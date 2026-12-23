using Android.Animation;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Net;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Sp.AppLogic;
using Sp.Core.Models;
using Sp.Core.Platform;
using Sp.Core.State;
using Sp.Core.Toml;
using Sp.Core.Utils;
using Sp.Platform.Android;
using Sp.Presentation;
using Sp.Presentation.Services;
using Sp.Presentation.ViewModels;

namespace Sp.Android.App;

/// <summary>
/// Ultra-minimal, icon-first native Android UI with a 60fps custom Canvas KineticOrbView,
/// floating icon-only bottom dock, zero dividers, and smooth spring animations.
/// </summary>
[global::Android.Runtime.Register("org.sp.ui.android.MainActivity")]
public sealed class MainActivity : Activity
{
    private const int VpnPermissionRequestCode = 4001;

    private MainViewModel _main = null!;
    private TextView _serverNameView = null!;
    private TextView _statusTitleView = null!;
    private TextView _statusHintView = null!;
    private View _serverCapsule = null!;
    private KineticOrbView _orb = null!;
    private Button _pasteButton = null!;
    private FrameLayout _contentContainer = null!;
    private string _activeTab = "home";
    private bool _dark = true;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        InitViewModel();
        BuildUi();
        HandleDeepLink(Intent);
        RefreshUi();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleDeepLink(intent);
    }

    private void InitViewModel()
    {
        var paths = AndroidAppPaths.Create(FilesDir?.AbsolutePath ?? "");
        paths.EnsureRoot();
        AppLog.Configure(paths);

        var state = new AppState(paths, new AndroidSecretProtector());
        var bridge = new AndroidServiceBridge(this);
        var backend = new AndroidVpnBackend(bridge);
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
        _main.Dashboard.PropertyChanged += (_, _) => RunOnUiThread(RefreshUi);
    }

    private void BuildUi()
    {
        var root = new FrameLayout(this);
        root.SetBackgroundColor(Color.ParseColor(_dark ? "#080C15" : "#EEF3FB"));

        _contentContainer = new FrameLayout(this);
        root.AddView(_contentContainer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        var dock = BuildFloatingIconDock();
        var dockParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Bottom | GravityFlags.CenterHorizontal)
        {
            BottomMargin = 54,
        };
        root.AddView(dock, dockParams);

        SetContentView(root);
        RenderHomeTab();
    }

    private View BuildFloatingIconDock()
    {
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetPadding(24, 14, 24, 14);
        var bg = new GradientDrawable();
        bg.SetColor(Color.ParseColor(_dark ? "#CC141E33" : "#D9FFFFFF"));
        bg.SetCornerRadius(80);
        bar.Background = bg;

        bar.AddView(MakeDockIcon("⌂", "home"));
        bar.AddView(MakeDockIcon("◉", "servers"));
        bar.AddView(MakeDockIcon("⇄", "routing"));
        bar.AddView(MakeDockIcon("☰", "logs"));
        bar.AddView(MakeDockIcon("⚙", "settings"));
        return bar;
    }

    private Button MakeDockIcon(string glyph, string key)
    {
        var active = _activeTab == key;
        var btn = new Button(this)
        {
            Text = glyph,
            TextSize = 20f,
        };
        btn.SetAllCaps(false);
        var bg = new GradientDrawable();
        bg.SetColor(active ? Color.ParseColor("#5B8DEF") : Color.Transparent);
        bg.SetCornerRadius(44);
        btn.Background = bg;
        btn.SetTextColor(active ? Color.White : Color.ParseColor("#7688A6"));
        btn.Click += (_, _) =>
        {
            _activeTab = key;
            BuildUi();
            if (key == "home") RenderHomeTab();
            else if (key == "servers") RenderServersTab();
            else if (key == "routing") RenderRoutingTab();
            else if (key == "logs") RenderLogsTab();
            else RenderSettingsTab();
        };
        var lp = new LinearLayout.LayoutParams(96, 92) { LeftMargin = 6, RightMargin = 6 };
        btn.LayoutParameters = lp;
        return btn;
    }

    private void RenderHomeTab()
    {
        _contentContainer.RemoveAllViews();
        var stage = new FrameLayout(this);

        // Top floating server pill (no redundant labels)
        var capsule = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        capsule.SetPadding(36, 20, 36, 20);
        var chipBg = new GradientDrawable();
        chipBg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#D9FFFFFF"));
        chipBg.SetCornerRadius(60);
        capsule.Background = chipBg;

        _serverNameView = new TextView(this)
        {
            Text = _main.Dashboard.CurrentName,
            TextSize = 15f,
            Gravity = GravityFlags.Center,
        };
        _serverNameView.SetTextColor(Color.ParseColor(_dark ? "#F4F7FC" : "#0E192D"));
        capsule.AddView(_serverNameView);
        capsule.Click += (_, _) => { _activeTab = "servers"; BuildUi(); RenderServersTab(); };
        _serverCapsule = capsule;

        var capParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Top | GravityFlags.CenterHorizontal)
        {
            TopMargin = 110,
        };
        stage.AddView(capsule, capParams);

        // Center 60fps KineticOrbView + concise status text
        var centerCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        centerCol.SetGravity(GravityFlags.CenterHorizontal);
        _orb = new KineticOrbView(this);
        _orb.Click += (_, _) => OnToggleClicked();
        centerCol.AddView(_orb, new LinearLayout.LayoutParams(760, 760));

        _statusTitleView = new TextView(this) { TextSize = 22f, Gravity = GravityFlags.Center };
        _statusTitleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        centerCol.AddView(_statusTitleView);

        _statusHintView = new TextView(this) { TextSize = 13f, Gravity = GravityFlags.Center };
        _statusHintView.SetTextColor(Color.ParseColor("#7688A6"));
        _statusHintView.SetPadding(48, 8, 48, 0);
        centerCol.AddView(_statusHintView);

        _pasteButton = new Button(this) { Text = UiContract.Texts.PasteLink, TextSize = 15f };
        _pasteButton.SetAllCaps(false);
        _pasteButton.SetPadding(48, 0, 48, 0);
        var pasteBg = new GradientDrawable();
        pasteBg.SetColor(Color.ParseColor(UiContract.Palette.Accent));
        pasteBg.SetCornerRadius(44);
        _pasteButton.Background = pasteBg;
        _pasteButton.SetTextColor(Color.White);
        _pasteButton.Click += (_, _) => _main.Servers.ImportClipboardCommand.Execute(null);
        centerCol.AddView(_pasteButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, 104) { TopMargin = 28 });

        stage.AddView(centerCol, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Center));

        _contentContainer.AddView(stage);
        RefreshUi();
    }

    private void RenderServersTab()
    {
        _contentContainer.RemoveAllViews();
        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(48, 120, 48, 220);

        var pasteBtn = new Button(this) { Text = UiContract.Texts.PasteLink, TextSize = 15f };
        pasteBtn.SetAllCaps(false);
        pasteBtn.SetPadding(48, 0, 48, 0);
        var pbg = new GradientDrawable();
        pbg.SetColor(Color.ParseColor("#5B8DEF"));
        pbg.SetCornerRadius(60);
        pasteBtn.Background = pbg;
        pasteBtn.SetTextColor(Color.White);
        pasteBtn.Click += (_, _) => _main.Servers.ImportClipboardCommand.Execute(null);
        list.AddView(pasteBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, 110)
        {
            Gravity = GravityFlags.CenterHorizontal,
            BottomMargin = 36,
        });

        if (_main.Servers.IsEmpty)
        {
            var empty = new TextView(this)
            {
                Text = UiContract.Texts.EmptyServers + "\n" + UiContract.Texts.EmptyServersHint,
                TextSize = 15f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(Color.ParseColor("#7688A6"));
            empty.SetPadding(0, 64, 0, 0);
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
            card.SetPadding(42, 32, 42, 32);
            card.SetTextColor(Color.ParseColor(_dark ? "#F4F7FC" : "#0E192D"));
            var cbg = new GradientDrawable();
            cbg.SetColor(Color.ParseColor(item.IsConnected ? "#10332C" : item.IsActive ? "#1B2E52" : (_dark ? "#AA141E33" : "#FFFFFF")));
            cbg.SetCornerRadius(40);
            card.Background = cbg;
            var captured = item;
            card.Click += (_, _) => { _main.Servers.Select(captured); _activeTab = "home"; BuildUi(); RenderHomeTab(); };
            list.AddView(card, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = 20 });
        }

        scroll.AddView(list);
        _contentContainer.AddView(scroll);
    }

    private void RenderSettingsTab()
    {
        _contentContainer.RemoveAllViews();
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(60, 160, 60, 220);

        var themeBtn = new Button(this)
        {
            Text = _dark ? "☀  Light theme" : "🌙  Dark theme",
            TextSize = 16f,
        };
        themeBtn.SetAllCaps(false);
        var tbg = new GradientDrawable();
        tbg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#FFFFFF"));
        tbg.SetCornerRadius(44);
        themeBtn.Background = tbg;
        themeBtn.SetTextColor(Color.ParseColor(_dark ? "#F4F7FC" : "#0E192D"));
        themeBtn.Click += (_, _) =>
        {
            _dark = !_dark;
            _main.Settings.ThemeIndex = _dark ? (int)AppTheme.Dark : (int)AppTheme.Light;
            BuildUi();
            RenderSettingsTab();
        };
        list.AddView(themeBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, 130) { BottomMargin = 24 });

        var modeBtn = new Button(this)
        {
            Text = $"Mode: {_main.Dashboard.FriendlyModeTitle}",
            TextSize = 16f,
        };
        modeBtn.SetAllCaps(false);
        var mbg = new GradientDrawable();
        mbg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#FFFFFF"));
        mbg.SetCornerRadius(44);
        modeBtn.Background = mbg;
        modeBtn.SetTextColor(Color.ParseColor(_dark ? "#F4F7FC" : "#0E192D"));
        modeBtn.Click += (_, _) =>
        {
            var next = _main.Dashboard.IsTunMode ? ConnectionMode.Proxy : ConnectionMode.Tun;
            _main.Dashboard.SetModeCommand.Execute(next);
            RenderSettingsTab();
        };
        list.AddView(modeBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, 130) { BottomMargin = 24 });

        var ver = new TextView(this) { Text = _main.Settings.Version, TextSize = 13f, Gravity = GravityFlags.Center };
        ver.SetTextColor(Color.ParseColor("#7688A6"));
        list.AddView(ver);

        _contentContainer.AddView(list);
    }

    private void RenderRoutingTab()
    {
        _contentContainer.RemoveAllViews();
        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(48, 120, 48, 220);

        var title = new TextView(this)
        {
            Text = UiContract.GetSection("routing").Title,
            TextSize = 22f,
            Gravity = GravityFlags.Center,
        };
        title.SetTextColor(Color.ParseColor(_dark ? "#F4F7FC" : "#0E192D"));
        title.SetPadding(0, 0, 0, 24);
        list.AddView(title);

        if (_main.Routing.IsEmpty)
        {
            var empty = new TextView(this)
            {
                Text = "No routing rules yet.\nRules can be added in the desktop app.",
                TextSize = 15f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(Color.ParseColor("#7688A6"));
            empty.SetPadding(0, 64, 0, 0);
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
                card.SetPadding(32, 24, 32, 24);
                card.SetTextColor(Color.ParseColor(captured.Enabled ? (_dark ? "#F4F7FC" : "#0E192D") : "#7688A6"));
                var cbg = new GradientDrawable();
                cbg.SetColor(Color.ParseColor(_dark ? "#AA141E33" : "#FFFFFF"));
                cbg.SetCornerRadius(32);
                card.Background = cbg;
                card.Click += (_, _) =>
                {
                    captured.Enabled = !captured.Enabled;
                    RenderRoutingTab();
                };
                list.AddView(card, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = 16 });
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
        list.SetPadding(40, 120, 40, 220);

        var title = new TextView(this)
        {
            Text = UiContract.GetSection("logs").Title,
            TextSize = 22f,
            Gravity = GravityFlags.Center,
        };
        title.SetTextColor(Color.ParseColor(_dark ? "#F4F7FC" : "#0E192D"));
        title.SetPadding(0, 0, 0, 24);
        list.AddView(title);

        var entries = _main.Logs.Entries;
        if (entries.Count == 0)
        {
            var empty = new TextView(this)
            {
                Text = "No log entries yet.",
                TextSize = 15f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(Color.ParseColor("#7688A6"));
            empty.SetPadding(0, 64, 0, 0);
            list.AddView(empty);
        }
        else
        {
            foreach (var entry in entries.Skip(Math.Max(0, entries.Count - 200)))
            {
                var row = new TextView(this)
                {
                    Text = $"{entry.Timestamp:HH:mm:ss}  {entry.Message}",
                    TextSize = 12f,
                    Typeface = global::Android.Graphics.Typeface.Monospace,
                };
                row.SetTextColor(Color.ParseColor(_dark ? "#D7E0EE" : "#1F2A3C"));
                row.SetPadding(0, 4, 0, 4);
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
            _activeTab = "servers";
            BuildUi();
            RenderServersTab();
            return;
        }
        _orb.TriggerTapSpring();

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

    private void RefreshUi()
    {
        if (_activeTab != "home") return;
        var d = _main.Dashboard;
        _serverCapsule.Visibility = d.HasProfile ? ViewStates.Visible : ViewStates.Invisible;
        _serverNameView.Text = d.CurrentName + "  ⌄";
        _statusTitleView.Text = d.HeroTitle;
        _statusHintView.Text = d.HeroHint;
        _pasteButton.Visibility = d.HasProfile ? ViewStates.Gone : ViewStates.Visible;
        _statusTitleView.SetTextColor(Color.ParseColor(d.IsConnected ? "#10D99B" : d.HasError ? "#FB7185" : (_dark ? "#F4F7FC" : "#0E192D")));
        _orb.UpdateState(d.State, d.HasProfile, !_dark);
    }

    private void HandleDeepLink(Intent? intent)
    {
        var data = intent?.DataString;
        if (string.IsNullOrWhiteSpace(data) ||
            !(data.StartsWith("sar://", StringComparison.OrdinalIgnoreCase) ||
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

    /// <summary>60fps custom Canvas orb with cached shaders (zero per-frame gradient allocations).</summary>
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
        private float _scale = 1f;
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
            _loop.Start();
        }

        public void UpdateState(ConnectionState state, bool hasProfile, bool isLight)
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

            // Breathing aurora (GPU-scaled cached shader)
            var breath = 1f + (float)Math.Sin(_phase * 1.4f) * 0.06f;
            _paint.SetStyle(Paint.Style.Fill);
            canvas.Save();
            canvas.Scale(breath, breath, cx, cy);
            _paint.SetShader(_haloShader);
            canvas.DrawCircle(cx, cy, br * 2.0f, _paint);
            canvas.Restore();
            _paint.SetShader(null);

            // Sonar ripples when connected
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

            // 3 Counter-rotating orbital arcs
            _paint.SetStyle(Paint.Style.Stroke);
            _paint.StrokeCap = Paint.Cap.Round;
            DrawArc(canvas, cx, cy, br * 1.26f, _phase * 55f, 128f, c1, 200, 7f);
            DrawArc(canvas, cx, cy, br * 1.42f, -_phase * 42f, 96f, c2, 165, 5f);
            DrawArc(canvas, cx, cy, br * 1.58f, _phase * 28f, 68f, c1, 120, 4f);

            // Orbiting particles when connected or connecting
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

            // Glossy sphere (cached shaders)
            _paint.SetStyle(Paint.Style.Fill);
            _paint.SetShader(_sphereShader);
            canvas.DrawCircle(cx, cy, br * _scale, _paint);
            _paint.SetShader(_specShader);
            canvas.DrawCircle(cx, cy, br * 0.94f, _paint);
            _paint.SetShader(null);

            // Crisp centered glyph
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

    private sealed class AndroidServiceBridge : IAndroidVpnBridge
    {
        private const string ServiceClass = "org.sp.ui.android.SpVpnService";
        private const string ActionStart = "org.sp.ui.android.action.START";
        private const string ActionStop = "org.sp.ui.android.action.STOP";
        private const string StateAction = "org.sp.ui.android.VPN_STATE";
        private const string ExtraConfigJson = "config_json";
        private const string ExtraState = "state";
        private const string ExtraError = "error";

        private readonly Context _context;
        private readonly BroadcastReceiver _receiver;
        private TaskCompletionSource<bool>? _startTcs;
        private TaskCompletionSource<bool>? _stopTcs;
        private bool _stopping;
        private bool _connected;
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
            _startTcs = tcs;
            _stopping = false;
            _connected = false;
            try
            {
                _rxBase = ReadTotalRx();
                _txBase = ReadTotalTx();
            }
            catch { _rxBase = 0; _txBase = 0; }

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
            _stopping = true;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopTcs = tcs;
            var intent = new Intent()
                .SetClassName(_context.PackageName!, ServiceClass)
                .SetAction(ActionStop);
            try { _context.StartService(intent); } catch { }
            try
            {
                await tcs.Task.WaitAsync(timeout);
            }
            catch (TimeoutException) { }
            catch (System.OperationCanceledException) { }
            _stopTcs = null;
        }

        private void OnStateBroadcast(int nativeState, string? error)
        {
            VpnSessionState state = nativeState switch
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
            if (state == VpnSessionState.Connected)
            {
                _connected = true;
                _startTcs?.TrySetResult(true);
            }
            else if (state == VpnSessionState.Failed)
            {
                _startTcs?.TrySetException(new InvalidOperationException(error ?? "The VPN connection failed."));
            }
            else if (state == VpnSessionState.Stopped)
            {
                _startTcs?.TrySetException(new InvalidOperationException(error ?? "The VPN service stopped before connecting."));
                _stopTcs?.TrySetResult(true);
            }
            TunnelStateChanged?.Invoke(state, error);
        }

        private static long ReadTotalRx()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return 0;
            try { return Math.Max(0, global::Android.Net.TrafficStats.GetRxBytes("tun0")); } catch { return 0; }
        }

        private static long ReadTotalTx()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return 0;
            try { return Math.Max(0, global::Android.Net.TrafficStats.GetTxBytes("tun0")); } catch { return 0; }
        }

        public VpnTrafficCounters ReadCounters()
        {
            if (!_connected) return new VpnTrafficCounters();
            var rx = ReadTotalRx();
            var tx = ReadTotalTx();
            return new VpnTrafficCounters
            {
                BytesDown = Math.Max(0, rx - _rxBase),
                BytesUp = Math.Max(0, tx - _txBase),
            };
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
            if (cm != null) cm.PrimaryClip = ClipData.NewPlainText("Sp", text);
            return Task.CompletedTask;
        }
    }

    private sealed class AndroidSimpleDialogService(Activity activity) : IDialogService
    {
        public bool Confirm(string title, string message, string primary = "OK", bool danger = false) => true;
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
        public string Version => "1.1.0";
        public string PlatformName => "Android";
        public void Shutdown() => activity.FinishAffinity();
    }
}
