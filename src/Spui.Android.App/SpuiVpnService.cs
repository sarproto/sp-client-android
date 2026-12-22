using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Spui.Core.Platform;
using Spui.Platform.Android;
using Spui.Presentation;

namespace Spui.Android.App;

/// <summary>Foreground Android VpnService that establishes the TUN interface and feeds the embedded Spui library.</summary>
[global::Android.Runtime.Register("org.spui.ui.android.SpuiVpnService")]
public sealed class SpuiVpnService : VpnService
{
    public const string ActionStart = "org.spui.ui.android.action.START";
    public const string ActionStop = "org.spui.ui.android.action.STOP";
    public const string ExtraConfigJson = "config_json";
    private const string ChannelId = "spui_vpn";
    private const int NotificationId = 1001;

    private ParcelFileDescriptor? _tunInterface;

    public static event Action<VpnSessionState, string?>? StateChanged;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var action = intent?.Action;
        if (action == ActionStop)
        {
            StopTunnel();
            return StartCommandResult.NotSticky;
        }

        EnsureNotificationChannel();
        StartForeground(NotificationId, BuildNotification("Turning on safety…"));

        try
        {
            var builder = new Builder(this)
                .SetSession("Spui")
                .SetMtu(1350)
                .AddAddress("10.0.0.2", 32)
                .AddRoute("0.0.0.0", 0)
                .AddDnsServer("1.1.1.1");

            _tunInterface?.Close();
            _tunInterface = builder.Establish();
            if (_tunInterface == null)
            {
                StateChanged?.Invoke(VpnSessionState.Failed, "VPN permission was not granted.");
                StopSelf();
                return StartCommandResult.NotSticky;
            }

            // NOTE: Pass _tunInterface.Fd and ExtraConfigJson into the embedded libspui_client.so JNI entry point.
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            manager?.Notify(NotificationId, BuildNotification(UiContract.Texts.ConnectedTitle));
            StateChanged?.Invoke(VpnSessionState.Connected, null);
        }
        catch (Exception ex)
        {
            StateChanged?.Invoke(VpnSessionState.Failed, ex.Message);
            StopTunnel();
        }
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        StopTunnel();
        base.OnDestroy();
    }

    private void StopTunnel()
    {
        try { _tunInterface?.Close(); } catch { }
        _tunInterface = null;
        StateChanged?.Invoke(VpnSessionState.Stopped, null);
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    private void EnsureNotificationChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var channel = new NotificationChannel(ChannelId, "Spui Protection", NotificationImportance.Low)
        {
            Description = "Shows whether your internet safety is turned on"
        };
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        manager?.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification(string text)
    {
        var openIntent = new Intent(this, typeof(MainActivity));
        var openPending = PendingIntent.GetActivity(this, 0, openIntent, PendingIntentFlags.Immutable);

        var stopIntent = new Intent(this, typeof(SpuiVpnService)).SetAction(ActionStop);
        var stopPending = PendingIntent.GetService(this, 1, stopIntent, PendingIntentFlags.Immutable);

#pragma warning disable CA1422
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);
#pragma warning restore CA1422

        return builder
            .SetContentTitle("Spui")
            .SetContentText(text)
            .SetSmallIcon(global::Android.Resource.Drawable.IcLockLock)
            .SetOngoing(true)
            .SetContentIntent(openPending)
            .AddAction(new Notification.Action.Builder(null, UiContract.Texts.TurnOff, stopPending).Build())
            .Build();
    }
}
