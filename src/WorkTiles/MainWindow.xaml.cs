using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using WorkTiles.Controls;
using WorkTiles.Models;
using WorkTiles.Services;
using WorkTiles.Shared;
using WorkTiles.ViewModels;
using Windows.Graphics;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace WorkTiles;

public sealed partial class MainWindow : Window
{
    // 网格大小只取整数：旧配置里的小数值（例如拖动过旧版滑块留下的 48.37）在这里统一收敛。
    private double GridSize => Math.Clamp(Math.Round(_settings.GridSize), LayoutMetrics.MinimumGridSize, LayoutMetrics.MaximumGridSize);
    private static readonly Brush FullScreenHintBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 220, 38, 38));
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _fullScreenLabelTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly DispatcherTimer _weatherTimer = new() { Interval = TimeSpan.FromMinutes(10) };
        private readonly NoiseMonitorService _noiseMonitor = new();
        private long _pendingNoiseBits;
        private int _noiseAlertQueued;
        private long _pendingLevelBits;
        private int _levelQueued;
    private readonly XiaomiWeatherService _weatherService = new();
    private readonly WeatherCityCatalog _weatherCityCatalog = new();
    private readonly ReleaseUpdateService _updateService = new();
    private readonly AppDataStore _dataStore = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private Storyboard? _arrangeTilesAnimation;
    private readonly DispatcherTimer _autoBackupTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    private readonly AutofillService _autofill;
    private readonly AutofillPopup _autofillPopup = new();
    private BoardSettingsState _settings = new();
    private readonly bool _startFullScreen;
    private readonly string _initialView;
    private readonly string? _launchProject;
    private AppWindow? _appWindow;
    private SingleInstanceService? _instanceGate;
    private bool _isEditing;
    private bool _isFullScreen;
    private bool _isLoaded;
    private bool _refreshingDevices;
    private bool _checkingForUpdates;
    private bool _showFullScreenExitHint;
    private readonly NoiseAlertGate _noiseAlertGate = new();
    private readonly NoiseAlertPlayer _noiseAlertPlayer = new();
    private readonly System.Diagnostics.Stopwatch _noiseAlertClock = System.Diagnostics.Stopwatch.StartNew();
    private WeatherSnapshot? _lastWeather;
    private int _activeTileInteractions;
    private double _renderedGridWidth;
    private double _renderedGridHeight;
    // 绘制窗口（视口可见的内容坐标矩形）也是缓存键的一部分：视口变大、缩放或平移后必须重绘，
    // 否则初始窗口之外的区域会一直没有网格。
    private string _renderedGridWindow = string.Empty;
    private string _renderedGridAppearance = string.Empty;
    private bool IsGridSnappingEnabled = true;
    private bool _dialogOpen;
    private double _autofillScrollX;
    private double _autofillScrollY;
    private uint? _globalGesturePointerId;
    private Point _globalGestureStart;

    public MainViewModel ViewModel { get; } = new();

    private bool _allowClose;
    private bool _silentStart;
    private bool _updateCheckStarted;
    private bool _layoutProbe;
    private TrayIcon? _tray;

    /// <summary>布局持久化测试：允许正常关闭，并跳过会触碰真实系统状态的启动副作用。</summary>
    public void EnableLayoutProbe()
    {
        _layoutProbe = true;
        _allowClose = true;
    }

    public MainWindow(bool startFullScreen = true, string initialView = "display", string? projectArgument = null, bool silentStart = false)
    {
        _startFullScreen = startFullScreen;
        _silentStart = silentStart;
        _initialView = initialView;
        _launchProject = string.IsNullOrWhiteSpace(projectArgument) ? null : projectArgument.Trim();
        InitializeComponent();
        // 补全设置跟随当前设置对象，切换项目或回滚时无需重新创建服务。
        _autofill = new AutofillService(() => _settings.Autofill);
        _autofillPopup.AttachTo(RootShell);
        // 滚动位置变化时让候选浮层跟随输入位置：缩放和内容尺寸变化也会触发 ViewChanged，
        // 这些无关更新不应该关掉正在使用的浮层，否则输入过程中候选会莫名消失。
        BoardScroller.ViewChanged += (_, _) =>
        {
            double x = BoardScroller.HorizontalOffset;
            double y = BoardScroller.VerticalOffset;
            if (Math.Abs(x - _autofillScrollX) < 0.5 && Math.Abs(y - _autofillScrollY) < 0.5) return;
            _autofillScrollX = x;
            _autofillScrollY = y;
            _autofillPopup.Reposition();
        };
        // 候选浮层的键盘操作放在窗口根面板：Tab 与上下键在输入框内部会被焦点导航或光标移动抢先处理。
        // 只挂 PreviewKeyDown：同时挂 KeyDown 会让一次按键被处理两遍，
        // 上下键会先加一又立刻减一，表现成完全切不动的样子。
        RootShell.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(RootShell_PreviewKeyDown), true);
        // 仅时钟模式的整屏笔迹写进当前项目，改动后按常规节奏安排保存。
        ClockInkLayer.StrokesChanged += ScheduleSave;
        LoadPersistentState();
        InitializeProjectCommands();
        InitializeFloatingIslands();
        InitializeExtendedSettings();
        InitializeBoardNavigation();

        RootShell.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootShell_GlobalPointerPressed), true);
        RootShell.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(RootShell_GlobalPointerMoved), true);
        RootShell.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(RootShell_GlobalPointerReleased), true);
        RootShell.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(RootShell_GlobalPointerReleased), true);
        RootShell.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(RootShell_GlobalPointerReleased), true);

        RootShell.RequestedTheme = _settings.Theme switch { "Light" => ElementTheme.Light, "Default" => ElementTheme.Default, _ => ElementTheme.Dark };
        ApplyPalette();
        RootShell.ActualThemeChanged += (_, _) => ApplyActualTheme();
        ApplyActualTheme();
        AppVersionText.Text = typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
            ?? typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "未知版本";
        RefreshMicrophoneDevices();
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new PersistentMicaBackdrop();
        InitializeAppWindow();
        SetTitleBar(TopBarHost);
        InitializeTitleBarRegions();
        InitializeDesktopTiles();
        InitializeTimersAndServices();
        InitializePresentationBehavior();
        InitializeCloudSync();
        InitializeCloudEditLock();

        RootShell.Loaded += (_, _) =>
        {
            _isLoaded = true;
            ApplyActualTheme();
            ApplyExtendedSettings();
            if (_launchProject is null) ShowInitialView();
            else _ = ApplyLaunchStateAsync();
            if (_initialView != "verification" && !_layoutProbe)
            {
                StartNoiseMonitoring();
                ScheduleSave();
                _ = RefreshWeatherAsync();
                CleanupStaleUpdateDirectories();
                CleanupStaleMediaCopies();
                ShowRecentUpdateFailure();
                StartAutomaticUpdateCheck();
                // 自动备份按到期检查推进；定时器只负责触发，是否执行由上次备份时间决定。
                _autoBackupTimer.Start();
                RunAutoBackupIfDue();
                StartupRegistration.Apply(_settings.LaunchAtStartup, _settings.SilentStartup);
                InstallTrayIcon();
            }
            if (_silentStart) AppWindow.Hide();
            else RootShell.Focus(FocusState.Programmatic);
            if (_startFullScreen && !_silentStart)
            {
                DispatcherQueue.TryEnqueue(() => SetFullScreen(true));
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => HoverTransition.ApplyTo(RootShell));
        };
        // 静默启动时窗口先隐藏，等用户真正打开主界面后再补一次自动更新检查。
        Activated += (_, _) => DispatcherQueue.TryEnqueue(StartAutomaticUpdateCheck);
        Closed += (_, _) =>
        {
            // 先掐掉排队中的作业板缩放回调：窗口已销毁，再碰视口会崩在 CoreMessaging。
            _boardClosed = true;
            _isLoaded = false;
            _clockTimer.Stop();
            _weatherTimer.Stop();
            _presentationTimer.Stop();
            _toolbarAnimation?.Stop();
            _autoBackupTimer.Stop();
            SaveStateNow();
            _noiseMonitor.Dispose();
            _noiseAlertPlayer.Dispose();
            _tray?.Dispose();
            UninstallShowDesktopMonitor();
        };
    }

    private void InitializeTimersAndServices()
    {
        UpdateClock();
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        _fullScreenLabelTimer.Tick += (_, _) =>
        {
            _fullScreenLabelTimer.Stop();
            HideFullScreenExitHint();
        };
        _weatherTimer.Tick += async (_, _) => await RefreshWeatherAsync();
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            ReloadIdleTileContent();
            if (_settings.AutoSaveEnabled) SaveStateNow();
        };
        _autoBackupTimer.Tick += (_, _) => RunAutoBackupIfDue();

        // 采集块大约 50 毫秒来一次。界面忙的时候只保留最新电平，避免把提示判断排成一长队。
        _noiseMonitor.FastLevelAvailable += (_, level) =>
        {
            Interlocked.Exchange(ref _pendingNoiseBits, BitConverter.DoubleToInt64Bits(level));
            if (Interlocked.Exchange(ref _noiseAlertQueued, 1) == 1) return;
            if (!DispatcherQueue.TryEnqueue(PublishNoiseAlert))
                Interlocked.Exchange(ref _noiseAlertQueued, 0);
        };
        _noiseMonitor.LevelAvailable += (_, level) =>
        {
            Interlocked.Exchange(ref _pendingLevelBits, BitConverter.DoubleToInt64Bits(level));
            if (Interlocked.Exchange(ref _levelQueued, 1) == 1) return;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref _levelQueued, 0);
                UpdateNoiseDisplay(BitConverter.Int64BitsToDouble(Interlocked.Read(ref _pendingLevelBits)));
            })) Interlocked.Exchange(ref _levelQueued, 0);
        };
        _noiseMonitor.CaptureFailed += (_, message) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isLoaded || _noiseSuspended || ShouldSuspendNoise) return;
            // 异常状态整段替换：数字框收起，状态文本承担全部提示，组件恢复紧贴内容。
            NoiseText.Visibility = Visibility.Collapsed;
            NoiseStatusText.Text = "麦克风不可用";
            MicrophoneStatusInfoBar.Severity = InfoBarSeverity.Error;
            MicrophoneStatusInfoBar.Message = $"麦克风启动失败：{message}";
        });
    }

    /// <summary>顶栏只有标准标题按钮那么高，系统按钮保持加高会探出菜单栏。</summary>
    private void UseStandardTitleBarHeight()
    {
        if (_appWindow is null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        _appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
    }

    private void InitializeAppWindow()
    {
        nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        AppIcon.Apply(_appWindow);
        if (_appWindow is { } appWindow)
        {
            UseStandardTitleBarHeight();
            Microsoft.UI.Windowing.DisplayArea area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
            int width = Math.Min(1440, Math.Max(1024, area.WorkArea.Width));
            int height = Math.Min(900, Math.Max(640, area.WorkArea.Height));
            appWindow.Resize(new SizeInt32(width, height));
        }
        if (_appWindow is not null)
            _appWindow.Closing += (_, args) =>
            {
                if (_allowClose || _initialView == "verification") return;
                args.Cancel = true;
                _appWindow.Hide();
            };
        InstallShowDesktopMonitor();
    }

    /// <summary>接管窗口启动闸门：再次启动选择打开主界面时唤醒本窗口，带参数时按参数行动。</summary>
    public void AttachSingleInstanceGate(SingleInstanceService gate)
    {
        _instanceGate = gate;
        gate.SecondLaunchRequested += request => DispatcherQueue.TryEnqueue(async () =>
        {
            try { await HandleSecondLaunchAsync(request); }
            catch (Exception ex) { App.WriteCrashLog(ex); }
        });
        gate.QuitRequested += () => DispatcherQueue.TryEnqueue(() => { _allowClose = true; Close(); });
        Closed += (_, _) => gate.Dispose();
    }

    /// <summary>
    /// 再次启动的唤醒动作：打开主界面，或打开并全屏；“不执行任何操作”根本不发信号。
    /// 转发参数存在时按参数行动：切换全屏/窗口、打开指定项目，再应用 --view。
    /// </summary>
    private async Task HandleSecondLaunchAsync(SecondLaunchRequest request)
    {
        if (request.Arguments is not { } arguments)
        {
            if (request.Action == SingleInstanceService.NoneAction) return;
            AppWindow.Show();
            SingleInstanceService.BringToForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (request.Action == SingleInstanceService.FullScreenAction) SetFullScreen(true);
            return;
        }
        AppWindow.Show();
        SingleInstanceService.BringToForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (arguments.Windowed is true) SetFullScreen(false);
        else if (arguments.Windowed is false) SetFullScreen(true);
        if (arguments.Project is not null) await ApplyLaunchProjectAsync(arguments.Project);
        if (arguments.HasViewOverride) ApplyViewArgument(arguments.View);
    }

    private void UpdateClock()
    {
        DateTime now = DateTime.Now;
        string dateText = $"{now:yyyy年M月d日} 星期{GetChineseWeekday(now.DayOfWeek)}";
        MainTimeText.Text = ClockFormat.MainText(now, _settings.ClockShowSeconds, _settings.ClockSecondStyle);
        SecondsText.Text = now.ToString("ss");
        ApplyClockDigitMode();
        ClockDateText.Text = dateText;
        // 考试模式挂在同一条一秒时钟上：到点切换、倒计时与全屏覆盖层的刷新都不再单独定时。
        UpdateExamDisplay();


    }

    private static string GetChineseWeekday(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "一", DayOfWeek.Tuesday => "二", DayOfWeek.Wednesday => "三",
        DayOfWeek.Thursday => "四", DayOfWeek.Friday => "五", DayOfWeek.Saturday => "六", _ => "日"
    };

    private void ShowInitialView() => ApplyViewArgument(_initialView);

    /// <summary>应用 --view 参数：settings 直接进设置页（过验证入口），editor/ink 进编辑模式。</summary>
    private void ApplyViewArgument(string view)
    {
        if (view == LaunchArgs.ViewSettings)
        {
            // 启动参数直接进设置页同样要过验证入口。
            _ = TryShowSettingsAsync();
            return;
        }
        ShowBoard();
        if (view is LaunchArgs.ViewEditor or LaunchArgs.ViewInk) EnterEditing();
        if (view == LaunchArgs.ViewInk) GlobalPenButton.IsChecked = true;
    }

    /// <summary>启动参数带 --project 时先打开项目再应用视图，保证编辑模式落在目标项目上。</summary>
    private async Task ApplyLaunchStateAsync()
    {
        if (_launchProject is not null) await ApplyLaunchProjectAsync(_launchProject);
        ShowInitialView();
    }

    /// <summary>
    /// 启动参数 --project：按名称（精确，其次前缀）打开已有项目；给出的是存在的 .wth 路径时先导入再打开。
    /// </summary>
    private async Task ApplyLaunchProjectAsync(string reference)
    {
        await RunProjectAction(async () =>
        {
            ProjectDocument? target = FindProjectByReference(reference);
            if (target is null && File.Exists(reference))
            {
                string path = System.IO.Path.GetFullPath(reference);
                string extension = System.IO.Path.GetExtension(path);
                if (!extension.Equals(".wth", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".pch", StringComparison.OrdinalIgnoreCase))
                {
                    await ShowMessageAsync("无法打开项目", "仅支持打开 .wth 或 .pch 作业文件。", "知道了");
                    return;
                }
                target = _library.Projects.FirstOrDefault(p => string.Equals(p.LinkedFile, path, StringComparison.OrdinalIgnoreCase));
                if (target is null)
                {
                    target = new WthPackageService(_projectStore).Import(path);
                    _library.Projects.Add(target);
                }
            }
            if (target is null)
            {
                await ShowMessageAsync("未找到项目", $"没有找到与“{reference}”匹配的项目或 .wth 文件。", "知道了");
                return;
            }
            if (CurrentProject?.Id == target.Id) return;
            if (_isEditing) FinishEditing();
            PersistProjects();
            await ActivateProjectAsync(target);
        });
    }

    private ProjectDocument? FindProjectByReference(string reference) =>
        _library.Projects.FirstOrDefault(p => string.Equals(p.Name, reference, StringComparison.Ordinal))
        ?? _library.Projects.FirstOrDefault(p => string.Equals(p.Name, reference, StringComparison.OrdinalIgnoreCase))
        ?? _library.Projects.FirstOrDefault(p => p.Name.StartsWith(reference, StringComparison.OrdinalIgnoreCase));

    private void ShowBoard()
    {
        RecordToolbarActivity(false);
        UpdateEditButtonPosition();
        DisplayRoot.Visibility = Visibility.Visible;
        SettingsRoot.Visibility = Visibility.Collapsed;
        CloudControlRoot.Visibility = Visibility.Collapsed;
        // 设置页里调整过网格大小或吸附后，回到看板时一次性应用磁贴位置与网格。
        ApplyPendingBoardLayout();
        ScheduleScreenReport();
        UpdateProjectCommands();
        BackToBoardButton.Visibility = Visibility.Collapsed;
        EditBoardButton.Visibility = Visibility.Visible;
        SettingsButton.Visibility = Visibility.Visible;
        // 连接集控后控制窗显示“班级”入口，查看班务、同步状态与全部作业。
        UpdateCloudToolbarButton();
        // 回到作业板时缩放岛重新出现，并重新贴合控制窗。
        RefreshIslands();
        // 考试进行中从设置页返回看板时恢复全屏考试画面。
        UpdateExamDisplay();
    }

    private void ShowSettings()
    {
        _previewScenes.Remove("Shared");
        _previewScenes.Remove("Board");
        HideAutofillPopups();
        RecordToolbarActivity(false);
        DisplayRoot.Visibility = Visibility.Collapsed;
        SettingsRoot.Visibility = Visibility.Visible;
        CloudControlRoot.Visibility = Visibility.Collapsed;
        // 考试画面只在看板上显示，打开设置后立即收起，避免元素透在设置页后面。
        UpdateExamDisplay();
        if (SettingsRoot.SelectedItem is null)
        {
            SettingsRoot.SelectedItem = GeneralNavItem;
        }
        ProjectCommands.Visibility = Visibility.Collapsed;
        EmptyProjectPanel.Visibility = Visibility.Collapsed;
        BackToBoardButton.Visibility = Visibility.Visible;
        EditBoardButton.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Collapsed;
        CloudControlButton.Visibility = Visibility.Collapsed;
        UpdateEditingToolbarVisibility();
        // 设置页里没有作业板，缩放岛随作业板一起收起。
        RefreshIslands();
        UpdatePreviewHosting();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => UpdatePreviewHosting());
    }

    private void EditBoardButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isEditing) FinishEditing(); else EnterEditing();
    }

    private void EnterEditing()
    {
        if (_isEditing || CurrentProject is null) return;
        // 连了集控时先申请编辑占用：网页上有老师在改这个项目时不进入编辑，也就不必再问解锁密码。
        if (NeedsCloudEditLock()) { RequestCloudLockThenEnter(); return; }
        // 锁定生效且要求编辑前验证时，先弹出解锁对话框，通过后才进入编辑模式。
        if (NeedsEditAuth()) { RequestEditAuthThenEnter(); return; }
        ViewModel.BeginEditing();
        _widgetEditSnapshot = WidgetLayout.Copy(_settings.Widgets);
        _dockedCustomizationEditSnapshot = [.. _settings.CustomizedDockedWidgets];
        _isEditing = true;
        UpdateEditButtonPosition();
        UpdateRichTextToolbar();
        SnapshotClockInkForEditing();
        EditBoardIcon.Glyph = FluentGlyphs.Checkmark;
        AutomationProperties.SetName(EditBoardButton, "保存修改");
        UpdateEditingToolbarVisibility();
        UpdateGridSnapHint();
        SetTilesEditing(true);
        ApplyExtendedSettings();
        StartEditLockHeartbeat();
        SyncDesktopTiles();
        ScheduleGridRefresh();
    }

    private void FinishEditing()
    {
        ViewModel.PublishEditing();
        _widgetEditSnapshot = null;
        _dockedCustomizationEditSnapshot = null;
        _clockInkEditSnapshot = null;
        _isEditing = false;
        UpdateEditButtonPosition();
        GlobalPenButton.IsChecked = false;
        UpdateRichTextToolbar();
        _activeTileInteractions = 0;
        EditBoardIcon.Glyph = FluentGlyphs.Edit;
        AutomationProperties.SetName(EditBoardButton, "编辑看板");
        UpdateEditingToolbarVisibility();
        SetTilesEditing(false);
        ApplyExtendedSettings();
        if (_cloudTilesRebuildPending) { _cloudTilesRebuildPending = false; BuildTiles(); }
        ScheduleSave();
        ReleaseCloudEditLock();
        SyncDesktopTiles();
        ScheduleGridRefresh();
    }

    private async void DiscardEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (await ShowConfirmAsync("放弃更改", "是否放弃本次更改？") != ContentDialogResult.Primary) return;
        ViewModel.DiscardEditing();
        if (_widgetEditSnapshot is not null) _settings.Widgets = _widgetEditSnapshot;
        if (_dockedCustomizationEditSnapshot is not null) _settings.CustomizedDockedWidgets = _dockedCustomizationEditSnapshot;
        _widgetEditSnapshot = null;
        _dockedCustomizationEditSnapshot = null;
        RestoreClockInkSnapshot();
        _isEditing = false;
        UpdateEditButtonPosition();
        GlobalPenButton.IsChecked = false;
        UpdateRichTextToolbar();
        _activeTileInteractions = 0;
        BuildTiles();
        EditBoardIcon.Glyph = FluentGlyphs.Edit;
        AutomationProperties.SetName(EditBoardButton, "编辑看板");
        ApplyExtendedSettings();
        UpdateEditingToolbarVisibility();
        ScheduleSave();
        ReleaseCloudEditLock();
        SyncDesktopTiles();
        ScheduleGridRefresh();
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isEditing) FinishEditing();
        // 锁定生效且要求打开设置前验证时，先通过身份验证再进入设置页。
        if (!await AuthorizeAsync()) return;
        ShowSettings();
    }

    private void BackToBoardButton_Click(object sender, RoutedEventArgs e) => ShowBoard();

    private void ManageSubjectsButton_Click(object sender, RoutedEventArgs e)
    {
        ShowBoard();
        EnterEditing();
    }

    private void BuildTiles()
    {
        // 重建磁贴会丢弃动画目标，先停掉上一轮自动排列的位移，避免 Storyboard 继续引用已移除的控件。
        _arrangeTilesAnimation?.Stop();
        _arrangeTilesAnimation = null;
        _previewScenes.Remove("Shared");
        _previewScenes.Remove("Board");
        AlignmentCanvas.Children.Clear();
        UpdateRichTextToolbar();
        foreach (SubjectTileControl tile in BoardCanvas.Children.OfType<SubjectTileControl>()) tile.Detach();
        BoardCanvas.Children.Clear();
        foreach (SubjectBoard subject in ViewModel.Subjects) AddTile(subject);
        ApplyGlobalInkMode();
        UpdateBoardBounds();
        UpdateSubjectCount();
        SyncDesktopTiles();
    }

    private void AddTile(SubjectBoard subject)
    {
        SubjectTileControl? tile = null;
        tile = new(
            subject,
            DeleteSubject,
            LayoutChanged,
            LayoutCommitted,
            SetTileInteractionActive,
            AddAttachmentAsync,
            () => { if (tile is not null) NoteTileContentChanged(tile); },
            _settings,
            _autofill,
            _autofillPopup)
        {
            DataContext = subject
        };
        tile.FormattingToolbarChanged += (toolbar, active) =>
        {
            // 工具条由窗口统一承载在控制窗左侧的悬浮岛上，只在当前作业获得焦点时出现。
            if (active && _isEditing) ShowRichTextToolbar(toolbar);
            else HideRichTextToolbar(toolbar);
        };
        tile.InkActivated += subject => { _activeInkSubject = subject; UpdateInkSubjectLabel(); };
        // 拖动或缩放开始时把磁贴提到所有同级磁贴之上，松手后保持这个层级。
        tile.RaiseToFrontRequested += () => BringBoardTileToFront(tile);
        tile.ApplyAppearance(_settings);
        tile.SetEditing(_isEditing);
        Canvas.SetLeft(tile, subject.X);
        Canvas.SetTop(tile, subject.Y);
        BoardCanvas.Children.Add(tile);
        BringBoardTileToFront(tile);
    }

    /// <summary>把磁贴放到同级最上层。只改 Canvas.ZIndex，不重排子元素，避免打断正在进行的拖拽。</summary>
    private void BringBoardTileToFront(SubjectTileControl tile)
    {
        if (!ReferenceEquals(tile.Parent, BoardCanvas)) return;
        SubjectTileControl[] tiles = BoardCanvas.Children.OfType<SubjectTileControl>().ToArray();
        int highest = Canvas.GetZIndex(tile);
        foreach (SubjectTileControl sibling in tiles)
        {
            if (!ReferenceEquals(sibling, tile))
                highest = Math.Max(highest, Canvas.GetZIndex(sibling));
        }
        if (highest == int.MaxValue)
        {
            // 长时间运行后 ZIndex 可能达到上限，按当前顺序重新编号后再置顶。
            int order = 0;
            foreach (SubjectTileControl sibling in tiles.OrderBy(candidate => Canvas.GetZIndex(candidate)))
                Canvas.SetZIndex(sibling, order++);
            highest = order - 1;
        }
        Canvas.SetZIndex(tile, highest + 1);
    }

    private void SetTilesEditing(bool editing)
    {
        foreach (SubjectTileControl tile in BoardCanvas.Children.OfType<SubjectTileControl>()) tile.SetEditing(editing);
    }

    /// <summary>看板滚动或切换布局时收起补全浮层，避免候选窗停在旧位置。</summary>
    private void HideAutofillPopups()
    {
        _autofillPopup.Hide();
        foreach (SubjectTileControl tile in BoardCanvas.Children.OfType<SubjectTileControl>()) tile.HideAutofill();
    }

    /// <summary>候选浮层打开时接管上下键、Tab、回车与 Esc，其余按键照常交给输入框。</summary>
    private void RootShell_PreviewKeyDown(object sender, KeyRoutedEventArgs e) => _autofillPopup.HandleKey(e);

    private void UpdateRichTextToolbar()
    {
        // 结束编辑或重建磁贴时释放旧编辑器，避免按钮继续修改已删除的作业。
        RichTextToolbarHost.Content = null;
        RefreshIslands();
        UpdateProjectCommands();
    }

    private void SetTileInteractionActive(bool active)
    {
        _activeTileInteractions = Math.Max(0, _activeTileInteractions + (active ? 1 : -1));
    }

    private void AddSubjectButton_Click(object sender, RoutedEventArgs e) => AddSubjectCore();

    private void UpdateEditButtonPosition()
    {
        ToolbarItems.Children.Remove(EditBoardButton);
        ToolbarItems.Children.Insert(_isEditing ? ToolbarItems.Children.Count : 0, EditBoardButton);
    }

    private async void AutoArrangeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isEditing || ViewModel.Subjects.Count == 0) return;
        try
        {
            var visible = VisibleBoardRect();
            ArrangeTiles(visible.Width, visible.Height, visible.X, visible.Y);
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("无法自动排列", exception.Message, "知道了");
        }
    }

    /// <summary>按给定作业板尺寸自动排列磁贴；空间不足时抛出异常，由调用方决定如何提示。原点用来把结果放到缩放后正在看的那一块。</summary>
    private void ArrangeTiles(double width, double height, double originX = 0, double originY = 0)
    {
        // 先留一份旧坐标，排好后从这些视觉位置缓出到新槽位。
        Dictionary<SubjectBoard, Point> previousPositions = ViewModel.Subjects
            .ToDictionary(subject => subject, subject => new Point(subject.X, subject.Y));
        Dictionary<SubjectBoard, Size> previousSizes = ViewModel.Subjects
            .ToDictionary(subject => subject, subject => new Size(subject.TileWidth, subject.TileHeight));
        bool aligned = _settings.AutoLayoutResize && _settings.AutoLayoutAlign;
        double grid = IsGridSnappingEnabled && _settings.AutoLayoutAlign ? GridSize : 0;
        double gap = _settings.AutoLayoutGap;
        List<SubjectTileControl> tiles = ViewModel.Subjects.Select(subject => FindTile(subject)!).ToList();
        List<LayoutRect>? TryArrange(IReadOnlyList<(double Width, double Height)> values, double rowWidth, double rowHeight)
        {
            try { return BoardLayout.Arrange(values, rowWidth, rowHeight, gap, _settings.AutoLayoutAlign, grid); }
            catch (InvalidOperationException) { return null; }
        }
        List<(double Width, double Height)> AlignAndSnap(List<(double Width, double Height)> sizes)
        {
            var fitted = aligned ? BoardLayout.AlignSizes(sizes) : sizes;
            return grid > 0
                ? fitted.Select(s => (Math.Ceiling(s.Item1 / grid) * grid, Math.Ceiling(s.Item2 / grid) * grid)).ToList()
                : fitted;
        }
        List<LayoutRect> ArrangeOnce(out bool skipRefit)
        {
            if (!_settings.AutoLayoutResize)
            {
                // 只挪位置不改尺寸，内容不受影响，无需复测。
                skipRefit = true;
                return TryArrange(ViewModel.Subjects.Select(subject => (subject.TileWidth, subject.TileHeight)).ToList(), width, height)
                    ?? throw new InvalidOperationException("当前作业板空间不足，无法在不低于最小磁贴尺寸的情况下自动排列。");
            }
            // 先横排满一行再换行：从最多列开始试，必要时收窄磁贴让文字换行；放不下才减少列数。
            int maxColumns = Math.Min(tiles.Count,
                Math.Max(1, (int)Math.Floor((width + gap) / (SubjectTileControl.MinimumTileWidth + gap))));
            List<(double Width, double Height)> content = [];
            List<LayoutRect>? result = null;
            for (int columns = maxColumns; columns >= 1 && result is null; columns--)
            {
                double cap = columns <= 1 ? width : (width - gap * (columns - 1)) / columns;
                content = tiles.Select(tile => tile.MeasureContentSize(cap)).ToList();
                var sizes = AlignAndSnap(content);
                double rowWidth = _settings.InfiniteBoard ? Math.Max(width, sizes.Max(size => size.Item1)) : width;
                double rowHeight = _settings.InfiniteBoard ? Math.Max(height, sizes.Sum(size => size.Item2 + gap + grid)) : height;
                result = TryArrange(sizes, rowWidth, rowHeight);
            }
            skipRefit = result is null;
            if (result is null)
            {
                // 内容尺寸仍放不下时等比缩小，保留旧版“总能排好”的行为；磁贴内文字可滚动，不会因此丢失。
                for (double scale = .9; scale >= .4 && result is null; scale -= .1)
                {
                    var shrunk = content.Select(size => (Math.Max(SubjectTileControl.MinimumTileWidth, size.Width * scale),
                        Math.Max(SubjectTileControl.MinimumTileHeight, size.Height * scale))).ToList();
                    result = TryArrange(shrunk, width, height);
                }
            }
            return result ?? throw new InvalidOperationException("当前作业板空间不足，无法在不低于最小磁贴尺寸的情况下自动排列。");
        }
        void Apply(List<LayoutRect> values)
        {
            for (int index = 0; index < values.Count; index++)
            {
                var subject = ViewModel.Subjects[index];
                subject.X = originX + values[index].X; subject.Y = originY + values[index].Y;
                subject.TileWidth = values[index].Width; subject.TileHeight = values[index].Height;
                // 先套用到现有磁贴上，让下面的强制布局把富文本换行刷新到目标宽度。
                tiles[index].ApplyModelLayout();
            }
        }
        // 富文本的换行高度要等一次真实布局才刷新：单次测量拿到的是旧宽度下的行数，磁贴一收窄，底部就被裁掉，
        // 得再点一次自动排列才恢复。这里套用后立即强制布局并复测高度，不够高就带着真实高度重排，单次点击内收敛。
        List<LayoutRect> placements = ArrangeOnce(out bool skipRefit);
        Apply(placements);
        for (int attempt = 0; !skipRefit && attempt < 3; attempt++)
        {
            BoardCanvas.UpdateLayout();
            bool fits = true;
            for (int index = 0; index < placements.Count && fits; index++)
                fits = tiles[index].MeasureContentSize(placements[index].Width).Height <= placements[index].Height + .5;
            if (fits) break;
            try { placements = ArrangeOnce(out skipRefit); }
            catch (InvalidOperationException) { break; } // 复测后的真实高度可能排不进同一块画布，保留上一次能完整排下的结果。
            Apply(placements);
        }
        // 不重建磁贴：直接复用现有控件，套用目标坐标后立刻开始位移动画。
        // BuildTiles 会重新创建所有富文本控件，是点击后卡顿的主要来源。
        foreach (SubjectBoard subject in ViewModel.Subjects)
        {
            if (FindTile(subject) is not { } tile) continue;
            Canvas.SetLeft(tile, subject.X);
            Canvas.SetTop(tile, subject.Y);
        }
        AlignmentCanvas.Children.Clear();
        AnimateTilesToArrangedLayout(previousPositions, previousSizes);
        ScheduleSave();
        // 画板边界与桌面磁贴同步放在下一轮低优先级任务里，先让动画提交出第一帧。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            UpdateBoardBounds();
            UpdateSubjectCount();
            SyncDesktopTiles();
        });
    }

    /// <summary>
    /// 自动排列的视觉过渡：位置用渲染层位移，尺寸直接动画磁贴的宽高，让边框和内部布局一起变化而不是把文字整体拉伸。
    /// 使用三次缓出曲线，模型坐标和保存数据不受动画影响。
    /// </summary>
    private void AnimateTilesToArrangedLayout(
        IReadOnlyDictionary<SubjectBoard, Point> previousPositions,
        IReadOnlyDictionary<SubjectBoard, Size> previousSizes)
    {
        _arrangeTilesAnimation?.Stop();
        _arrangeTilesAnimation = null;
        Storyboard storyboard = new();
        List<(SubjectBoard Subject, SubjectTileControl Tile, TranslateTransform? Transform, bool SizeAnimated)> animated = [];
        foreach (SubjectBoard subject in ViewModel.Subjects)
        {
            if (FindTile(subject) is not { } tile) continue;
            bool hasPosition = previousPositions.TryGetValue(subject, out Point previous);
            bool hasSize = previousSizes.TryGetValue(subject, out Size previousSize);
            double offsetX = hasPosition ? previous.X - subject.X : 0;
            double offsetY = hasPosition ? previous.Y - subject.Y : 0;
            bool positionChanged = Math.Abs(offsetX) >= .5 || Math.Abs(offsetY) >= .5;
            bool sizeChanged = hasSize &&
                (Math.Abs(previousSize.Width - subject.TileWidth) >= .5 || Math.Abs(previousSize.Height - subject.TileHeight) >= .5);
            if (!positionChanged && !sizeChanged) continue;

            TranslateTransform? transform = null;
            if (positionChanged)
            {
                transform = new TranslateTransform { X = offsetX, Y = offsetY };
                tile.RenderTransform = transform;
            }
            void AddAnimation(DependencyObject target, string property, double from, double to)
            {
                DoubleAnimation animation = new()
                {
                    From = from,
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(460),
                    EnableDependentAnimation = true,
                    EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(animation, target);
                Storyboard.SetTargetProperty(animation, property);
                storyboard.Children.Add(animation);
            }
            if (transform is not null)
            {
                AddAnimation(transform, "X", offsetX, 0);
                AddAnimation(transform, "Y", offsetY, 0);
            }
            if (sizeChanged)
            {
                AddAnimation(tile, "Width", previousSize.Width, subject.TileWidth);
                AddAnimation(tile, "Height", previousSize.Height, subject.TileHeight);
            }
            animated.Add((subject, tile, transform, sizeChanged));
        }
        if (storyboard.Children.Count == 0) return;

        _arrangeTilesAnimation = storyboard;
        storyboard.Completed += (_, _) =>
        {
            storyboard.Stop();
            foreach ((SubjectBoard _, SubjectTileControl tile, TranslateTransform? transform, bool sizeAnimated) in animated)
            {
                if (transform is not null && ReferenceEquals(tile.RenderTransform, transform)) tile.RenderTransform = null;
                if (sizeAnimated) tile.ApplyModelLayout();
            }
            if (ReferenceEquals(_arrangeTilesAnimation, storyboard)) _arrangeTilesAnimation = null;
        };
        storyboard.Begin();
    }

    private async void DeleteSubject(SubjectBoard subject)
    {
        if (await ShowConfirmAsync("删除这个科目", DeleteSubjectMessage(subject)) != ContentDialogResult.Primary) return;
        RemoveSubject(subject);
    }

    /// <summary>桌面磁贴在自己的窗口上确认后再调用。不要在这条路径上激活主窗口。</summary>
    private void RemoveSubject(SubjectBoard subject)
    {
        if (FindTile(subject) is { } tile) { tile.Detach(); BoardCanvas.Children.Remove(tile); }
        ViewModel.Subjects.Remove(subject);
        if (CurrentProject is { } project) _settings.ForgetDesktopTileSize(project.Id.ToString(), subject.Id);
        if (RichTextToolbarHost is not null) RichTextToolbarHost.Content = null;
        RefreshIslands();
        UpdateBoardBounds();
        UpdateSubjectCount();
        SyncDesktopTiles();
        ScheduleSave();
    }

    private static string DeleteSubjectMessage(SubjectBoard subject) =>
        $"确定删除“{subject.Name}”以及其中的文字、图片和笔迹吗？";

    private void LayoutChanged(SubjectBoard subject)
    {
        ClampSubjectToViewport(subject);
        SubjectTileControl? tile = FindTile(subject);
        if (tile is null) return;
        if (!IsGridSnappingEnabled && tile.IsMoving)
        {
            var snap = BoardLayout.Snap(new(subject.X, subject.Y, subject.TileWidth, subject.TileHeight),
                ViewModel.Subjects.Where(s => !ReferenceEquals(s, subject)).Select(s => new LayoutRect(s.X, s.Y, s.TileWidth, s.TileHeight)),
                BoardCanvas.Width, BoardCanvas.Height);
            subject.X = snap.X; subject.Y = snap.Y;
            AlignmentGuides.Draw(AlignmentCanvas, snap, BoardCanvas.Width, BoardCanvas.Height);
        }
        Canvas.SetLeft(tile, subject.X);
        Canvas.SetTop(tile, subject.Y);
        tile.ApplyModelLayout();
    }

    private void LayoutCommitted(SubjectBoard subject)
    {
        if (IsGridSnappingEnabled)
        {
            double width = Math.Floor(BoardCanvas.Width / GridSize) * GridSize;
            double height = Math.Floor(BoardCanvas.Height / GridSize) * GridSize;
            double minWidth = Math.Ceiling(280 / GridSize) * GridSize;
            if (width >= minWidth && height >= SubjectTileControl.MinimumTileHeight)
            {
                subject.TileWidth = Math.Clamp(SnapToGrid(subject.TileWidth), minWidth, width);
                subject.TileHeight = Math.Clamp(SnapToGrid(subject.TileHeight), SubjectTileControl.MinimumTileHeight, height);
                subject.X = Math.Clamp(SnapToGrid(subject.X), 0, width - subject.TileWidth);
                subject.Y = Math.Clamp(SnapToGrid(subject.Y), 0, height - subject.TileHeight);
            }
        }
        LayoutChanged(subject);
        AlignmentCanvas.Children.Clear();
        ScheduleSave();
        SyncDesktopTiles();
    }

    private double SnapToGrid(double value) => Math.Round(value / GridSize) * GridSize;

    private SubjectTileControl? FindTile(SubjectBoard subject) => BoardCanvas.Children
        .OfType<SubjectTileControl>()
        .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, subject));

    private async Task AddAttachmentAsync(HomeworkEntry homework)
    {
        string owned;
        string name;
        var project = CurrentProject;
        if (project is null) return;
        try
        {
            string? selected = await SelectAttachmentImageAsync();
            if (selected is null || CurrentProject != project) return;
            string recent = await MediaLibraryStore.ImportAsync(selected);
            if (CurrentProject != project) return;
            owned = _projectStore.CopyAttachment(project.Id, recent);
            name = MediaLibrary.DisplayName(selected);
        }
        catch (Exception ex) { await ShowMessageAsync("添加图片失败", ex.Message, "知道了"); return; }
        homework.Attachments.Add(new AttachmentItem { Name = name, Kind = "图片", Path = owned });
        homework.NotifyAttachmentsChanged();
        BuildTiles();
        SetTilesEditing(_isEditing);
        ScheduleSave();
    }

    /// <summary>等这一帧布局结束再画网格。进入编辑时菜单栏刚占位，当时算的窗口盖不住新视口。</summary>
    private void ScheduleGridRefresh()
    {
        int ticket = ++_gridRefreshTicket;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ticket != _gridRefreshTicket || _boardClosed) return;
            _renderedGridWidth = 0;
            _renderedGridWindow = string.Empty;
            UpdateBoardBounds();
        });
    }

    private static Line GridLine(double x1, double y1, double x2, double y2, Brush stroke, double thickness) => new()
    {
        X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
        Stroke = stroke,
        StrokeThickness = thickness
    };

    private void UpdateBoardBounds()
    {
        if (_updatingBoardBounds)
        {
            if (_boardBoundsAgain) return;
            _boardBoundsAgain = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _boardBoundsAgain = false;
                UpdateBoardBounds();
            });
            return;
        }
        _updatingBoardBounds = true;
        try
        {
        // XAML 在首次布局前会报告 0；使用设计基准尺寸可避免启动时把磁贴压缩到最小值。
        double width = BoardScroller.ActualWidth > 1 ? BoardScroller.ActualWidth : 1100;
        double height = BoardScroller.ActualHeight > 1 ? BoardScroller.ActualHeight : 780;
        if (_settings.InfiniteBoard)
        {
            width = Math.Max(width / BoardScroller.ZoomFactor, ViewModel.Subjects.Select(s => s.X + s.TileWidth + 600).DefaultIfEmpty(2000).Max());
            height = Math.Max(height / BoardScroller.ZoomFactor, ViewModel.Subjects.Select(s => s.Y + s.TileHeight + 600).DefaultIfEmpty(1600).Max());
            _infiniteWidth = Math.Max(_infiniteWidth, Math.Max(width, (BoardScroller.HorizontalOffset + BoardScroller.ActualWidth) / BoardScroller.ZoomFactor + 600));
            _infiniteHeight = Math.Max(_infiniteHeight, Math.Max(height, (BoardScroller.VerticalOffset + BoardScroller.ActualHeight) / BoardScroller.ZoomFactor + 600));
            width = _infiniteWidth; height = _infiniteHeight;
        }
        else
        {
            _infiniteWidth = _infiniteHeight = 0;
            // 视口变化只改画板视野。磁贴坐标和尺寸留在原处，窗口缩小、全屏切换和分屏都不会把它们叠到一起。
            (width, height) = BoardLayout.FixedBoardSize(width, height, _boardZoom,
                ViewModel.Subjects.Select(subject => new LayoutRect(subject.X, subject.Y, subject.TileWidth, subject.TileHeight)).ToList());
        }
        BoardSurface.Width = width;
        BoardSurface.Height = height;
        BoardCanvas.Width = width;
        BoardCanvas.Height = height;
        GridCanvas.Width = width;
        GridCanvas.Height = height;
        string gridAppearance = $"{GridAppearance.EffectiveStyle(_settings.GridStyle, _isEditing, _settings.ShowGridWhileEditing)}|{GridSize}|{_settings.GridColor}|{_settings.GridLineThickness}|{_settings.GridDotColor}|{_settings.GridDotDiameter}";
        (double gridLeft, double gridTop, double gridRight, double gridBottom) = GridRenderWindow(width, height);
        string gridWindow = $"{Math.Round(gridLeft / 4)}:{Math.Round(gridTop / 4)}:{Math.Round(gridRight / 4)}:{Math.Round(gridBottom / 4)}";
        // 拖动分隔条时网格已按整块显示区预先铺好，逐帧重建会让拖动明显卡顿。
        if (_splitDragging) return;
        if (Math.Abs(width - _renderedGridWidth) > 0.5 || Math.Abs(height - _renderedGridHeight) > 0.5
            || _renderedGridWindow != gridWindow || _renderedGridAppearance != gridAppearance)
        {
            RenderGrid(width, height);
            _renderedGridWidth = width;
            _renderedGridHeight = height;
            _renderedGridWindow = gridWindow;
            _renderedGridAppearance = gridAppearance;
        }
        }
        finally { _updatingBoardBounds = false; }
    }

    private void BoardViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateBoardBounds();
        // 窗口启动和全屏切换会经过短暂的小视口，不能把这个临时尺寸裁剪回持久布局。
        // 只有用户实际拖动或缩放磁贴时，LayoutChanged 才能修改模型坐标。
    }

    private void ClampSubjectToViewport(SubjectBoard subject)
    {
        if (_settings.InfiniteBoard)
        {
            subject.X = Math.Max(0, subject.X); subject.Y = Math.Max(0, subject.Y);
            UpdateBoardBounds(); return;
        }
        double viewportWidth = BoardScroller.ActualWidth > 1 ? BoardScroller.ActualWidth : 1100;
        double viewportHeight = BoardScroller.ActualHeight > 1 ? BoardScroller.ActualHeight : 780;
        // 缩小后画板比视口大，边界要跟画板走，不能停在缩放前的视口边上。
        double limitWidth = BoardCanvas.Width > 1 ? BoardCanvas.Width : viewportWidth / Math.Max(0.05, _boardZoom);
        double limitHeight = BoardCanvas.Height > 1 ? BoardCanvas.Height : viewportHeight / Math.Max(0.05, _boardZoom);
        subject.TileWidth = Math.Clamp(subject.TileWidth, Math.Min(280, limitWidth), limitWidth);
        subject.TileHeight = Math.Clamp(subject.TileHeight, Math.Min(SubjectTileControl.MinimumTileHeight, limitHeight), limitHeight);
        subject.X = Math.Clamp(subject.X, 0, Math.Max(0, limitWidth - subject.TileWidth));
        subject.Y = Math.Clamp(subject.Y, 0, Math.Max(0, limitHeight - subject.TileHeight));
    }

    /// <summary>缩放后眼睛里的作业板范围：宽高按比例换算，原点是当前滚到的位置。</summary>
    private (double X, double Y, double Width, double Height) VisibleBoardRect()
    {
        double viewportWidth = BoardScroller.ActualWidth > 1 ? BoardScroller.ActualWidth : 1100;
        double viewportHeight = BoardScroller.ActualHeight > 1 ? BoardScroller.ActualHeight : 780;
        double zoom = Math.Max(0.05, _boardZoom);
        return (BoardScroller.HorizontalOffset / zoom, BoardScroller.VerticalOffset / zoom, viewportWidth / zoom, viewportHeight / zoom);
    }

    /// <summary>
    /// 网格绘制窗口：视口当前可见的内容坐标矩形，吸附到网格边界并外扩两格余量。
    /// 用可视变换取矩形（zoom≠1 时 WinUI 会把小于视口的内容居中，代数换算拿不到这段边距）。
    /// 无限画板把窗口夹进画板范围，平移很远也不会创建成千上万的 XAML 对象；
    /// 固定作业板允许越出板界填满可见区，缩小时四周露出的部分同样要有网格。
    /// </summary>
    private (double Left, double Top, double Right, double Bottom) GridRenderWindow(double width, double height)
    {
        if (GridCanvas.ActualWidth < 1 || BoardScroller.ActualWidth < 1) return (0, 0, width, height);
        GeneralTransform transform = BoardScroller.TransformToVisual(GridCanvas);
        Point topLeft = transform.TransformPoint(new Point(0, 0));
        Point bottomRight = transform.TransformPoint(new Point(BoardScroller.ActualWidth, BoardScroller.ActualHeight));
        double left = Math.Floor(topLeft.X / GridSize) * GridSize;
        double top = Math.Floor(topLeft.Y / GridSize) * GridSize;
        double right = Math.Ceiling(bottomRight.X / GridSize) * GridSize;
        double bottom = Math.Ceiling(bottomRight.Y / GridSize) * GridSize;
        return _settings.InfiniteBoard
            ? (Math.Max(0, left), Math.Max(0, top), Math.Min(width, right), Math.Min(height, bottom))
            : (left, top, right, bottom);
    }

    private void RenderGrid(double width, double height)
    {
        GridCanvas.Children.Clear();
        string style = GridAppearance.EffectiveStyle(_settings.GridStyle, _isEditing, _settings.ShowGridWhileEditing);
        if (style == "None") return;
        (double left, double top, double right, double bottom) = GridRenderWindow(width, height);
        DrawGrid(GridCanvas, style, left, top, right, bottom);
    }

    /// <summary>
    /// 拖动分隔条前把网格铺到整块显示区那么大：作业区在拖动中最多长到这么大，
    /// 此后逐帧调整尺寸都不必重建网格，松手后再按最终尺寸重新裁剪。
    /// </summary>
    private void RenderSplitDragGrid()
    {
        string style = GridAppearance.EffectiveStyle(_settings.GridStyle, _isEditing, _settings.ShowGridWhileEditing);
        double width = BoardCanvas.Width > 0 ? BoardCanvas.Width : 1100, height = BoardCanvas.Height > 0 ? BoardCanvas.Height : 780;
        (double left, double top, double right, double bottom) = GridRenderWindow(width, height);
        right = Math.Max(right, left + Math.Ceiling(DisplayRoot.ActualWidth / GridSize) * GridSize);
        bottom = Math.Max(bottom, top + Math.Ceiling(DisplayRoot.ActualHeight / GridSize) * GridSize);
        if (_settings.InfiniteBoard) { right = Math.Min(width, right); bottom = Math.Min(height, bottom); }
        DrawGrid(GridCanvas, style, left, top, right, bottom);
    }

    /// <param name="viewScale">预览等缩小显示的倍率：线宽与点直径按倍率反向放大，缩放后仍与看板观感一致。</param>
    private void DrawGrid(Canvas canvas, string style, double left, double top, double right, double bottom, double viewScale = 1)
    {
        canvas.Children.Clear();
        if (style == "None" || LayoutMetrics.GridTooDense(right - left, bottom - top, GridSize)) return;
        double inverseScale = viewScale > 0 ? 1 / viewScale : 1;
        if (style == "Dots")
        {
            double diameter = Math.Clamp(_settings.GridDotDiameter, 1, 12) * inverseScale;
            SolidColorBrush fill = new(GridAppearance.ParseColor(_settings.GridDotColor, Windows.UI.Color.FromArgb(143, 86, 86, 92)));
            for (double y = top; y <= bottom; y += GridSize)
            for (double x = left; x <= right; x += GridSize)
            {
                Ellipse dot = new() { Width = diameter, Height = diameter, Fill = fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                Canvas.SetLeft(dot, x - diameter / 2); Canvas.SetTop(dot, y - diameter / 2);
                canvas.Children.Add(dot);
            }
            return;
        }
        SolidColorBrush stroke = new(GridAppearance.ParseColor(_settings.GridColor, Windows.UI.Color.FromArgb(105, 86, 86, 92)));
        double thickness = Math.Clamp(_settings.GridLineThickness, .5, 5) * inverseScale;
        for (double x = left; x <= right; x += GridSize)
            canvas.Children.Add(GridLine(x, top, x, bottom, stroke, thickness));
        for (double y = top; y <= bottom; y += GridSize)
            canvas.Children.Add(GridLine(left, y, right, y, stroke, thickness));
    }

    private void GridSnapToggleButton_Checked(object sender, RoutedEventArgs e)
    {
        IsGridSnappingEnabled = true;
        // 设置页的“吸附到网格”是同一个开关，这里同步它的显示状态。
        if (_gridSnapToggle is not null) _gridSnapToggle.IsOn = true;
        ApplyGridSnapIconForeground();
        UpdateGridSnapHint();
        UpdateAutoLayoutGapStep();
        ScheduleSave();
    }

    private void GridSnapToggleButton_Unchecked(object sender, RoutedEventArgs e)
    {
        IsGridSnappingEnabled = false;
        if (_gridSnapToggle is not null) _gridSnapToggle.IsOn = false;
        ApplyGridSnapIconForeground();
        UpdateGridSnapHint();
        UpdateAutoLayoutGapStep();
        ScheduleSave();
    }

    /// <summary>
    /// 选中态改回 Windows 强调色底。浅色模式底深、图标白；深色模式底浅、图标黑。全局开关选中色是中性灰。
    /// 画笔引用主题字典里已经涂好的强调色，深浅主题和系统强调色变化后不用再铺一遍。
    /// </summary>
    private void ApplyGridSnapAccent()
    {
        SystemAccent.ApplyCheckedFill(GridSnapToggleButton, refreshState: true);
        ApplyGridSnapIconForeground();
    }

    /// <summary>图标包在说明文字外面，选中态的前景有时传不进去，这里按当前主题直接铺。</summary>
    private void ApplyGridSnapIconForeground()
    {
        FluentIcon? icon = null;
        if (_toolbarLabels.TryGetValue(GridSnapToggleButton, out var pair))
            icon = pair.Icon as FluentIcon;
        icon ??= GridSnapToggleButton.Content as FluentIcon;
        if (icon is null && GridSnapToggleButton.Content is Panel panel)
            icon = panel.Children.OfType<FluentIcon>().FirstOrDefault();
        if (icon is null) return;
        if (GridSnapToggleButton.IsChecked == true)
            icon.Foreground = SystemAccent.CheckedIconBrush(BoardTheme.IsLight);
        else
            icon.ClearValue(IconElement.ForegroundProperty);
    }

    private void UpdateGridSnapHint()
    {
        ToolTipService.SetToolTip(GridSnapToggleButton, IsGridSnappingEnabled
            ? $"网格吸附已开启：位置和大小吸附到 {GridSize:0.#}px 网格"
            : "网格吸附已关闭：磁贴仍限制在可视区域内");
    }

    private void UpdateSubjectCount() => SubjectCountText.Text = $"{ViewModel.Subjects.Count} 个科目";

    private void SettingsNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item && item.Tag?.ToString() is { } page)
            ShowSettingsPage(page);
    }

    private void SettingsRoot_Loaded(object sender, RoutedEventArgs e)
    {
        // NavigationView 会给内部 SplitView 单独套右侧圆角，需在模板生成后精准移除。
        SettingsRoot.ApplyTemplate();
        if (FindNamedDescendant<SplitView>(SettingsRoot, "RootSplitView") is { } splitView)
        {
            splitView.CornerRadius = new CornerRadius(0);
        }
    }

    private static T? FindNamedDescendant<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T element && element.Name == name)
            {
                return element;
            }

            if (FindNamedDescendant<T>(child, name) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private void ApplyActualTheme()
    {
        BoardTheme.IsLight = RootShell.ActualTheme == ElementTheme.Light;
        SystemAccent.Apply(BoardTheme.IsLight);
        // 强调色画笔刚涂完，吸附按钮要引用同一支，主题和系统强调色变化后才会跟着变。
        ApplyGridSnapAccent();
        ApplyAxisLockAccent();
        RefreshSplitLayoutCommands();
        if (!_isLoaded) return;
        ApplyExtendedSettings();
        // 设置页里代码生成的学科/作业列表用的是当前主题画笔，切浅色后必须重建，否则会留下深色模式下的白字。
        _refreshSubjectAutofill?.Invoke();
        _refreshHomeworkAutofill?.Invoke();
        RefreshInkPalette();
        // 已有笔迹保留原始颜色；富文本在加载和保存时进行默认内容色转换。
        BuildTiles();
        HideFullScreenExitHint();
        // 班级页与班务条由代码生成，按新主题重建配色。
        RefreshCloudStatusViews();
        if (_appWindow is not null)
        {
            UseStandardTitleBarHeight();
            _appWindow.TitleBar.ButtonForegroundColor = BoardTheme.TextColor;
            _appWindow.TitleBar.ButtonInactiveForegroundColor = BoardTheme.TextColor;
            _appWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            _appWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }
    }

    private void PaletteComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _refreshingPaletteChoices) return;
        if (PaletteComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string palette) return;
        _settings.Palette = palette;
        RememberAppearance();
        ApplyPalette();
        BuildTiles();
        ScheduleSave();
    }

    private bool _refreshingPaletteChoices;

    private void ApplyPalette()
    {
        NamedPalette? named = _settings.CustomPalettes.FirstOrDefault(palette => palette.Name == _settings.Palette);
        if (named is not null)
        {
            _settings.CustomPalette = named.Colors;
            ColorPalette.Use("Custom", named.Colors);
        }
        else
        {
            if (_settings.Palette is not ("Vivid" or "Macaron")) _settings.Palette = "Vivid";
            ColorPalette.Use(_settings.Palette, null);
        }
        RebuildPaletteChoices();
        RefreshPaletteSwatches();
        RefreshInkPalette();
        _refreshSubjectAutofill?.Invoke();
        foreach (var subject in ViewModel.Subjects)
        {
            subject.AccentBrush = MainViewModel.BrushFromHex(ColorPalette.ResolveAccent(subject.AccentHex, subject.IsAccentExplicit, ColorPalette.IsMacaron));
        }
    }

    private void RebuildPaletteChoices()
    {
        if (PaletteComboBox is null) return;
        _refreshingPaletteChoices = true;
        try
        {
            while (PaletteComboBox.Items.Count > 2) PaletteComboBox.Items.RemoveAt(PaletteComboBox.Items.Count - 1);
            foreach (NamedPalette palette in _settings.CustomPalettes)
                PaletteComboBox.Items.Add(new ComboBoxItem { Content = palette.Name, Tag = palette.Name });
            int index = 0;
            for (int i = 0; i < PaletteComboBox.Items.Count; i++)
                if (PaletteComboBox.Items[i] is ComboBoxItem item && item.Tag as string == _settings.Palette) index = i;
            if (PaletteComboBox.SelectedIndex != index) PaletteComboBox.SelectedIndex = index;
        }
        finally { _refreshingPaletteChoices = false; }
    }

    private void RefreshPaletteSwatches()
    {
        if (PaletteSwatchRow is null) return;
        PaletteSwatchRow.Children.Clear();
        NamedPalette? named = _settings.CustomPalettes.FirstOrDefault(palette => palette.Name == _settings.Palette);
        IReadOnlyList<string> colors = named?.Colors ?? ColorPalette.ActiveSwatches;
        bool custom = named is not null;
        for (int index = 0; index < colors.Count; index++)
        {
            int slot = index;
            string hex = colors[index];
            Border swatch = new()
            {
                Width = 28,
                Height = 28,
                Background = MainViewModel.BrushFromHex(hex),
                BorderThickness = new Thickness(1),
                BorderBrush = BoardTheme.LineBrush,
                CornerRadius = new CornerRadius(4)
            };
            swatch.PointerEntered += (_, _) => swatch.BorderThickness = new Thickness(2);
            swatch.PointerExited += (_, _) => swatch.BorderThickness = new Thickness(1);
            ToolTipService.SetToolTip(swatch, custom ? "修改这一色" : hex);
            if (custom && named is { } palette)
            {
                ColorPicker picker = new()
                {
                    IsAlphaEnabled = false,
                    IsHexInputVisible = true,
                    Color = MainViewModel.BrushFromHex(hex).Color
                };
                Flyout flyout = new() { Content = picker };
                picker.ColorChanged += (_, args) =>
                {
                    if (palette.Colors.Count <= slot) return;
                    palette.Colors[slot] = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
                    _settings.CustomPalette = palette.Colors;
                    swatch.Background = new SolidColorBrush(args.NewColor);
                    if (CurrentProject is { } project)
                    {
                        project.CustomPalette = [..palette.Colors];
                        project.CustomPalettes = _settings.CustomPalettes;
                    }
                    ColorPalette.Use("Custom", palette.Colors);
                    foreach (SubjectBoard subject in ViewModel.Subjects)
                        subject.AccentBrush = MainViewModel.BrushFromHex(ColorPalette.ResolveAccent(subject.AccentHex, subject.IsAccentExplicit, false));
                    _refreshSubjectAutofill?.Invoke();
                    BuildTiles();
                    ScheduleSave();
                };
                swatch.Tapped += (_, _) => flyout.ShowAt(swatch);
            }
            PaletteSwatchRow.Children.Add(swatch);
        }
    }

    private void NewCustomPalette_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<string> source = ColorPalette.ActiveSwatches;
        List<string> colors = (source.Count == 9 ? source : ColorPalette.Presets).ToList();
        int number = 1;
        while (_settings.CustomPalettes.Any(palette => palette.Name == $"自定义{number}")) number++;
        NamedPalette created = new() { Name = $"自定义{number}", Colors = colors };
        _settings.CustomPalettes.Add(created);
        _settings.CustomPalette = colors;
        _settings.Palette = created.Name;
        RememberAppearance();
        ApplyPalette();
        BuildTiles();
        ScheduleSave();
    }

    private void InstallTrayIcon()
    {
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _tray = new TrayIcon(hwnd, () => DesktopTilesVisible);
        _tray.Command += command => DispatcherQueue.TryEnqueue(() => HandleTrayCommand(command));
    }

    private void ShowTrayMenu()
    {
        TrayMenuWindow.Show(DesktopTilesVisible, command => DispatcherQueue.TryEnqueue(() =>
        {
            switch (command)
            {
                case TrayIcon.CommandOpen:
                    AppWindow.Show();
                    Activate();
                    SingleInstanceService.BringToForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
                    break;
                case TrayIcon.CommandShowTiles:
                    bool changed = !_settings.DesktopTilesEnabled;
                    _settings.DesktopTilesEnabled = true;
                    SetDesktopTilesHidden(false);
                    SyncDesktopTiles();
                    if (changed) ScheduleSave();
                    break;
                case TrayIcon.CommandHideTiles:
                    _settings.DesktopTilesEnabled = false;
                    SyncDesktopTiles();
                    ScheduleSave();
                    break;
                default:
                    HandleTrayCommand(command);
                    break;
            }
        }));
    }

    private void HandleTrayCommand(int command)
    {
        switch (command)
        {
            case TrayIcon.CommandMenu:
                ShowTrayMenu();
                break;
            case TrayIcon.CommandOpen:
                AppWindow.Show();
                Activate();
                SingleInstanceService.BringToForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
                break;
            case TrayIcon.CommandShowTiles:
                RunAfterEditAuth(() =>
                {
                    bool changed = !_settings.DesktopTilesEnabled;
                    _settings.DesktopTilesEnabled = true;
                    SetDesktopTilesHidden(false);
                    SyncDesktopTiles();
                    if (changed) ScheduleSave();
                });
                break;
            case TrayIcon.CommandHideTiles:
                RunAfterEditAuth(() => { _settings.DesktopTilesEnabled = false; SyncDesktopTiles(); ScheduleSave(); });
                break;
            case TrayIcon.CommandSettings:
                AppWindow.Show();
                Activate();
                _ = TryShowSettingsAsync("General");
                break;
            case TrayIcon.CommandRestart:
                RestartFromTray();
                break;
            case TrayIcon.CommandExit:
                _allowClose = true;
                Close();
                break;
        }
    }

    private void StartNoiseMonitoring()
    {
        if (ShouldSuspendNoise) { RefreshNoiseSuspension(); return; }
        _noiseMonitor.IntervalSeconds = _settings.NoiseIntervalSeconds;
        _noiseMonitor.CalibrationOffsetDb = _settings.MicrophoneCalibrationDb;
        MicrophoneStatusInfoBar.Severity = InfoBarSeverity.Informational;
        MicrophoneStatusInfoBar.Message = "正在启动输入设备…";
        _noiseAlertGate.Reset();
        _noiseAlertPlayer.Volume = (float)Math.Clamp(_settings.NoiseAlertVolume, 0, 1);
        _noiseMonitor.Start(_settings.MicrophoneDeviceId);
        if (_settings.NoiseAlertEnabled) PrepareNoiseAlert();
    }

    private void RefreshMicrophoneDevices_Click(object sender, RoutedEventArgs e) => RefreshMicrophoneDevices();

    private void RefreshMicrophoneDevices()
    {
        _refreshingDevices = true;
        try
        {
            var devices = NoiseMonitorService.GetDevices();
            // 保留失联设备的选择，避免悄悄切换到另一支未经校准的麦克风。
            if (!devices.Any(device => device.Id == _settings.MicrophoneDeviceId))
                devices.Add(new(_settings.MicrophoneDeviceId, "已选择的设备不可用（请选择其他输入设备）"));
            MicrophoneDeviceComboBox.DisplayMemberPath = "Name";
            MicrophoneDeviceComboBox.ItemsSource = devices;
            MicrophoneDeviceComboBox.SelectedItem = devices.First(device => device.Id == _settings.MicrophoneDeviceId);
        }
        catch (Exception exception) { MicrophoneStatusInfoBar.Message = exception.Message; }
        finally { _refreshingDevices = false; }
        if (_isLoaded) StartNoiseMonitoring();
    }

    private void MicrophoneDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _refreshingDevices || MicrophoneDeviceComboBox.SelectedItem is not MicrophoneDevice device) return;
        _settings.MicrophoneDeviceId = device.Id;
        _settings.MicrophoneCalibrationDb = 0;
        MicrophoneCalibrationLabel.Text = "校准偏移 · 0 dB（请重新校准）";
        StartNoiseMonitoring();
        ScheduleSave();
    }

    private void NoiseIntervalSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (NoiseIntervalLabel is not null) NoiseIntervalLabel.Text = $"检测间隔 · {e.NewValue:0.0} 秒";
        if (!_isLoaded) return;
        _settings.NoiseIntervalSeconds = Math.Round(e.NewValue, 1);
        _noiseMonitor.IntervalSeconds = _settings.NoiseIntervalSeconds;
        ScheduleSave();
    }

    private void NoiseThresholdSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (NoiseThresholdLabel is not null) NoiseThresholdLabel.Text = $"吵闹阈值 · {e.NewValue:0} dB";
        if (!_isLoaded) return;
        _settings.NoiseThresholdDb = e.NewValue;
        ScheduleSave();
    }

    private void NoiseAlertToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        _settings.NoiseAlertEnabled = NoiseAlertToggle.IsOn;
        _noiseAlertGate.Reset();
        if (_settings.NoiseAlertEnabled) PrepareNoiseAlert();
        else _noiseAlertPlayer.Dispose();
        ScheduleSave();
    }

    private void NoiseAlertVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (NoiseAlertVolumeLabel is not null) NoiseAlertVolumeLabel.Text = $"提示音音量 · {e.NewValue:0}%";
        if (!_isLoaded) return;
        _settings.NoiseAlertVolume = Math.Clamp(e.NewValue / 100, 0, 1);
        _noiseAlertPlayer.Volume = (float)_settings.NoiseAlertVolume;
        ScheduleSave();
    }

    private void CalibrateMicrophone_Click(object sender, RoutedEventArgs e)
    {
        if (!_noiseMonitor.TryCalibrate(CalibrationTargetBox.Value))
        {
            MicrophoneStatusInfoBar.Severity = InfoBarSeverity.Warning;
            MicrophoneStatusInfoBar.Message = "请填写 20–120 dB 的环境音量，并等待麦克风产生有效读数后再校准。";
            return;
        }
        _settings.CalibrationTargetDb = CalibrationTargetBox.Value;
        _settings.MicrophoneCalibrationDb = _noiseMonitor.CalibrationOffsetDb;
        MicrophoneCalibrationLabel.Text = $"校准偏移 · {_settings.MicrophoneCalibrationDb:+0.0;-0.0;0} dB";
        ScheduleSave();
    }

    private void UpdateNoiseDisplay(double level)
    {
        if (!_isLoaded || _noiseSuspended || ShouldSuspendNoise) return;
        bool noisy = level >= _settings.NoiseThresholdDb;
        string state = noisy ? "吵闹" : level < Math.Min(45, _settings.NoiseThresholdDb) ? "安静" : "适中";
        // 正常读数只有数字在变：数字框定宽居中，单位与状态是独立文本，状态固定两字，宽度不变。
        NoiseText.Visibility = Visibility.Visible;
        NoiseText.Text = $"{level:0}";
        NoiseStatusText.Text = $"dB · {state}";
        MicrophoneStatusInfoBar.Severity = noisy ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        MicrophoneStatusInfoBar.Message = $"麦克风工作正常 · {level:0.0} dB";
    }

    private void PrepareNoiseAlert()
    {
        try { _noiseAlertPlayer.Prepare(); }
        catch (Exception exception) { MicrophoneStatusInfoBar.Message = $"提示音设备不可用：{exception.Message}"; }
    }

    /// <summary>
    /// 取出当前电平并放行下一次入队。清空标记之后如果又写入了更新的采样，补排一次，
    /// 否则那一次超阈值会因为标记还没清掉而被丢掉。
    /// </summary>
    private void PublishNoiseAlert()
    {
        double seen = BitConverter.Int64BitsToDouble(Interlocked.Read(ref _pendingNoiseBits));
        Interlocked.Exchange(ref _noiseAlertQueued, 0);
        ProcessNoiseAlert(seen);
        if (Interlocked.Read(ref _pendingNoiseBits) == BitConverter.DoubleToInt64Bits(seen)) return;
        if (Interlocked.CompareExchange(ref _noiseAlertQueued, 1, 0) != 0) return;
        if (!DispatcherQueue.TryEnqueue(PublishNoiseAlert))
            Interlocked.Exchange(ref _noiseAlertQueued, 0);
    }

    private void ProcessNoiseAlert(double level)
    {
        if (!_isLoaded || _noiseSuspended || ShouldSuspendNoise) return;
        if (_noiseAlertGate.ShouldPlay(level, _settings.NoiseThresholdDb, _settings.NoiseAlertEnabled, _noiseAlertClock.Elapsed.TotalSeconds))
            PlayNoiseAlert();
    }

    private void PreviewNoiseAlert_Click(object sender, RoutedEventArgs e)
    {
        _noiseAlertGate.Reset();
        _noiseAlertGate.ShouldPlay(_settings.NoiseThresholdDb, _settings.NoiseThresholdDb, true, _noiseAlertClock.Elapsed.TotalSeconds);
        PlayNoiseAlert();
    }

    private void PlayNoiseAlert()
    {
        try { _noiseAlertPlayer.Play(); }
        catch (Exception exception)
        {
            MicrophoneStatusInfoBar.Severity = InfoBarSeverity.Warning;
            MicrophoneStatusInfoBar.Message = $"提示音播放失败：{exception.Message}";
        }
    }

    private void WeatherAlertsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        _settings.ShowWeatherAlerts = WeatherAlertsToggle.IsOn;
        DisplayWeather();
        ScheduleSave();
    }

    private void DisplayWeather()
    {
        if (_lastWeather is not WeatherSnapshot snapshot) return;
        string alerts = _settings.ShowWeatherAlerts ? string.Join("；", snapshot.Alerts.Select(alert => alert.Title)) : "";
        WeatherText.Text = $"{snapshot.Condition}  {snapshot.TemperatureCelsius:0.#}°C" + (alerts.Length > 0 ? $" · {alerts}" : "");
        ToolTipService.SetToolTip(WeatherText, string.Join("\n\n", snapshot.Alerts.Select(alert => $"{alert.Title}\n{alert.Detail}")));
        WeatherAlertsText.Text = _settings.ShowWeatherAlerts
            ? (snapshot.Alerts.Count == 0 ? "当前地区暂无预警" : string.Join("\n\n", snapshot.Alerts.Select(alert => $"{alert.Title}\n{alert.Detail}")))
            : "已关闭预警显示";
    }

    private async void RefreshWeatherButton_Click(object sender, RoutedEventArgs e) => await RefreshWeatherAsync();

    private async Task RefreshWeatherAsync()
    {
        WeatherStatusText.Text = "正在刷新…";
        try
        {
            WeatherSnapshot snapshot = await _weatherService.GetCurrentAsync(_settings.WeatherCityCode);
            _lastWeather = snapshot;
            DisplayWeather();
            WeatherStatusText.Text = $"更新于 {DateTime.Now:HH:mm}";
            if (!_weatherTimer.IsEnabled) _weatherTimer.Start();
        }
        catch (Exception exception)
        {
            _lastWeather = null;
            WeatherAlertsText.Text = "预警更新失败，请稍后重试。";
            ToolTipService.SetToolTip(WeatherText, null);
            WeatherText.Text = "天气不可用";
            WeatherStatusText.Text = exception.Message;
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string theme) return;
        RootShell.RequestedTheme = theme switch { "Light" => ElementTheme.Light, "Dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        _settings.Theme = theme;
        RememberAppearance();
        ScheduleSave();
    }

    private async void ChooseWeatherCityButton_Click(object sender, RoutedEventArgs e)
    {
        TextBox searchBox = new() { PlaceholderText = "搜索地区名称" };
        ListView results = new() { Height = 420, SelectionMode = ListViewSelectionMode.Single };
        async Task RefreshResultsAsync() => results.ItemsSource = await _weatherCityCatalog.SearchAsync(searchBox.Text);
        searchBox.TextChanged += async (_, _) => await RefreshResultsAsync();
        await RefreshResultsAsync();
        StackPanel content = new() { Width = 560, Spacing = 10 };
        content.Children.Add(searchBox);
        content.Children.Add(results);
        ContentDialog dialog = new()
        {
            XamlRoot = RootShell.XamlRoot, Title = "选择天气地区", Content = content,
            PrimaryButtonText = "选择", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || results.SelectedItem is not WeatherCity city) return;
        _settings.WeatherCityName = city.Name;
        _settings.WeatherCityCode = city.Code;
        WeatherCityTextBox.Text = city.Name;
        ScheduleSave();
        await RefreshWeatherAsync();
    }

    private void AutoUpdateToggle_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.AutoUpdateEnabled = AutoUpdateToggle.IsOn;
        ScheduleSave();
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(true);

    private async void ViewChangelogButton_Click(object sender, RoutedEventArgs e) => await ShowChangelogAsync();

    /// <summary>更新日志：读取当前更新源最新 Release 的说明，按 Markdown 渲染，可选中复制。</summary>
    private async Task ShowChangelogAsync()
    {
        ReleaseSnapshot? latest;
        try { latest = await _updateService.GetLatestAsync(_settings.UpdateSource); }
        catch (Exception exception)
        {
            await ShowMessageAsync("无法获取更新日志", exception.Message, "知道了");
            return;
        }
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            ScrollViewer scroll = new()
            {
                MaxHeight = 420,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Disabled
            };
            bool hasNotes = !string.IsNullOrWhiteSpace(latest?.Notes);
            scroll.Content = hasNotes
                ? new ChangelogView(latest!.Notes, compact: false, RootShell.ActualTheme)
                : new TextBlock
                {
                    Text = "最新发布没有填写更新说明。",
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                };
            ContentDialog dialog = new()
            {
                XamlRoot = RootShell.XamlRoot,
                Title = latest is null ? "更新日志（当前更新源没有发布）" : $"更新日志 · {latest.Tag}",
                Content = scroll, CloseButtonText = "关闭"
            };
            // 模板读的是这两个资源。直接设 Width 会裁掉按钮行。必须是 double。
            if (hasNotes)
            {
                dialog.Resources["ContentDialogMinWidth"] = 480d;
                dialog.Resources["ContentDialogMaxWidth"] = 560d;
            }
            dialog.RequestedTheme = RootShell.ActualTheme;
            await dialog.ShowAsync();
        }
        finally { _dialogOpen = false; }
    }

    /// <summary>发现新版本的确认弹窗：附上 Release 更新说明，长文本在弹窗内滚动。</summary>
    private async Task<ContentDialogResult> ShowUpdateConfirmAsync(string tag, string prompt, string? notes)
    {
        StackPanel content = new() { Spacing = 12, MinWidth = 320 };
        content.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(notes))
        {
            content.MinWidth = 480;
            content.Children.Add(new TextBlock { Text = $"{tag} 更新内容", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 });
            ScrollViewer scroll = new()
            {
                MaxHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Disabled
            };
            scroll.Content = new ChangelogView(notes, compact: true, RootShell.ActualTheme);
            content.Children.Add(scroll);
        }
        ContentDialog dialog = new()
        {
            XamlRoot = RootShell.XamlRoot, Title = "发现新版本", Content = content,
            PrimaryButtonText = "立即更新", CloseButtonText = "稍后",
            // 默认按钮保持“稍后”：启动时自动检查也会弹出，误按回车不应直接重启更新。
            DefaultButton = ContentDialogButton.Close
        };
        if (!string.IsNullOrWhiteSpace(notes)) dialog.Resources["ContentDialogMaxWidth"] = 560d;
        dialog.RequestedTheme = RootShell.ActualTheme;
        // 窗口不可见时弹框没人能关，还会一直占住 _dialogOpen；直接按“稍后”处理。
        if (!AppWindow.IsVisible) return ContentDialogResult.None;
        // WinUI 同一时间只能显示一个 ContentDialog；重复触发按“取消”处理，避免异步点击直接崩溃。
        if (_dialogOpen) return ContentDialogResult.None;
        _dialogOpen = true;
        try { return await dialog.ShowAsync(); }
        finally { _dialogOpen = false; }
    }

    /// <summary>自动检查更新只在窗口可见时启动一次；静默启动不能弹出不可见的确认框。</summary>
    private void StartAutomaticUpdateCheck()
    {
        if (!_isLoaded || _updateCheckStarted || _silentStart || _layoutProbe || !_settings.AutoUpdateEnabled || _initialView == "verification") return;
        try
        {
            if (!AppWindow.IsVisible) return;
        }
        catch (Exception)
        {
            return;
        }
        _updateCheckStarted = true;
        _ = CheckForUpdatesAsync(false);
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_checkingForUpdates) return;
        _checkingForUpdates = true;
        try
        {
            UpdateStatusText.Text = $"正在检查 {_settings.UpdateSource} Release…";
            await RefreshUpdateSourceHintAsync();
            var latest = await _updateService.GetLatestAsync(_settings.UpdateSource);
            GitHubReleaseUpdate? update = latest is not null && ReleaseUpdateService.IsNewer(latest.Version, typeof(MainWindow).Assembly.GetName().Version!) ? latest.Update : null;
            if (update is null)
            {
                UpdateStatusText.Text = "当前已是最新版，或最新 Release 没有可安装资产。";
                return;
            }
            UpdateStatusText.Text = $"发现 {update.Tag}，正在下载 {update.AssetName}…";
            // GitHub Release 必须带 sha256 digest；Gitee 不提供摘要，只能靠 HTTPS，界面上要提示。
            bool requireDigest = !string.Equals(_settings.UpdateSource, "Gitee", StringComparison.OrdinalIgnoreCase);
            string package = await _updateService.DownloadAsync(update, _dataStore.DataDirectory, default, requireDigest);
            bool portable = System.IO.Path.GetExtension(package).Equals(".zip", StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetExtension(package).Equals(".7z", StringComparison.OrdinalIgnoreCase);
            if (portable) package = await SplitUpdatePackage.NormalizeAsync(package);
            UpdateStatusText.Text = portable ? $"{update.Tag} 便携版已下载，可以自动更新。" : $"{update.Tag} 已下载，等待安装。";
            string prompt = portable
                ? $"已下载 {update.Tag} 便携版。现在保存项目并重启更新吗？程序将自动解压、覆盖旧版本并重新启动，项目和设置会保留。"
                : $"已将 {update.Tag} 下载到软件目录。现在启动安装程序吗？";
            if (!requireDigest) prompt += "\n\n注意：Gitee 源不提供校验摘要，无法验证下载内容是否被篡改。";
            if (await ShowUpdateConfirmAsync(update.Tag, prompt, update.Notes) != ContentDialogResult.Primary)
            {
                // 用户选择稍后：删掉本次下载，避免 updates 目录随每次启动无限累积。
                CleanupDownloadedPackage(package);
                return;
            }
            if (portable)
            {
                UpdateStatusText.Text = "正在校验并解压更新…";
                string configuration = await Task.Run(() => PortableUpdateService.Prepare(package, AppContext.BaseDirectory,
                    System.IO.Path.Combine(_dataStore.DataDirectory, "updates"), Environment.ProcessId));
                PersistProjects();
                if (!await PortableUpdateService.LaunchAsync(configuration))
                {
                    UpdateStatusText.Text = "更新程序未能启动，可能被系统策略拦截。";
                    if (interactive) await ShowMessageAsync("无法启动更新程序", "系统可能阻止了 PowerShell 脚本。请检查安全策略后重试。", "知道了");
                    return;
                }
                // 关闭即隐藏的处理器会拦下这次 Close；更新必须真正退出，脚本才能替换文件并重启。
                _allowClose = true;
                Close();
            }
            else GitHubUpdateService.LaunchInstaller(package);
        }
        catch (Exception exception)
        {
            UpdateStatusText.Text = $"更新检查失败：{exception.Message}";
            if (interactive) await ShowMessageAsync("无法检查更新", exception.Message, "知道了");
        }
        finally { _checkingForUpdates = false; }
    }

    private void LoadPersistentState()
    {
        try
        {
            _library = _projectStore.Load();
            _settings = _library.Settings;
            _settings.Widgets ??= [];
            _settings.CustomizedDockedWidgets ??= [];
            if (_settings.DockedWidgetLayoutVersion < 2)
            {
                foreach (string key in new[] { "SplitClock", "SplitComponents", "ClockModeClock", "ClockModeComponents" })
                    _settings.Widgets.Remove(key);
                _settings.CustomizedDockedWidgets.Clear();
                _settings.DockedWidgetLayoutVersion = 2;
            }
            _settings.GridStyle = GridAppearance.EffectiveStyle(_settings.GridStyle, false, false);
            // 旧配置缺少自动填充字段或整体为 null 时补齐默认值，保持向后兼容。
            _settings.Autofill ??= new AutofillSettings();
            _settings.Autofill.Subject ??= new SubjectCompletionSettings();
            _settings.Autofill.Homework ??= new HomeworkCompletionSettings();
            _settings.Autofill.Subject.Subjects ??= [];
            _settings.Autofill.Homework.Items ??= [];
            _settings.Autofill.Homework.Blocked ??= [];
            // 旧配置缺少锁定与数据字段时补齐默认值，保持向后兼容。
            _settings.Lock ??= new LockSettings();
            _settings.Data ??= new DataSettings();
            _settings.Data.Backup ??= new BackupSettings();
            _settings.Data.AutoBackup ??= new BackupSettings();
            _settings.CloudSync ??= new CloudSyncSettings();
            if (string.IsNullOrWhiteSpace(_settings.CloudSync.LayoutPolicy)) _settings.CloudSync.LayoutPolicy = LayoutPolicies.Shared;
            // 旧配置缺少本机考试安排或手改数据时补齐默认值。
            _settings.LocalExam ??= new LocalExamSettings();
            _settings.DesktopTileOrder ??= new();
            _settings.DesktopTileOrderIds ??= new();
            _settings.DesktopTilePlacements ??= new();
            _settings.DesktopTileSizes ??= new();
            if (_settings.DesktopTilesZoom is < 0.5 or > 2 || double.IsNaN(_settings.DesktopTilesZoom))
                _settings.DesktopTilesZoom = 1;
            if (_settings.LocalExam.Days is null) _settings.LocalExam.Days = [];
            _settings.LocalExam.Days.RemoveAll(day => day is null);
            foreach (LocalExamDay day in _settings.LocalExam.Days)
                if (day.Segments is null) day.Segments = [];
            _autofill.EnsureBuiltIns();
            _autofill.Prune(DateTime.Now);
            _settings.GridLineThickness = Math.Clamp(_settings.GridLineThickness, .5, 5);
            _settings.GridDotDiameter = Math.Clamp(_settings.GridDotDiameter, 1, 12);
            // 无法识别的再次启动行为回到“提示实例重复”。
            _settings.SecondLaunchAction = BoardSettingsState.NormalizeSecondLaunchAction(_settings.SecondLaunchAction);
            // 字号按整数调节：旧版字号滑块按 0.01 步进留下的小数值（如 20.37）在这里统一收敛。
            _settings.TileBodyFontSize = Math.Round(_settings.TileBodyFontSize, MidpointRounding.AwayFromZero);
            _library.ActiveProjectId = CurrentProject?.Id ?? _library.Projects.OrderByDescending(p => p.LastUsedAt).FirstOrDefault()?.Id;
            ViewModel.ReplaceSubjects(AppDataStore.RestoreSubjects(CurrentProject?.Subjects ?? []));
            LoadClockInk();
            ThemeComboBox.SelectedIndex = _settings.Theme switch { "Light" => 1, "Default" => 2, _ => 0 };
            ColorPalette.Use(_settings.Palette, _settings.CustomPalette);
            NoiseIntervalSlider.Value = Math.Clamp(_settings.NoiseIntervalSeconds, 0.1, 2);
            _settings.NoiseIntervalSeconds = NoiseIntervalSlider.Value;
            NoiseThresholdSlider.Value = Math.Clamp(_settings.NoiseThresholdDb, 20, 120);
            _settings.NoiseThresholdDb = NoiseThresholdSlider.Value;
            NoiseAlertToggle.IsOn = _settings.NoiseAlertEnabled;
            NoiseAlertVolumeSlider.Value = Math.Clamp(_settings.NoiseAlertVolume, 0, 1) * 100;
            _settings.NoiseAlertVolume = NoiseAlertVolumeSlider.Value / 100;
            CalibrationTargetBox.Value = _settings.CalibrationTargetDb;
            MicrophoneCalibrationLabel.Text = $"校准偏移 · {_settings.MicrophoneCalibrationDb:+0.0;-0.0;0} dB";
            WeatherAlertsToggle.IsOn = _settings.ShowWeatherAlerts;
            WeatherCityTextBox.Text = _settings.WeatherCityName;
            IsGridSnappingEnabled = _settings.GridSnappingEnabled;
            GridSnapToggleButton.IsChecked = IsGridSnappingEnabled;
            AutoUpdateToggle.IsOn = _settings.AutoUpdateEnabled;
        }
        catch (Exception exception)
        {
            _storageReady = false;
            ViewModel.ReplaceSubjects([]);
            ReportStorageError("读取项目失败，已停止写入以保护原数据", exception);
        }
    }

    private void ScheduleSave()
    {
        if (!_isLoaded) return;
        // 自动保存关闭后只在退出、手动保存或立即保存时写盘，防止意外损坏来不及挽救；设置改动仍会同步到集控。
        // 计时器照样走：桌面磁贴和看板上的另一份内容按这个节拍刷新，关闭自动保存时到点不写盘。
        if (!_settings.AutoSaveEnabled) RequestCloudLayoutSync();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveStateNow()
    {
        if (!_storageReady || _skipSaveOnClose) return;
        try
        {
            _settings.GridSnappingEnabled = IsGridSnappingEnabled;
            _settings.AutoUpdateEnabled = AutoUpdateToggle.IsOn;
            CaptureCurrentProject();
            _library.Settings = _settings;
            _projectStore.Save(_library);
            // 自动保存也要把改动送到集控；内容没变时同步服务会直接跳过。
            if (!_skipSaveOnClose && _isLoaded) RequestCloudSync();
        }
        catch (Exception exception)
        {
            ReportStorageError("自动保存失败", exception);
        }
    }

    private void FullScreenButton_Click(object sender, RoutedEventArgs e)
    {
        // 考试期间用户主动切换全屏后，考试结束不再把用户的选择强行改回去。
        if (_examActive) _examForcedFullScreen = false;
        SetFullScreen(!_isFullScreen);
    }

    private void RootShell_GlobalPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // 触控点选的组件外框：点到组件以外就收起；点回组件则保留，方便接着拖或抓缩放箭头。
        // 只在编辑态处理，且交互层的按下处理先于这里执行并置位标记，所以这里只需读标记。
        bool insideWidget = _widgetTouchPressInside;
        _widgetTouchPressInside = false;
        if (_isEditing && !insideWidget && _clearWidgetTouchSelection is not null)
            _clearWidgetTouchSelection();
        if (_isEditing || !_isFullScreen) return;
        // 子控件可能接管指针且不再把释放事件路由到根容器；新的按下必须能覆盖陈旧状态。
        _globalGesturePointerId = e.Pointer.PointerId;
        _globalGestureStart = e.GetCurrentPoint(RootShell).Position;
    }

    private void RootShell_GlobalPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_globalGesturePointerId != e.Pointer.PointerId) return;
        Point current = e.GetCurrentPoint(RootShell).Position;
        double distance = Math.Sqrt(Math.Pow(current.X - _globalGestureStart.X, 2) + Math.Pow(current.Y - _globalGestureStart.Y, 2));
        if (distance < 8) return;
        ShowFullScreenExitHint();
        _globalGesturePointerId = null;
    }

    private void RootShell_GlobalPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_globalGesturePointerId == e.Pointer.PointerId) _globalGesturePointerId = null;
    }

    private void ShowFullScreenExitHint()
    {
        if (_isEditing || !_isFullScreen) return;
        _showFullScreenExitHint = true;
        FullScreenButton.Background = FullScreenHintBrush;
        FullScreenButton.Foreground = BoardTheme.TextBrush;
        ApplyToolbarSettings();
        _fullScreenLabelTimer.Stop();
        _fullScreenLabelTimer.Start();
    }

    private void HideFullScreenExitHint()
    {
        _fullScreenLabelTimer.Stop();
        _showFullScreenExitHint = false;
        FullScreenButton.ClearValue(Control.BackgroundProperty);
        FullScreenButton.Foreground = BoardTheme.TextBrush;
        ApplyToolbarSettings();
    }

    private void SetFullScreen(bool isFullScreen)
    {
        if (_appWindow is null || _isFullScreen == isFullScreen) return;
        _appWindow.SetPresenter(isFullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        _isFullScreen = isFullScreen;
        FullScreenIcon.Glyph = isFullScreen ? FluentGlyphs.ExitFullScreen : FluentGlyphs.FullScreen;
        AutomationProperties.SetName(FullScreenButton, isFullScreen ? "退出全屏" : "进入全屏");
        HideFullScreenExitHint();
    }

    private void RootShell_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        if (_isEditing) FinishEditing(); else if (_isFullScreen) SetFullScreen(false);
        e.Handled = true;
    }

    private void RootShell_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyDisplayLayout();
        RenderBoardBanner();
        ApplyToolbarSettings();
        RecordToolbarActivity(false);
        RefreshAppearancePreviews();
    }

    private async Task<ContentDialogResult> ShowConfirmAsync(string title, string message)
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootShell.XamlRoot, Title = title, Content = message,
            PrimaryButtonText = "确定", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
        };
        // WinUI 同一时间只能显示一个 ContentDialog；重复触发按“取消”处理，避免异步点击直接崩溃。
        if (_dialogOpen) return ContentDialogResult.None;
        _dialogOpen = true;
        try { return await dialog.ShowAsync(); }
        finally { _dialogOpen = false; }
    }

    private async Task ShowMessageAsync(string title, string message, string closeText)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        ContentDialog dialog = new() { XamlRoot = RootShell.XamlRoot, Title = title, Content = message, CloseButtonText = closeText };
        try { await dialog.ShowAsync(); }
        finally { _dialogOpen = false; }
    }
}
