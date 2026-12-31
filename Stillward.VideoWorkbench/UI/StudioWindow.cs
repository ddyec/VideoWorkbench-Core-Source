using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace Stillward.VideoWorkbench;

public sealed partial class StudioWindow : Window
{
    private sealed record OperationDefinition(
        string Id,
        string Label,
        string Glyph,
        string Group,
        string Description,
        string Note,
        bool SupportsBatch,
        bool UsesVideoPreview);

    private sealed record MergePreviewEntry(string Path, Button Button, Border Surface, Border Badge, TextBlock Metadata);

    private static readonly string[] VideoExtensions = { ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".ts", ".flv", ".wmv" };
    private static readonly string[] AudioExtensions = { ".mp3", ".m4a", ".wav", ".flac", ".aac", ".ogg", ".opus", ".wma" };
    private static readonly string[] SubtitleExtensions = { ".srt", ".ass", ".ssa", ".vtt" };
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };

    private static readonly OperationDefinition[] Operations =
    {
        // 剪辑与合成
        new("trim", "截取与分段", "\ue8c6", "剪辑与合成",
            "极速无损剪切、精准剪辑、删去中间片段，或多段同时导出与精华拼接。",
            "支持快捷键 Space 播放/暂停、I 设起点、O 设终点、←/→ 微调时间。无损剪切无需重编码，秒级完成。",
            SupportsBatch: false, UsesVideoPreview: true),
        new("merge", "多视频合并", "\ue8f1", "剪辑与合成",
            "按列表顺序合并多个视频；支持极速无损拼接、模糊背景竖转横与平滑转场。",
            "兼容合并会自动检测无音轨素材并补齐静音轨，不再报错。同参数素材可选无损合并极速直出。",
            SupportsBatch: false, UsesVideoPreview: true),
        new("transform", "变速 / 裁剪 / 旋转", "\ue7a8", "剪辑与合成",
            "画面可视化拖框裁剪、0.25x–8x 变速、旋转镜像、倒放及亮度/对比度/饱和度微调。",
            "在预览画面上直接拖拽裁剪框即可精准裁切；批量添加多个视频可一键应用相同的变速或旋转。",
            SupportsBatch: true, UsesVideoPreview: true),

        // 画面与文字
        new("text", "多图层文字与字幕", "\ue8d2", "画面与文字",
            "添加多条独立时间轴的文字图层、半透明底框与淡入淡出，或硬烧录 SRT/ASS 字幕。",
            "直接在画面中拖拽文字调整坐标，支持九宫格快捷对齐，还可将多条文字一键导出为 SRT 字幕。",
            SupportsBatch: false, UsesVideoPreview: true),
        new("erase", "区域打码 / 去水印", "\ue7a7", "画面与文字",
            "直接在画面上框选多个矩形区域，进行高斯模糊、马赛克、智能去台标或纯色遮盖。",
            "支持同时添加多个独立时间段的遮挡区域；智能去台标使用周围像素插值修复小水印。",
            SupportsBatch: false, UsesVideoPreview: true),
        new("snapshot", "封面截帧与总览墙", "\ue722", "画面与文字",
            "高清截取当前预览帧作封面、按时间间隔批量抽帧，或一键生成多宫格缩略图总览墙。",
            "支持 PNG、JPG、WebP 格式，批量添加视频可同时为多个视频生成缩略图总览墙。",
            SupportsBatch: true, UsesVideoPreview: true),

        // 音频处理
        new("extract", "导出音轨", "\ue8d6", "音频处理",
            "从视频中快速提取音频，支持原始音轨无损直出、常用格式转码与响度标准化。",
            "支持批量拖入多个视频一键提取音轨；开启“仅导出区间”可只分离某段声音。",
            SupportsBatch: true, UsesVideoPreview: false),
        new("replace", "音轨替换与混音", "\ue8ee", "音频处理",
            "保留原画无损直通，完全替换音轨、保留人声混入 BGM 背景音乐，或一键移除视频声音。",
            "混音模式支持独立调节原声与 BGM 音量、BGM 自动循环、音画延迟微调与结尾淡出。",
            SupportsBatch: false, UsesVideoPreview: true),
        new("denoise", "音频净化与增强", "\ue720", "音频处理",
            "内置 FFmpeg 频谱降噪、高通去轰鸣、人声增强与响度标准化，并兼容本地 RNNoise AI 引擎。",
            "处理完成后自动绘制降噪前后同刻度波形对比。支持批量添加多个文件队列净化。",
            SupportsBatch: true, UsesVideoPreview: false),

        // 压缩与导出
        new("compress", "智能压缩与转码", "\ue73f", "压缩与导出",
            "按画质或指定目标体积（如 10MB 微信 / 25MB）智能压缩，支持 GPU 硬件加速与超清 GIF 导出。",
            "自动探测 NVIDIA NVENC / Intel QSV / AMD AMF 硬件编码器；支持批量多文件队列压制。",
            SupportsBatch: true, UsesVideoPreview: true)
    };

    private static readonly (string Name, Color Color)[] TextColorPresets =
    {
        ("白色", Color.FromArgb(255, 255, 255, 255)),
        ("黄色", Color.FromArgb(255, 255, 214, 64)),
        ("红色", Color.FromArgb(255, 255, 91, 91)),
        ("青色", Color.FromArgb(255, 73, 205, 255)),
        ("绿色", Color.FromArgb(255, 113, 229, 142)),
        ("黑色", Color.FromArgb(255, 20, 20, 20))
    };

    private readonly JobQueueManager queueManager;
    private readonly AppSettings appSettings;
    private IReadOnlyList<VideoEncoderCapability> availableEncoders = HardwareEncoderDetector.GetCachedOrFallbackEncoders();

    private readonly NavigationView navigation = new NavigationView
    {
        IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsSettingsVisible = true,
        OpenPaneLength = 236.0,
        PaneDisplayMode = NavigationViewPaneDisplayMode.Auto,
        CompactModeThresholdWidth = 680.0,
        ExpandedModeThresholdWidth = 900.0
    };

    private readonly Dictionary<string, NavigationViewItem> navItems = new Dictionary<string, NavigationViewItem>(StringComparer.OrdinalIgnoreCase);
    private NavigationViewItem? queueNavItem;
    private InfoBadge? queueNavBadge;

    private readonly Grid root = new Grid { AllowDrop = true };
    private readonly Border dropOverlay = new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(196, 15, 23, 34)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248)),
        BorderThickness = new Thickness(2.0),
        CornerRadius = new CornerRadius(12.0),
        Margin = new Thickness(20.0),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false
    };

    private readonly Grid pageViewport = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel page = new StackPanel
    {
        Spacing = 18.0,
        Padding = new Thickness(28.0, 20.0, 28.0, 28.0),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly ScrollViewer pageScrollViewer;

    private readonly StackPanel commandArea = new StackPanel
    {
        Spacing = 10.0,
        Padding = new Thickness(28.0, 12.0, 28.0, 16.0)
    };
    private readonly StackPanel commandButtonsRow = new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 10.0
    };

    private readonly StackPanel editable = new StackPanel { Spacing = 18.0 };
    private readonly StackPanel settings = new StackPanel { Spacing = 14.0 };
    private readonly StackPanel files = new StackPanel { Spacing = 8.0 };

    private readonly TextBlock heading = Text("截取与分段", 26.0, semibold: true);
    private readonly TextBlock description = Text("");
    private readonly TextBlock fileCount = Text("尚未添加素材 · 支持直接拖拽视频/音频文件到此窗口", 12.0);
    private readonly TextBlock mediaInfoBanner = Text("", 12.0);
    private readonly Border mediaInfoCard = new Border
    {
        Padding = new Thickness(12.0, 8.0, 12.0, 8.0),
        CornerRadius = new CornerRadius(6.0),
        BorderThickness = new Thickness(1.0),
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock outputLabel = Text("选择保存位置");
    private readonly TextBlock note = Text("", 12.5);

    private readonly Button startNowButton = new Button { Content = "立即处理", MinWidth = 128.0, IsEnabled = false };
    private readonly Button enqueueButton = new Button { Content = "加入队列", MinWidth = 108.0, IsEnabled = false };
    private readonly Button secondaryButton = new Button { Content = "＋ 选择替换/背景音轨", Visibility = Visibility.Collapsed };
    private readonly Button clearFilesButton = new Button { Content = "清空素材", Visibility = Visibility.Collapsed };
    private readonly Button recentFilesButton = new Button { Content = "最近打开 ▾" };
    private readonly Button outputButton = new Button
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left
    };
    private readonly Button resetOutputButton = new Button { Content = "自动命名" };

    // Global non-blocking queue progress strip in bottom command bar
    private readonly Border liveQueueBar = new Border
    {
        Padding = new Thickness(12.0, 8.0, 12.0, 8.0),
        CornerRadius = new CornerRadius(8.0),
        BorderThickness = new Thickness(1.0),
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock liveQueueTitle = Text("", 12.5, semibold: true);
    private readonly TextBlock liveQueueDetail = Text("", 11.5);
    private readonly ProgressBar liveQueueProgress = new ProgressBar { Minimum = 0.0, Maximum = 100.0 };
    private readonly Button liveQueueOpenButton = new Button { Content = "查看队列" };
    private readonly Button liveQueueCancelButton = new Button { Content = "取消当前" };

    private readonly InfoBar result = new InfoBar { IsOpen = false, IsClosable = true };

    private readonly Dictionary<string, Func<object>> values = new Dictionary<string, Func<object>>();
    private readonly List<string> inputs = new List<string>();
    private readonly Dictionary<string, MediaInfo> probedMediaCache = new Dictionary<string, MediaInfo>(StringComparer.OrdinalIgnoreCase);

    private string operation = "trim";
    private string output = "";
    private string batchOutputDirectory = "";
    private bool userPickedOutputManually;
    private bool preserveInputsForNextRender;
    private bool isClosed;
    private string secondary = "";
    private string? activeLiveJobId;
    private long mediaProbeGeneration;
    private CheckBox? cropToggle;
    private bool isColorDialogOpen;

    // Multi-item states for advanced operations
    private readonly List<TrimSegmentItem> trimSegments = new List<TrimSegmentItem>();
    private readonly List<TextLayerItem> textLayers = new List<TextLayerItem>();
    private int selectedTextLayerIndex;
    private string externalSubtitlePath = "";
    private readonly List<EraseRegionItem> eraseRegions = new List<EraseRegionItem>();
    private int selectedEraseRegionIndex;

    // Transform visual crop state
    private bool cropEnabled;
    private int cropX;
    private int cropY;
    private int cropWidth = 640;
    private int cropHeight = 360;
    private double? cropAspectLock;
    private NumberBox? cropXBox;
    private NumberBox? cropYBox;
    private NumberBox? cropWBox;
    private NumberBox? cropHBox;
    private bool updatingCropBoxes;

    // Dynamic operation panels rebuilt when lists change
    private StackPanel? trimSegmentsListPanel;
    private StackPanel? textLayersListPanel;
    private StackPanel? textLayerEditorPanel;
    private TextBlock? subtitlePathLabel;
    private StackPanel? eraseRegionsListPanel;
    private StackPanel? eraseRegionEditorPanel;
    private TextBlock? compressEstimateLabel;
    private NumberBox? snapshotTimestampBox;
    private StackPanel? queuePageListPanel;
    private TextBlock? queueSummaryText;
    private TextBlock? settingsHardwareStatusText;
    private ComboBox? settingsEncoderCombo;

    public StudioWindow()
    {
        appSettings = AppSettingsStore.Load();
        queueManager = new JobQueueManager(appSettings.MaxConcurrentJobs);

        base.Title = "Stillward VideoWorkbench";
        base.SystemBackdrop = new MicaBackdrop();
        base.AppWindow.Resize(new SizeInt32(1340, 920));
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "App.ico");
        if (File.Exists(iconPath))
        {
            base.AppWindow.SetIcon(iconPath);
        }

        InitPreviewInfrastructure();

        root.RequestedTheme = (ElementTheme)appSettings.ThemeIndex;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
        root.ActualThemeChanged += (_, _) => UpdateCaptionTheme();
        root.Loaded += (_, _) => UpdateCaptionTheme();
        root.DragOver += OnRootDragOver;
        root.DragLeave += (_, _) => dropOverlay.Visibility = Visibility.Collapsed;
        root.Drop += OnRootDropAsync;
        root.KeyDown += OnRootKeyDown;

        // Custom Title Bar
        Grid titleBar = new Grid
        {
            Height = 42.0,
            Padding = new Thickness(16.0, 0.0, 160.0, 0.0)
        };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        StackPanel identity = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10.0,
            VerticalAlignment = VerticalAlignment.Center
        };
        string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "App.png");
        if (File.Exists(pngPath))
        {
            identity.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri(pngPath)),
                Width = 22.0,
                Height = 22.0
            });
        }
        identity.Children.Add(Text("Stillward VideoWorkbench", 13.0, semibold: true));
        titleBar.Children.Add(identity);

        root.Children.Add(titleBar);
        base.ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);

        // Build grouped NavigationView items
        BuildNavigationMenu();

        pageViewport.Children.Add(page);
        pageScrollViewer = new ScrollViewer
        {
            Content = pageViewport,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        BuildLiveQueueBar();

        Grid contentGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto }
            }
        };
        contentGrid.Children.Add(pageScrollViewer);

        startNowButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        ToolTipService.SetToolTip(startNowButton, "立即提交任务到后台处理 (Ctrl+Enter)");
        ToolTipService.SetToolTip(enqueueButton, "添加到后台队列并可继续准备下一个任务");
        commandButtonsRow.Children.Add(startNowButton);
        commandButtonsRow.Children.Add(enqueueButton);

        commandArea.Children.Add(commandButtonsRow);
        commandArea.Children.Add(liveQueueBar);
        commandArea.Children.Add(result);
        Grid.SetRow(commandArea, 1);
        contentGrid.Children.Add(commandArea);

        navigation.Content = contentGrid;
        Grid.SetRow(navigation, 1);
        root.Children.Add(navigation);

        // Drag-and-drop visual overlay
        StackPanel dropHintStack = new StackPanel
        {
            Spacing = 10.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        dropHintStack.Children.Add(new FontIcon { Glyph = "\ue896", FontSize = 42.0, Foreground = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248)) });
        TextBlock dropTitle = Text("松开即可导入媒体文件", 20.0, semibold: true);
        dropTitle.Foreground = new SolidColorBrush(Colors.White);
        dropTitle.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock dropSub = Text("支持视频、音频与字幕文件（支持一次拖入多个文件批量处理）", 13.0);
        dropSub.Foreground = new SolidColorBrush(Color.FromArgb(220, 210, 224, 238));
        dropSub.HorizontalAlignment = HorizontalAlignment.Center;
        dropHintStack.Children.Add(dropTitle);
        dropHintStack.Children.Add(dropSub);
        dropOverlay.Child = dropHintStack;
        Grid.SetRowSpan(dropOverlay, 2);
        root.Children.Add(dropOverlay);

        mediaInfoCard.Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 26, 32, 40));
        mediaInfoCard.BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 54, 64, 76));
        mediaInfoCard.Child = mediaInfoBanner;

        base.Content = root;

        // Wire events
        navigation.SelectionChanged += OnNavigationSelectionChanged;
        startNowButton.Click += (_, _) => SubmitCurrentJob(switchToQueueIfBatch: false);
        enqueueButton.Click += (_, _) => SubmitCurrentJob(switchToQueueIfBatch: false, showEnqueuedNotice: true);
        secondaryButton.Click += async (_, _) => await PickInputAsync(audioOnly: true);
        clearFilesButton.Click += (_, _) =>
        {
            inputs.Clear();
            secondary = "";
            output = "";
            batchOutputDirectory = "";
            userPickedOutputManually = false;
            externalSubtitlePath = "";
            if (subtitlePathLabel != null) subtitlePathLabel.Text = "未加载外部字幕";
            trimSegments.Clear();
            RebuildTrimSegmentsList();
            cropEnabled = false;
            cropAspectLock = null;
            if (cropToggle != null) cropToggle.IsChecked = false;
            RenderFiles();
            UpdateStart();
            UpdateCompressSizeEstimate();
        };
        recentFilesButton.Click += (_, _) => ShowRecentFilesFlyout();
        outputButton.Content = outputLabel;
        outputButton.Click += async (_, _) => await PickOutputAsync();
        resetOutputButton.Click += (_, _) =>
        {
            userPickedOutputManually = false;
            batchOutputDirectory = "";
            RefreshAutoOutputPath();
            UpdateStart();
        };

        Action onQueueChangedHandler = () => { if (!isClosed) DispatcherQueue.TryEnqueue(OnQueueChangedUi); };
        Action<QueuedJob> onJobUpdatedHandler = job => { if (!isClosed) DispatcherQueue.TryEnqueue(() => OnJobUpdatedUi(job)); };
        Action<QueuedJob> onJobCompletedHandler = job => { if (!isClosed) DispatcherQueue.TryEnqueue(() => OnJobCompletedUi(job)); };
        queueManager.QueueChanged += onQueueChangedHandler;
        queueManager.JobUpdated += onJobUpdatedHandler;
        queueManager.JobCompleted += onJobCompletedHandler;

        base.Closed += (_, _) =>
        {
            isClosed = true;
            queueManager.QueueChanged -= onQueueChangedHandler;
            queueManager.JobUpdated -= onJobUpdatedHandler;
            queueManager.JobCompleted -= onJobCompletedHandler;
            queueManager.Dispose();
            StopVideoPreview();
            CancelWaveformLoad();
        };

        // Start async hardware encoder probe in background
        _ = ProbeHardwareEncodersAsync();

        // Select initial operation ("trim")
        navigation.SelectedItem = navItems["trim"];
    }

    private void BuildNavigationMenu()
    {
        navigation.PaneHeader = new TextBlock
        {
            Text = "媒体处理工作台",
            FontSize = 12.0,
            Opacity = 0.65,
            Margin = new Thickness(16.0, 10.0, 0.0, 8.0)
        };

        string? currentGroup = null;
        foreach (OperationDefinition op in Operations)
        {
            if (op.Group != currentGroup)
            {
                currentGroup = op.Group;
                navigation.MenuItems.Add(new NavigationViewItemHeader { Content = currentGroup });
            }
            NavigationViewItem item = new NavigationViewItem
            {
                Content = op.Label,
                Tag = op.Id,
                Icon = new FontIcon { Glyph = op.Glyph }
            };
            navItems[op.Id] = item;
            navigation.MenuItems.Add(item);
        }

        navigation.MenuItems.Add(new NavigationViewItemSeparator());
        queueNavBadge = new InfoBadge { Value = 0, Visibility = Visibility.Collapsed };
        queueNavItem = new NavigationViewItem
        {
            Content = "任务队列",
            Tag = "queue",
            Icon = new FontIcon { Glyph = "\ue8fd" },
            InfoBadge = queueNavBadge
        };
        navItems["queue"] = queueNavItem;
        navigation.MenuItems.Add(queueNavItem);
    }

    private void BuildLiveQueueBar()
    {
        liveQueueBar.Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 25, 30, 38));
        liveQueueBar.BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 56, 66, 78));

        Grid grid = new Grid { ColumnSpacing = 12.0, RowSpacing = 6.0 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        StackPanel textStack = new StackPanel { Spacing = 2.0 };
        liveQueueDetail.Opacity = 0.78;
        textStack.Children.Add(liveQueueTitle);
        textStack.Children.Add(liveQueueDetail);
        grid.Children.Add(textStack);

        StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, VerticalAlignment = VerticalAlignment.Center };
        liveQueueOpenButton.Click += (_, _) =>
        {
            if (queueNavItem != null) navigation.SelectedItem = queueNavItem;
        };
        liveQueueCancelButton.Click += (_, _) =>
        {
            if (activeLiveJobId != null) queueManager.CancelJob(activeLiveJobId);
        };
        actions.Children.Add(liveQueueOpenButton);
        actions.Children.Add(liveQueueCancelButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        Grid.SetRow(liveQueueProgress, 1);
        Grid.SetColumnSpan(liveQueueProgress, 2);
        grid.Children.Add(liveQueueProgress);

        liveQueueBar.Child = grid;
    }

    private void OnNavigationSelectionChanged(NavigationView _, NavigationViewSelectionChangedEventArgs e)
    {
        if (e.IsSettingsSelected)
        {
            operation = "settings";
            RenderPreferences();
        }
        else if (e.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            if (tag == "queue")
            {
                operation = "queue";
                RenderQueuePage();
            }
            else
            {
                operation = tag;
                RenderOperation();
            }
        }
    }

    private async Task ProbeHardwareEncodersAsync(bool forceRefresh = false)
    {
        try
        {
            IReadOnlyList<VideoEncoderCapability> encoders = await HardwareEncoderDetector.GetAvailableEncodersAsync(forceRefresh);
            availableEncoders = encoders;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (operation == "settings")
                {
                    RefreshSettingsHardwareUi();
                }
            });
        }
        catch
        {
        }
    }

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "导入到 Stillward VideoWorkbench";
            e.DragUIOverride.IsCaptionVisible = true;
            dropOverlay.Visibility = Visibility.Visible;
        }
    }

    private async void OnRootDropAsync(object sender, DragEventArgs e)
    {
        dropOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        try
        {
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            List<string> droppedFiles = items.OfType<StorageFile>().Select(f => f.Path).Where(File.Exists).ToList();
            if (droppedFiles.Count == 0) return;

            List<string> subFiles = droppedFiles.Where(p => SubtitleExtensions.Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();
            List<string> mediaFiles = droppedFiles.Where(IsSupportedMediaPath).ToList();

            if (subFiles.Count == 0 && mediaFiles.Count == 0)
            {
                ShowNotice("不支持的文件格式", "请拖入常见视频（MP4/MKV/MOV/AVI/WebM）、音频或字幕（SRT/ASS）文件。", InfoBarSeverity.Warning);
                return;
            }

            // If user dropped on Queue/Settings, automatically switch to an appropriate tool AFTER validating file types
            if (operation is "queue" or "settings")
            {
                string targetOp = mediaFiles.Count == 0 && subFiles.Count > 0
                    ? "text"
                    : (IsAudioPath(mediaFiles[0]) ? "denoise" : "trim");
                operation = targetOp;
                navigation.SelectedItem = navItems[targetOp];
            }

            // Handle subtitle file dropped onto Text Overlay page
            if (operation == "text" && subFiles.Count > 0)
            {
                externalSubtitlePath = subFiles[0];
                if (subtitlePathLabel != null) subtitlePathLabel.Text = $"已加载字幕：{Path.GetFileName(externalSubtitlePath)}";
                if (mediaFiles.Count == 0) return;
            }

            // Handle audio file dropped onto Replace/Mix page (works whether video is already loaded or not)
            if (operation == "replace" && mediaFiles.Count > 0 && mediaFiles.All(IsAudioPath))
            {
                secondary = mediaFiles[0];
                AppSettingsStore.AddRecentFile(secondary);
                RenderFiles();
                UpdateStart();
                return;
            }

            if (!OperationAcceptsAudioAsPrimary(operation))
            {
                mediaFiles = mediaFiles.Where(p => !IsAudioPath(p)).ToList();
                if (mediaFiles.Count == 0)
                {
                    ShowNotice("当前工具需要视频文件", "此功能仅支持导入视频文件；如需处理纯音频，请切换到“截取与分段”或“音频净化与增强”。", InfoBarSeverity.Warning);
                    return;
                }
            }

            ApplyImportedFiles(mediaFiles, append: operation == "merge" || GetCurrentOp().SupportsBatch);
        }
        catch (Exception ex)
        {
            Error("拖放导入失败：" + ex.Message);
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (root.XamlRoot == null) return;

        // Ignore global shortcuts when a ContentDialog or popup (e.g. ColorPicker / ComboBox dropdown) is open
        foreach (Microsoft.UI.Xaml.Controls.Primitives.Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot))
        {
            if (popup.Child is ContentDialog || popup.IsLightDismissEnabled)
            {
                return;
            }
        }

        bool ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        bool alt = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & CoreVirtualKeyStates.Down) != 0;
        bool shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
        if (alt) return;

        object? focused = FocusManager.GetFocusedElement(root.XamlRoot);
        bool inTextInput = IsInsideTextOrInputControl(focused as DependencyObject);

        if (ctrl && e.Key == VirtualKey.O && operation is not ("queue" or "settings"))
        {
            e.Handled = true;
            _ = PickInputAsync(audioOnly: false);
            return;
        }
        if (ctrl && e.Key == VirtualKey.Enter && startNowButton.IsEnabled && operation is not ("queue" or "settings"))
        {
            if (focused is TextBox { AcceptsReturn: true }) return;
            e.Handled = true;
            SubmitCurrentJob(switchToQueueIfBatch: false);
            return;
        }

        if (ctrl || inTextInput) return;
        if (previewPlayer == null || mediaDurationSeconds <= 0.0) return;

        switch (e.Key)
        {
            case VirtualKey.Space:
                TogglePreviewPlayback();
                e.Handled = true;
                break;
            case VirtualKey.I when operation is "trim" or "text" or "erase":
                SetRangePointFromPlayhead(isStart: true);
                e.Handled = true;
                break;
            case VirtualKey.O when operation is "trim" or "text" or "erase":
                SetRangePointFromPlayhead(isStart: false);
                e.Handled = true;
                break;
            case VirtualKey.Left:
                NudgePreviewPosition(shift ? -0.1 : -1.0);
                e.Handled = true;
                break;
            case VirtualKey.Right:
                NudgePreviewPosition(shift ? 0.1 : 1.0);
                e.Handled = true;
                break;
        }
    }

    private static bool IsInsideTextOrInputControl(DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is TextBox or NumberBox or PasswordBox or RichEditBox or ComboBox or AutoSuggestBox or MediaTransportControls)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private OperationDefinition GetCurrentOp() =>
        Operations.FirstOrDefault(o => o.Id == operation) ?? Operations[0];

    private void ApplyImportedFiles(IReadOnlyList<string> newFiles, bool append)
    {
        if (newFiles.Count == 0) return;
        bool hadInputs = inputs.Count > 0;
        if (!append)
        {
            inputs.Clear();
            inputs.Add(newFiles[0]);
        }
        else
        {
            foreach (string path in newFiles)
            {
                if (operation == "merge" || !inputs.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    inputs.Add(path);
                }
            }
        }

        foreach (string path in newFiles.Take(5))
        {
            AppSettingsStore.AddRecentFile(path);
        }

        if (!append || !hadInputs || string.IsNullOrWhiteSpace(output))
        {
            userPickedOutputManually = false;
            RefreshAutoOutputPath();
        }
        RenderFiles();
        UpdateStart();
    }

    private void ShowRecentFilesFlyout()
    {
        MenuFlyout flyout = new MenuFlyout();
        List<string> recents = AppSettingsStore.Current.RecentFiles
            .Where(File.Exists)
            .Where(p => OperationAcceptsAudioAsPrimary(operation) || !IsAudioPath(p))
            .ToList();
        if (recents.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "暂无适用的最近打开文件", IsEnabled = false });
        }
        else
        {
            foreach (string path in recents)
            {
                MenuFlyoutItem item = new MenuFlyoutItem { Text = Path.GetFileName(path) };
                ToolTipService.SetToolTip(item, path);
                string captured = path;
                item.Click += (_, _) => ApplyImportedFiles(new[] { captured }, append: operation == "merge" || GetCurrentOp().SupportsBatch);
                flyout.Items.Add(item);
            }
            flyout.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem clear = new MenuFlyoutItem { Text = "清空历史记录" };
            clear.Click += (_, _) =>
            {
                appSettings.RecentFiles.Clear();
                AppSettingsStore.Save(appSettings);
            };
            flyout.Items.Add(clear);
        }
        flyout.ShowAt(recentFilesButton);
    }

    private void SendOutputToTool(string filePath, string targetOperation) =>
        SendOutputsToTool(new[] { filePath }, targetOperation);

    private void SendOutputsToTool(IReadOnlyList<string> filePaths, string targetOperation)
    {
        List<string> valid = filePaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        if (valid.Count == 0)
        {
            Error("输出文件不存在或已被移动。");
            return;
        }

        OperationDefinition? targetOpDef = Operations.FirstOrDefault(o => o.Id == targetOperation);
        bool keepMultiple = targetOperation == "merge" || (targetOpDef?.SupportsBatch == true);

        inputs.Clear();
        if (keepMultiple)
        {
            inputs.AddRange(valid);
        }
        else
        {
            inputs.Add(valid[0]);
        }
        secondary = "";
        batchOutputDirectory = "";
        userPickedOutputManually = false;
        AppSettingsStore.AddRecentFile(valid[0]);

        preserveInputsForNextRender = true;
        operation = targetOperation;
        if (navItems.TryGetValue(targetOperation, out NavigationViewItem? item))
        {
            if (ReferenceEquals(navigation.SelectedItem, item))
            {
                RenderOperation();
            }
            else
            {
                navigation.SelectedItem = item;
            }
        }
        else
        {
            RenderOperation();
        }
    }

    private IEnumerable<OperationDefinition> GetCompatibleTargetOperations(string filePath)
    {
        if (IsImagePath(filePath)) return Enumerable.Empty<OperationDefinition>();
        if (IsAudioPath(filePath))
        {
            return Operations.Where(o => OperationAcceptsAudioAsPrimary(o.Id));
        }
        return Operations;
    }

    private MenuFlyout BuildSendToToolFlyout(IReadOnlyList<string> filePaths)
    {
        MenuFlyout flyout = new MenuFlyout();
        string primary = filePaths.FirstOrDefault() ?? "";
        foreach (OperationDefinition op in GetCompatibleTargetOperations(primary))
        {
            MenuFlyoutItem item = new MenuFlyoutItem
            {
                Text = op.Label,
                Icon = new FontIcon { Glyph = op.Glyph }
            };
            string targetId = op.Id;
            item.Click += (_, _) => SendOutputsToTool(filePaths, targetId);
            flyout.Items.Add(item);
        }
        return flyout;
    }

    private void UpdateCaptionTheme()
    {
        AppWindowTitleBar titleBar = base.AppWindow.TitleBar;
        bool light = root.ActualTheme == ElementTheme.Light;
        Color foreground = light ? Colors.Black : Colors.White;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = light ? Colors.DimGray : Colors.LightGray;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = light ? Color.FromArgb(255, 229, 229, 229) : Color.FromArgb(255, 58, 58, 58);
        titleBar.ButtonPressedForegroundColor = light ? Color.FromArgb(255, 96, 96, 96) : Color.FromArgb(255, 208, 208, 208);
        titleBar.ButtonPressedBackgroundColor = light ? Color.FromArgb(255, 217, 217, 217) : Color.FromArgb(255, 50, 50, 50);
    }

    private static TextBlock Text(string text, double size = 14.0, bool semibold = false) => new TextBlock
    {
        Text = text,
        FontSize = size,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static Border Card(UIElement child) => new Border
    {
        Child = child,
        Padding = new Thickness(20.0),
        CornerRadius = new CornerRadius(10.0),
        BorderThickness = new Thickness(1.0),
        Style = (Style)Application.Current.Resources["StudioCardStyle"]
    };

    private static Brush ThemeBrush(string key, Color fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out object resource) && resource is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(fallback);
    }

    private static Button Action(string label, Action action)
    {
        Button button = new Button { Content = label };
        button.Click += (_, _) => action();
        return button;
    }

    private void ResetPageScrollPosition()
    {
        DispatcherQueue.TryEnqueue(() => pageScrollViewer.ChangeView(0.0, 0.0, null, true));
    }

    private void DetachReusableControls()
    {
        DetachElementFromParent(previewArea);
        FrameworkElement[] elements =
        {
            heading, description, fileCount, mediaInfoCard, files,
            secondaryButton, clearFilesButton, recentFilesButton,
            settings, note, outputButton, resetOutputButton,
            videoPreviewSection, editable
        };
        foreach (FrameworkElement element in elements) DetachElementFromParent(element);
    }

    private static void DetachElementFromParent(FrameworkElement element)
    {
        switch (element.Parent)
        {
            case Panel panel:
                panel.Children.Remove(element);
                break;
            case Border border when ReferenceEquals(border.Child, element):
                border.Child = null;
                break;
            case ContentControl content when ReferenceEquals(content.Content, element):
                content.Content = null;
                break;
        }
    }

    private static bool IsAudioPath(string path) => AudioExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static bool IsImagePath(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static bool OperationAcceptsAudioAsPrimary(string opId) => opId is "trim" or "extract" or "denoise";

    private static bool IsSupportedMediaPath(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return VideoExtensions.Contains(ext) || AudioExtensions.Contains(ext);
    }

    private bool UsesVideoPreview() => GetCurrentOp().UsesVideoPreview;

    private string CurrentExtension(string? forInputPath = null)
    {
        string? targetInput = forInputPath ?? (inputs.Count > 0 ? inputs[0] : null);
        switch (operation)
        {
            case "extract":
                string fmt = values.TryGetValue("format", out Func<object>? getFmt) ? getFmt().ToString() ?? "m4a" : "m4a";
                bool normalize = values.TryGetValue("normalize", out Func<object>? getNorm) && getNorm() is bool nb && nb;
                if (fmt == "copy")
                {
                    if (normalize) return ".m4a";
                    if (targetInput != null && probedMediaCache.TryGetValue(targetInput, out MediaInfo? info))
                    {
                        string ac = info.AudioCodec.ToLowerInvariant();
                        if (ac.StartsWith("pcm_", StringComparison.Ordinal)) return ".wav";
                        return ac switch
                        {
                            "mp3" => ".mp3",
                            "flac" => ".flac",
                            "opus" => ".opus",
                            "vorbis" => ".ogg",
                            "ac3" or "eac3" or "dts" => ".mka",
                            _ => ".m4a"
                        };
                    }
                    return ".m4a";
                }
                return "." + fmt;
            case "denoise":
                string dFmt = values.TryGetValue("denoiseFormat", out Func<object>? getDFmt) ? getDFmt().ToString() ?? "mp4" : "mp4";
                return "." + dFmt;
            case "compress":
                string container = values.TryGetValue("container", out Func<object>? getCont) ? getCont().ToString() ?? "mp4" : "mp4";
                return "." + container;
            case "snapshot":
                string imgFmt = values.TryGetValue("imageFormat", out Func<object>? getImg) ? getImg().ToString() ?? "jpg" : "jpg";
                return "." + imgFmt;
            case "trim":
            {
                string trimMode = values.TryGetValue("trimMode", out Func<object>? getTm) ? getTm().ToString() ?? "copy" : "copy";
                if (trimMode == "copy" && targetInput != null)
                {
                    string srcExt = Path.GetExtension(targetInput).ToLowerInvariant();
                    if (!string.IsNullOrEmpty(srcExt) && srcExt is ".mkv" or ".webm" or ".mov" or ".mp3" or ".m4a" or ".wav" or ".flac" or ".ogg" or ".opus")
                    {
                        return srcExt;
                    }
                }
                if (targetInput != null && IsAudioPath(targetInput)) return ".m4a";
                return ".mp4";
            }
            case "merge":
            {
                string mergeMode = values.TryGetValue("mergeMode", out Func<object>? getMm) ? getMm().ToString() ?? "reencode" : "reencode";
                if (mergeMode == "fast_copy" && targetInput != null)
                {
                    string srcExt = Path.GetExtension(targetInput).ToLowerInvariant();
                    if (srcExt is ".mkv" or ".webm" or ".mov") return srcExt;
                }
                return ".mp4";
            }
            case "replace":
            {
                if (targetInput != null)
                {
                    string srcExt = Path.GetExtension(targetInput).ToLowerInvariant();
                    if (srcExt is ".mkv" or ".mov") return srcExt;
                }
                return ".mp4";
            }
            default:
                return ".mp4";
        }
    }

    private List<string> GetReservedOutputPaths(params string[] extra)
    {
        List<string> reserved = queueManager.Snapshot()
            .Where(j => j.Status is QueuedJobStatus.Queued or QueuedJobStatus.Running && !string.IsNullOrWhiteSpace(j.Request.Output))
            .Select(j => j.Request.Output)
            .ToList();
        foreach (string item in extra)
        {
            if (!string.IsNullOrWhiteSpace(item)) reserved.Add(item);
        }
        return reserved;
    }

    private void RefreshAutoOutputPath()
    {
        if (userPickedOutputManually) return;
        if (inputs.Count == 0)
        {
            output = "";
            return;
        }
        string? overrideDir = !string.IsNullOrWhiteSpace(batchOutputDirectory) ? batchOutputDirectory : null;
        output = OutputPathHelper.SuggestOutputPath(inputs[0], operation, CurrentExtension(), GetReservedOutputPaths(), overrideDir);
    }

    private void UpdateStart()
    {
        OperationDefinition op = GetCurrentOp();
        bool hasEnoughInputs = operation == "merge" ? inputs.Count >= 2 : inputs.Count >= 1;
        bool replaceNeedsAudio = operation == "replace" &&
                                 (!values.TryGetValue("mode", out Func<object>? getMode) || !string.Equals(getMode().ToString(), "mute", StringComparison.OrdinalIgnoreCase));
        bool hasSecondary = !replaceNeedsAudio || secondary.Length > 0;
        bool ready = hasEnoughInputs && hasSecondary && output.Length > 0;

        startNowButton.IsEnabled = ready;
        enqueueButton.IsEnabled = ready;

        bool isBatch = op.SupportsBatch && inputs.Count > 1;
        startNowButton.Content = isBatch ? $"批量处理 ({inputs.Count} 个文件)" : "立即处理";
        enqueueButton.Content = isBatch ? $"批量加入队列 ({inputs.Count})" : "加入队列";

        if (isBatch)
        {
            string dir = !string.IsNullOrWhiteSpace(batchOutputDirectory)
                ? batchOutputDirectory
                : (appSettings.UseCustomOutputDirectory && !string.IsNullOrWhiteSpace(appSettings.CustomOutputDirectory)
                    ? appSettings.CustomOutputDirectory
                    : "各源文件所在目录");
            outputLabel.Text = $"批量自动命名保存至：{dir}（共 {inputs.Count} 个输出文件，点击可改选输出目录）";
        }
        else
        {
            outputLabel.Text = output.Length > 0 ? output : "自动生成路径（添加素材后即刻就绪，也可点击自定义）";
        }
    }

    private void Error(string message) => ShowNotice("无法开始处理", message, InfoBarSeverity.Error);

    private void ShowNotice(string title, string message, InfoBarSeverity severity, Button? actionButton = null)
    {
        result.Title = title;
        result.Message = message;
        result.Severity = severity;
        result.ActionButton = actionButton;
        result.IsOpen = true;
    }

    private async Task PickInputAsync(bool audioOnly)
    {
        try
        {
            FileOpenPicker picker = new FileOpenPicker(AppWindow.Id);
            string[] exts = audioOnly
                ? AudioExtensions
                : (OperationAcceptsAudioAsPrimary(operation)
                    ? VideoExtensions.Concat(AudioExtensions).ToArray()
                    : VideoExtensions);
            foreach (string ext in exts) picker.FileTypeFilter.Add(ext);

            if (!audioOnly && (operation == "merge" || GetCurrentOp().SupportsBatch))
            {
                IReadOnlyList<PickFileResult> picked = await picker.PickMultipleFilesAsync();
                List<string> paths = picked.Select(f => f.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                if (paths.Count == 0) return;
                ApplyImportedFiles(paths, append: operation == "merge" || inputs.Count > 0);
            }
            else
            {
                PickFileResult? file = await picker.PickSingleFileAsync();
                if (file == null || string.IsNullOrWhiteSpace(file.Path)) return;
                if (audioOnly)
                {
                    secondary = file.Path;
                    AppSettingsStore.AddRecentFile(secondary);
                    RenderFiles();
                    UpdateStart();
                }
                else
                {
                    ApplyImportedFiles(new[] { file.Path }, append: false);
                }
            }
        }
        catch (Exception ex)
        {
            Error(string.IsNullOrWhiteSpace(ex.Message) ? $"打开文件选择器失败 (0x{ex.HResult:X8})" : ex.Message);
        }
    }

    private async Task PickOutputAsync()
    {
        try
        {
            bool isBatch = GetCurrentOp().SupportsBatch && inputs.Count > 1;
            if (isBatch)
            {
                FolderPicker folderPicker = new FolderPicker(AppWindow.Id);
                PickFolderResult? folder = await folderPicker.PickSingleFolderAsync();
                if (folder != null && !string.IsNullOrWhiteSpace(folder.Path))
                {
                    batchOutputDirectory = folder.Path;
                    UpdateStart();
                }
                return;
            }

            string ext = CurrentExtension();
            FileSavePicker picker = new FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = !string.IsNullOrWhiteSpace(output)
                    ? Path.GetFileNameWithoutExtension(output)
                    : ((inputs.Count > 0 ? Path.GetFileNameWithoutExtension(inputs[0]) : "Stillward") + "-" + operation),
                DefaultFileExtension = ext
            };
            string? suggestedDir = !string.IsNullOrWhiteSpace(output)
                ? Path.GetDirectoryName(output)
                : (inputs.Count > 0 ? Path.GetDirectoryName(inputs[0]) : null);
            if (!string.IsNullOrWhiteSpace(suggestedDir) && Directory.Exists(suggestedDir))
            {
                picker.SuggestedFolder = suggestedDir;
            }
            picker.FileTypeChoices.Add("输出媒体", new List<string> { ext });
            PickFileResult? file = await picker.PickSaveFileAsync();
            if (file != null && !string.IsNullOrWhiteSpace(file.Path))
            {
                string chosen = file.Path;
                if (string.IsNullOrEmpty(Path.GetExtension(chosen)))
                {
                    chosen += ext;
                }
                output = chosen;
                userPickedOutputManually = true;
            }
            UpdateStart();
        }
        catch (Exception ex)
        {
            Error(string.IsNullOrWhiteSpace(ex.Message) ? $"打开保存对话框失败 (0x{ex.HResult:X8})" : ex.Message);
        }
    }

    private async Task ProbePrimaryMediaInfoAsync(string path)
    {
        long gen = ++mediaProbeGeneration;
        try
        {
            MediaInfo info = await MediaProbeService.ProbeAsync(path);
            probedMediaCache[path] = info;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (isClosed || gen != mediaProbeGeneration || inputs.Count == 0 || !string.Equals(inputs[0], path, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                mediaInfoBanner.Text = "媒体详情：" + info.FormatCompactSummary();
                mediaInfoCard.Visibility = Visibility.Visible;
                RefreshAutoOutputPath();
                UpdateStart();
                UpdateCompressSizeEstimate();
                if (info.DisplayWidth > 0 && info.DisplayHeight > 0)
                {
                    // Fix rotated (portrait) video geometry when NaturalVideoWidth/Height were coded (pre-rotation)
                    if (previewSourceWidth > 0 && previewSourceHeight > 0 &&
                        (previewSourceWidth != (uint)info.DisplayWidth || previewSourceHeight != (uint)info.DisplayHeight) &&
                        Math.Abs(info.RotationDegrees) % 180 == 90)
                    {
                        previewSourceWidth = (uint)info.DisplayWidth;
                        previewSourceHeight = (uint)info.DisplayHeight;
                        previewAspectRatio = (double)info.DisplayWidth / info.DisplayHeight;
                        UpdatePreviewViewportSize();
                        if (operation == "transform") ResetCropToFullFrame(info.DisplayWidth, info.DisplayHeight);
                        if (operation == "erase" && eraseRegions.Count > 0) ClampEraseRegionsToSource(info.DisplayWidth, info.DisplayHeight);
                        UpdateTextPreviewOverlay();
                        UpdateVisualBoxesOverlay();
                    }
                    else if (operation == "transform" && cropWidth == 640 && cropHeight == 360 && cropX == 0 && cropY == 0)
                    {
                        ResetCropToFullFrame(info.DisplayWidth, info.DisplayHeight);
                    }
                }
            });
        }
        catch
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!isClosed && gen == mediaProbeGeneration) mediaInfoCard.Visibility = Visibility.Collapsed;
            });
        }
    }

    private void SubmitCurrentJob(bool switchToQueueIfBatch, bool showEnqueuedNotice = false)
    {
        try
        {
            OperationDefinition op = GetCurrentOp();
            Dictionary<string, object> options = CollectCurrentOperationOptions();

            if (op.SupportsBatch && inputs.Count > 1)
            {
                List<string> reserved = GetReservedOutputPaths();
                string? overrideDir = !string.IsNullOrWhiteSpace(batchOutputDirectory) ? batchOutputDirectory : null;
                foreach (string inputFile in inputs)
                {
                    string ext = CurrentExtension(inputFile);
                    string batchOut = OutputPathHelper.SuggestOutputPath(inputFile, operation, ext, reserved, overrideDir);
                    reserved.Add(batchOut);
                    JobRequest req = new JobRequest(
                        operation,
                        new List<string> { inputFile },
                        secondary,
                        batchOut,
                        JsonSerializer.SerializeToElement(options, JsonOptions.Default));
                    queueManager.Enqueue(op.Label, req);
                }
                ShowNotice(
                    $"已加入 {inputs.Count} 个批量任务",
                    "所有任务正在后台队列自动执行，您可继续编辑其他素材。",
                    InfoBarSeverity.Informational,
                    Action("查看任务队列", () =>
                    {
                        if (queueNavItem != null) navigation.SelectedItem = queueNavItem;
                    }));
                if (switchToQueueIfBatch && queueNavItem != null)
                {
                    navigation.SelectedItem = queueNavItem;
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(output))
            {
                RefreshAutoOutputPath();
            }

            if (inputs.Append(secondary).Where(x => x.Length > 0)
                .Any(x => string.Equals(Path.GetFullPath(x), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("输出位置不能与输入文件相同，请选择新的文件名。");
            }

            JobRequest singleRequest = new JobRequest(
                operation,
                new List<string>(inputs),
                secondary,
                output,
                JsonSerializer.SerializeToElement(options, JsonOptions.Default));

            QueuedJob job = queueManager.Enqueue(op.Label, singleRequest);
            if (!userPickedOutputManually)
            {
                // Auto-advance next suggested filename reserving all active queued jobs so rapid repeated exports never collide!
                output = OutputPathHelper.SuggestOutputPath(inputs[0], operation, CurrentExtension(), GetReservedOutputPaths(job.Request.Output));
                UpdateStart();
            }

            if (showEnqueuedNotice)
            {
                ShowNotice(
                    "已加入后台队列",
                    $"{job.DisplayName} 已提交，您现在可以继续配置下一个任务。",
                    InfoBarSeverity.Informational,
                    Action("查看队列", () =>
                    {
                        if (queueNavItem != null) navigation.SelectedItem = queueNavItem;
                    }));
            }
            else
            {
                result.IsOpen = false;
            }
        }
        catch (Exception ex)
        {
            Error(ex.Message);
        }
    }

    private Dictionary<string, object> CollectCurrentOperationOptions()
    {
        Dictionary<string, object> options = new Dictionary<string, object>();
        foreach (KeyValuePair<string, Func<object>> kv in values)
        {
            options[kv.Key] = kv.Value();
        }

        if (options.Remove("size", out object? sizeObj) && sizeObj is string sizeStr)
        {
            if (sizeStr != "source")
            {
                string[] parts = sizeStr.Split('x');
                options["width"] = int.Parse(parts[0], CultureInfo.InvariantCulture);
                options["height"] = int.Parse(parts[1], CultureInfo.InvariantCulture);
            }
        }

        if (operation == "trim")
        {
            string trimMode = options.TryGetValue("trimMode", out object? tm) ? tm.ToString() ?? "accurate" : "accurate";
            if (trimMode is "multi_split" or "multi_concat")
            {
                if (trimSegments.Count == 0)
                {
                    throw new ArgumentException("多段模式需要至少添加一个片段，请点击“＋ 将当前选区加入片段列表”。");
                }
                options["segments"] = trimSegments.ToList();
            }
            else
            {
                NormalizeStartEnd(options, clampToDuration: true);
            }
        }
        else if (operation == "text")
        {
            if (textLayers.Count == 0 && string.IsNullOrWhiteSpace(externalSubtitlePath))
            {
                throw new ArgumentException("请至少保留一条文字图层或选择外部 SRT/ASS 字幕文件。");
            }
            options["layers"] = textLayers.ToList();
            if (!string.IsNullOrWhiteSpace(externalSubtitlePath))
            {
                options["subtitlePath"] = externalSubtitlePath;
            }
        }
        else if (operation == "erase")
        {
            if (eraseRegions.Count == 0)
            {
                throw new ArgumentException("请至少添加一个处理区域。");
            }
            options["regions"] = eraseRegions.ToList();
        }
        else if (operation == "transform")
        {
            options["cropEnabled"] = cropEnabled;
            options["cropX"] = cropX;
            options["cropY"] = cropY;
            options["cropWidth"] = cropWidth;
            options["cropHeight"] = cropHeight;
        }
        else if (options.ContainsKey("start") && options.ContainsKey("end"))
        {
            bool useRange = !options.TryGetValue("useRange", out object? ur) || ur is bool b && b;
            if (useRange)
            {
                NormalizeStartEnd(options, clampToDuration: mediaDurationSeconds > 0.0);
            }
        }

        return options;
    }

    private void NormalizeStartEnd(Dictionary<string, object> options, bool clampToDuration)
    {
        double from = FfmpegCommandBuilder.ParseTimeSeconds(options["start"].ToString() ?? "0");
        double to = FfmpegCommandBuilder.ParseTimeSeconds(options["end"].ToString() ?? "5");
        if (clampToDuration && mediaDurationSeconds > 0.0)
        {
            from = Math.Clamp(from, 0.0, mediaDurationSeconds);
            to = Math.Clamp(to, 0.0, mediaDurationSeconds);
        }
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0.0 || to <= from)
        {
            throw new ArgumentException("结束时间必须大于开始时间，且不能为负数。");
        }
        options["start"] = from.ToString("0.###", CultureInfo.InvariantCulture);
        options["end"] = to.ToString("0.###", CultureInfo.InvariantCulture);
    }

    internal async Task RunNavigationCheckAsync(string? samplePath)
    {
        await Task.Delay(450);

        // Verify Windows App SDK 1.8 elevated-safe pickers activate cleanly
        FileOpenPicker testOpen = new FileOpenPicker(AppWindow.Id);
        testOpen.FileTypeFilter.Add(".mp4");
        FileSavePicker testSave = new FileSavePicker(AppWindow.Id);
        testSave.FileTypeChoices.Add("MP4", new List<string> { ".mp4" });
        _ = new FolderPicker(AppWindow.Id);

        bool mergeMediaPreviewOpened = false;
        List<NavigationViewItem> clickableItems = navigation.MenuItems.OfType<NavigationViewItem>().ToList();

        for (int pass = 0; pass < 3; pass++)
        {
            foreach (NavigationViewItem item in clickableItems)
            {
                string tag = item.Tag?.ToString() ?? "";
                try
                {
                    navigation.SelectedItem = item;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Navigation pass {pass + 1}, tool {tag}", ex);
                }

                if (samplePath != null && tag is ("trim" or "merge" or "erase" or "transform"))
                {
                    if (!inputs.Contains(samplePath, StringComparer.OrdinalIgnoreCase))
                    {
                        inputs.Add(samplePath);
                    }
                    RenderFiles();
                    if (tag == "merge")
                    {
                        await WaitForMergePreviewOpenAsync();
                        mergeMediaPreviewOpened = true;
                    }
                    else
                    {
                        await Task.Delay(200);
                    }
                }
                await Task.Delay(120);
            }

            try
            {
                navigation.SelectedItem = navigation.SettingsItem;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Navigation pass {pass + 1}, Settings", ex);
            }
            await Task.Delay(120);
        }

        if (samplePath != null && !mergeMediaPreviewOpened)
        {
            throw new InvalidOperationException("The navigation check did not open its merge preview sample.");
        }
    }

    private async Task WaitForMergePreviewOpenAsync()
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(12.0);
        while (DateTime.UtcNow < deadline)
        {
            if (previewSourceWidth > 0 && previewSourceHeight > 0) return;
            if (previewPlayer == null) throw new InvalidOperationException("The merge preview player was released before opening the sample.");
            await Task.Delay(100);
        }
        throw new TimeoutException("The merge preview sample did not open within 12 seconds.");
    }
}
