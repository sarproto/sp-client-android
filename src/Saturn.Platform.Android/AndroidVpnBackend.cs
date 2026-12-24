using System.Text.Json;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Routing;
using Saturn.Core.Toml;

namespace Saturn.Platform.Android;

/// <summary>Serialized native SATURN v1.0 tunnel config passed to Android <c>VpnService</c>.</summary>
public sealed class AndroidTunnelConfig
{
    public string ProfileId { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public string Sni { get; set; } = "";
    public List<string> Addresses { get; set; } = [];
    public string PinSha256 { get; set; } = "";
    public string DevicePrivateKey { get; set; } = "";
    public string EnrollGrant { get; set; } = "";
    public string Transport { get; set; } = "auto";
    public bool Stealth { get; set; } = true;
    public bool Padding { get; set; } = true;
    public int Mtu { get; set; } = 1350;
    public bool AllowIpv6 { get; set; } = true;
    public bool KillSwitch { get; set; }
    public List<string> DnsUpstreams { get; set; } = [];
    public string VpnMode { get; set; } = "general";
    public List<string> Exclusions { get; set; } = [];
    public List<string> IncludedRoutes { get; set; } = [];
    public List<string> ExcludedRoutes { get; set; } = [];
    public string ConfigJson { get; set; } = "";
    public string Toml { get; set; } = "";

    public static AndroidTunnelConfig FromRequest(VpnSessionRequest request)
    {
        var compiled = RoutingCompiler.Compile(request.Rules, request.Routing);
        var settings = request.Settings.Clone();
        var rawIncluded = SplitRoutes(settings.TunIncludedRoutes);
        var rawExcluded = SplitRoutes(settings.TunExcludedRoutes);
        if (!settings.TunAllowIpv6)
        {
            rawIncluded.RemoveAll(route => route.Contains(':'));
            rawExcluded.RemoveAll(route => route.Contains(':'));
        }
        var computedIncluded = CidrMath.ExcludeCidrs(rawIncluded, rawExcluded).ToList();
        var engine = ClientConfigWriter.Build(request.Profile, settings, ConnectionMode.Tun, 10809,
            compiled.VpnMode, compiled.Exclusions, includeDeviceKey: true);
        return new AndroidTunnelConfig
        {
            ProfileId = request.Profile.Id.ToString(),
            ProfileName = request.Profile.Name,
            Sni = request.Profile.Endpoint.EffectiveSni,
            Addresses = [.. request.Profile.Endpoint.Addresses],
            PinSha256 = request.Profile.Endpoint.PinSha256,
            DevicePrivateKey = request.Profile.Endpoint.DevicePrivateKey,
            EnrollGrant = request.Profile.Endpoint.EnrollGrant,
            Transport = request.Profile.Endpoint.Transport.ToConfigValue(),
            Stealth = request.Profile.Endpoint.Stealth && settings.StealthMode,
            Padding = request.Profile.Endpoint.Padding,
            Mtu = settings.TunMtu,
            AllowIpv6 = settings.TunAllowIpv6,
            KillSwitch = settings.KillSwitch,
            DnsUpstreams = [.. request.Profile.Endpoint.DnsUpstreams],
            VpnMode = compiled.VpnMode,
            Exclusions = [.. compiled.Exclusions],
            IncludedRoutes = computedIncluded,
            ExcludedRoutes = rawExcluded,
            ConfigJson = engine.Json,
            Toml = engine.Toml,
        };
    }

    private static List<string> SplitRoutes(string value) =>
        value.Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public string ToJson() => JsonSerializer.Serialize(this);
}

/// <summary>Bridge to Android <c>VpnService</c> + embedded native <c>libsaturn_android.so</c>.</summary>
public interface IAndroidVpnBridge
{
    event Action<VpnSessionState, string?>? TunnelStateChanged;
    Task StartTunnelAsync(AndroidTunnelConfig config, CancellationToken cancellationToken);
    Task StopTunnelAsync(TimeSpan timeout);
    VpnTrafficCounters ReadCounters();
}

/// <summary>Portable Android VPN backend built around Android <c>VpnService</c> (no child processes).</summary>
public sealed class AndroidVpnBackend(IAndroidVpnBridge bridge) : IVpnBackend
{
    public bool SupportsProxyMode => false;

    public IVpnSession CreateSession(VpnSessionRequest request) => new AndroidVpnSession(bridge, request);

    public void RecoverStaleProcesses(AppSettings settings) { }
}

public sealed class AndroidVpnSession : IVpnSession
{
    private readonly IAndroidVpnBridge _bridge;
    private readonly VpnSessionRequest _request;
    private VpnSessionState _state = VpnSessionState.Stopped;
    private string? _lastError;
    private readonly List<string> _warnings = [];

    public AndroidVpnSession(IAndroidVpnBridge bridge, VpnSessionRequest request)
    {
        _bridge = bridge;
        _request = request;
        _bridge.TunnelStateChanged += OnBridgeStateChanged;
    }

    public VpnSessionState State => _state;
    public string? LastError => _lastError;
    public int ProcessId => 0;
    public string? ConfigPath => null;
    public IReadOnlyList<string> Warnings => _warnings;
    public VpnTrafficCounters Traffic => _bridge.ReadCounters();

    public event Action<VpnSessionState>? StateChanged;
    public event Action<int>? ProcessExited;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var config = AndroidTunnelConfig.FromRequest(_request);
        var compiled = RoutingCompiler.Compile(_request.Rules, _request.Routing);
        _warnings.Clear();
        _warnings.AddRange(compiled.Warnings);

        SetState(VpnSessionState.Starting, null);
        SetState(VpnSessionState.Connecting, null);
        try
        {
            await _bridge.StartTunnelAsync(config, cancellationToken).ConfigureAwait(false);
            if (_state != VpnSessionState.Connected)
                SetState(VpnSessionState.Connected, null);
        }
        catch (Exception ex)
        {
            SetState(VpnSessionState.Failed, ex.Message);
            throw new VpnSessionException("Failed to start Android VPN tunnel: " + ex.Message, ex);
        }
    }

    public async Task StopAsync(TimeSpan? timeout = null)
    {
        if (_state == VpnSessionState.Stopped) return;
        SetState(VpnSessionState.Stopping, null);
        await _bridge.StopTunnelAsync(timeout ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        SetState(VpnSessionState.Stopped, null);
    }

    public async ValueTask DisposeAsync()
    {
        _bridge.TunnelStateChanged -= OnBridgeStateChanged;
        await StopAsync().ConfigureAwait(false);
    }

    private void OnBridgeStateChanged(VpnSessionState state, string? error)
    {
        SetState(state, error);
        if (state == VpnSessionState.Stopped) ProcessExited?.Invoke(0);
    }

    private void SetState(VpnSessionState state, string? error)
    {
        _state = state;
        _lastError = error;
        StateChanged?.Invoke(state);
    }
}
