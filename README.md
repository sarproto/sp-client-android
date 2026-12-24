<p align="center">
  <img src="https://raw.githubusercontent.com/saturn-vpn/.github/main/assets/banners/saturn-client-android.svg" alt="Saturn for Android" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/saturn-vpn/saturn-client-android/actions/workflows/ci.yml"><img src="https://github.com/saturn-vpn/saturn-client-android/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://github.com/saturn-vpn/saturn-client-android/actions/workflows/emulator-e2e.yml"><img src="https://github.com/saturn-vpn/saturn-client-android/actions/workflows/emulator-e2e.yml/badge.svg" alt="Emulator E2E" /></a>
  <a href="https://github.com/saturn-vpn/saturn-client-android/releases/latest"><img src="https://img.shields.io/github/v/release/saturn-vpn/saturn-client-android?color=5B8DEF&label=release" alt="Latest Release" /></a>
  <a href="https://saturn-vpn.github.io/clients/android"><img src="https://img.shields.io/badge/docs-saturn-vpn.github.io-8B5CF6" alt="Docs" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-10D99B" alt="MIT License" /></a>
</p>

<p align="center">
  <a href="https://saturn-vpn.github.io/">Website</a> ·
  <a href="https://saturn-vpn.github.io/clients/android">Docs</a> ·
  <a href="https://github.com/saturn-vpn/saturn-panel">Panel</a> ·
  <a href="https://github.com/saturn-vpn/saturn">Protocol</a> ·
  <a href="https://github.com/saturn-vpn/saturn-client-windows">Windows</a> ·
  <a href="https://github.com/saturn-vpn/saturn-client-macos">macOS</a> ·
  <a href="https://github.com/saturn-vpn/saturn-client-ios">iOS</a> ·
  <a href="https://github.com/saturn-vpn/saturn-client-shared">Shared Core</a>
</p>

# Saturn for Android

An open-source native Android VPN client built with **.NET 10 for Android**, `VpnService`, and the shared portable [saturn-client-shared](https://github.com/saturn-vpn/saturn-client-shared) core (`shared/` submodule). Powered by the upstream **TrustTunnel Android SDK** (`libtrusttunnel_android.so` v1.3.0, Apache-2.0).

## What's included

- **`src/Saturn.Platform.Android`** (`net10.0`) — portable, unit-tested Android adapters:
  - `AndroidAppPaths` — app container storage (`FilesDir`);
  - `AndroidSecretProtector` — AES-256-GCM envelope encryption backed by `IAndroidKeystoreBridge` (legacy `plain1:` read support);
  - `AndroidVpnBackend` (`SupportsProxyMode = false`) — `VpnService` session state machine, split-tunneling route compiler, and engine TOML payload;
  - `AndroidEmbeddedEngineManager` — reports bundled `libtrusttunnel_android.so` v1.3.0.
- **`src/Saturn.Android.App`** (`net10.0-android`) — native Android app head featuring:
  - `MainActivity` — 5-tab UI (`Home`, `Servers`, `Routing`, `Logs`, `Settings`), persistent floating dock, 60fps `KineticOrbView` with proper animator lifecycle cleanup, density-independent layout, TalkBack accessibility labels, `AndroidKeystoreBridge` persistent master key, `saturn://` and `tt://` deep-link import, long-press server deletion, `POST_NOTIFICATIONS` runtime request (API 33+), and dark/light theme toggle;
  - `SaturnVpnService` — foreground `VpnService` (Android 12–14+ `FOREGROUND_SERVICE_TYPE_SPECIAL_USE` compliant) with Always-On restart handling, sanitized reconnect config (no plaintext password persisted), IPv6 and kill switch options, neutral fallback DNS, custom vector notification icon, and socket protection;
  - `Java/com/adguard/trusttunnel/VpnClient.java` — dependency-free JNI binding for `libtrusttunnel_android.so`;
  - Adaptive launcher icons (`mipmap-*`, `mipmap-anydpi-v26`) and R8/ProGuard keep rules (`proguard-rules.pro`).
- **`tests/Saturn.Android.Tests`** — unit tests for Android adapters and VPN session lifecycle.

## Installation

Download signed artifacts from [Releases](https://github.com/saturn-vpn/saturn-client-android/releases/latest) and verify checksums with `SHA256SUMS.txt`:

- `saturn-client-android-arm64.apk` — ARM64 phones and tablets;
- `saturn-client-android-x64.apk` — x86_64 emulators;
- `saturn-client-android-arm64.aab` — Google Play App Bundle (signed with the same release key).

## Build and test

Portable adapters & tests:

```bash
git clone --recursive https://github.com/saturn-vpn/saturn-client-android.git
cd saturn-client-android

python3 shared/scripts/check-ui-contract.py --repo .
dotnet build Saturn.Android.slnx -c Release
dotnet test Saturn.Android.slnx -c Release --no-build
```

Native Android app (`net10.0-android`):

```bash
dotnet workload install android
dotnet build src/Saturn.Android.App/Saturn.Android.App.csproj -c Release
```

## Release signing

Release APKs/AAB are signed in CI using repository secrets (`ANDROID_SIGNING_KEYSTORE_BASE64`, `ANDROID_SIGNING_STORE_PASSWORD`, `ANDROID_SIGNING_KEY_ALIAS`, `ANDROID_SIGNING_KEY_PASSWORD`) and verified with `apksigner verify`.

Full documentation is available at [https://saturn-vpn.github.io/clients/android](https://saturn-vpn.github.io/clients/android).

## Attribution & License

Application code is licensed under the **MIT License** ([LICENSE](LICENSE)). The bundled **TrustTunnel Android SDK** (`com.adguard.trusttunnel:trusttunnel-client-android:1.3.0`, AdGuard Software Limited / TrustTunnel) is licensed under **Apache-2.0**; see `third_party/TrustTunnel/LICENSE`.
