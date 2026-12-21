# TrustTunnel UI — Android (`ttui-client-android`)

> **Status: port not started yet.** The repository currently contains only this description and the
> license — there is no Android client source code yet.

A client for the **TrustTunnel** VPN protocol for Android. The platform-independent core (models,
`tt://`/TOML, routing, subscriptions, `ConnectionController`, ViewModels) is already available in
[ttui-client-shared](https://github.com/trusttunnel-ui/ttui-client-shared); the working Windows version
lives in [ttui-client-windows](https://github.com/trusttunnel-ui/ttui-client-windows).

## What will appear in this repository

The porting checklist and contracts are in
[PORTING.md](https://github.com/trusttunnel-ui/ttui-client-shared/blob/main/docs/PORTING.md).

- An Android UI head (.NET MAUI or Jetpack Compose) built around the same `MainViewModel` and sections:
  `dashboard`, `servers`, `routing`, `logs`, `settings`.
- The `TrustTunnel.Platform.Android` project with adapters for the `TrustTunnel.Core.Platform` contracts:
  - `IAppPaths` — `Context.FilesDir`;
  - `ISecretProtector` — Android Keystore / EncryptedSharedPreferences;
  - `ISystemProxy`, `IProcessResolver` — `UnsupportedSystemProxy` / `NullProcessResolver`;
  - `IPrivilegeService` — elevation not supported;
  - `IStartupService` — not supported (or WorkManager);
  - `IUrlProtocolService` — `<intent-filter>` for the `tt://` scheme in `AndroidManifest.xml`;
  - `ITrafficMeter` — `TrafficStats`/accounting in `VpnService`;
  - `INetworkProbe`, `IUiDispatcher`, `IEngineManager` ("embedded in the app" stub).
- A dedicated `IVpnBackend`/`IVpnSession` on top of `VpnService` (foreground service) and the embedded
  TrustTunnel library — `DesktopVpnBackend` is not used on mobile.
- The shared code is connected as the `shared/` git submodule
  (`git submodule add https://github.com/trusttunnel-ui/ttui-client-shared.git shared`).

## Build

Not applicable yet: there is no source code in this repository. CI auto-detects a .NET solution
(`*.sln`/`*.slnx`) or a Gradle wrapper (`gradlew`) as soon as one is added.

## License

MIT, see [LICENSE](LICENSE). The official [TrustTunnel Client](https://github.com/TrustTunnel/TrustTunnelClient)
engine is Apache-2.0.
