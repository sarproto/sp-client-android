# Spui UI — Android (`spui-client-android`)

A simple, kid-friendly **Spui** VPN client for Android built around the shared portable layer
[spui-client-shared](https://github.com/trusttunnel-ui/spui-client-shared) (`shared/` submodule).

## What's included

- `src/Spui.Platform.Android` (`net10.0`) — portable, unit-tested Android adapters:
  - `AndroidAppPaths` — app container paths (`FilesDir`);
  - `AndroidSecretProtector` — AES-256-GCM envelope encryption backed by `IAndroidKeystoreBridge` (with legacy `plain1:` compatibility);
  - `AndroidVpnBackend` / `AndroidVpnSession` / `AndroidTunnelConfig` — `VpnService` session state machine, JSON IPC config, and `RoutingCompiler` split-tunneling;
  - `AndroidPrivilegeService`, `AndroidStartupService`, `AndroidProtocolService`, `AndroidEmbeddedEngineManager`, `AndroidTrafficMeter`.
- `src/Spui.Android.App` (`net10.0-android`) — native Android app head featuring:
  - `MainActivity` — simple 3-tab UI (`Home`, `Servers`, `More`), animated breathing shield orb with spring bounce, one-tap **Turn On / Turn Off**, `sar://` deep-link intent handling, and dark/bright toggle;
  - `SpuiVpnService` — foreground `VpnService` with persistent notification and one-tap **Turn Off** action;
  - `Properties/AndroidManifest.xml` — VPN permission, foreground service declaration, and `sar://` `<intent-filter>`.
- `tests/Spui.Android.Tests` — unit tests for Android adapters and VPN session lifecycle.

## Build and test

Portable adapters & tests (runs on Windows, Linux, macOS without the Android workload):

```bash
dotnet build Spui.Android.slnx -c Release
dotnet test Spui.Android.slnx -c Release --no-build
```

Native Android app (`net10.0-android`, requires `.NET` Android workload and Android SDK):

```bash
dotnet workload install android
dotnet build src/Spui.Android.App/Spui.Android.App.csproj -c Release
```

## Notes

- To complete packet forwarding inside `SpuiVpnService`, link the compiled native `libspui_client.so` (JNI) and pass `_tunInterface.Fd` + `ExtraConfigJson` into it.
- For remote GitHub Actions CI, push the updated `spui-client-shared` commit referenced by `shared/`.

## Release signing

Release APKs/AAB are signed in CI with a persistent release keystore. The workflow requires these
repository secrets (otherwise the build fails before publishing):

- `ANDROID_SIGNING_KEYSTORE_BASE64` — base64-encoded PKCS12/JKS keystore
- `ANDROID_SIGNING_STORE_PASSWORD` — keystore password
- `ANDROID_SIGNING_KEY_ALIAS` — key alias
- `ANDROID_SIGNING_KEY_PASSWORD` — key password

Keep the same keystore across releases: Android refuses to update an installed app whose signing
certificate differs from the previous build (`INSTALL_FAILED_UPDATE_INCOMPATIBLE`).

## Installation

- `spui-client-android-arm64.apk` — for ARM64 phones/tablets.
- `spui-client-android-x64.apk` — for x86_64 emulators.
- `spui-client-android-arm64.aab` — for Google Play upload (signed with the same release key).

## License

MIT, see [LICENSE](LICENSE). The official [Spui Client](https://github.com/Spui/SpuiClient) engine is Apache-2.0.
