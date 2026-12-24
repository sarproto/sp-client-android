using Android;
using Android.Animation;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Net;
using Android.OS;
using Android.Security.Keystore;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using Saturn.AppLogic;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.State;
using Saturn.Core.Toml;
using Saturn.Core.Utils;
using Saturn.Platform.Android;
using Saturn.Presentation;
using Saturn.Presentation.Services;
using Saturn.Presentation.ViewModels;

namespace Saturn.Android.App;

/// <summary>
/// Minimal, icon-first native Android UI with a 60fps custom Canvas KineticOrbView,
/// persistent floating bottom dock, Android Keystore encryption, and TalkBack support.
/// </summary>
[global::Android.Runtime.Register("org.saturn.ui.android.MainActivity")]
public sealed class MainActivity : Activity
{
    private const int VpnPermissionRequestCode = 4001;
    private const int NotificationsPermissionRequestCode = 4002;

    private MainViewModel _main = null!;
    private AndroidServiceBridge _bridge = null!;
    private TextView? _serverNameView;
    private TextView? _statusTitleView;
    private TextView? _statusHintView;
    private View? _serverCapsule;
    private KineticOrbView? _orb;
    private Button? _pasteButton;
    private FrameLayout _contentContainer = null!;
    private readonly Dictionary<string, Button> _dockButtons = new();
    private string _activeTab = "home";
    private bool _dark = true;
    private LinearLayout _dockBar = null!;
    private FrameLayout _root = null!;

    private int Dp(int dp) => (int)Math.Round(dp * (Resources?.DisplayMetrics?.Density ?? 1f));

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        InitViewModel();
        BuildUi();
        RequestNotificationsIfNeeded();
        HandleDeepLink(Intent);
        RefreshHomeUi();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        HandleDeepLink(intent);
    }

    protected override void OnDestroy()
    {
        try { _orb?.StopLoop(); } catch { /* ignore */ }
        try { _bridge?.Dispose(); } catch { /* ignore */ }
        try { _main?.Dispose(); } catch { /* ignore */ }
        base.OnDestroy();
    }

    private void RequestNotificationsIfNeeded()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (CheckSelfPermission(Manifest.Permission.PostNotifications) != global::Android.Content.PM.Permission.Granted)
            RequestPermissions([Manifest.Permission.PostNotifications], NotificationsPermissionRequestCode);
    }

    private void InitViewModel()
    {
        var paths = AndroidAppPaths.Create(FilesDir?.AbsolutePath ?? "");
        paths.EnsureRoot();
        AppLog.Configure(paths);

        var keystore = new AndroidKeystoreBridge(this);
        var state = new AppState(paths, new AndroidSecretProtector(keystore));
        _bridge = new AndroidServiceBridge(this);
        var backend = new AndroidVpnBackend(_bridge);
        var dispatcher = new AndroidUiDispatcher(this);
        var connection = new ConnectionController(state, backend, paths,
            new UnsupportedSystemProxy(), new AndroidPrivilegeService(), new NetworkProbe(), dispatcher);

        var services = new PresentationServices
        {
            State = state,
            Connection = connection,
            Paths = paths,
            Privileges = new AndroidPrivilegeService(),
            NetworkProbe = new NetworkProbe(),
            EngineManager = new AndroidEmbeddedEngineManager(),
            Startup = new AndroidStartupService(),
            ProtocolRegistration = new AndroidProtocolService(),
            Dispatcher = dispatcher,
            Dialogs = new AndroidSimpleDialogService(this),
            Clipboard = new AndroidClipboardService(this),
            Shell = new NullShellLauncher(),
            Theme = new NullThemeService(),
            Lifecycle = new AndroidLifecycle(this),
        };
        _main = new MainViewModel(services);
        _dark = _main.Settings.ThemeIndex != (int)AppTheme.Light;

        _main.Dashboard.PropertyChanged += (_, _) => RunOnUiThread(() =>
        {
            if (_activeTab == "home") RefreshHomeUi();
        });
        _main.Servers.Items.CollectionChanged += (_, _) => RunOnUiThread(() =>
        {
            if (_activeTab == "servers") RenderServersTab();
        });
        _main.Routing.Rules.CollectionChanged += (_, _) => RunOnUiThread(() =>
        {
            if (_activeTab == "routing") RenderRoutingTab();
        });
        _main.Logs.Entries.CollectionChanged += (_, _) => RunOnUiThread(() =>
        {
            if (_activeTab == "logs") RenderLogsTab();
        });
    }

    private void BuildUi()
    {
        _root = new FrameLayout(this);
        _root.SetFitsSystemWindows(true);
        _root.SetBackgroundColor(Color.ParseColor(_dark ? UiContract.Palette.Background : UiContract.Palette.BackgroundLight));

        _contentContainer = new FrameLayout(this);
        _root.AddView(_contentContainer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _dockBar = BuildFloatingIconDock();
        var dockParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Bottom | GravityFlags.CenterHorizontal)
        {
            BottomMargin = Dp(20),
        };
        _root.AddView(_dockBar, dockParams);

        SetContentView(_root);
        SelectTab(_activeTab);
    }

    private LinearLayout BuildFloatingIconDock()
    {
        _dockButtons.Clear();
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetPadding(Dp(10), Dp(6), Dp(10), Dp(6));
        ApplyDockBackground(bar);

        bar.AddView(MakeDockIcon("⌂", "home", UiContract.GetSection("dashboard").Title));
        bar.AddView(MakeDockIcon("◉", "servers", UiContract.GetSection("servers").Title));
        bar.AddView(MakeDockIcon("⇄", "routing", UiContract.GetSection("routing").Title));
        bar.AddView(MakeDockIcon("☰", "logs", UiContract.GetSection("logs").Title));
        bar.AddView(MakeDockIcon("⚙", "settings", UiContract.GetSection("settings").Title));
        return bar;
    }

    private void ApplyDockBackground(LinearLayout bar)
    {
        var bg = new GradientDrawable();
        bg.SetColor(Color.ParseColor(_dark ? "#CC141E33" : "#E6FFFFFF"));
        bg.SetCornerRadius(Dp(32));
        bar.Background = bg;
    }

    private Button MakeDockIcon(string glyph, string key, string label)
    {
        var btn = new Button(this)
        {
            Text = glyph,
            TextSize = 19f,
            ContentDescription = label,
        };
        btn.SetAllCaps(false);
        btn.Click += (_, _) => SelectTab(key);
        var lp = new LinearLayout.LayoutParams(Dp(48), Dp(44)) { LeftMargin = Dp(3), RightMargin = Dp(3) };
        btn.LayoutParameters = lp;
        _dockButtons[key] = btn;
        return btn;
    }

    private void UpdateDockStyles()
    {
        _root.SetBackgroundColor(Color.ParseColor(_dark ? UiContract.Palette.Background : UiContract.Palette.BackgroundLight));
        ApplyDockBackground(_dockBar);
        foreach (var (key, btn) in _dockButtons)
        {
            var active = _activeTab == key;
            var bg = new GradientDrawable();
            bg.SetColor(active ? Color.ParseColor(UiContract.Palette.Accent) : Color.Transparent);
            bg.SetCornerRadius(Dp(22));
            btn.Background = bg;
            btn.SetTextColor(active ? Color.White : Color.ParseColor(UiContract.Palette.TextMuted));
        }
    }

    private void SelectTab(string key)
    {
        _activeTab = key;
        _orb?.StopLoop();
        _orb = null;
        _serverNameView = null;
        _statusTitleView = null;
        _statusHintView = null;
        _serverCapsule = null;
        _pasteButton = null;

        UpdateDockStyles();
        switch (key)
        {
            case "servers": RenderServersTab(); break;
            case "routing": RenderRoutingTab(); break;
            case "logs": RenderLogsTab(); break;
            case "settings": RenderSettingsTab(); break;
            default: RenderHomeTab(); break;
        }
    }

    private void RenderHomeTab()
    {
        _contentContainer.RemoveAllViews();
        var stage = new FrameLayout(this);

        var capsule = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        capsule.SetPadding(Dp(16), Dp(9), Dp(16), Dp(9));
        var chipBg = new GradientDrawable();
        chipBg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#E6FFFFFF"));
        chipBg.SetCornerRadius(Dp(24));
        capsule.Background = chipBg;

        _serverNameView = new TextView(this)
        {
            Text = _main.Dashboard.CurrentName,
            TextSize = 15f,
            Gravity = GravityFlags.Center,
            ContentDescription = "Select server",
        };
        _serverNameView.SetTextColor(Color.ParseColor(_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight));
        capsule.AddView(_serverNameView);
        capsule.Click += (_, _) => SelectTab("servers");
        _serverCapsule = capsule;

        var capParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Top | GravityFlags.CenterHorizontal)
        {
            TopMargin = Dp(40),
        };
        stage.AddView(capsule, capParams);

        // Keep orb dead center on screen so E2E tap at (WIDTH/2, HEIGHT/2) always hits it reliably.
        var orbSize = Dp(260);
        _orb = new KineticOrbView(this)
        {
            ContentDescription = _main.Dashboard.FriendlyConnectLabel,
        };
        _orb.Click += (_, _) => OnToggleClicked();
        stage.AddView(_orb, new FrameLayout.LayoutParams(orbSize, orbSize, GravityFlags.Center));

        var bottomStatus = new LinearLayout(this) { Orientation = Orientation.Vertical };
        bottomStatus.SetGravity(GravityFlags.CenterHorizontal);

        _statusTitleView = new TextView(this) { TextSize = 22f, Gravity = GravityFlags.Center };
        _statusTitleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        bottomStatus.AddView(_statusTitleView);

        _statusHintView = new TextView(this) { TextSize = 13f, Gravity = GravityFlags.Center };
        _statusHintView.SetTextColor(Color.ParseColor(UiContract.Palette.TextMuted));
        _statusHintView.SetPadding(Dp(24), Dp(6), Dp(24), 0);
        bottomStatus.AddView(_statusHintView);

        _pasteButton = new Button(this) { Text = UiContract.Texts.PasteLink, TextSize = 15f };
        _pasteButton.SetAllCaps(false);
        _pasteButton.SetPadding(Dp(24), 0, Dp(24), 0);
        var pasteBg = new GradientDrawable();
        pasteBg.SetColor(Color.ParseColor(UiContract.Palette.Accent));
        pasteBg.SetCornerRadius(Dp(22));
        _pasteButton.Background = pasteBg;
        _pasteButton.SetTextColor(Color.White);
        _pasteButton.Click += (_, _) => _main.Servers.ImportClipboardCommand.Execute(null);
        bottomStatus.AddView(_pasteButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, Dp(46)) { TopMargin = Dp(14) });

        var statusParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Bottom | GravityFlags.CenterHorizontal)
        {
            BottomMargin = Dp(96),
        };
        stage.AddView(bottomStatus, statusParams);

        _contentContainer.AddView(stage, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        RefreshHomeUi();
    }

    private void RenderServersTab()
    {
        _contentContainer.RemoveAllViews();
        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(Dp(20), Dp(44), Dp(20), Dp(96));

        var pasteBtn = new Button(this) { Text = UiContract.Texts.PasteLink, TextSize = 15f };
        pasteBtn.SetAllCaps(false);
        pasteBtn.SetPadding(Dp(24), 0, Dp(24), 0);
        var pbg = new GradientDrawable();
        pbg.SetColor(Color.ParseColor(UiContract.Palette.Accent));
        pbg.SetCornerRadius(Dp(24));
        pasteBtn.Background = pbg;
        pasteBtn.SetTextColor(Color.White);
        pasteBtn.Click += (_, _) => _main.Servers.ImportClipboardCommand.Execute(null);
        list.AddView(pasteBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, Dp(46))
        {
            Gravity = GravityFlags.CenterHorizontal,
            BottomMargin = Dp(16),
        });

        if (_main.Servers.IsEmpty)
        {
            var empty = new TextView(this)
            {
                Text = UiContract.Texts.EmptyServers + "\n" + UiContract.Texts.EmptyServersHint,
                TextSize = 15f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(Color.ParseColor(UiContract.Palette.TextMuted));
            empty.SetPadding(0, Dp(28), 0, 0);
            list.AddView(empty);
        }

        foreach (var item in _main.Servers.Items)
        {
            var card = new Button(this)
            {
                Text = item.HasPing ? $"{item.Name}   ● {item.PingText}" : item.Name,
                Gravity = GravityFlags.Left | GravityFlags.CenterVertical,
                TextSize = 15f,
            };
            card.SetAllCaps(false);
            card.SetPadding(Dp(18), Dp(14), Dp(18), Dp(14));
            card.SetTextColor(Color.ParseColor(_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight));
            var cbg = new GradientDrawable();
            cbg.SetColor(Color.ParseColor(item.IsConnected ? "#10332C" : item.IsActive ? "#1B2E52" : (_dark ? "#AA141E33" : "#FFFFFF")));
            cbg.SetCornerRadius(Dp(16));
            card.Background = cbg;
            var captured = item;
            card.Click += (_, _) => { _main.Servers.Select(captured); SelectTab("home"); };
            card.LongClick += (_, args) =>
            {
                args.Handled = true;
                new AlertDialog.Builder(this)!
                    .SetTitle("Delete server")!
                    .SetMessage($"Remove \"{captured.Name}\"?")!
                    .SetPositiveButton("Delete", (_, _) => _main.Servers.DeleteCommand.Execute(captured))!
                    .SetNegativeButton("Cancel", (_, _) => { })!
                    .Show();
            };
            list.AddView(card, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(10) });
        }

        scroll.AddView(list);
        _contentContainer.AddView(scroll);
    }

    private void RenderSettingsTab()
    {
        _contentContainer.RemoveAllViews();
        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(Dp(20), Dp(56), Dp(20), Dp(96));

        var title = new TextView(this)
        {
            Text = UiContract.GetSection("settings").Title,
            TextSize = 22f,
            Gravity = GravityFlags.Center,
        };
        title.SetTextColor(Color.ParseColor(_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight));
        title.SetPadding(0, 0, 0, Dp(20));
        list.AddView(title);

        Button MakeSettingsButton(string text, Action onClick)
        {
            var btn = new Button(this) { Text = text, TextSize = 15f };
            btn.SetAllCaps(false);
            var bg = new GradientDrawable();
            bg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#FFFFFF"));
            bg.SetCornerRadius(Dp(18));
            btn.Background = bg;
            btn.SetTextColor(Color.ParseColor(_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight));
            btn.Click += (_, _) => onClick();
            return btn;
        }

        var themeBtn = MakeSettingsButton(_dark ? "☀  Light theme" : "🌙  Dark theme", () =>
        {
            _dark = !_dark;
            _main.Settings.ThemeIndex = _dark ? (int)AppTheme.Dark : (int)AppTheme.Light;
            UpdateDockStyles();
            RenderSettingsTab();
        });
        list.AddView(themeBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, Dp(52)) { BottomMargin = Dp(10) });

        var killSwitchBtn = MakeSettingsButton(
            $"Kill switch: {(_main.Settings.KillSwitch ? "On" : "Off")}",
            () =>
            {
                _main.Settings.KillSwitch = !_main.Settings.KillSwitch;
                RenderSettingsTab();
            });
        list.AddView(killSwitchBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, Dp(52)) { BottomMargin = Dp(14) });

        var engineText = new TextView(this)
        {
            Text = $"Engine: libtrusttunnel_android.so {_main.Settings.EngineVersion}",
            TextSize = 12.5f,
            Gravity = GravityFlags.Center,
        };
        engineText.SetTextColor(Color.ParseColor(UiContract.Palette.TextMuted));
        engineText.SetPadding(0, Dp(8), 0, Dp(4));
        list.AddView(engineText);

        var ver = new TextView(this)
        {
            Text = _main.Settings.Version,
            TextSize = 12.5f,
            Gravity = GravityFlags.Center,
        };
        ver.SetTextColor(Color.ParseColor(UiContract.Palette.TextMuted));
        list.AddView(ver);

        scroll.AddView(list);
        _contentContainer.AddView(scroll);
    }

    private void RenderRoutingTab()
    {
        _contentContainer.RemoveAllViews();
        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(Dp(20), Dp(48), Dp(20), Dp(96));

        var title = new TextView(this)
        {
            Text = UiContract.GetSection("routing").Title,
            TextSize = 22f,
            Gravity = GravityFlags.Center,
        };
        title.SetTextColor(Color.ParseColor(_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight));
        title.SetPadding(0, 0, 0, Dp(14));
        list.AddView(title);

        if (_main.Routing.IsEmpty)
        {
            var empty = new TextView(this)
            {
                Text = "No routing rules yet.\nRules can be imported via subscription or desktop.",
                TextSize = 14f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(Color.ParseColor(UiContract.Palette.TextMuted));
            empty.SetPadding(0, Dp(28), 0, 0);
            list.AddView(empty);
        }
        else
        {
            foreach (var rule in _main.Routing.Rules)
            {
                var captured = rule;
                var card = new Button(this)
                {
                    Text = $"{captured.Name}\n{captured.ActionDisplay} · {captured.ProtocolDisplay}",
                    TextSize = 14f,
                    Gravity = GravityFlags.Left | GravityFlags.CenterVertical,
                };
                card.SetAllCaps(false);
                card.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
                card.SetTextColor(Color.ParseColor(captured.Enabled ? (_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight) : UiContract.Palette.TextMuted));
                var cbg = new GradientDrawable();
                cbg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#FFFFFF"));
                cbg.SetCornerRadius(Dp(14));
                card.Background = cbg;
                card.Click += (_, _) =>
                {
                    captured.Enabled = !captured.Enabled;
                    RenderRoutingTab();
                };
                list.AddView(card, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(8) });
            }
        }

        scroll.AddView(list);
        _contentContainer.AddView(scroll);
    }

    private void RenderLogsTab()
    {
        _contentContainer.RemoveAllViews();
        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(Dp(16), Dp(48), Dp(16), Dp(96));

        var title = new TextView(this)
        {
            Text = UiContract.GetSection("logs").Title,
            TextSize = 22f,
            Gravity = GravityFlags.Center,
        };
        title.SetTextColor(Color.ParseColor(_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight));
        title.SetPadding(0, 0, 0, Dp(14));
        list.AddView(title);

        var entries = _main.Logs.Entries;
        if (entries.Count == 0)
        {
            var empty = new TextView(this)
            {
                Text = "No log entries yet.",
                TextSize = 14f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(Color.ParseColor(UiContract.Palette.TextMuted));
            empty.SetPadding(0, Dp(28), 0, 0);
            list.AddView(empty);
        }
        else
        {
            foreach (var entry in entries.Skip(Math.Max(0, entries.Count - 200)))
            {
                var row = new TextView(this)
                {
                    Text = $"{entry.Timestamp:HH:mm:ss}  {entry.Message}",
                    TextSize = 11.5f,
                    Typeface = Typeface.Monospace,
                };
                row.SetTextColor(Color.ParseColor(_dark ? "#D7E0EE" : "#1F2A3C"));
                row.SetPadding(0, Dp(2), 0, Dp(2));
                list.AddView(row);
            }
        }

        scroll.AddView(list);
        _contentContainer.AddView(scroll);
    }

    private void OnToggleClicked()
    {
        if (!_main.Dashboard.HasProfile)
        {
            SelectTab("servers");
            return;
        }
        _orb?.TriggerTapSpring();

        if (!_main.Dashboard.IsConnected)
        {
            var prepare = VpnService.Prepare(this);
            if (prepare != null)
            {
                StartActivityForResult(prepare, VpnPermissionRequestCode);
                return;
            }
        }
        _main.Dashboard.ToggleConnectionCommand.Execute(null);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == VpnPermissionRequestCode && resultCode == Result.Ok)
            _main.Dashboard.ToggleConnectionCommand.Execute(null);
    }

    private void RefreshHomeUi()
    {
        if (_activeTab != "home" || _orb == null || _serverCapsule == null ||
            _serverNameView == null || _statusTitleView == null || _statusHintView == null || _pasteButton == null)
            return;
        var d = _main.Dashboard;
        _serverCapsule.Visibility = d.HasProfile ? ViewStates.Visible : ViewStates.Invisible;
        _serverNameView.Text = d.CurrentName + "  ⌄";
        _statusTitleView.Text = d.HeroTitle;
        _statusHintView.Text = d.HeroHint;
        _pasteButton.Visibility = d.HasProfile ? ViewStates.Gone : ViewStates.Visible;
        _statusTitleView.SetTextColor(Color.ParseColor(d.IsConnected
            ? UiContract.Palette.Success
            : d.HasError
                ? UiContract.Palette.Danger
                : (_dark ? UiContract.Palette.TextPrimary : UiContract.Palette.TextPrimaryLight)));
        _orb.ContentDescription = d.FriendlyConnectLabel;
        _orb.UpdateState(d.State, d.HasProfile);
    }

    private void HandleDeepLink(Intent? intent)
    {
        var data = intent?.DataString;
        if (string.IsNullOrWhiteSpace(data) ||
            !(data.StartsWith("saturn://", StringComparison.OrdinalIgnoreCase) ||
              data.StartsWith("saturn://", StringComparison.OrdinalIgnoreCase) ||
              data.StartsWith("tt://", StringComparison.OrdinalIgnoreCase))) return;
        try
        {
            var result = ProfileImporter.Import(data);
            _ = _main.Servers.ApplyImportAsync(result);
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, Humanize.FriendlyError(ex.Message), ToastLength.Long)?.Show();
        }
    }

    /// <summary>Persistent AES-256-GCM master key wrapped by Android Keystore.</summary>
    private sealed class AndroidKeystoreBridge(Context context) : IAndroidKeystoreBridge
    {
        private const string PrefsName = "saturn_keystore_vault";
        private const string PrefWrappedKey = "wrapped_master_key";
        private const string PrefIv = "wrapped_master_iv";
        private readonly object _lock = new();
        private byte[]? _cached;

        public byte[] GetOrCreateMasterKey(string alias)
        {
            lock (_lock)
            {
                if (_cached != null) return _cached;
                var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private)!;
                var ks = KeyStore.GetInstance("AndroidKeyStore")!;
                ks.Load(null);

                if (!ks.ContainsAlias(alias))
                {
                    var keyGen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
                    var spec = new KeyGenParameterSpec.Builder(alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                        .SetBlockModes(KeyProperties.BlockModeGcm)
                        .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                        .SetKeySize(256)
                        .Build();
                    keyGen.Init(spec);
                    keyGen.GenerateKey();
                }

                var kek = ks.GetKey(alias, null)!;
                var wrappedB64 = prefs.GetString(PrefWrappedKey, null);
                var ivB64 = prefs.GetString(PrefIv, null);

                if (!string.IsNullOrEmpty(wrappedB64) && !string.IsNullOrEmpty(ivB64))
                {
                    try
                    {
                        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
                        cipher.Init(CipherMode.DecryptMode, kek, new GCMParameterSpec(128, Convert.FromBase64String(ivB64)));
                        var unwrapped = cipher.DoFinal(Convert.FromBase64String(wrappedB64));
                        if (unwrapped is { Length: 32 })
                        {
                            _cached = unwrapped;
                            return _cached;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("secrets", "Failed to unwrap master key; regenerating: " + ex.Message);
                    }
                }

                var created = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
                var encCipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
                encCipher.Init(CipherMode.EncryptMode, kek);
                var wrapped = encCipher.DoFinal(created)!;
                var iv = encCipher.GetIV()!;
                prefs.Edit()!
                    .PutString(PrefWrappedKey, Convert.ToBase64String(wrapped))!
                    .PutString(PrefIv, Convert.ToBase64String(iv))!
                    .Apply();
                _cached = created;
                return _cached;
            }
        }
    }

    /// <summary>60fps custom Canvas orb with proper Animator lifecycle cleanup.</summary>
    private sealed class KineticOrbView : View
    {
        private readonly Paint _paint = new(PaintFlags.AntiAlias);
        private readonly ValueAnimator _loop;
        private readonly float[] _pAngle = new float[12];
        private readonly float[] _pDist = new float[12];
        private readonly float[] _pSpeed = new float[12];
        private Shader? _haloShader;
        private Shader? _sphereShader;
        private Shader? _specShader;
        private int _cachedW;
        private int _cachedH;
        private Color _cachedC1;
        private Color _cachedC2;
        private bool _shadersInit;
        private long _lastFrameMs;
        private float _smoothedDt = 1f / 60f;
        private float _phase;
        private float _r1 = 91f, _g1 = 141f, _b1 = 239f;
        private float _r2 = 139f, _g2 = 92f, _b2 = 246f;
        private ConnectionState _state = ConnectionState.Disconnected;
        private bool _hasProfile = true;

        public KineticOrbView(Context context) : base(context)
        {
            var rng = new Random(1337);
            for (var i = 0; i < _pAngle.Length; i++)
            {
                _pAngle[i] = (float)(rng.NextDouble() * Math.PI * 2);
                _pDist[i] = 0.58f + (float)rng.NextDouble() * 0.30f;
                _pSpeed[i] = ((float)rng.NextDouble() * 0.5f + 0.2f) * (i % 2 == 0 ? 1 : -1);
            }

            _loop = ValueAnimator.OfFloat(0f, 1f)!;
            _loop.SetDuration(1000);
            _loop.SetInterpolator(new LinearInterpolator());
            _loop.RepeatCount = ValueAnimator.Infinite;
            _loop.Update += (_, _) =>
            {
                var nowMs = SystemClock.UptimeMillis();
                var rawDt = _lastFrameMs == 0 ? 1f / 60f : (nowMs - _lastFrameMs) / 1000f;
                _lastFrameMs = nowMs;
                if (rawDt > 0.1f) rawDt = 1f / 60f;
                rawDt = Math.Clamp(rawDt, 0.001f, 0.033f);
                _smoothedDt += (rawDt - _smoothedDt) * 0.25f;
                var speed = _state is ConnectionState.Connecting or ConnectionState.Reconnecting ? 4.8f : 1.5f;
                _phase += _smoothedDt * speed;
                Invalidate();
            };
        }

        protected override void OnAttachedToWindow()
        {
            base.OnAttachedToWindow();
            if (!_loop.IsStarted && Visibility == ViewStates.Visible)
                _loop.Start();
        }

        protected override void OnDetachedFromWindow()
        {
            StopLoop();
            base.OnDetachedFromWindow();
        }

        protected override void OnVisibilityChanged(View changedView, ViewStates visibility)
        {
            base.OnVisibilityChanged(changedView, visibility);
            if (visibility == ViewStates.Visible && IsAttachedToWindow)
            {
                if (!_loop.IsStarted) _loop.Start();
                else if (_loop.IsPaused) _loop.Resume();
            }
            else if (_loop.IsStarted && !_loop.IsPaused)
            {
                _loop.Pause();
            }
        }

        public void StopLoop()
        {
            _lastFrameMs = 0;
            if (_loop.IsStarted) _loop.Cancel();
        }

        public void UpdateState(ConnectionState state, bool hasProfile)
        {
            _state = state;
            _hasProfile = hasProfile;
            Invalidate();
        }

        public void TriggerTapSpring()
        {
            Animate()?.ScaleX(0.95f).ScaleY(0.95f).SetDuration(75)
                .WithEndAction(new Java.Lang.Runnable(() =>
                    Animate()?.ScaleX(1f).ScaleY(1f).SetDuration(180)
                        .SetInterpolator(new DecelerateInterpolator(2.0f)).Start()))
                .Start();
        }

        protected override void OnDraw(Canvas? canvas)
        {
            if (canvas == null) return;
            var cx = Width * 0.5f;
            var cy = Height * 0.5f;
            var br = Math.Min(Width, Height) * 0.23f;

            var (tr1, tg1, tb1, tr2, tg2, tb2, glyph) = !_hasProfile
                ? (91f, 141f, 239f, 139f, 92f, 246f, "+")
                : _state switch
                {
                    ConnectionState.Connected => (16f, 217f, 155f, 6f, 182f, 212f, "✓"),
                    ConnectionState.Connecting or ConnectionState.Reconnecting => (251f, 191f, 36f, 245f, 158f, 11f, "↻"),
                    ConnectionState.Error => (251f, 113f, 133f, 225f, 29f, 72f, "!"),
                    _ => (91f, 141f, 239f, 139f, 92f, 246f, "⏻"),
                };
            var k = 1f - (float)Math.Exp(-6.0 * _smoothedDt);
            _r1 += (tr1 - _r1) * k; _g1 += (tg1 - _g1) * k; _b1 += (tb1 - _b1) * k;
            _r2 += (tr2 - _r2) * k; _g2 += (tg2 - _g2) * k; _b2 += (tb2 - _b2) * k;
            if (Math.Abs(tr1 - _r1) < 0.5f && Math.Abs(tg1 - _g1) < 0.5f && Math.Abs(tb1 - _b1) < 0.5f) { _r1 = tr1; _g1 = tg1; _b1 = tb1; }
            if (Math.Abs(tr2 - _r2) < 0.5f && Math.Abs(tg2 - _g2) < 0.5f && Math.Abs(tb2 - _b2) < 0.5f) { _r2 = tr2; _g2 = tg2; _b2 = tb2; }

            var c1 = Color.Rgb((int)Math.Round(_r1), (int)Math.Round(_g1), (int)Math.Round(_b1));
            var c2 = Color.Rgb((int)Math.Round(_r2), (int)Math.Round(_g2), (int)Math.Round(_b2));

            if (!_shadersInit || _cachedW != Width || _cachedH != Height || c1.ToArgb() != _cachedC1.ToArgb() || c2.ToArgb() != _cachedC2.ToArgb())
            {
                _shadersInit = true;
                _cachedW = Width;
                _cachedH = Height;
                _cachedC1 = c1;
                _cachedC2 = c2;
                _haloShader = new RadialGradient(cx, cy, br * 2.0f,
                    [Color.Argb(90, c1.R, c1.G, c1.B), Color.Argb(0, c1.R, c1.G, c1.B)],
                    null, Shader.TileMode.Clamp!);
                _sphereShader = new LinearGradient(cx - br, cy - br, cx + br, cy + br, c1, c2, Shader.TileMode.Clamp!);
                _specShader = new RadialGradient(cx - br * 0.25f, cy - br * 0.35f, br * 0.7f,
                    [Color.Argb(110, 255, 255, 255), Color.Argb(0, 255, 255, 255)], null, Shader.TileMode.Clamp!);
            }

            var breath = 1f + (float)Math.Sin(_phase * 1.4f) * 0.06f;
            _paint.SetStyle(Paint.Style.Fill);
            canvas.Save();
            canvas.Scale(breath, breath, cx, cy);
            _paint.SetShader(_haloShader);
            canvas.DrawCircle(cx, cy, br * 2.0f, _paint);
            canvas.Restore();
            _paint.SetShader(null);

            if (_state == ConnectionState.Connected)
            {
                _paint.SetStyle(Paint.Style.Stroke);
                for (var i = 0; i < 3; i++)
                {
                    var p = ((_phase * 0.25f) + i / 3f) % 1f;
                    _paint.Color = Color.Argb((int)((1f - p) * 140), c1.R, c1.G, c1.B);
                    _paint.StrokeWidth = 4f * (1f - p) + 1f;
                    canvas.DrawCircle(cx, cy, br * (1.02f + p * 1.05f), _paint);
                }
            }

            _paint.SetStyle(Paint.Style.Stroke);
            _paint.StrokeCap = Paint.Cap.Round;
            DrawArc(canvas, cx, cy, br * 1.26f, _phase * 55f, 128f, c1, 200, 7f);
            DrawArc(canvas, cx, cy, br * 1.42f, -_phase * 42f, 96f, c2, 165, 5f);
            DrawArc(canvas, cx, cy, br * 1.58f, _phase * 28f, 68f, c1, 120, 4f);

            if (_state is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)
            {
                _paint.SetStyle(Paint.Style.Fill);
                for (var i = 0; i < _pAngle.Length; i++)
                {
                    var ang = _pAngle[i] + _phase * _pSpeed[i];
                    var d = br * 2.05f * _pDist[i];
                    var px = cx + (float)Math.Cos(ang) * d;
                    var py = cy + (float)Math.Sin(ang) * d;
                    _paint.Color = Color.Argb(180, c1.R, c1.G, c1.B);
                    canvas.DrawCircle(px, py, 6f, _paint);
                }
            }

            _paint.SetStyle(Paint.Style.Fill);
            _paint.SetShader(_sphereShader);
            canvas.DrawCircle(cx, cy, br, _paint);
            _paint.SetShader(_specShader);
            canvas.DrawCircle(cx, cy, br * 0.94f, _paint);
            _paint.SetShader(null);

            _paint.Color = Color.White;
            _paint.TextAlign = Paint.Align.Center;
            _paint.TextSize = br * 0.75f;
            var y = cy - (_paint.Descent() + _paint.Ascent()) * 0.5f;
            canvas.DrawText(glyph, cx, y, _paint);
        }

        private void DrawArc(Canvas canvas, float cx, float cy, float r, float startDeg, float sweepDeg, Color c, int alpha, float stroke)
        {
            _paint.Color = Color.Argb(alpha, c.R, c.G, c.B);
            _paint.StrokeWidth = stroke;
            canvas.DrawArc(cx - r, cy - r, cx + r, cy + r, startDeg, sweepDeg, false, _paint);
        }
    }

    private sealed class AndroidServiceBridge : IAndroidVpnBridge, IDisposable
    {
        private const string ServiceClass = "org.saturn.ui.android.SaturnVpnService";
        private const string ActionStart = "org.saturn.ui.android.action.START";
        private const string ActionStop = "org.saturn.ui.android.action.STOP";
        private const string StateAction = "org.saturn.ui.android.VPN_STATE";
        private const string ExtraConfigJson = "config_json";
        private const string ExtraState = "state";
        private const string ExtraError = "error";

        private readonly Context _context;
        private readonly BroadcastReceiver _receiver;
        private readonly object _sync = new();
        private TaskCompletionSource<bool>? _startTcs;
        private TaskCompletionSource<bool>? _stopTcs;
        private bool _stopping;
        private bool _connected;
        private bool _disposed;
        private long _rxBase;
        private long _txBase;

        public event Action<VpnSessionState, string?>? TunnelStateChanged;

        public AndroidServiceBridge(Context context)
        {
            _context = context;
            _receiver = new StateReceiver(this);
            var filter = new IntentFilter(StateAction);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                _context.RegisterReceiver(_receiver, filter, ReceiverFlags.NotExported);
            else
                _context.RegisterReceiver(_receiver, filter);
        }

        public async Task StartTunnelAsync(AndroidTunnelConfig config, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                _startTcs = tcs;
                _stopping = false;
                _connected = false;
                try
                {
                    _rxBase = ReadTotalRx();
                    _txBase = ReadTotalTx();
                }
                catch { _rxBase = 0; _txBase = 0; }
            }

            var intent = new Intent()
                .SetClassName(_context.PackageName!, ServiceClass)
                .SetAction(ActionStart)
                .PutExtra(ExtraConfigJson, config.ToJson());
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                _context.StartForegroundService(intent);
            else
                _context.StartService(intent);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try
            {
                await tcs.Task.WaitAsync(timeout.Token);
            }
            catch (System.OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await StopTunnelAsync(TimeSpan.FromSeconds(3));
                throw new TimeoutException("The VPN tunnel did not connect within 45 seconds.");
            }
        }

        public async Task StopTunnelAsync(TimeSpan timeout)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                _stopping = true;
                _stopTcs = tcs;
            }
            var intent = new Intent()
                .SetClassName(_context.PackageName!, ServiceClass)
                .SetAction(ActionStop);
            try { _context.StartService(intent); } catch { /* ignore */ }
            try
            {
                await tcs.Task.WaitAsync(timeout);
            }
            catch (TimeoutException) { }
            catch (System.OperationCanceledException) { }
            lock (_sync) { _stopTcs = null; }
        }

        private void OnStateBroadcast(int nativeState, string? error)
        {
            TaskCompletionSource<bool>? startTcs;
            TaskCompletionSource<bool>? stopTcs;
            VpnSessionState state;
            lock (_sync)
            {
                state = nativeState switch
                {
                    1 => VpnSessionState.Connecting,
                    2 => VpnSessionState.Connected,
                    3 or 4 => VpnSessionState.Recovering,
                    5 => VpnSessionState.WaitingForNetwork,
                    0 when _stopping => VpnSessionState.Stopped,
                    0 when !string.IsNullOrWhiteSpace(error) => VpnSessionState.Failed,
                    0 when _connected => VpnSessionState.Stopped,
                    0 => VpnSessionState.Failed,
                    _ => VpnSessionState.Connecting,
                };
                if (state == VpnSessionState.Connected) _connected = true;
                startTcs = _startTcs;
                stopTcs = _stopTcs;
            }

            if (state == VpnSessionState.Connected)
                startTcs?.TrySetResult(true);
            else if (state == VpnSessionState.Failed)
                startTcs?.TrySetException(new InvalidOperationException(error ?? "The VPN connection failed."));
            else if (state == VpnSessionState.Stopped)
            {
                startTcs?.TrySetException(new InvalidOperationException(error ?? "The VPN service stopped before connecting."));
                stopTcs?.TrySetResult(true);
            }
            TunnelStateChanged?.Invoke(state, error);
        }

        private static long ReadTotalRx()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return 0;
            try { return Math.Max(0, TrafficStats.GetRxBytes("tun0")); } catch { return 0; }
        }

        private static long ReadTotalTx()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return 0;
            try { return Math.Max(0, TrafficStats.GetTxBytes("tun0")); } catch { return 0; }
        }

        public VpnTrafficCounters ReadCounters()
        {
            bool connected;
            long rxBase, txBase;
            lock (_sync)
            {
                connected = _connected;
                rxBase = _rxBase;
                txBase = _txBase;
            }
            if (!connected) return new VpnTrafficCounters();
            return new VpnTrafficCounters
            {
                BytesDown = Math.Max(0, ReadTotalRx() - rxBase),
                BytesUp = Math.Max(0, ReadTotalTx() - txBase),
            };
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
            }
            try { _context.UnregisterReceiver(_receiver); } catch { /* ignore */ }
            _receiver.Dispose();
        }

        private sealed class StateReceiver(AndroidServiceBridge owner) : BroadcastReceiver
        {
            public override void OnReceive(Context? context, Intent? intent)
            {
                if (intent == null) return;
                owner.OnStateBroadcast(intent.GetIntExtra(ExtraState, -1), intent.GetStringExtra(ExtraError));
            }
        }
    }

    private sealed class AndroidUiDispatcher(Activity activity) : IUiDispatcher
    {
        public bool IsOnUiThread => Looper.MainLooper == Looper.MyLooper();
        public void Post(Action action) => activity.RunOnUiThread(action);
        public Task InvokeAsync(Action action)
        {
            var tcs = new TaskCompletionSource();
            activity.RunOnUiThread(() => { action(); tcs.SetResult(); });
            return tcs.Task;
        }
    }

    private sealed class AndroidClipboardService(Context context) : IClipboardService
    {
        public Task<string?> GetTextAsync()
        {
            var cm = (ClipboardManager?)context.GetSystemService(ClipboardService);
            return Task.FromResult(cm?.PrimaryClip?.GetItemAt(0)?.Text);
        }

        public Task SetTextAsync(string text)
        {
            var cm = (ClipboardManager?)context.GetSystemService(ClipboardService);
            if (cm != null) cm.PrimaryClip = ClipData.NewPlainText("Saturn", text);
            return Task.CompletedTask;
        }
    }

    private sealed class AndroidSimpleDialogService(Activity activity) : IDialogService
    {
        public bool Confirm(string title, string message, string primary = "OK", bool danger = false)
        {
            AppLog.Warn("ui", $"Synchronous confirm dialog skipped on Android: {title} — {message}");
            return false;
        }

        public void Info(string title, string message) =>
            activity.RunOnUiThread(() => Toast.MakeText(activity, message, ToastLength.Short)?.Show());
        public Profile? EditProfile(Profile? existing, string title = "") => existing?.Clone();
        public ImportResult? ImportConfig(string initialText = "", bool subscriptionMode = false) => null;
        public RoutingRule? EditRule(RoutingRule? existing) => existing?.Clone();
        public string? OpenFile(string title, IReadOnlyList<FilePickerFilter> filters) => null;
        public string? SaveFile(string title, IReadOnlyList<FilePickerFilter> filters, string suggestedFileName) => null;
    }

    private sealed class AndroidLifecycle(Activity activity) : IAppLifecycle
    {
        public string Version
        {
            get
            {
                try
                {
                    var pkg = activity.PackageManager?.GetPackageInfo(activity.PackageName!, 0);
                    return pkg?.VersionName ?? "2.0.0";
                }
                catch { return "2.0.0"; }
            }
        }
        public string PlatformName => "Android";
        public void Shutdown() => activity.FinishAffinity();
    }
}
