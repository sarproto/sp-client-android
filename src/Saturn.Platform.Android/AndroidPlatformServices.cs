using Saturn.Core.Platform;

namespace Saturn.Platform.Android;

public static class AndroidAppPaths
{
    public static AppPaths Create(string filesDir, string? nativeLibDir = null)
    {
        var root = string.IsNullOrWhiteSpace(filesDir)
            ? Path.Combine(Path.GetTempPath(), "StAndroid")
            : filesDir;
        return new AppPaths(root, nativeLibDir ?? Path.Combine(root, "native"));
    }
}

public sealed class AndroidPrivilegeService : IPrivilegeService
{
    public bool IsElevated => true;
    public bool IsElevationSupported => false;
    public string ExecutablePath => "";
    public bool RelaunchElevated(string arguments) => false;
}

public sealed class AndroidStartupService : IStartupService
{
    public bool IsSupported => false;
    public bool IsEnabled() => false;
    public void SetEnabled(bool enabled) { }
}

public sealed class AndroidProtocolService : IUrlProtocolService
{
    public bool IsSupported => true;
    public bool IsRegistered() => true;
    public void Register() { }
    public void Unregister() { }
}

/// <summary>Status-only engine manager for the embedded native <c>libtrusttunnel_android.so</c> library.</summary>
public sealed class AndroidEmbeddedEngineManager : IEngineManager
{
    private readonly string _version;

    public AndroidEmbeddedEngineManager(string version = "1.3.0") => _version = version;

    public string ExecutableFileName => "libtrusttunnel_android.so";
    public string? BundledExecutablePath => "embedded://libtrusttunnel_android.so";

    public EngineInfo? Find(string? configuredPath = null) =>
        new("embedded://libtrusttunnel_android.so", "", _version, IsBundled: true);

    public Task<EngineDownloadResult> DownloadLatestAsync(
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The Saturn engine is embedded inside the Android app.");
}

public sealed class AndroidTrafficMeter : ITrafficMeter
{
    private Func<(long Rx, long Tx)>? _reader;

    public AndroidTrafficMeter(Func<(long Rx, long Tx)>? reader = null) => _reader = reader;

    public void AttachReader(Func<(long Rx, long Tx)> reader) => _reader = reader;

    public AdapterCounters Read(string adapterName)
    {
        if (_reader == null) return default;
        var (rx, tx) = _reader();
        return new AdapterCounters(rx, tx);
    }
}
