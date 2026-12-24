package org.saturn.ui.android;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Intent;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.VpnService;
import android.os.Build;
import android.os.ParcelFileDescriptor;
import org.json.JSONArray;
import org.json.JSONObject;
import org.saturn.core.SaturnClient;

/**
 * Android VpnService powered directly by native SATURN v1.0 (`libsaturn_android.so`).
 */
public final class SaturnVpnService extends VpnService {
    public static final String ACTION_START = "org.saturn.ui.android.START";
    public static final String ACTION_STOP = "org.saturn.ui.android.STOP";
    public static final String ACTION_STATE = "org.saturn.ui.android.VPN_STATE";
    public static final String EXTRA_CONFIG_JSON = "config_json";
    public static final String EXTRA_STATE = "state";
    public static final String EXTRA_ERROR = "error";
    private static final String CHANNEL_ID = "saturn_vpn";

    private SaturnClient client;
    private ParcelFileDescriptor tunInterface;
    private ConnectivityManager.NetworkCallback networkCallback;

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null) {
            stopSelf();
            return START_NOT_STICKY;
        }
        String action = intent.getAction();
        if (ACTION_STOP.equals(action)) {
            stopTunnel();
            stopSelf();
            return START_NOT_STICKY;
        }
        String configJson = intent.getStringExtra(EXTRA_CONFIG_JSON);
        if (configJson != null && !configJson.isEmpty()) {
            startForeground(1, buildNotification("Connecting…"));
            startTunnel(configJson);
        }
        return START_NOT_STICKY;
    }

    private synchronized void startTunnel(String wrapperJson) {
        stopTunnel();
        try {
            JSONObject obj = new JSONObject(wrapperJson);
            String coreJson = obj.optString("ConfigJson", wrapperJson);
            int mtu = obj.optInt("Mtu", 1350);
            boolean allowIpv6 = obj.optBoolean("AllowIpv6", true);

            Builder builder = new Builder()
                    .setSession(obj.optString("ProfileName", "Saturn"))
                    .setMtu(Math.max(576, Math.min(1500, mtu)))
                    .addAddress("172.20.2.13", 32);

            if (allowIpv6) {
                builder.addAddress("fdfd:29::2", 64);
            }

            JSONArray dns = obj.optJSONArray("DnsUpstreams");
            if (dns != null && dns.length() > 0) {
                for (int i = 0; i < dns.length(); i++) {
                    String d = dns.optString(i, "").trim();
                    if (!d.isEmpty() && !d.contains("://")) builder.addDnsServer(d);
                }
            } else {
                builder.addDnsServer("1.1.1.1");
                builder.addDnsServer("1.0.0.1");
            }

            JSONArray routes = obj.optJSONArray("IncludedRoutes");
            if (routes != null && routes.length() > 0) {
                for (int i = 0; i < routes.length(); i++) {
                    String cidr = routes.optString(i, "").trim();
                    int slash = cidr.indexOf('/');
                    if (slash > 0) {
                        builder.addRoute(cidr.substring(0, slash), Integer.parseInt(cidr.substring(slash + 1)));
                    }
                }
            } else {
                builder.addRoute("0.0.0.0", 0);
            }

            builder.addDisallowedApplication(getPackageName());
            tunInterface = builder.establish();
            if (tunInterface == null) {
                broadcastState(SaturnClient.STATE_FAILED, "VPN interface unavailable");
                return;
            }

            client = new SaturnClient(coreJson, new SaturnClient.Listener() {
                @Override
                public boolean protectSocket(int fd) {
                    return SaturnVpnService.this.protect(fd);
                }

                @Override
                public void onStateChanged(int state, String detail) {
                    String label = state == SaturnClient.STATE_CONNECTED ? "Connected" :
                            state == SaturnClient.STATE_CONNECTING ? "Connecting…" :
                            state == SaturnClient.STATE_RECONNECTING ? "Reconnecting…" : "Disconnected";
                    updateNotification(label);
                    broadcastState(state, detail);
                }
            });

            int fd = tunInterface.detachFd();
            tunInterface = null;
            if (!client.start(fd)) {
                broadcastState(SaturnClient.STATE_FAILED, "Native Saturn tunnel failed to start");
                stopTunnel();
                return;
            }
            registerNetworkCallback();
        } catch (Exception ex) {
            broadcastState(SaturnClient.STATE_FAILED, ex.getMessage());
            stopTunnel();
        }
    }

    private synchronized void stopTunnel() {
        unregisterNetworkCallback();
        if (client != null) {
            try { client.stop(); } catch (Throwable ignored) {}
            try { client.close(); } catch (Throwable ignored) {}
            client = null;
        }
        if (tunInterface != null) {
            try { tunInterface.close(); } catch (Throwable ignored) {}
            tunInterface = null;
        }
        broadcastState(SaturnClient.STATE_DISCONNECTED, null);
    }

    private void registerNetworkCallback() {
        ConnectivityManager cm = (ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE);
        if (cm == null) return;
        networkCallback = new ConnectivityManager.NetworkCallback() {
            @Override
            public void onAvailable(Network network) {
                if (client != null) client.notifyNetworkChange(true);
            }

            @Override
            public void onLost(Network network) {
                if (client != null) client.notifyNetworkChange(false);
            }
        };
        cm.registerDefaultNetworkCallback(networkCallback);
    }

    private void unregisterNetworkCallback() {
        if (networkCallback == null) return;
        ConnectivityManager cm = (ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE);
        if (cm != null) {
            try { cm.unregisterNetworkCallback(networkCallback); } catch (Throwable ignored) {}
        }
        networkCallback = null;
    }

    private void broadcastState(int state, String error) {
        Intent i = new Intent(ACTION_STATE);
        i.setPackage(getPackageName());
        i.putExtra(EXTRA_STATE, state);
        if (error != null) i.putExtra(EXTRA_ERROR, error);
        sendBroadcast(i);
    }

    private Notification buildNotification(String text) {
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && nm != null) {
            nm.createNotificationChannel(new NotificationChannel(CHANNEL_ID, "Saturn VPN", NotificationManager.IMPORTANCE_LOW));
        }
        PendingIntent pi = PendingIntent.getActivity(this, 0,
                new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder nb = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);
        return nb.setContentTitle("Saturn VPN")
                .setContentText(text)
                .setSmallIcon(android.R.drawable.ic_lock_lock)
                .setContentIntent(pi)
                .setOngoing(true)
                .build();
    }

    private void updateNotification(String text) {
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        if (nm != null) nm.notify(1, buildNotification(text));
    }

    @Override
    public void onDestroy() {
        stopTunnel();
        super.onDestroy();
    }
}
