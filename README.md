# TrustTunnel UI — Android (`ttui-client-android`)

> **Статус: порт ещё не начат.** В репозитории пока только описание и лицензия — исходного кода
> Android-клиента ещё нет.

Клиент VPN-протокола **TrustTunnel** для Android. Платформенно-независимое ядро (модели, `tt://`/TOML,
маршрутизация, подписки, `ConnectionController`, ViewModels) уже готово и лежит в
[ttui-client-shared](https://github.com/trusttunnel-ui/ttui-client-shared); рабочая Windows-версия —
в [ttui-client-windows](https://github.com/trusttunnel-ui/ttui-client-windows).

## Что должно появиться в этом репозитории

Чек-лист порта и контракты — в
[PORTING.md](https://github.com/trusttunnel-ui/ttui-client-shared/blob/main/docs/PORTING.md).

- UI-голова на Android (.NET MAUI или Jetpack Compose) по тем же `MainViewModel` и разделам:
  `dashboard`, `servers`, `routing`, `logs`, `settings`.
- Проект `TrustTunnel.Platform.Android` с адаптерами контрактов `TrustTunnel.Core.Platform`:
  - `IAppPaths` — `Context.FilesDir`;
  - `ISecretProtector` — Android Keystore / EncryptedSharedPreferences;
  - `ISystemProxy`, `IProcessResolver` — `UnsupportedSystemProxy` / `NullProcessResolver`;
  - `IPrivilegeService` — повышение прав не поддерживается;
  - `IStartupService` — не поддерживается (или WorkManager);
  - `IUrlProtocolService` — `<intent-filter>` для схемы `tt://` в `AndroidManifest.xml`;
  - `ITrafficMeter` — `TrafficStats`/учёт в `VpnService`;
  - `INetworkProbe`, `IUiDispatcher`, `IEngineManager` (заглушка «встроен в приложение»).
- Собственный `IVpnBackend`/`IVpnSession` поверх `VpnService` (foreground service) и встроенной
  библиотеки TrustTunnel — `DesktopVpnBackend` на мобильных не используется.
- Общий код подключается git-сабмодулем `shared/`
  (`git submodule add https://github.com/trusttunnel-ui/ttui-client-shared.git shared`).

## Сборка

Пока не применимо: исходного кода в репозитории нет.

## Лицензия

MIT, см. [LICENSE](LICENSE). Официальный движок [TrustTunnel Client](https://github.com/TrustTunnel/TrustTunnelClient) —
Apache-2.0.
