package org.saturn.ui.android;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.VpnService;
import android.os.Build;
import android.os.ParcelFileDescriptor;

import com.adguard.trusttunnel.VpnClient;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.net.InetAddress;
import java.security.KeyStore;
import java.security.cert.CertificateFactory;
import java.security.cert.X509Certificate;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import javax.net.ssl.TrustManager;
import javax.net.ssl.TrustManagerFactory;
import javax.net.ssl.X509TrustManager;

/**
 * Android VpnService backed by the upstream TrustTunnel native engine.
 * Creates the TUN interface, hands its file descriptor to libtrusttunnel_android.so,
 * protects engine sockets and reports native connection states to the .NET UI.
 */
public final class SaturnVpnService extends VpnService {
    public static final String ACTION_START = "org.saturn.ui.android.action.START";
    public static final String ACTION_STOP = "org.saturn.ui.android.action.STOP";
    public static final String EXTRA_CONFIG_JSON = "config_json";
    public static final String STATE_ACTION = "org.saturn.ui.android.VPN_STATE";
    public static final String EXTRA_STATE = "state";
    public static final String EXTRA_ERROR = "error";

    private static final String PREFS = "saturn_vpn";
    private static final String PREF_CONFIG = "config_json";
    private static final String CHANNEL_ID = "saturn_vpn";
    private static final int NOTIFICATION_ID = 1001;

    private static final int STATE_DISCONNECTED = 0;
    private static final int STATE_CONNECTED = 2;

    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private ParcelFileDescriptor tunInterface;
    private VpnClient client;
    private ConnectivityManager connectivityManager;
    private ConnectivityManager.NetworkCallback networkCallback;
    private CertificateVerifier certificateVerifier;
    private volatile boolean stopping;
    private volatile boolean everConnected;
    private boolean started;

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent != null ? intent.getAction() : null;
        if (ACTION_STOP.equals(action)) {
            clearPersistedConfig();
            requestStop();
            return START_NOT_STICKY;
        }

        // Satisfy Android 12+ foreground-service deadline before inspecting config / Always-On restarts.
        ensureNotificationChannel();
        startForegroundCompat(buildNotification("Connecting..."));

        String config = intent != null ? intent.getStringExtra(EXTRA_CONFIG_JSON) : null;
        if (config == null || config.isEmpty()) {
            config = getSharedPreferences(PREFS, MODE_PRIVATE).getString(PREF_CONFIG, null);
        }
        if (config == null || config.isEmpty()) {
            stopForegroundCompat();
            stopSelf();
            return START_NOT_STICKY;
        }

        final String startConfig = config;
        persistSanitizedConfig(startConfig);
        executor.execute(new Runnable() {
            @Override
            public void run() {
                startTunnel(startConfig);
            }
        });
        return START_STICKY;
    }

    private void startForegroundCompat(Notification notification) {
        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        } else {
            startForeground(NOTIFICATION_ID, notification);
        }
    }

    private void stopForegroundCompat() {
        if (Build.VERSION.SDK_INT >= 33) {
            stopForeground(STOP_FOREGROUND_REMOVE);
        } else {
            stopForeground(true);
        }
    }

    private void persistSanitizedConfig(String configJson) {
        try {
            JSONObject obj = new JSONObject(configJson);
            obj.remove("Password");
            getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString(PREF_CONFIG, obj.toString()).apply();
        } catch (Exception ignored) {
            clearPersistedConfig();
        }
    }

    private void clearPersistedConfig() {
        getSharedPreferences(PREFS, MODE_PRIVATE).edit().remove(PREF_CONFIG).apply();
    }

    private void startTunnel(String configJson) {
        stopping = false;
        everConnected = false;
        try {
            if (started) {
                stopClient(false);
            }
            JSONObject cfg = new JSONObject(configJson);
            String toml = cfg.optString("Toml", "");
            if (toml.isEmpty()) {
                throw new IllegalStateException("Missing engine configuration");
            }
            int mtu = cfg.optInt("Mtu", 1350);
            if (mtu < 576) mtu = 1350;
            boolean allowIpv6 = cfg.optBoolean("AllowIpv6", true);
            boolean killSwitch = cfg.optBoolean("KillSwitch", false);
            String[] included = jsonArray(cfg.optJSONArray("IncludedRoutes"));
            String[] excluded = jsonArray(cfg.optJSONArray("ExcludedRoutes"));
            String[] dns = jsonArray(cfg.optJSONArray("DnsUpstreams"));

            certificateVerifier = new CertificateVerifier();
            tunInterface = createTunInterface(mtu, allowIpv6, killSwitch, included, excluded, dns);
            if (tunInterface == null) {
                throw new IllegalStateException("VPN permission was not granted or TUN setup failed");
            }

            client = new VpnClient(toml, new VpnClient.Listener() {
                @Override
                public boolean protectSocket(int socket) {
                    return protect(socket);
                }

                @Override
                public boolean verifyCertificate(byte[] certificate, List<byte[]> chain) {
                    return certificateVerifier != null && certificateVerifier.verify(certificate, chain);
                }

                @Override
                public void onStateChanged(int state) {
                    handleNativeState(state);
                }

                @Override
                public void onConnectionInfo(String info) {
                }
            });

            registerNetworkCallback();
            ParcelFileDescriptor tun = tunInterface;
            tunInterface = null;
            if (!client.start(tun, false)) {
                throw new IllegalStateException("The VPN engine failed to start");
            }
            started = true;
        } catch (Exception ex) {
            fail(ex.getMessage() != null ? ex.getMessage() : ex.toString());
        }
    }

    private ParcelFileDescriptor createTunInterface(
            int mtu,
            boolean allowIpv6,
            boolean killSwitch,
            String[] includedRoutes,
            String[] excludedRoutes,
            String[] dnsUpstreams) throws Exception {
        Builder builder = new Builder()
                .setSession("Saturn")
                .setMtu(mtu)
                .addAddress("172.20.2.13", 32);

        if (allowIpv6) {
            builder.addAddress("fdfd:29::2", 64);
        }
        if (killSwitch && Build.VERSION.SDK_INT >= 29) {
            builder.setMetered(false);
        }

        if (dnsUpstreams.length > 0) {
            builder.addDnsServer("198.18.53.53");
        } else {
            builder.addDnsServer("1.1.1.1");
            builder.addDnsServer("1.0.0.1");
            if (allowIpv6) {
                builder.addDnsServer("2606:4700:4700::1111");
                builder.addDnsServer("2606:4700:4700::1001");
            }
        }

        String[] effectiveExcluded = new String[excludedRoutes.length + 2];
        System.arraycopy(excludedRoutes, 0, effectiveExcluded, 0, excludedRoutes.length);
        effectiveExcluded[excludedRoutes.length] = "0.0.0.0/8";
        effectiveExcluded[excludedRoutes.length + 1] = "224.0.0.0/3";

        String[] routes = VpnClient.excludeCidr(includedRoutes, effectiveExcluded);
        if (routes == null) {
            throw new IllegalStateException("Failed to compile TUN routes");
        }
        for (String route : routes) {
            if (!allowIpv6 && route.indexOf(':') >= 0) continue;
            String[] parts = route.split("/", 2);
            if (parts.length != 2) {
                throw new IllegalStateException("Invalid route: " + route);
            }
            InetAddress address = InetAddress.getByName(parts[0]);
            int prefix = Integer.parseInt(parts[1]);
            builder.addRoute(address, prefix);
        }
        return builder.establish();
    }

    private void registerNetworkCallback() {
        if (connectivityManager == null) {
            connectivityManager = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
        }
        if (connectivityManager == null) {
            return;
        }
        networkCallback = new ConnectivityManager.NetworkCallback() {
            @Override
            public void onAvailable(Network network) {
                VpnClient current = client;
                if (current != null) current.notifyNetworkChange(true);
            }

            @Override
            public void onLost(Network network) {
                VpnClient current = client;
                if (current != null) current.notifyNetworkChange(false);
            }
        };
        try {
            connectivityManager.registerDefaultNetworkCallback(networkCallback);
        } catch (Exception ignored) {
            networkCallback = null;
        }
    }

    private void unregisterNetworkCallback() {
        if (connectivityManager != null && networkCallback != null) {
            try {
                connectivityManager.unregisterNetworkCallback(networkCallback);
            } catch (Exception ignored) {
            }
        }
        networkCallback = null;
    }

    private void handleNativeState(int state) {
        if (state == STATE_CONNECTED) {
            everConnected = true;
            updateNotification("Connected");
        }
        if (state == STATE_DISCONNECTED) {
            if (stopping) {
                broadcastState(STATE_DISCONNECTED, null);
            } else {
                broadcastState(STATE_DISCONNECTED, everConnected ? null : "The VPN engine disconnected");
                stopping = true;
                executor.execute(new Runnable() {
                    @Override
                    public void run() {
                        stopClient(false);
                        stopForegroundCompat();
                        stopSelf();
                    }
                });
            }
            return;
        }
        broadcastState(state, null);
    }

    private void fail(String message) {
        broadcastState(STATE_DISCONNECTED, message != null ? message : "VPN failed to start");
        stopClient(false);
        stopping = true;
        stopForegroundCompat();
        stopSelf();
    }

    private void requestStop() {
        stopping = true;
        executor.execute(new Runnable() {
            @Override
            public void run() {
                stopClient(true);
                stopForegroundCompat();
                stopSelf();
            }
        });
    }

    private void stopClient(boolean notify) {
        unregisterNetworkCallback();
        VpnClient current = client;
        client = null;
        if (current != null) {
            try { current.stop(); } catch (Exception ignored) { }
            try { current.close(); } catch (Exception ignored) { }
        }
        if (tunInterface != null) {
            try { tunInterface.close(); } catch (Exception ignored) { }
            tunInterface = null;
        }
        started = false;
        if (notify) {
            broadcastState(STATE_DISCONNECTED, null);
        }
    }

    private void broadcastState(int state, String error) {
        Intent intent = new Intent(STATE_ACTION);
        intent.setPackage(getPackageName());
        intent.putExtra(EXTRA_STATE, state);
        if (error != null) intent.putExtra(EXTRA_ERROR, error);
        sendBroadcast(intent);
    }

    private static String[] jsonArray(JSONArray array) {
        if (array == null) return new String[0];
        String[] result = new String[array.length()];
        for (int i = 0; i < result.length; i++) {
            result[i] = array.optString(i, "");
        }
        return result;
    }

    @Override
    public void onRevoke() {
        clearPersistedConfig();
        requestStop();
    }

    @Override
    public void onDestroy() {
        stopping = true;
        stopClient(false);
        stopForegroundCompat();
        executor.shutdownNow();
        super.onDestroy();
    }

    private void ensureNotificationChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return;
        NotificationManager manager = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        if (manager == null) return;
        NotificationChannel channel = new NotificationChannel(CHANNEL_ID, "Saturn Protection", NotificationManager.IMPORTANCE_LOW);
        channel.setDescription("Shows whether the VPN tunnel is running");
        manager.createNotificationChannel(channel);
    }

    private Notification buildNotification(String text) {
        Intent openIntent = getPackageManager().getLaunchIntentForPackage(getPackageName());
        PendingIntent openPending = null;
        if (openIntent != null) {
            openPending = PendingIntent.getActivity(this, 0, openIntent,
                    PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        }
        Intent stopIntent = new Intent(this, SaturnVpnService.class).setAction(ACTION_STOP);
        PendingIntent stopPending = PendingIntent.getService(this, 1, stopIntent,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);

        Notification.Builder builder;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            builder = new Notification.Builder(this, CHANNEL_ID);
        } else {
            builder = new Notification.Builder(this);
        }
        int smallIcon = getResources().getIdentifier("ic_vpn_notification", "drawable", getPackageName());
        if (smallIcon == 0) {
            smallIcon = android.R.drawable.ic_lock_lock;
        }
        builder
                .setContentTitle("Saturn")
                .setContentText(text)
                .setSmallIcon(smallIcon)
                .setOngoing(true)
                .addAction(new Notification.Action.Builder(android.R.drawable.ic_menu_close_clear_cancel, "Turn Off", stopPending).build());
        if (openPending != null) {
            builder.setContentIntent(openPending);
        }
        return builder.build();
    }

    private void updateNotification(String text) {
        NotificationManager manager = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        if (manager != null) {
            manager.notify(NOTIFICATION_ID, buildNotification(text));
        }
    }

    /** Certificate verification using Android's system CA store when no pinned certificate is supplied. */
    private static final class CertificateVerifier {
        private final CertificateFactory certificateFactory;
        private final TrustManagerFactory trustManagerFactory;

        CertificateVerifier() throws Exception {
            certificateFactory = CertificateFactory.getInstance("X.509");
            KeyStore keyStore = KeyStore.getInstance("AndroidCAStore");
            keyStore.load(null, null);
            trustManagerFactory = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm());
            trustManagerFactory.init(keyStore);
        }

        boolean verify(byte[] certificate, List<byte[]> rawChain) {
            try {
                if (certificate == null) return false;
                List<X509Certificate> chain = new ArrayList<>();
                chain.add((X509Certificate) certificateFactory.generateCertificate(new ByteArrayInputStream(certificate)));
                if (rawChain != null) {
                    for (byte[] item : rawChain) {
                        if (item != null) {
                            chain.add((X509Certificate) certificateFactory.generateCertificate(new ByteArrayInputStream(item)));
                        }
                    }
                }
                for (TrustManager manager : trustManagerFactory.getTrustManagers()) {
                    if (manager instanceof X509TrustManager) {
                        ((X509TrustManager) manager).checkServerTrusted(chain.toArray(new X509Certificate[0]), "UNKNOWN");
                    }
                }
                return true;
            } catch (Exception ex) {
                return false;
            }
        }
    }
}
