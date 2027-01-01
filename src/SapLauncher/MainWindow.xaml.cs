using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SapLauncher.Models;
using SapLauncher.Services;
using SapLauncher.Views;

namespace SapLauncher;

public partial class MainWindow : Window
{
    private enum NavMode
    {
        All,
        Favorites,
        Production,
        Group,
        Ungrouped
    }

    private readonly ObservableCollection<SapSystem> _visible = new();
    private readonly Dictionary<SapSystem, PropertyChangedEventHandler> _handlers = new();
    private NavMode _nav = NavMode.All;
    private string? _navGroup;
    private string _search = "";
    private CancellationTokenSource? _probeCts;
    private TrayService? _tray;
    private HotkeyService? _hotkey;
    private LandscapeWatcher? _watcher;
    private LockService? _locker;
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _activityTimer;
    private bool _syncing;
    private bool _forceClose;
    private bool _wasMinimized;
    private readonly LoginEntryGuard _loginEntryGuard = new();

    // ---- 界面模式 A（完整）/ D（竖向精简 + 贴边缩进） ----
    private HwndSource? _hwndSource;
    private const int WM_NCHITTEST = 0x0084;
    private const int HTCLIENT = 1;
    private DataTemplate? _fullRowTemplate;
    private DataTemplate? _compactRowTemplate;
    private DispatcherTimer? _dockTimer;
    private bool _docked;
    private bool _docking;
    private double _undockedLeft, _undockedTop, _undockedWidth, _undockedHeight;
    /// <summary>贴边方向：左 / 右 / 顶部。</summary>
    private enum DockSide { Left, Right, Top }

    /// <summary>鼠标离开窗口的起始时刻，用于延时隐藏。</summary>
    private DateTime _awaySince = DateTime.MinValue;
    /// <summary>隐藏后是否允许「鼠标到边缘滑出」：需先离开边缘感应区一次，避免刚隐藏又被立刻弹出。</summary>
    private bool _canReveal = true;
    /// <summary>本次显示周期内鼠标是否进入过窗口：避免任务栏/托盘唤出窗口后被贴边逻辑立刻隐藏。</summary>
    private bool _wasHovered;
    /// <summary>当前隐藏到哪条边。</summary>
    private DockSide _dockSide = DockSide.Right;
    /// <summary>精简模式自绘拖拽状态（不走系统拖动循环，避免 Windows 半屏吸附/顶部最大化）。</summary>
    private bool _manualDrag;
    private Point _dragOffset;
    // 贴边滑入/滑出动画（缓动，QQ 风格）
    private DispatcherTimer? _slideTimer;
    private DateTime _slideStartUtc;
    private double _slideFromLeft, _slideFromTop, _slideToLeft, _slideToTop;
    private int _slideMs;
    private bool _slideEaseOut;
    private bool _sliding;
    /// <summary>窗口与停靠边的距离在该阈值内视为「已靠边」。</summary>
    private const double DockThresholdPx = 20;
    /// <summary>鼠标距屏幕边缘在该阈值内视为「靠近边缘」。</summary>
    private const double EdgeHoverPx = 24;
    /// <summary>鼠标离开靠边窗口后延时隐藏（毫秒）。</summary>
    private const int HideDelayMs = 800;
    private const double CompactWidth = 280;

    /// <summary>当前已打开的快速搜索窗口，避免热键连发叠加多个模态窗口。</summary>
    private QuickSearchWindow? _quickSearch;
    /// <summary>主窗口 Closing 事件处理期间为 true，期间不得 Show/Activate。</summary>
    private bool _closingNow;

    // ---- 前台/活动时的连通状态即时刷新 ----
    /// <summary>用户最后一次操作的时间（UTC）。</summary>
    private DateTime _lastUserActivity = DateTime.MinValue;
    /// <summary>上一次连通性探测的开始时间（UTC）。</summary>
    private DateTime _lastProbeAt = DateTime.MinValue;
    /// <summary>是否有探测正在执行，防止并发叠加。</summary>
    private bool _probing;
    /// <summary>活动判定的静默窗口：此时间内有操作即视为“活动中”。</summary>
    private const int ActivityWindowMs = 3000;
    /// <summary>活动触发的最小探测间隔（毫秒），避免频繁打网络。</summary>
    private const int MinActivityProbeIntervalMs = 30000;
    /// <summary>窗口重新激活触发的最小探测间隔（毫秒）。</summary>
    private const int MinActivateProbeIntervalMs = 10000;

    // 长按拖拽排序
    private readonly Dictionary<RadioButton, GroupDef> _groupOfRb = new();
    private DispatcherTimer? _pressTimer;
    private Point _pressPoint;
    private SapSystem? _pressItem;
    private bool _dragging;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateCaptionIconPixels();
        DpiChanged += (_, _) => UpdateCaptionIconPixels();
        WindowTheme.Apply(this);
        DataContext = _visible;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += OnWindowStateChanged;
        Activated += OnWindowActivatedUndock;
        PreviewKeyDown += OnPreviewKeyDown;
        CaptionBar.PreviewMouseLeftButtonDown += OnCaptionMouseDown;
        CaptionBar.PreviewMouseMove += OnCaptionMouseMove;
        CaptionBar.PreviewMouseLeftButtonUp += OnCaptionMouseUp;
        SystemList.PreviewMouseRightButtonDown += OnListRightButtonDown;
        SystemList.PreviewMouseLeftButtonDown += OnListPressDown;
        SystemList.PreviewMouseMove += OnListMouseMove;
        SystemList.PreviewMouseLeftButtonUp += OnListPressUp;

        SortBox.SelectedIndex = AppServices.Settings.SortMode switch
        {
            "Name" => 1,
            "Recent" => 2,
            "Custom" => 3,
            _ => 0
        };

        foreach (var s in AppServices.Manifest.Data.Systems) HookSystem(s);
        RefreshGuiText();
        BuildGroups();
        ApplyFilter();
        RefreshDefaultUsers();
        UpdateLockState();
        ApplyUiMode();

        InitActivityRefresh();
    }

    // ==================== 界面模式 A（完整）/ D（竖向精简 + 贴边缩进） ====================

    /// <summary>从 256×256 高清母图按当前屏幕物理像素精确解码标题图标，避免 16 帧拉伸模糊。</summary>
    private void UpdateCaptionIconPixels()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var px = Math.Max(24, (int)Math.Round(16 * dpi));
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/app-logo-256.png", UriKind.Absolute);
            bmp.DecodePixelWidth = px;
            bmp.DecodePixelHeight = px;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            CaptionIcon.Source = bmp;
        }
        catch { }
    }

    /// <summary>
    /// 按设置应用的界面模式；完整模式保留原布局，精简模式收窄为竖向常驻条。
    /// reposition=false 时只切换布局可见性/模板/图标（用于最大化状态下切到正常模式）。
    /// </summary>
    internal void ApplyUiMode(bool reposition = true)
    {
        var compact = AppServices.Settings.UiMode == "Compact";
        // 精简模式不存在最大化形态：若当前处于最大化（完整模式）则先还原为普通窗口
        if (compact && WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        StopSlide();
        // 只有贴边滑出的精简窗口需要保持在顶层；切回完整模式时取消置顶
        if (!compact) Topmost = false;
        _fullRowTemplate ??= SystemList.ItemTemplate;
        _compactRowTemplate ??= FindResource("CompactRowTemplate") as DataTemplate;

        ToolbarRow.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        LastLogonBar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactHeader.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        SideBar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SideCol.Width = compact ? new GridLength(0) : new GridLength(212);
        StatusBarRow.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        MainBody.Margin = compact ? new Thickness(10, 0, 10, 10) : new Thickness(18, 0, 18, 0);
        SystemList.ItemTemplate = compact ? _compactRowTemplate : _fullRowTemplate;
        // 精简模式：禁用系统缩放（避免 Windows 半屏吸附），标题栏改为自绘拖拽；完整模式恢复系统行为
        ResizeMode = compact ? ResizeMode.NoResize : ResizeMode.CanResize;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(CaptionBar, compact);
        // 精简模式下列表滚动条调细为默认宽度的一半；完整模式恢复默认粗细
        if (compact && FindResource("ScrollBar.Compact") is Style compactBar)
            SystemList.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = compactBar;
        else
            SystemList.Resources.Remove(typeof(System.Windows.Controls.Primitives.ScrollBar));
        CaptionTitle.Visibility = Visibility.Visible;   // 标题栏左上角始终显示软件名称
        // 精简模式窗口窄，收紧图标与标题边距，避免软件名被省略号截断
        CaptionTitleWrap.Margin = compact ? new Thickness(10, 0, 4, 0) : new Thickness(14, 0, 8, 0);
        CaptionIcon.Margin = compact ? new Thickness(0, 0, 6, 0) : new Thickness(0, 0, 7, 0);
        CapMaxBtn.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;   // 精简模式不可最大化，隐藏以让出标题空间

        if (compact)
        {
            // 精简模式：显示左箭头（点击切换成正常模式）
            ModeIconLeft.Visibility = Visibility.Visible;
            ModeIconRight.Visibility = Visibility.Collapsed;
            ModeToggleBtn.ToolTip = Localizer.Get("Mode.ToFull");
        }
        else
        {
            // 正常模式：显示右箭头（点击切换成精简模式）
            ModeIconLeft.Visibility = Visibility.Collapsed;
            ModeIconRight.Visibility = Visibility.Visible;
            ModeToggleBtn.ToolTip = Localizer.Get("Mode.ToCompact");
        }

        if (reposition)
        {
            _docked = false;
            var wa = WorkAreaDip;
            if (compact)
            {
                MinWidth = 260; MinHeight = 400;
                Width = CompactWidth;
                Height = Math.Max(440, Math.Min(wa.Height - 40, 620));
                Left = wa.Right - CompactWidth - 40;
                Top = wa.Top + 40;
            }
            else
            {
                MinWidth = 900; MinHeight = 560;
                Width = 1140; Height = 740;
                Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
                Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
            }
        }
        else
        {
            MinWidth = compact ? 260 : 900;
            MinHeight = compact ? 400 : 560;
        }

        if (compact)
        {
            _dockTimer ??= CreateDockTimer();
            _dockTimer.Start();
        }
        else
        {
            _dockTimer?.Stop();
        }

        UpdateMaxGlyph();
        UpdateSelectionUi();   // 精简模式不显示批量操作条
        foreach (var s in AppServices.Manifest.Data.Systems) s.RefreshLocalization();
        RefreshLastLogonUi();
        _tray?.UpdateTexts();
    }

    /// <summary>刷新「上次登录客户端」展示文本与按钮启用状态；未登录过时置灰。</summary>
    private void RefreshLastLogonUi()
    {
        var snap = LastLogonService.Snapshot;
        var can = LastLogonService.HasValidTarget;
        var text = snap is null ? Localizer.Get("LastLogon.None") : LastLogonService.Describe();
        var hint = snap is null ? Localizer.Get("LastLogon.NoneHint") : Localizer.Get("LastLogon.Hint");
        LastLogonText.Text = text;
        LastLogonHint.Text = hint;
        CompactLastLogonText.Text = text;
        CompactLastLogonHint.Text = hint;
        LastLogonBtn.IsEnabled = can;
        CompactLastLogonBtn.IsEnabled = can;
    }

    /// <summary>点击「上次登录客户端」：按全局最近一次的客户端 + 账号 + 语言直接登录。</summary>
    private async void OnLastLogonClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureUnlocked()) return;
        var resolved = LastLogonService.Resolve();
        if (resolved is null)
        {
            ShowToast(Localizer.Get("LastLogon.Unavailable"), true);
            RefreshLastLogonUi();
            return;
        }
        var (system, cred, _, lang) = resolved.Value;
        SystemList.SelectedItem = system;
        await LoginAsync(system, cred, languageOverride: lang);
        RefreshLastLogonUi();
    }

    /// <summary>QQ 效率模式风格切换：完整模式 A ↔ 竖向精简模式 D。</summary>
    private void OnModeToggleClick(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Settings;
        s.UiMode = s.UiMode == "Compact" ? "Full" : "Compact";
        AppServices.Manifest.Save();
        ApplyUiMode();
    }

    private void OnCaptionMinClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    /// <summary>从最小化恢复（点击任务栏图标等）时：更新按钮字形，若隐藏于边缘则先展开。</summary>
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            UpdateMaxGlyph();
            // 精简模式下最大化（含双击标题栏等系统触发）：自动切到正常模式的最大化
            if (AppServices.Settings.UiMode == "Compact")
            {
                AppServices.Settings.UiMode = "Full";
                AppServices.Manifest.Save();
                ApplyUiMode(reposition: false);
                // 还原时的窗口尺寸改为完整模式默认尺寸
                Width = 1140; Height = 740;
            }
        }
        else if (WindowState == WindowState.Normal)
        {
            UpdateMaxGlyph();
            if (_wasMinimized)
            {
                if (_docked) Undock();
                ShowInTaskbar = true;
                Activate();
            }
        }
        _wasMinimized = WindowState == WindowState.Minimized;
    }

    /// <summary>同步最大化/还原图标显示（矢量方框图标，替代字体符号避免不协调）。</summary>
    private void UpdateMaxGlyph()
    {
        var max = WindowState == WindowState.Maximized;
        CapMaxIcon.Visibility = max ? Visibility.Collapsed : Visibility.Visible;
        CapRestoreIcon.Visibility = max ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCaptionMaxClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            // 精简模式下点最大化：先切到正常模式（完整布局），再最大化
            if (AppServices.Settings.UiMode == "Compact")
            {
                AppServices.Settings.UiMode = "Full";
                AppServices.Manifest.Save();
                ApplyUiMode();   // 先恢复完整布局的 1140×740 窗口
            }
            SystemCommands.MaximizeWindow(this);
        }
        UpdateMaxGlyph();
    }

    private void OnCaptionCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>窗口被激活（如点击任务栏图标）时若正隐藏在屏幕边缘，先滑出显示，避免“点任务栏看不到窗口”。</summary>
    private void OnWindowActivatedUndock(object? sender, EventArgs e)
    {
        if (_docked && WindowState == WindowState.Normal) Undock();
    }

    /// <summary>
    /// 主屏工作区（WPF DIP 单位）。统一用 SystemParameters.WorkArea，
    /// 避免与 WinForms Screen 的物理像素混用导致高 DPI 下窗口被算到屏幕外。
    /// </summary>
    private static Rect WorkAreaDip => SystemParameters.WorkArea;

    private DispatcherTimer CreateDockTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += OnDockTick;
        return timer;
    }

    // ==================== 贴边滑入/滑出缓动动画 ====================

    private DispatcherTimer CreateSlideTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += OnSlideTick;
        return timer;
    }

    /// <summary>以缓动方式把窗口移动到目标位置（easeOut=true 用于滑出，false 用于收回）。</summary>
    private void StartSlide(double toLeft, double toTop, int ms, bool easeOut)
    {
        _slideTimer?.Stop();
        _slideFromLeft = Left; _slideFromTop = Top;
        _slideToLeft = toLeft; _slideToTop = toTop;
        _slideStartUtc = DateTime.UtcNow;
        _slideMs = Math.Max(1, ms);
        _slideEaseOut = easeOut;
        _sliding = true;
        _slideTimer ??= CreateSlideTimer();
        _slideTimer.Start();
    }

    private void OnSlideTick(object? sender, EventArgs e)
    {
        var t = Math.Min(1.0, (DateTime.UtcNow - _slideStartUtc).TotalMilliseconds / _slideMs);
        // 滑出：三次缓出（先快后慢，贴近 QQ）；收回：二次缓入
        var k = _slideEaseOut ? 1 - Math.Pow(1 - t, 3) : t * t;
        Left = _slideFromLeft + (_slideToLeft - _slideFromLeft) * k;
        Top = _slideFromTop + (_slideToTop - _slideFromTop) * k;
        if (t >= 1.0)
        {
            _slideTimer!.Stop();
            _sliding = false;
            if (_docked) Topmost = false;   // 已完全收回边缘，恢复普通窗口层级
        }
    }

    private void StopSlide()
    {
        _slideTimer?.Stop();
        _sliding = false;
    }

    /// <summary>光标在屏幕 DIP 坐标系中的位置（与 WorkArea 同一坐标系）。</summary>
    private Point CursorDip()
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        var p = PointFromScreen(new Point(cursor.X, cursor.Y));
        return new Point(Left + p.X, Top + p.Y);
    }

    // ==================== 精简模式自绘拖拽（屏蔽 Windows 半屏吸附 / 顶部最大化） ====================

    private static bool IsInsideButton(DependencyObject? src)
    {
        while (src is not null)
        {
            if (src is System.Windows.Controls.Primitives.ButtonBase) return true;
            src = src is System.Windows.Media.Visual || src is System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(src)
                : LogicalTreeHelper.GetParent(src);
        }
        return false;
    }

    private void OnCaptionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (AppServices.Settings.UiMode != "Compact") return;
        if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;
        if (e.ClickCount >= 2) { e.Handled = true; return; }   // 精简模式双击标题栏不做最大化
        StopSlide();
        _manualDrag = true;
        var cur = CursorDip();
        _dragOffset = new Point(cur.X - Left, cur.Y - Top);
        CaptionBar.CaptureMouse();
        e.Handled = true;
    }

    private void OnCaptionMouseMove(object sender, MouseEventArgs e)
    {
        if (!_manualDrag) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndManualDrag();
            return;
        }
        var wa = WorkAreaDip;
        var cur = CursorDip();
        // 限制在屏幕工作区内拖动；拖到边缘即精确贴边，随后由计时器负责隐藏
        var x = Math.Max(wa.Left, Math.Min(cur.X - _dragOffset.X, wa.Right - Width));
        var y = Math.Max(wa.Top, Math.Min(cur.Y - _dragOffset.Y, wa.Bottom - Height));
        Left = x;
        Top = y;
        e.Handled = true;
    }

    private void OnCaptionMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_manualDrag) return;
        EndManualDrag();
        // 若拖离了所有边缘（不再处于贴边显示态），取消置顶，避免一直压在其他窗口上
        var wa = WorkAreaDip;
        var nearEdge = Math.Abs(Left - wa.Left) <= DockThresholdPx ||
                       Math.Abs(wa.Right - (Left + Width)) <= DockThresholdPx ||
                       Math.Abs(Top - wa.Top) <= DockThresholdPx;
        if (!nearEdge) Topmost = false;
        e.Handled = true;
    }

    private void EndManualDrag()
    {
        _manualDrag = false;
        if (CaptionBar.IsMouseCaptured) CaptionBar.ReleaseMouseCapture();
    }

    /// <summary>
    /// 贴边隐藏统一由计时器判定：
    ///  · 显示态：窗口靠住左 / 右 / 顶部边缘（≤20 DIP），且鼠标离开窗口超过延时 → 隐藏到该边缘之外；
    ///  · 隐藏态：光标进入隐藏边缘的感应区 → 滑出贴边显示；隐藏后须先离开感应区一次才允许再次滑出。
    /// </summary>
    private void OnDockTick(object? sender, EventArgs e)
    {
        if (_docking || _sliding) return;
        if (AppServices.Settings.UiMode != "Compact" || !AppServices.Settings.EdgeDockEnabled) return;
        if (WindowState != WindowState.Normal || !IsVisible) return;

        var wa = WorkAreaDip;
        var curDip = CursorDip();

        if (_docked)
        {
            bool reveal = _dockSide switch
            {
                DockSide.Left => curDip.X <= wa.Left + EdgeHoverPx &&
                                 curDip.Y >= Top - 8 && curDip.Y <= Top + Height + 8,
                DockSide.Right => curDip.X >= wa.Right - EdgeHoverPx &&
                                  curDip.Y >= Top - 8 && curDip.Y <= Top + Height + 8,
                _ => curDip.Y <= wa.Top + EdgeHoverPx &&
                     curDip.X >= Left - 16 && curDip.X <= Left + Width + 16,
            };
            if (!reveal)
            {
                // 光标已离开边缘感应区，下一次靠近才允许滑出
                _canReveal = true;
                return;
            }
            if (_canReveal)
            {
                _canReveal = false;
                Undock();
            }
            return;
        }

        var p = PointFromScreen(new Point(System.Windows.Forms.Cursor.Position.X,
                                          System.Windows.Forms.Cursor.Position.Y));
        var inside = p.X >= 0 && p.X <= ActualWidth && p.Y >= 0 && p.Y <= ActualHeight;
        if (inside || IsMouseOver)
        {
            _wasHovered = true;
            _awaySince = DateTime.MinValue;
            return;
        }

        // 动态判断窗口最贴近哪条边：左 / 右 / 顶部（阈值内取距离最小者）
        var leftGap = Math.Abs(Left - wa.Left);
        var rightGap = Math.Abs(wa.Right - (Left + Width));
        var topGap = Math.Abs(Top - wa.Top);
        DockSide? side = null;
        var best = DockThresholdPx + 0.001;
        if (leftGap <= DockThresholdPx && leftGap < best) { best = leftGap; side = DockSide.Left; }
        if (rightGap <= DockThresholdPx && rightGap < best) { best = rightGap; side = DockSide.Right; }
        if (topGap <= DockThresholdPx && topGap < best) { best = topGap; side = DockSide.Top; }

        if (!_wasHovered || side is null)
        {
            _awaySince = DateTime.MinValue;
            return;
        }

        if (_awaySince == DateTime.MinValue) _awaySince = DateTime.Now;
        if ((DateTime.Now - _awaySince).TotalMilliseconds >= HideDelayMs)
            DockToEdge(side.Value);
    }

    /// <summary>贴边隐藏：把整个窗口移出对应屏幕边缘（左 / 右 / 顶部）之外，鼠标靠近该边缘再滑出。</summary>
    private void DockToEdge(DockSide side)
    {
        if (_docking || _docked) return;
        _docking = true;
        try
        {
            _undockedLeft = Left; _undockedTop = Top;
            _undockedWidth = Width; _undockedHeight = Height;
            var wa = WorkAreaDip;
            double targetLeft = Left, targetTop = Top;
            switch (side)
            {
                case DockSide.Left:
                    targetTop = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
                    targetLeft = wa.Left - Width;
                    break;
                case DockSide.Right:
                    targetTop = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
                    targetLeft = wa.Right;
                    break;
                default: // Top
                    targetLeft = Math.Max(wa.Left, Math.Min(Left, wa.Right - Width));
                    targetTop = wa.Top - Height;
                    break;
            }
            if (IsVisible && WindowState == WindowState.Normal)
                StartSlide(targetLeft, targetTop, 200, easeOut: false);
            else
            {
                Left = targetLeft;
                Top = targetTop;
                Topmost = false;
            }
            _dockSide = side;
            _docked = true;
            _canReveal = false;
            _wasHovered = false;
            _awaySince = DateTime.MinValue;
        }
        finally { _docking = false; }
    }

    /// <summary>从贴边隐藏态滑出为 280px 竖向精简窗口（贴住刚才隐藏的那条边完整可见）。</summary>
    private void Undock()
    {
        if (_docking || !_docked) return;
        _docking = true;
        try
        {
            var wa = WorkAreaDip;
            var w = _undockedWidth > 0 ? Math.Min(_undockedWidth, wa.Width) : CompactWidth;
            var h = _undockedHeight > 0 ? Math.Min(_undockedHeight, wa.Height) : Math.Max(440, wa.Height - 80);
            Width = w;
            Height = h;
            double targetLeft, targetTop;
            switch (_dockSide)
            {
                case DockSide.Left:
                    targetLeft = wa.Left;
                    targetTop = Math.Max(wa.Top, Math.Min(_undockedTop, wa.Bottom - h));
                    break;
                case DockSide.Right:
                    targetLeft = wa.Right - w;
                    targetTop = Math.Max(wa.Top, Math.Min(_undockedTop, wa.Bottom - h));
                    break;
                default: // Top
                    targetLeft = Math.Max(wa.Left, Math.Min(_undockedLeft, wa.Right - w));
                    targetTop = wa.Top;
                    break;
            }
            Topmost = true;   // 滑出时置顶显示，避免被资源管理器等窗口遮挡
            if (IsVisible && WindowState == WindowState.Normal)
                StartSlide(targetLeft, targetTop, 240, easeOut: true);
            else
            {
                Left = targetLeft;
                Top = targetTop;
            }
            _docked = false;
            _canReveal = false;
            _wasHovered = false;
            _awaySince = DateTime.MinValue;
        }
        finally { _docking = false; }
    }

    /// <summary>
    /// 启动「前台/活动 → 连通状态即时刷新」：
    ///  · 窗口被激活（从托盘恢复、切回本程序）→ 立刻探测一次
    ///  · 用户在窗口内有操作（鼠标/键盘）→ 满足最小间隔后立刻探测
    /// 两者都受节流约束，避免频繁对 SAP 服务器发起 TCP 连接。
    /// </summary>
    private void InitActivityRefresh()
    {
        Activated += OnWindowActivated;
        PreviewMouseMove += OnUserActivity;
        PreviewMouseDown += OnUserActivity;
        PreviewKeyDown += OnUserActivity;
        PreviewMouseWheel += OnUserActivity;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += OnActivityTick;
        timer.Start();
        _activityTimer = timer;
    }

    /// <summary>记录用户操作时间（不做探测，探测统一由定时器判定）。</summary>
    private void OnUserActivity(object sender, MouseEventArgs e) => MarkActivity();

    private void OnUserActivity(object sender, MouseButtonEventArgs e) => MarkActivity();

    private void OnUserActivity(object sender, KeyEventArgs e) => MarkActivity();

    private void OnUserActivity(object sender, MouseWheelEventArgs e) => MarkActivity();

    private void MarkActivity() => _lastUserActivity = DateTime.UtcNow;

    /// <summary>窗口重新获得焦点：立刻刷新一次连通状态。</summary>
    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (_probing) return;
        var now = DateTime.UtcNow;
        if (now - _lastProbeAt < TimeSpan.FromMilliseconds(MinActivateProbeIntervalMs)) return;
        _ = ProbeAllAsync(true);
    }

    /// <summary>活动检测：处于前台且刚有操作、且距上次探测已过最小间隔时立刻刷新。</summary>
    private void OnActivityTick(object? sender, EventArgs e)
    {
        if (!ShouldProbeForActivity(IsVisible, _probing, DateTime.UtcNow,
                _lastUserActivity, _lastProbeAt, ActivityWindowMs, MinActivityProbeIntervalMs))
            return;

        _ = ProbeAllAsync();
    }

    /// <summary>
    /// 活动触发的判定规则（抽为纯函数以便自检）：
    /// 窗口可见 + 无探测在跑 + 最近有操作 + 距上次探测已过最小间隔。
    /// </summary>
    internal static bool ShouldProbeForActivity(bool isVisible, bool probing, DateTime now,
        DateTime lastUserActivity, DateTime lastProbeAt, int activityWindowMs, int minIntervalMs)
    {
        if (!isVisible) return false;      // 隐藏（最小化到托盘）时不刷新
        if (probing) return false;         // 已有探测在执行，避免并发叠加
        if (now - lastUserActivity > TimeSpan.FromMilliseconds(activityWindowMs)) return false;
        if (now - lastProbeAt < TimeSpan.FromMilliseconds(minIntervalMs)) return false;
        return true;
    }

    // ==================== 生命周期 ====================

    public void StartHidden()
    {
        ShowInTaskbar = false;
        WindowState = WindowState.Minimized;
        Show();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_NCHITTEST && AppServices.Settings.UiMode == "Compact")
        {
            handled = true;
            return new IntPtr(HTCLIENT);
        }
        return IntPtr.Zero;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 精简模式下整个窗口按客户区处理：标题栏由 WPF 自绘拖拽，
        // 不走系统 HTCAPTION，彻底避免 Windows 半屏吸附与拖到顶部最大化。
        if (PresentationSource.FromVisual(this) is HwndSource src)
        {
            _hwndSource = src;
            src.AddHook(WndProc);
        }

        // 「跟随系统」主题：监听系统深浅色切换广播（仅需主窗口挂一次）
        SystemThemeWatcher.Attach(this);

        _hotkey = new HotkeyService();
        if (!_hotkey.TryRegister(this, AppServices.Settings.Hotkey, out var error))
        {
            Log.Warn("全局热键注册失败：" + error);
            _hotkey = null;
        }
        else
        {
            _hotkey.Pressed += ShowQuickSearch;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (App.StartMinimized) Hide();

        _tray = new TrayService();
        _tray.ShowRequested += RestoreFromTray;
        _tray.SearchRequested += ShowQuickSearch;
        _tray.SyncRequested += async () => await SyncAsync(true);
        _tray.LockRequested += () => { LockVault(); ShowToast(Localizer.Get("Toast.VaultLocked")); };
        _tray.ExitRequested += ExitApp;

        _watcher = new LandscapeWatcher();
        _watcher.Changed += () => Dispatcher.BeginInvoke(new Action(async () => await SyncAsync(false)));
        _watcher.Start();

        _locker = new LockService();
        _locker.Locked += () =>
        {
            UpdateLockState();
            ShowToast(Localizer.Get("Toast.IdleLocked"));
        };
        _locker.Start();

        RefreshDefaultUsers();
        await SyncAsync(false);

_ = ProbeAllAsync(true);

    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Close() 处理期间 WPF 禁止对窗口调用 Show/Close/EnsureHandle；
        // 此时若收到热键或单实例「show」命令，由 RestoreFromTray 延后执行。
        _closingNow = true;
        try
        {
            if (!_forceClose && AppServices.Settings.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                _tray?.ShowBalloon(Localizer.Get("App.Title"), string.Format(Localizer.Get("Tray.MinimizedHint"), AppServices.Settings.Hotkey));
                return;
            }
            if (!_forceClose)
            {
                // 未开启「最小化到托盘」时，点关闭必须真正退出进程：
                // App.xaml 使用 OnExplicitShutdown，只 Close 不 Shutdown 会留下无窗口、无托盘的幽灵进程，
                // 导致后续双击被单实例拦截却无法唤出。
                e.Cancel = true;
                ExitApp();
                return;
            }
            Cleanup();
        }
        finally
        {
            _closingNow = false;
        }
    }

    private void ExitApp()
    {
        _forceClose = true;
        Cleanup();
        Application.Current.Shutdown();
    }

    private void Cleanup()
    {
        try { _activityTimer?.Stop(); } catch { }
        try { _dockTimer?.Stop(); } catch { }
        try { _hotkey?.Dispose(); } catch { }
        try { _watcher?.Dispose(); } catch { }
        try { _locker?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _probeCts?.Cancel(); } catch { }
        AppServices.Manifest.Save();
        AppPaths.CleanTemp();
    }

    public void RestoreFromTray()
    {
        if (_closingNow)
        {
            Dispatcher.BeginInvoke(new Action(RestoreFromTray), DispatcherPriority.Background);
            return;
        }
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    // ==================== 过滤 / 排序 ====================

    private void ApplyFilter()
    {
        var systems = AppServices.Manifest.Data.Systems;
        IEnumerable<SapSystem> query = systems;

        switch (_nav)
        {
            case NavMode.Favorites:
                query = query.Where(s => s.Favorite);
                break;
            case NavMode.Production:
                query = query.Where(s => s.IsProduction);
                break;
            case NavMode.Group:
                query = query.Where(s => string.Equals(s.Group, _navGroup, StringComparison.CurrentCultureIgnoreCase));
                break;
            case NavMode.Ungrouped:
                query = query.Where(s => string.IsNullOrWhiteSpace(s.Group));
                break;
        }

        if (!string.IsNullOrWhiteSpace(_search))
        {
            var key = _search.Trim();
            query = query.Where(s => Matches(s, key));
        }

        IOrderedEnumerable<SapSystem> ordered = AppServices.Settings.SortMode switch
        {
            "Name" => query.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            "Recent" => query.OrderByDescending(s => s.LastLogin ?? DateTime.MinValue),
            "Custom" => query.OrderBy(s => s.SortOrder),
            _ => query.OrderByDescending(s => s.Favorite).ThenBy(s => s.SortOrder)
        };

        // 失效条目统一沉底
        query = ordered.ThenBy(s => s.IsStale);

        _visible.Clear();
        foreach (var s in query) _visible.Add(s);

        EmptyState.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionUi();
        RefreshLastLogonUi();
    }

    private static bool Matches(SapSystem s, string key)
        => s.DisplayName.Contains(key, StringComparison.CurrentCultureIgnoreCase)
           || s.Name.Contains(key, StringComparison.CurrentCultureIgnoreCase)
           || s.Sid.Contains(key, StringComparison.OrdinalIgnoreCase)
           || s.Host.Contains(key, StringComparison.OrdinalIgnoreCase)
           || s.MessageServer.Contains(key, StringComparison.OrdinalIgnoreCase)
           || s.Memo.Contains(key, StringComparison.CurrentCultureIgnoreCase)
           || s.LastClient.Contains(key, StringComparison.OrdinalIgnoreCase);

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortBox.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            AppServices.Settings.SortMode = mode;
            AppServices.Manifest.Save();
            if (IsLoaded) ApplyFilter();
        }
    }

    private void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (NavAll.IsChecked == true) { _nav = NavMode.All; _navGroup = null; }
        else if (NavFav.IsChecked == true) { _nav = NavMode.Favorites; _navGroup = null; }
        else if (NavProd.IsChecked == true) { _nav = NavMode.Production; _navGroup = null; }
        ApplyFilter();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _search = SearchBox.Text;
        if (IsLoaded) ApplyFilter();
    }

    /// <summary>竖向精简模式搜索框：与完整模式共用同一筛选状态。</summary>
    private void OnCompactSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchBox.Text = CompactSearchBox.Text;
        _search = CompactSearchBox.Text;
        if (IsLoaded) ApplyFilter();
    }

    // ==================== 长按拖拽排序 ====================

    /// <summary>仅当「全部」视图且无搜索时可拖动（此时 _visible 即全部条目，顺序可安全固化）。</summary>
    private bool CanReorder => IsLoaded && string.IsNullOrWhiteSpace(_search) && _nav == NavMode.All;

    private void OnListPressDown(object sender, MouseButtonEventArgs e)
    {
        // 只有按在左侧系统标识（角标把手区）上才允许长按排序；其它位置不启动长按计时，保证双击直接登录
        if (!IsRowDragHandleSource(e.OriginalSource as DependencyObject))
        {
            CancelPress();
            return;
        }
        if (!CanReorder) return;
        var item = ItemUnder(e.GetPosition(SystemList));
        if (item is null) return;

        _pressItem = item;
        _pressPoint = e.GetPosition(SystemList);
        _dragging = false;

        _pressTimer?.Stop();
        _pressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _pressTimer.Tick += (_, _) =>
        {
            _pressTimer?.Stop();
            BeginDrag();
        };
        _pressTimer.Start();
    }

    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(SystemList);

        if (!_dragging)
        {
            // 松手前明显移动 → 当普通点击/双击处理，取消长按
            if (_pressTimer is not null && _pressItem is not null &&
                (Math.Abs(pos.X - _pressPoint.X) > 8 || Math.Abs(pos.Y - _pressPoint.Y) > 8))
                CancelPress();
            return;
        }

        var target = ItemUnder(pos);
        if (target is null || ReferenceEquals(target, _pressItem)) return;

        int from = _visible.IndexOf(_pressItem!);
        int to = _visible.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;

        _visible.Move(from, to);                       // ObservableCollection 实时刷新列表
        for (int i = 0; i < _visible.Count; i++) _visible[i].SortOrder = i;
    }

    private void OnListPressUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            SystemList.ReleaseMouseCapture();
            SystemList.Cursor = Cursors.Arrow;
            Cursor = Cursors.Arrow;
            AppServices.Manifest.Save();
            ShowToast(Localizer.Get("Toast.SortSavedCustom"));
        }
        CancelPress();
    }

    private static bool IsRowDragHandleSource(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is FrameworkElement fe && Equals(fe.Tag, "RowDragHandle")) return true;
            if (d is ListBoxItem) break;
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private SapSystem? ItemUnder(Point pos)
    {
        var hit = SystemList.InputHitTest(pos) as DependencyObject;
        if (hit is null) return null;
        return (ItemsControl.ContainerFromElement(SystemList, hit) as ListBoxItem)?.DataContext as SapSystem;
    }

    private void BeginDrag()
    {
        if (_pressItem is null || !_visible.Contains(_pressItem)) return;
        EnsureCustomOrder();
        _dragging = true;
        SystemList.CaptureMouse();
        SystemList.Cursor = Cursors.SizeAll;
        Cursor = Cursors.SizeAll;
        ShowToast(Localizer.Get("Toast.DragHint"));
    }

    /// <summary>若不是自定义排序，则把当前显示顺序固化为 SortOrder，并切到「自定义」。</summary>
    private void EnsureCustomOrder()
    {
        if (string.Equals(AppServices.Settings.SortMode, "Custom", StringComparison.Ordinal)) return;
        for (int i = 0; i < _visible.Count; i++) _visible[i].SortOrder = i;
        AppServices.Settings.SortMode = "Custom";
        SortBox.SelectedIndex = 3;
        AppServices.Manifest.Save();
    }

    private void CancelPress()
    {
        _pressTimer?.Stop();
        _pressTimer = null;
        if (!_dragging) _pressItem = null;
    }

    /// <summary>给分组项挂上长按拖拽（松手时按落点重排分组）。</summary>
    private void AttachGroupDrag(RadioButton rb, GroupDef group)
    {
        DispatcherTimer? timer = null;
        bool dragging = false;

        rb.PreviewMouseLeftButtonDown += (_, _) =>
        {
            dragging = false;
            timer?.Stop();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
            timer.Tick += (_, _) =>
            {
                timer?.Stop();
                dragging = true;
                rb.CaptureMouse();
                Cursor = Cursors.SizeAll;
                ShowToast(Localizer.Get("Toast.DragGroupHint"));
            };
            timer.Start();
        };

        rb.PreviewMouseLeftButtonUp += (_, e) =>
        {
            timer?.Stop();
            if (!dragging) return;
            dragging = false;
            rb.ReleaseMouseCapture();
            Cursor = Cursors.Arrow;

            var hit = GroupPanel.InputHitTest(e.GetPosition(GroupPanel)) as DependencyObject;
            var targetRb = FindAncestor<RadioButton>(hit);
            if (targetRb is null || !_groupOfRb.TryGetValue(targetRb, out var targetGroup) ||
                ReferenceEquals(targetGroup, group)) return;

            if (ReorderUtil.MoveGroup(AppServices.Manifest.Data.Groups, group, targetGroup))
            {
                AppServices.Manifest.Save();
                BuildGroups();
                ShowToast(Localizer.Get("Toast.GroupOrderSaved"));
            }
        };
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null && d is not T) d = VisualTreeHelper.GetParent(d);
        return d as T;
    }

    // ==================== 分组 ====================

    private void BuildGroups()
    {
        GroupPanel.Children.Clear();
        _groupOfRb.Clear();
        var navStyle = (Style)FindResource("NavButton");

        foreach (var group in AppServices.Manifest.Data.Groups.OrderBy(g => g.SortOrder))
        {
            var name = group.Name;
            var rb = new RadioButton
            {
                Style = navStyle,
                GroupName = "nav",
                Tag = "·",
                Content = name
            };
            rb.Checked += (_, _) =>
            {
                _nav = NavMode.Group;
                _navGroup = name;
                ApplyFilter();
            };

            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "重命名分组" };
            rename.Click += (_, _) =>
            {
                var dlg = new InputDialog("重命名分组", "分组名称", name) { Owner = this };
                if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
                foreach (var s in AppServices.Manifest.Data.Systems)
                    if (string.Equals(s.Group, name, StringComparison.CurrentCultureIgnoreCase)) s.Group = dlg.Value;
                group.Name = dlg.Value;
                AppServices.Manifest.Save();
                BuildGroups();
                ApplyFilter();
            };
            var remove = new MenuItem { Header = "删除分组" };
            remove.Click += (_, _) =>
            {
                foreach (var s in AppServices.Manifest.Data.Systems)
                    if (string.Equals(s.Group, name, StringComparison.CurrentCultureIgnoreCase)) s.Group = "";
                AppServices.Manifest.Data.Groups.Remove(group);
                AppServices.Manifest.Save();
                _nav = NavMode.All;
                NavAll.IsChecked = true;
                BuildGroups();
                ApplyFilter();
            };
            menu.Items.Add(rename);
            menu.Items.Add(remove);
            rb.ContextMenu = menu;
            _groupOfRb[rb] = group;
            AttachGroupDrag(rb, group);

            if (_nav == NavMode.Group && string.Equals(_navGroup, name, StringComparison.CurrentCultureIgnoreCase))
                rb.IsChecked = true;

            GroupPanel.Children.Add(rb);
        }

        var ungrouped = new RadioButton
        {
            Style = navStyle,
            GroupName = "nav",
            Tag = "·",
            Content = Localizer.Get("Editor.GroupNone")
        };
        ungrouped.Checked += (_, _) =>
        {
            _nav = NavMode.Ungrouped;
            _navGroup = null;
            ApplyFilter();
        };
        if (_nav == NavMode.Ungrouped) ungrouped.IsChecked = true;
        GroupPanel.Children.Add(ungrouped);
    }

    private void OnNewGroupClick(object sender, RoutedEventArgs e)
    {
        var dlg = new InputDialog(Localizer.Get("Nav.NewGroup"), Localizer.Get("Msg.GroupName"), "") { Owner = this };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
        if (AppServices.Manifest.Data.Groups.Any(g => string.Equals(g.Name, dlg.Value, StringComparison.CurrentCultureIgnoreCase)))
            return;
        AppServices.Manifest.Data.Groups.Add(new GroupDef
        {
            Name = dlg.Value,
            SortOrder = AppServices.Manifest.Data.Groups.Count
        });
        AppServices.Manifest.Save();
        BuildGroups();
    }

    // ==================== 同步 ====================

    private async void OnSyncClick(object sender, RoutedEventArgs e) => await SyncAsync(true);

    private async Task SyncAsync(bool manual)
    {
        if (_syncing) return;
        _syncing = true;
        SyncButton.IsEnabled = false;
        var originalContent = SyncButton.Content;
        SyncButton.Content = "同步中…";

        try
        {
            AppServices.RefreshGui();
            RefreshGuiText();

            var scan = await Task.Run(LandscapeReader.Scan).ConfigureAwait(true);

            if (scan.Entries.Count == 0)
            {
                var reason = scan.Warnings.Count > 0 ? string.Join("；", scan.Warnings.Take(2)) : "未找到 SAP Logon 配置文件";
                Log.Warn("同步未获得条目：" + reason);
                if (manual) ShowToast(Localizer.Get("Msg.SyncFailed") + "：" + reason, true);
                return;
            }

            AppServices.Manifest.Snapshot();
            var result = ListSyncService.Merge(AppServices.Manifest.Data.Systems, scan, AppServices.Settings);
            AppServices.Settings.LastSyncUtc = DateTime.UtcNow;

            bool changed = result.Added + result.Updated + result.Renamed + result.Stale + result.Revived > 0;
            if (changed) AppServices.Manifest.Save();

            foreach (var s in AppServices.Manifest.Data.Systems) HookSystem(s);
            BuildGroups();
            ApplyFilter();
            RefreshGuiText();

            // SAP GUI 启动会话时会回写配置，导致监听频繁触发；无变化时不刷日志
            if (changed) Log.Info("同步完成：" + result.Summary);
            if (manual) ShowToast(result.Summary);
            _ = ProbeAllAsync(true);
        }
        catch (Exception ex)
        {
            Log.Error("同步失败", ex);
            if (manual) ShowToast(Localizer.Get("Msg.SyncFailed") + "：" + ex.Message, true);
        }
        finally
        {
            _syncing = false;
            SyncButton.IsEnabled = true;
            SyncButton.Content = originalContent;
        }
    }

    /// <summary>
    /// 探测全部系统的连通状态。
    /// force=true 时忽略「已有探测在执行」的判断（同步后、启动时用）；
    /// 否则若已有探测在跑则直接返回，避免并发叠加与状态抖动。
    /// </summary>
    private async Task ProbeAllAsync(bool force = false)
    {
        if (!force && _probing) return;

        try { _probeCts?.Cancel(); } catch { }
        _probeCts = new CancellationTokenSource();
        var token = _probeCts.Token;
        _probing = true;
        _lastProbeAt = DateTime.UtcNow;
        try
        {
            var targets = AppServices.Manifest.Data.Systems.Where(s => !s.IsStale).ToList();
            await ConnectivityProbe.ProbeAllAsync(targets, token);
            Log.Debug($"连通状态已刷新：{targets.Count} 个连接（耗时 {(DateTime.UtcNow - _lastProbeAt).TotalMilliseconds:F0} ms）");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("连通性探测异常：" + ex.Message);
        }
        finally
        {
            _probing = false;
        }
    }

    private void RefreshGuiText()
    {
        GuiText.Text = AppServices.Gui.IsInstalled
            ? AppServices.Gui.Version
            : Localizer.Get("Status.GuiMissing");
        // 最左下角状态栏：悬停可看安装路径与配置来源
        GuiText.ToolTip = AppServices.Gui.IsInstalled
            ? AppServices.Gui.InstallDir + (string.IsNullOrWhiteSpace(AppServices.Gui.LandscapePath)
                ? "" : "\n配置：" + AppServices.Gui.LandscapePath)
            : Localizer.Get("Status.GuiMissing");

        SyncText.Text = Localizer.Get("Status.LastSync") + "：" +
                        (AppServices.Settings.LastSyncUtc?.ToLocalTime().ToString("MM-dd HH:mm")
                         ?? Localizer.Get("Status.NeverSynced"));
    }

    private void UpdateLockState()
    {
        LockText.Text = AppServices.Vault.IsUnlocked
            ? Localizer.Get("Status.Unlocked")
            : Localizer.Get("Status.Locked");
        LockText.Foreground = AppServices.Vault.IsUnlocked
            ? (Brush)FindResource("Brush.Success")
            : (Brush)FindResource("Brush.Warn");
    }

    private void LockVault()
    {
        AppServices.Vault.Lock();
        UpdateLockState();
    }

    private bool EnsureUnlocked()
    {
        if (AppServices.Vault.IsUnlocked) return true;

        // 以凭据库实际能否用空密码打开为准：未启用主密码保护时直接解锁
        if (AppServices.Vault.Unlock("", out _))
        {
            AppServices.Settings.MasterPasswordRequired = false;
            UpdateLockState();
            return true;
        }
        AppServices.Settings.MasterPasswordRequired = true;

        var dlg = new VaultDialog(VaultMode.Unlock) { Owner = this };
        var ok = dlg.ShowDialog() == true;
        UpdateLockState();
        if (ok) RefreshDefaultUsers();
        return ok;
    }

    // ==================== 登录 ====================

    private Credential? ResolveCredential(SapSystem system, out string client)
    {
        Credential? cred = null;
        if (AppServices.Vault.IsUnlocked)
        {
            cred = AppServices.Vault.GetAny(system.Uuid);
        }

        client = cred?.Client is { Length: > 0 } c ? c
            : !string.IsNullOrWhiteSpace(system.LastClient) ? system.LastClient
            : AppServices.Settings.DefaultClient;

        if (cred is not null) system.DefaultUser = cred.Display;
        return cred;
    }

    /// <summary>该连接默认使用的客户端（用于展示账号列表）。</summary>
    private string ResolveClientFor(SapSystem system)
    {
        if (AppServices.Vault.IsUnlocked)
        {
            var any = AppServices.Vault.GetAny(system.Uuid);
            if (any is not null && !string.IsNullOrWhiteSpace(any.Client)) return any.Client;
        }
        return !string.IsNullOrWhiteSpace(system.LastClient) ? system.LastClient : AppServices.Settings.DefaultClient;
    }

    /// <summary>刷新各行显示的默认账号名。</summary>
    private void RefreshDefaultUsers()
    {
        foreach (var s in AppServices.Manifest.Data.Systems)
            s.DefaultUser = AppServices.Vault.IsUnlocked ? (AppServices.Vault.GetAny(s.Uuid)?.Display ?? "") : "";
    }

    private async Task LoginAsync(SapSystem system, Credential? chosen = null, bool fromBatch = false, string? languageOverride = null)
    {
        // 只吞掉同一次手势被多个入口重复投递的情况（同一系统 150ms 内）；不排队、不延迟、不冷却：
        // 超过窗口的每次点击仍立即发起登录，用户有意连续多开不受影响。
        var key = string.IsNullOrEmpty(system.Uuid) ? system.DisplayName : system.Uuid;
        if (_loginEntryGuard.ShouldIgnore(key))
        {
            Log.Info($"忽略同手势重复登录入口：{system.Name}");
            return;
        }
        await LoginCoreAsync(system, chosen, fromBatch, languageOverride);
    }

    private async Task LoginCoreAsync(SapSystem system, Credential? chosen = null, bool fromBatch = false, string? languageOverride = null)
    {
        if (!fromBatch && system.IsProduction && AppServices.Settings.ConfirmProduction)
        {
            var ok = MessageBox.Show(string.Format(Localizer.Get("Msg.ProdConfirm"), system.DisplayName),
                Localizer.Get("App.Title"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.OK) return;
        }

        if (system.Probe == ProbeState.Offline && !fromBatch)
        {
            var ep = ConnectivityProbe.ResolveEndpoint(system);
            var go = MessageBox.Show($"{system.DisplayName} 的 {ep.host}:{ep.port} 当前不可达，仍要尝试登录？",
                Localizer.Get("App.Title"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (go != MessageBoxResult.OK) return;
        }

        var cred = chosen;
        var client = chosen?.Client ?? "";

        if (cred is null)
        {
            cred = ResolveCredential(system, out client);

            if (cred is null || string.IsNullOrEmpty(cred.Password))
            {
                if (!EnsureUnlocked()) return;
                var editor = new EntryEditorWindow(system, cred) { Owner = this };
                if (editor.ShowDialog() != true) return;
                cred = editor.ResultCredential;
                client = editor.ResultClient;
                RefreshDefaultUsers();
                ApplyFilter();
                AppServices.Manifest.Save();
            }
        }

        ShowToast(string.Format(Localizer.Get("Toast.LoggingIn"), system.DisplayName), false, 12);   // 登录中保持提示，出结果立即覆盖
        // 语言优先用右键二级菜单所选；未指定时仍用账号保存的语言（空则 ZH）
        var loginLang = string.IsNullOrWhiteSpace(languageOverride) ? (cred?.Language ?? "ZH") : languageOverride;
        var result = await AppServices.Launch.LaunchAsync(system, cred, AppServices.Settings, client,
            loginLang, cred?.LogonGroup, CancellationToken.None,
            siblings: AppServices.Manifest.Data.Systems);

        if (result.Outcome is LaunchOutcome.Success or LaunchOutcome.LaunchedWithoutProof)
        {
            system.LastLogin = DateTime.Now;
            system.LoginCount++;
            system.LastClient = client;
            AccountService.MarkLoggedInClient(system, client);
            // 全局「上次登录客户端」：记录本次系统 + 客户端 + 账号 + 语言
            LastLogonService.Record(system, cred, client, loginLang);
            system.IsNew = false;
            if (cred is not null) system.DefaultUser = cred.Display;
            AppServices.Manifest.Save();
            ApplyFilter();
            if (!fromBatch) ShowToast(system.DisplayName + " · " + result.Message);
            await RunBoundScriptsAsync(system);
        }
        else if (!fromBatch)
        {
            ShowToast(result.Message, result.Outcome == LaunchOutcome.Failed);
        }
    }

    private async Task RunBoundScriptsAsync(SapSystem system)
    {
        if (system.Scripts.Count == 0) return;
        foreach (var id in system.Scripts.ToList())
        {
            var def = AppServices.Scripts.Find(id);
            if (def is null) continue;
            var (ok, output) = await AppServices.Scripts.RunAsync(def);
            if (!ok)
            {
                Log.Warn($"脚本 {def.Name} 执行失败：{output}");
                ShowToast(Localizer.Get("Msg.ScriptFail") + "：" + def.Name, true);
                break;
            }
        }
    }

    private async void OnRowLogin(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SapSystem system)
        {
            SystemList.SelectedItem = system;
            await LoginAsync(system);
        }
    }

    private async void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 行内非复选框区域双击：直接按默认账号与语言设置进入系统
        var src = e.OriginalSource as DependencyObject;
        if (src is null || FindAncestor<CheckBox>(src) is not null) return;
        var row = FindAncestor<ListBoxItem>(src);
        var system = row?.DataContext as SapSystem ?? SystemList.SelectedItem as SapSystem;
        if (system is not null)
        {
            CancelPress();
            SystemList.SelectedItem = system;
            await LoginAsync(system);
        }
    }

    private async void OnLoginSelected(object sender, RoutedEventArgs e)
    {
        var items = AppServices.Manifest.Data.Systems.Where(s => s.IsSelected).ToList();
        foreach (var s in items) s.IsSelected = false;
        foreach (var s in items) await LoginAsync(s, null, true);
    }

    private void OnClearSelection(object sender, RoutedEventArgs e)
    {
        foreach (var s in AppServices.Manifest.Data.Systems) s.IsSelected = false;
        UpdateSelectionUi();
    }

    private void UpdateSelectionUi()
    {
        int count = AppServices.Manifest.Data.Systems.Count(s => s.IsSelected);
        // 精简模式不显示批量操作条
        var showBatch = count > 0 && AppServices.Settings.UiMode != "Compact";
        BatchBar.Visibility = showBatch ? Visibility.Visible : Visibility.Collapsed;
        BatchText.Text = string.Format(Localizer.Get("Status.Selected"), count);
        LoginSelectedButton.Content = Localizer.Get("Ctx.Login") + " (" + count + ")";
        SelectionText.Text = count > 0 ? string.Format(Localizer.Get("Status.Selected"), count) : "";
        BatchButton.IsEnabled = count > 0;
    }

    private void HookSystem(SapSystem system)
    {
        if (_handlers.ContainsKey(system)) return;
        PropertyChangedEventHandler handler = (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(SapSystem.IsSelected):
                    UpdateSelectionUi();
                    break;
                case nameof(SapSystem.Favorite):
                    ApplyFilter();
                    break;
            }
        };
        system.PropertyChanged += handler;
        _handlers[system] = handler;
    }

    // ==================== 批量登录 ====================

    private void OnBatchClick(object sender, RoutedEventArgs e)
        => OpenBatchFor(AppServices.Manifest.Data.Systems.Where(s => s.IsSelected).ToList());

    /// <summary>右键菜单「批量登录」：对勾选集合（未勾选则当前行）打开批量登录窗口，精简/完整模式均可用。</summary>
    private void OnCtxBatch(object sender, RoutedEventArgs e)
        => OpenBatchFor(Targets());

    private void OpenBatchFor(List<SapSystem> selected)
    {
        if (selected.Count == 0)
        {
            ShowToast(Localizer.Get("Batch.None"));
            return;
        }
        if (!EnsureUnlocked()) return;   // 批量登录依赖凭据库密码，先确保已解锁

        var prod = selected.Where(s => s.IsProduction).Select(s => s.DisplayName).ToList();
        if (prod.Count > 0 && AppServices.Settings.ConfirmProduction)
        {
            var ok = MessageBox.Show(string.Format(Localizer.Get("Batch.ProdConfirm"), string.Join("、", prod)),
                Localizer.Get("App.Title"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.OK) return;
        }

        var window = new BatchWindow(selected) { Owner = this };
        window.ShowDialog();
        ApplyFilter();
    }

    // ==================== 右键菜单 ====================

    private void OnListRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src) return;
        if (ItemsControl.ContainerFromElement(SystemList, src) is not ListBoxItem item) return;

        item.IsSelected = true;

        // 右键未勾选的行：只选中它，避免把已有勾选项一起纳入右键操作
        if (item.DataContext is SapSystem system && !system.IsSelected)
        {
            foreach (var s in AppServices.Manifest.Data.Systems) s.IsSelected = false;
            system.IsSelected = true;
        }
    }

    /// <summary>右键/批量操作的目标集合：优先所有勾选项，否则当前选中行。</summary>
    private List<SapSystem> Targets()
    {
        var checkedItems = AppServices.Manifest.Data.Systems.Where(s => s.IsSelected).ToList();
        if (checkedItems.Count > 0) return checkedItems;
        return Current is { } current ? new List<SapSystem> { current } : new List<SapSystem>();
    }

    private readonly List<MenuItem> _accountMenuItems = new();

    private void OnContextMenuOpened(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        int count = targets.Count;
        var suffix = count > 1 ? $"  （{count}）" : "";

        MenuLogin.Header = Localizer.Get("Ctx.Login") + suffix;
        MenuBatch.Header = Localizer.Get("Btn.Batch") + suffix;
        MenuFav.Header = Localizer.Get("Ctx.Favorite") + suffix;
        MenuGroup.Header = Localizer.Get("Ctx.MoveGroup") + suffix;
        MenuClearNew.Header = Localizer.Get("Ctx.ClearNew") + suffix;
        MenuDelete.Header = Localizer.Get("Ctx.Delete") + suffix;

        bool single = count <= 1;
        MenuCred.IsEnabled = single;
        MenuEdit.IsEnabled = single;
        MenuCopy.IsEnabled = single;
        MenuSap.IsEnabled = single;
        MenuScripts.IsEnabled = single;

        BuildAccountMenuItems(Current);
    }

    /// <summary>默认登录项当前指向的凭据，供其预览鼠标登录与语言子菜单读取。</summary>
    private Credential? _menuDefaultAccount;
    private bool _defaultMenuHooked;

    /// <summary>
    /// 在「登录」项后插入账号菜单。每个凭据平铺为一项，显示「客户端 · 账号（姓名）」（不含语言）；
    /// 鼠标悬停展开二级菜单选择登录语言（ZH / EN），选后用该条完整凭据 + 所选语言登录；
    /// 直接点账号项主体（非右侧箭头区）则按该账号配置的语言登录。
    /// </summary>
    private void BuildAccountMenuItems(SapSystem? system)
    {
        var menu = SystemList.ContextMenu;
        if (menu is null) return;

        foreach (var item in _accountMenuItems) menu.Items.Remove(item);
        _accountMenuItems.Clear();
        MenuLogin.Items.Clear();

        if (system is null || !AppServices.Vault.IsUnlocked)
        {
            MenuLogin.Header = Localizer.Get("Ctx.Login");
            _menuDefaultAccount = null;
            return;
        }

        var groups = AccountService.GroupByClient(AppServices.Vault.Items, system.Uuid);
        var all = groups.SelectMany(g => g.Accounts).ToList();
        if (all.Count == 0)
        {
            MenuLogin.Header = Localizer.Get("Ctx.Login");
            _menuDefaultAccount = null;
            return;
        }

        // 默认登录项（带 Enter）取「最近使用客户端的默认账号」，双击/Enter 行为不变：
        // 仍按该账号保存的语言登录，只是文字不再显示语言；同样支持悬停选语言。
        var def = AppServices.Vault.GetAny(system.Uuid) ?? all[0];
        MenuLogin.Header = AccountService.FormatEntryLineNoLang(def);
        _menuDefaultAccount = def;

        // 账号菜单交互（语言二级菜单 / 点文字登录 / 去重）统一由共享构建器提供，
        // 快速搜索窗口右键菜单复用同一实现，避免两处逻辑漂移。
        void CloseMenu() { if (SystemList.ContextMenu is { } cm) cm.IsOpen = false; }
        AccountLoginMenu.LoginHandler login = (s, a, lang) => LoginAsync(s, a, languageOverride: lang);

        AccountLoginMenu.AttachLanguageMenu(MenuLogin, () => Current, () => _menuDefaultAccount,
            login, CloseMenu, ref _defaultMenuHooked);

        var insertAt = menu.Items.IndexOf(MenuLogin) + 1;
        foreach (var item in AccountLoginMenu.BuildAdditionalAccountItems(
                     AppServices.Vault.Items, system.Uuid, def, () => Current, login, CloseMenu))
        {
            menu.Items.Insert(insertAt++, item);
            _accountMenuItems.Add(item);
        }
    }

    private SapSystem? Current => SystemList.SelectedItem as SapSystem;

    private async void OnCtxLogin(object sender, RoutedEventArgs e)
    {
        if (Current is { } s) await LoginAsync(s);
    }

    private void OnCtxCredential(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) { ShowToast(Localizer.Get("Msg.SelectSystem")); return; }
        if (!EnsureUnlocked()) return;
        var cred = AppServices.Vault.GetAny(s.Uuid);
        var dlg = new EntryEditorWindow(s, cred, credentialOnly: true) { Owner = this };
        if (dlg.ShowDialog() == true) AppServices.Manifest.Save();
        RefreshDefaultUsers();
        ApplyFilter();
    }

    private void OnCtxEdit(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) { ShowToast(Localizer.Get("Msg.SelectSystem")); return; }
        Credential? cred = AppServices.Vault.IsUnlocked ? AppServices.Vault.GetAny(s.Uuid) : null;
        var dlg = new EntryEditorWindow(s, cred) { Owner = this };
        if (dlg.ShowDialog() == true) AppServices.Manifest.Save();
        ApplyFilter();
    }

    private void OnCtxCopyInfo(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) return;
        var user = AppServices.Vault.IsUnlocked ? AppServices.Vault.GetAny(s.Uuid)?.User : null;
        try
        {
            Clipboard.SetText(ExportImportService.BuildShareText(s, user));
            ShowToast(Localizer.Get("Msg.Copied"));
        }
        catch (Exception ex)
        {
            Log.Warn("复制失败：" + ex.Message);
        }
    }

    private void OnCtxExportSap(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "SAP 快捷方式 (*.sap)|*.sap",
            FileName = $"{s.Name} {s.LastClient}.sap".Replace("  ", " ")
        };
        if (dlg.ShowDialog() != true) return;

        var cred = AppServices.Vault.IsUnlocked ? AppServices.Vault.GetAny(s.Uuid) : null;
        var safeCred = cred is null ? null : new Credential
        {
            User = cred.User,
            Client = cred.Client,
            Language = cred.Language,
            Tcode = cred.Tcode,
            LogonGroup = cred.LogonGroup,
            Password = "" // 分享文件不含密码
        };
        var content = ShortcutFileBuilder.BuildContent(s, safeCred, AppServices.Settings,
            cred?.Client ?? AppServices.Settings.DefaultClient, cred?.Language ?? "ZH");
        System.IO.File.WriteAllBytes(dlg.FileName, Interop.NativeMethods.ToAnsi(content));
        ShowToast(Localizer.Get("Msg.ExportDone") + "：" + dlg.FileName);
    }

    private void OnCtxScripts(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) return;
        var dlg = new ScriptsWindow(s) { Owner = this };
        dlg.ShowDialog();
    }

    private void OnCtxFavorite(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        if (targets.Count == 0) return;

        // 批量时统一成同一种状态：只要有未收藏的就全部置为收藏
        var makeFavorite = targets.Any(s => !s.Favorite);
        BatchOps.SetFavorite(targets, makeFavorite);

        AppServices.Manifest.Save();
        ApplyFilter();
    }

    private void OnToggleFavorite(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SapSystem s) return;
        s.Favorite = !s.Favorite;
        AppServices.Manifest.Save();
        ApplyFilter();
    }

    private void OnCtxMoveGroup(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        if (targets.Count == 0)
        {
            ShowToast(Localizer.Get("Msg.SelectSystem"));
            return;
        }

        var dlg = new GroupPickerDialog(
            AppServices.Manifest.Data.Groups.Select(g => g.Name).ToList(), targets[0].Group)
        {
            Owner = this
        };
        if (dlg.ShowDialog() != true) return;

        var moved = BatchOps.MoveToGroup(targets, dlg.SelectedGroup, AppServices.Manifest.Data.Groups);
        AppServices.Manifest.Save();
        ApplyFilter();

        var groupName = dlg.SelectedGroup ?? Localizer.Get("Editor.GroupNone");
        ShowToast(string.Format(Localizer.Get("Toast.MovedToGroup"), moved, groupName));
    }

    private void OnCtxClearNew(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        if (targets.Count == 0) return;
        BatchOps.ClearNew(targets);
        AppServices.Manifest.Save();
        ApplyFilter();
    }

    private void OnCtxDelete(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        if (targets.Count == 0) return;

        var message = targets.Count == 1
            ? Localizer.Get("Msg.ConfirmDelete")
            : $"确认删除选中的 {targets.Count} 个连接？凭据将同时删除，不可撤销。";

        if (MessageBox.Show(message, Localizer.Get("App.Title"),
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        foreach (var s in targets)
        {
            if (_handlers.TryGetValue(s, out var handler)) s.PropertyChanged -= handler;
            _handlers.Remove(s);
            if (AppServices.Vault.IsUnlocked) AppServices.Vault.Remove(s.Uuid);
        }

        BatchOps.Delete(AppServices.Manifest.Data.Systems, targets);
        AppServices.Manifest.Save();
        ApplyFilter();
        ShowToast(string.Format(Localizer.Get("Toast.DeletedConnections"), targets.Count));
    }

    // ==================== 新增 ====================

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureUnlocked()) return;
        var dlg = new EntryEditorWindow(null, null) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        AddSystemFromEditor(dlg);
    }

    /// <summary>粘贴新建：解析剪贴板中的连接信息，打开编辑器确认后新增。</summary>
    private void OnPasteNewClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureUnlocked()) return;

        string? text = null;
        try { text = Clipboard.GetText(); } catch { /* 剪贴板被占用时按空处理 */ }

        var parsed = ConnectionPasteParser.TryParse(text);
        if (parsed is null)
        {
            MessageBox.Show(Localizer.Get("Msg.PasteInvalid"), Localizer.Get("App.Title"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 当前视图是某个项目分组时，草稿默认落入该分组（保存后直接显示在当前视图）
        if (_nav == NavMode.Group && !string.IsNullOrWhiteSpace(_navGroup))
            parsed.System.Group = _navGroup;

        var dlg = new EntryEditorWindow(parsed.System, null) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        AddSystemFromEditor(dlg);
    }

    /// <summary>编辑器确认后把草稿系统落入清单（新增 / 粘贴新建共用出口）。</summary>
    private void AddSystemFromEditor(EntryEditorWindow dlg)
    {
        AppServices.Manifest.Data.Systems.Add(dlg.ResultSystem);
        AppServices.Manifest.Save();
        HookSystem(dlg.ResultSystem);
        BuildGroups();
        RefreshDefaultUsers();
        ApplyFilter();
        ShowToast(string.Format(Localizer.Get("Toast.AddedConnection"), dlg.ResultSystem.DisplayName));
    }

    // ==================== 设置 / 关于 / 快速搜索 ====================

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(this) { Owner = this };
        dlg.ShowDialog();
        ReloadFromManifest();
        ThemeManager.Apply(AppServices.Settings.Theme);
        Localizer.Apply(AppServices.Settings.Language);
        WindowTheme.Refresh(this);
    }

    /// <summary>清单被外部替换（回滚/导入）后整体重建，避免持有失效引用。</summary>
    public void ReloadFromManifest()
    {
        foreach (var pair in _handlers) pair.Key.PropertyChanged -= pair.Value;
        _handlers.Clear();

        foreach (var s in AppServices.Manifest.Data.Systems) HookSystem(s);

        _nav = NavMode.All;
        NavAll.IsChecked = true;
        BuildGroups();
        ApplyFilter();
        RefreshDefaultUsers();
        RefreshGuiText();
        UpdateLockState();
        UpdateSelectionUi();
        _ = ProbeAllAsync(true);
    }

    private void OnAboutClick(object sender, RoutedEventArgs e)
    {
        new AboutWindow { Owner = this }.ShowDialog();
    }

    public void ShowQuickSearch()
    {
        // WM_HOTKEY 钩子与命名管道命令都在窗口过程内同步派发；
        // 排队到下一轮 Dispatcher，避免在消息处理中进入嵌套 ShowDialog。
        Dispatcher.BeginInvoke(new Action(ShowQuickSearchCore), DispatcherPriority.Normal);
    }

    private void ShowQuickSearchCore()
    {
        // 热键连发 / 托盘重复点击时只激活已有窗口，不叠加第二个模态循环
        var existing = _quickSearch;
        if (existing is not null)
        {
            try
            {
                if (existing.IsLoaded)
                {
                    existing.Activate();
                    return;
                }
            }
            catch { /* 窗口已释放，按未打开处理 */ }
            _quickSearch = null;
        }

        if (!AppServices.Vault.IsUnlocked && VaultExists())
        {
            RestoreFromTray();
            if (!EnsureUnlocked()) return;
        }

        var systems = AppServices.Manifest.Data.Systems.Where(s => !s.IsStale).ToList();
        // 第三参数为语言覆盖：默认 Enter/双击为 null（按账号配置语言），右击菜单选定语言时传入 ZH/EN
        var win = new QuickSearchWindow(systems, async (s, chosen, lang) =>
            await LoginAsync(s, chosen, languageOverride: lang));
        _quickSearch = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_quickSearch, win)) _quickSearch = null;
        };
        try
        {
            win.ShowDialog();
        }
        catch (InvalidOperationException ex)
        {
            // 窗口生命周期冲突时不再让异常冒泡到全局弹框
            Log.Warn("快速搜索窗口显示失败：" + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_quickSearch, win)) _quickSearch = null;
        }
    }

    private static bool VaultExists() => AppServices.Vault.Exists;

    // ==================== 键盘 / 提示 ====================

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await SyncAsync(true);
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }

        if (e.Key == Key.Escape && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Clear();
            return;
        }

        if (e.Key == Key.Enter && SearchBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            var first = _visible.FirstOrDefault();
            if (first is not null) await LoginAsync(first);
        }
    }

    private void ShowToast(string message, bool warning = false, double seconds = 3.4)
    {
        ToastText.Text = message;
        Toast.MaxWidth = Math.Max(200, SystemList.ActualWidth - 28);
        ToastText.Foreground = (Brush)FindResource(warning ? "Brush.Danger" : "Brush.Text");
        Toast.Visibility = Visibility.Visible;
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
            fade.Completed += (_, _) => Toast.Visibility = Visibility.Collapsed;
            Toast.BeginAnimation(OpacityProperty, fade);
        };
        _toastTimer.Start();
    }
}
