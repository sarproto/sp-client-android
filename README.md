# Sp UI — Android (`sp-client-android`)

A simple, kid-friendly **Sp** VPN client for Android built around the shared portable layer
[sp-client-shared](https://github.com/sarproto/sp-client-shared) (`shared/` submodule).

## What's included

- `src/Sp.Platform.Android` (`net10.0`) — portable, unit-tested Android adapters:
  - `AndroidAppPaths` — app container paths (`FilesDir`);
  - `AndroidSecretProtector` — AES-256-GCM envelope encryption backed by `IAndroidKeystoreBridge` (with legacy `plain1:` compatibility);
  - `AndroidVpnBackend` / `AndroidVpnSession` / `AndroidTunnelConfig` — `VpnService` session state machine, JSON session payload with the generated engine TOML, and `RoutingCompiler` split-tunneling;
  - `AndroidPrivilegeService`, `AndroidStartupService`, `AndroidProtocolService`, `AndroidEmbeddedEngineManager`, `AndroidTrafficMeter`.
- `src/Sp.Android.App` (`net10.0-android`) — native Android app head featuring:
  - `MainActivity` — simple 3-tab UI (`Home`, `Servers`, `More`), animated breathing shield orb with spring bounce, one-tap **Turn On / Turn Off**, `sar://` deep-link intent handling, and dark/bright toggle;
  - `SpVpnService` (`Java/org/sp/ui/android/SpVpnService.java`) — foreground `VpnService` backed by the official TrustTunnel native engine (`libtrusttunnel_android.so` v1.3.0 from the official Android SDK): creates the TUN interface, protects engine sockets, reports native connection states and supports Always-On restarts;
  - `Java/com/adguard/trusttunnel/VpnClient.java` — dependency-free JNI wrapper for the official native engine (no Kotlin/AndroidX runtime required);
  - `libs/trusttunnel/<abi>/libtrusttunnel_android.so` — bundled official native engine for `arm64-v8a`, `armeabi-v7a`, `x86` and `x86_64`;
  - `Properties/AndroidManifest.xml` — VPN permission, foreground service declaration, and `sar://` `<intent-filter>`.
- `tests/Sp.Android.Tests` — unit tests for Android adapters and VPN session lifecycle.

## Build and test

Portable adapters & tests (runs on Windows, Linux, macOS without the Android workload):

```bash
dotnet build Sp.Android.slnx -c Release
dotnet test Sp.Android.slnx -c Release --no-build
```

Native Android app (`net10.0-android`, requires `.NET` Android workload and Android SDK):

```bash
dotnet workload install android
dotnet build src/Sp.Android.App/Sp.Android.App.csproj -c Release
```

## Notes

- Full-tunnel packet forwarding is implemented by the official TrustTunnel native engine inside `SpVpnService`; the app uses `VpnService.Builder` for the TUN interface and the native `VpnClient` JNI entry points for packet processing.
- The native engine libraries come from the official `com.adguard.trusttunnel:trusttunnel-client-android:1.3.0` AAR; see `third_party/TrustTunnel/LICENSE`.
- For remote GitHub Actions CI, push the updated `sp-client-shared` commit referenced by `shared/`.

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

- `sp-client-android-arm64.apk` — for ARM64 phones/tablets.
- `sp-client-android-x64.apk` — for x86_64 emulators.
- `sp-client-android-arm64.aab` — for Google Play upload (signed with the same release key).

## License

MIT, see [LICENSE](LICENSE). The official [Sp Client](https://github.com/TrustTunnel/TrustTunnelClient) engine is Apache-2.0.
