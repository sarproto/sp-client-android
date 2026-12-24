using Saturn.Core.Crypto;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Platform.Android;
using Xunit;

namespace Saturn.Android.Tests;

public class AndroidPlatformTests
{
    private sealed class FakeAndroidVpnBridge : IAndroidVpnBridge
    {
        public AndroidTunnelConfig? LastConfig { get; private set; }
        public bool Stopped { get; private set; }
        public VpnTrafficCounters Counters { get; set; } = new() { BytesDown = 2048, BytesUp = 1024 };

        public event Action<VpnSessionState, string?>? TunnelStateChanged;

        public Task StartTunnelAsync(AndroidTunnelConfig config, CancellationToken cancellationToken)
        {
            LastConfig = config;
            TunnelStateChanged?.Invoke(VpnSessionState.Connected, null);
            return Task.CompletedTask;
        }

        public Task StopTunnelAsync(TimeSpan timeout)
        {
            Stopped = true;
            TunnelStateChanged?.Invoke(VpnSessionState.Stopped, null);
            return Task.CompletedTask;
        }

        public VpnTrafficCounters ReadCounters() => Counters;
    }

    [Fact]
    public void AndroidSecretProtector_RoundTripsAesGcmAndReadsLegacyPlain1()
    {
        var protector = new AndroidSecretProtector();
        var encrypted = protector.Protect("android-vpn-secret");
        Assert.StartsWith(AndroidSecretProtector.Prefix, encrypted);
        Assert.DoesNotContain("android-vpn-secret", encrypted);
        Assert.Equal("android-vpn-secret", protector.Unprotect(encrypted));

        var legacy = "plain1:" + Convert.ToBase64String("legacy-secret"u8.ToArray());
        Assert.Equal("legacy-secret", protector.Unprotect(legacy));
    }

    [Fact]
    public async Task AndroidVpnBackend_CompilesRoutingAndDrivesLifecycle()
    {
        var bridge = new FakeAndroidVpnBridge();
        var backend = new AndroidVpnBackend(bridge);
        Assert.False(backend.SupportsProxyMode);
        var (priv, _) = Ed25519.GenerateKeyPair();
        var request = new VpnSessionRequest
        {
            Profile = new Profile
            {
                Name = "Amsterdam",
                Endpoint = new EndpointConfig
                {
                    CustomSni = "nl.example.com",
                    Addresses = ["203.0.113.10:443"],
                    DevicePrivateKey = priv,
                    PinSha256 = new string('a', 64),
                },
            },
            Settings = new AppSettings { Mode = ConnectionMode.Tun, TunMtu = 1400 },
            Mode = ConnectionMode.Tun,
            Rules =
            [
                new RoutingRule { Name = "Direct example", Target = RuleTargetType.DomainSuffix, Value = "example.org", Action = RuleAction.Direct, Enabled = true },
            ],
            Routing = new RoutingSettings { FinalAction = RuleAction.Proxy },
        };

        await using var session = backend.CreateSession(request);
        await session.StartAsync();

        Assert.Equal(VpnSessionState.Connected, session.State);
        Assert.NotNull(bridge.LastConfig);
        Assert.Equal("general", bridge.LastConfig!.VpnMode);
        Assert.Contains("example.org", bridge.LastConfig.Exclusions);
        Assert.Equal(1400, bridge.LastConfig.Mtu);
        Assert.Contains("[listener.tun]", bridge.LastConfig.Toml);
        Assert.Contains("sni = \"nl.example.com\"", bridge.LastConfig.Toml);
        Assert.Contains("addresses = [\"203.0.113.10:443\"]", bridge.LastConfig.Toml);
        Assert.Contains("mtu = 1400", bridge.LastConfig.Toml);
        Assert.NotEmpty(bridge.LastConfig.IncludedRoutes);
        Assert.Contains("\"stealth\":true", bridge.LastConfig.ConfigJson);
        Assert.Equal(2048, session.Traffic.BytesDown);

        await session.StopAsync();
        Assert.True(bridge.Stopped);
        Assert.Equal(VpnSessionState.Stopped, session.State);
    }

    [Fact]
    public void AndroidAdapters_ReportMobileCapabilities()
    {
        Assert.False(new AndroidPrivilegeService().IsElevationSupported);
        Assert.False(new AndroidStartupService().IsSupported);
        Assert.True(new AndroidProtocolService().IsSupported);

        var engine = new AndroidEmbeddedEngineManager("1.0.0").Find();
        Assert.NotNull(engine);
        Assert.True(engine!.IsBundled);
        Assert.Equal("libsaturn_android.so", new AndroidEmbeddedEngineManager().ExecutableFileName);

        var meter = new AndroidTrafficMeter(() => (500, 300));
        Assert.Equal(new AdapterCounters(500, 300), meter.Read("tun0"));
    }
}
