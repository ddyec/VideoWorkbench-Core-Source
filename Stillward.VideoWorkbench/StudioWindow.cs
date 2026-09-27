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
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinRT.Interop;
using Windows.Graphics;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.UI;

namespace Stillward.VideoWorkbench;

public sealed class StudioWindow : Window
{
	private sealed record MergePreviewEntry(string Path, Button Button, Border Surface, Border Badge, TextBlock Metadata);

	private readonly MediaEngine engine = new MediaEngine();

	private readonly NavigationView navigation = new NavigationView
	{
		IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
		IsSettingsVisible = true,
		OpenPaneLength = 220.0,
		PaneDisplayMode = NavigationViewPaneDisplayMode.Auto,
		CompactModeThresholdWidth = 640.0,
		ExpandedModeThresholdWidth = 800.0
	};

	private readonly Grid root = new Grid();

	private readonly Grid pageViewport = new Grid
	{
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private readonly StackPanel page = new StackPanel
	{
		Spacing = 20.0,
		Padding = new Thickness(32.0, 24.0, 32.0, 32.0),
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private readonly ScrollViewer pageScrollViewer;

	private readonly StackPanel commandArea = new StackPanel
	{
		Spacing = 12.0,
		Padding = new Thickness(32.0, 16.0, 32.0, 20.0)
	};

	private readonly StackPanel settings = new StackPanel
	{
		Spacing = 16.0
	};

	private readonly StackPanel files = new StackPanel
	{
		Spacing = 8.0
	};

	private readonly TextBlock heading = Text("导出音轨", 28.0, semibold: true);

	private readonly TextBlock description = Text("");

	private readonly TextBlock fileCount = Text("尚未添加素材", 12.0);

	private readonly TextBlock outputLabel = Text("选择保存位置");

	private readonly TextBlock note = Text("", 13.0);

	private readonly TextBlock progressText = Text("");

	private readonly ProgressBar progress = new ProgressBar
	{
		Minimum = 0.0,
		Maximum = 100.0
	};

	private readonly InfoBar result = new InfoBar
	{
		IsOpen = false,
		IsClosable = true
	};

	private readonly Button start = new Button
	{
		Content = "开始处理",
		MinWidth = 132.0,
		IsEnabled = false
	};

	private readonly Button cancel = new Button
	{
		Content = "取消任务",
		Visibility = Visibility.Collapsed
	};

	private readonly Button secondaryButton = new Button
	{
		Content = "添加替换音轨",
		Visibility = Visibility.Collapsed
	};

	private readonly Button outputButton = new Button
	{
		HorizontalAlignment = HorizontalAlignment.Stretch,
		HorizontalContentAlignment = HorizontalAlignment.Left
	};

	private readonly StackPanel editable = new StackPanel
	{
		Spacing = 20.0
	};

	private readonly Dictionary<string, Func<object>> values = new Dictionary<string, Func<object>>();

	private readonly List<string> inputs = new List<string>();

	private readonly StackPanel progressPanel = new StackPanel
	{
		Spacing = 12.0,
		Visibility = Visibility.Collapsed
	};

	private readonly Grid previewArea = new Grid
	{
		HorizontalAlignment = HorizontalAlignment.Stretch,
		MinHeight = 200.0
	};

	private readonly TextBlock previewHint = new TextBlock
	{
		Text = "选择视频后，画面会在这里按原始比例预览。",
		FontSize = 13.0,
		TextWrapping = TextWrapping.Wrap,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center,
		Opacity = 0.75,
		TextAlignment = TextAlignment.Center,
		Margin = new Thickness(12.0)
	};

	private readonly StackPanel videoPreviewSection = new StackPanel { Spacing = 10.0 };
	private readonly List<MergePreviewEntry> mergePreviewEntries = new List<MergePreviewEntry>();
	private readonly Dictionary<string, string> mergeMetadataCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Task<string>> mergeMetadataTasks = new Dictionary<string, Task<string>>(StringComparer.OrdinalIgnoreCase);
	private StackPanel? mergePreviewChoiceList;
	private TextBlock? mergePreviewCurrentLabel;
	private int selectedMergePreviewIndex;
	private long mergePreviewListGeneration;

	private readonly Grid previewViewport = new Grid
	{
		Width = 640.0,
		Height = 360.0,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center,
		Background = new SolidColorBrush(Color.FromArgb(255, 8, 8, 8))
	};

	private readonly Canvas textOverlayCanvas = new Canvas
	{
		HorizontalAlignment = HorizontalAlignment.Stretch,
		VerticalAlignment = VerticalAlignment.Stretch
	};

	private readonly TextBlock textOverlay = new TextBlock
	{
		Foreground = new SolidColorBrush(Colors.White),
		FontFamily = new FontFamily("Microsoft YaHei"),
		TextWrapping = TextWrapping.NoWrap,
		Visibility = Visibility.Collapsed
	};

	private readonly TextBlock[] textOverlayOutline = CreateTextOverlayOutline();

	private static readonly (double X, double Y)[] TextOverlayOutlineOffsets =
	{
		(-2.0, 0.0), (2.0, 0.0), (0.0, -2.0), (0.0, 2.0),
		(-1.414, -1.414), (-1.414, 1.414), (1.414, -1.414), (1.414, 1.414)
	};

	private readonly TextBlock previewPlaceholder = new TextBlock
	{
		Text = "暂无预览\n选择视频后显示画面",
		FontSize = 16.0,
		FontWeight = FontWeights.SemiBold,
		TextWrapping = TextWrapping.Wrap,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center,
		TextAlignment = TextAlignment.Center,
		Opacity = 0.82,
		IsHitTestVisible = false
	};

	private readonly MediaPlayerElement videoPreview = new MediaPlayerElement
	{
		AreTransportControlsEnabled = true,
		AutoPlay = false,
		Stretch = Stretch.Uniform,
		HorizontalAlignment = HorizontalAlignment.Stretch,
		VerticalAlignment = VerticalAlignment.Stretch
	};

	private const double TrimThumbWidth = 16.0;
	private const double TrimThumbHeight = 28.0;
	private Slider previewSeek = new Slider { Minimum = 0.0, Maximum = 1.0, IsEnabled = false };
	private TextBlock previewClock = Text("播放位置 00:00.000 / 00:00.000", 12.0);
	private Canvas trimRangeCanvas = new Canvas { Height = 48.0, MinWidth = 80.0 };
	private Border trimTrack = new Border { Height = 6.0, CornerRadius = new CornerRadius(3.0), Background = new SolidColorBrush(Color.FromArgb(255, 52, 60, 70)) };
	private Border trimSelection = new Border { Height = 6.0, CornerRadius = new CornerRadius(3.0), Background = new SolidColorBrush(Color.FromArgb(255, 42, 116, 174)) };
	private Border trimStartThumb = new Border();
	private Border trimEndThumb = new Border();
	private Border trimPlayhead = new Border();
	private Microsoft.UI.Xaml.Shapes.Ellipse trimPlayheadCap = new Microsoft.UI.Xaml.Shapes.Ellipse();
	private TextBlock trimRangeLabel = Text("选区 00:00.000 → 00:10.000 · 时长 00:10.000", 12.0, semibold: true);
	private Border? trimTimelineSurface;
	private TextBox? trimStartBox;
	private TextBox? trimEndBox;
	private NumberBox? textXBox;
	private NumberBox? textYBox;
	private NumberBox? textFontSizeBox;
	private Slider? textFontSizeSlider;
	private string currentTextFontId = TextFontCatalog.DefaultId;
	private StackPanel? textColorSwatches;
	private TextBlock? textColorHexLabel;
	private readonly List<(Border Swatch, Color Color)> textColorSwatchBorders = new List<(Border, Color)>();
	private Color textColor = Colors.White;
	private int currentTextFontSize = 42;
	private bool updatingFontSizeControls;
	private MediaPlayer? previewPlayer;
	private string? previewSourcePath;
	private DispatcherTimer? previewTimer;
	private long previewGeneration;
	private double previewAspectRatio = 16.0 / 9.0;
	private uint previewSourceWidth;
	private uint previewSourceHeight;
	private double mediaDurationSeconds;
	private double previewPositionSeconds;
	private double trimStartSeconds;
	private double trimEndSeconds = 10.0;
	private bool updatingTrimControls;
	private bool updatingTextControls;
	private bool draggingTrimStart;
	private uint? textDragPointerId;
	private Point textDragOffset;
	private uint? trimPointerId;
	private bool trimRangeEventsAttached;
	private bool previewSeekEventAttached;
	private AudioWaveformView? sourceWaveformView;
	private AudioWaveformView? secondaryWaveformView;
	private AudioWaveformView? outputWaveformView;
	private CancellationTokenSource? waveformCancellation;
	private Task<WaveformData>? sourceWaveformTask;
	private WaveformData? sourceWaveform;
	private WaveformData? secondaryWaveform;
	private WaveformData? outputWaveform;

	private string operation = "extract";

	private string output = "";

	private string secondary = "";

	private bool running;

	private static readonly (string Id, string Label, string Glyph, string Description, string Note)[] Operations = new(string, string, string, string, string)[7]
	{
		("extract", "导出音轨", "\ue8d6", "从视频中分离声音，保存为常用音频格式。", "转换音频格式时会重新编码音频，不会改动原始文件。"),
		("replace", "更换音轨", "\ue8ee", "保留视频画面，替换为另一条音轨。", "画面不重新编码；输出时长取视频和新音轨中较短的一方。"),
		("denoise", "音频净化", "\ue720", "使用本地 AI 减少背景噪声，让语音更清晰。", "RNNoise 适合语音录音。建议先选均衡；强力模式可能削弱音乐和环境声。"),
		("trim", "截取片段", "\ue8c6", "设置开始和结束时间，导出一个新片段。", "时间使用秒数或 HH:MM:SS；精确截取会重新编码视频。"),
		("merge", "视频合并", "\ue8f1", "按照素材顺序，将多个视频合并为一个。", "素材会按比例缩放并补边。每个源视频都需要带音轨。"),
		("text", "添加文字", "\ue8d2", "为指定时间区间添加固定位置的文字。", "坐标从画面左上角开始；拖动预览文字可调整位置。导出文字带深色描边。"),
		("erase", "区域处理", "\ue7a7", "对指定矩形区域进行模糊或黑色遮盖。", "仅处理固定区域，不会恢复原本被遮挡的画面内容。")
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

	public StudioWindow()
	{
		base.Title = "Stillward VideoWorkbench";
		base.SystemBackdrop = new MicaBackdrop();
		base.AppWindow.Resize(new SizeInt32(1240, 900));
		base.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "App.ico"));
		previewArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		previewArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		previewArea.Children.Add(previewHint);
		Grid.SetRow(previewViewport, 1);
		previewViewport.Children.Add(videoPreview);
		previewViewport.Children.Add(previewPlaceholder);
		previewArea.Children.Add(previewViewport);
		previewArea.SizeChanged += (_, _) => UpdatePreviewViewportSize();
		root.SizeChanged += (_, _) => UpdatePreviewViewportSize();
		previewViewport.SizeChanged += (_, _) => UpdateTextPreviewOverlay();
		foreach (TextBlock outline in textOverlayOutline) textOverlayCanvas.Children.Add(outline);
		textOverlayCanvas.Children.Add(textOverlay);
		previewViewport.Children.Add(textOverlayCanvas);
		ToolTipService.SetToolTip(textOverlay, "拖动文字调整画面位置");
		textOverlay.PointerPressed += TextOverlayPointerPressed;
		textOverlay.PointerMoved += TextOverlayPointerMoved;
		textOverlay.PointerReleased += TextOverlayPointerReleased;
		textOverlay.PointerCanceled += TextOverlayPointerReleased;
		textOverlay.PointerCaptureLost += (_, _) => textDragPointerId = null;
		root.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		root.RowDefinitions.Add(new RowDefinition
		{
			Height = new GridLength(1.0, GridUnitType.Star)
		});
		root.ActualThemeChanged += delegate
		{
			UpdateCaptionTheme();
		};
		root.Loaded += delegate
		{
			UpdateCaptionTheme();
		};
		Grid titleBar = new Grid
		{
			Height = 40.0,
			Padding = new Thickness(16.0, 0.0, 150.0, 0.0)
		};
		StackPanel identity = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 10.0,
			VerticalAlignment = VerticalAlignment.Center
		};
		identity.Children.Add(new Image
		{
			Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "App.png"))),
			Width = 22.0,
			Height = 22.0
		});
		identity.Children.Add(Text("Stillward VideoWorkbench", 12.0));
		titleBar.Children.Add(identity);
		root.Children.Add(titleBar);
		base.ExtendsContentIntoTitleBar = true;
		SetTitleBar(titleBar);
		Grid.SetRow(navigation, 1);
		root.Children.Add(navigation);
		base.Content = root;
		navigation.PaneHeader = new TextBlock
		{
			Text = "媒体工作台",
			FontSize = 12.0,
			Opacity = 0.65,
			Margin = new Thickness(16.0, 12.0, 0.0, 12.0)
		};
		(string, string, string, string, string)[] operations = Operations;
		for (int num = 0; num < operations.Length; num++)
		{
			(string, string, string, string, string) op = operations[num];
			navigation.MenuItems.Add(new NavigationViewItem
			{
				Content = op.Item2,
				Tag = op.Item1,
				Icon = new FontIcon
				{
					Glyph = op.Item3
				}
			});
		}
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
		Grid contentGrid = new Grid
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Stretch,
			RowDefinitions =
			{
				new RowDefinition
				{
					Height = new GridLength(1.0, GridUnitType.Star)
				},
				new RowDefinition
				{
					Height = GridLength.Auto
				}
			},
			Children = { (UIElement)pageScrollViewer }
		};
		StackPanel commands = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 12.0
		};
		commands.Children.Add(start);
		commands.Children.Add(cancel);
		commandArea.Children.Add(commands);
		commandArea.Children.Add(progressPanel);
		commandArea.Children.Add(result);
		Grid.SetRow(commandArea, 1);
		contentGrid.Children.Add(commandArea);
		navigation.Content = contentGrid;
		navigation.SelectionChanged += delegate(NavigationView _, NavigationViewSelectionChangedEventArgs e)
		{
			if (e.IsSettingsSelected)
			{
				RenderPreferences();
			}
			else if (e.SelectedItem is NavigationViewItem navigationViewItem)
			{
				operation = (string)navigationViewItem.Tag;
				RenderOperation();
			}
		};
		start.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
		start.Click += async delegate
		{
			await Run();
		};
		cancel.Click += delegate
		{
			engine.Cancel();
			cancel.IsEnabled = false;
			cancel.Content = "正在取消…";
		};
		secondaryButton.Click += async delegate
		{
			await PickInput(audio: true);
		};
		outputButton.Content = outputLabel;
		outputButton.Click += async delegate
		{
			await PickOutput();
		};
		engine.Progress += delegate(JobProgress p)
		{
			base.DispatcherQueue.TryEnqueue(delegate
			{
				progress.Value = p.Percent;
				progressText.Text = $"{p.Title} · {p.Percent}%\n{p.Detail}";
			});
		};
		base.Closed += delegate
		{
			engine.Cancel();
			StopVideoPreview();
			CancelWaveformLoad();
		};
		navigation.SelectedItem = navigation.MenuItems[0];
	}

	private static TextBlock Text(string text, double size = 14.0, bool semibold = false)
	{
		return new TextBlock
		{
			Text = text,
			FontSize = size,
			FontWeight = (semibold ? FontWeights.SemiBold : FontWeights.Normal),
			TextWrapping = TextWrapping.Wrap,
			VerticalAlignment = VerticalAlignment.Center
		};
	}

	private void UpdateCaptionTheme()
	{
		AppWindowTitleBar titleBar = base.AppWindow.TitleBar;
		bool light = root.ActualTheme == ElementTheme.Light;
		Color foreground = (light ? Colors.Black : Colors.White);
		titleBar.ButtonBackgroundColor = Colors.Transparent;
		titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
		titleBar.ButtonForegroundColor = foreground;
		titleBar.ButtonInactiveForegroundColor = (light ? Colors.DimGray : Colors.LightGray);
		titleBar.ButtonHoverForegroundColor = foreground;
		titleBar.ButtonHoverBackgroundColor = (light ? Color.FromArgb(byte.MaxValue, 229, 229, 229) : Color.FromArgb(byte.MaxValue, 58, 58, 58));
		titleBar.ButtonPressedForegroundColor = (light ? Color.FromArgb(byte.MaxValue, 96, 96, 96) : Color.FromArgb(byte.MaxValue, 208, 208, 208));
		titleBar.ButtonPressedBackgroundColor = (light ? Color.FromArgb(byte.MaxValue, 217, 217, 217) : Color.FromArgb(byte.MaxValue, 50, 50, 50));
	}

	private static Border Card(UIElement child)
	{
		return new Border
		{
			Child = child,
			Padding = new Thickness(24.0),
			CornerRadius = new CornerRadius(8.0),
			BorderThickness = new Thickness(1.0),
			Style = CardStyle()
		};
	}

	private static Style CardStyle()
	{
		return (Style)Application.Current.Resources["StudioCardStyle"];
	}

	private static Brush ThemeBrush(string key, Color fallback)
	{
		if (Application.Current.Resources.TryGetValue(key, out object resource) && resource is Brush brush)
		{
			return brush;
		}
		return new SolidColorBrush(fallback);
	}

	private Button Action(string label, Action action)
	{
		Button button = new Button();
		button.Content = label;
		button.Click += delegate
		{
			action();
		};
		return button;
	}

	private void RenderOperation()
	{
		StopVideoPreview();
		mergePreviewListGeneration++;
		mergePreviewEntries.Clear();
		mergePreviewChoiceList = null;
		mergePreviewCurrentLabel = null;
		CancelWaveformLoad();
		trimStartBox = null;
		trimEndBox = null;
		textXBox = null;
		textYBox = null;
		textFontSizeBox = null;
		textFontSizeSlider = null;
		textColorSwatches = null;
		textColorHexLabel = null;
		textColorSwatchBorders.Clear();
		if (operation == "text")
		{
			textColor = Colors.White;
			currentTextFontSize = 42;
			currentTextFontId = TextFontCatalog.ResolveAvailableId(TextFontCatalog.DefaultId);
		}
		mediaDurationSeconds = 0.0;
		trimStartSeconds = 0.0;
		trimEndSeconds = operation == "text" ? 5.0 : 10.0;
		DetachReusableControls();
		commandArea.Visibility = Visibility.Visible;
		(string, string, string, string, string) op = Operations.First(((string Id, string Label, string Glyph, string Description, string Note) x) => x.Id == operation);
		page.Children.Clear();
		editable.Children.Clear();
		settings.Children.Clear();
		videoPreviewSection.Children.Clear();
		values.Clear();
		inputs.Clear();
		secondary = (output = "");
		result.IsOpen = false;
		heading.Text = op.Item2;
		description.Text = op.Item4;
		description.Opacity = 0.7;
		StackPanel header = new StackPanel
		{
			Spacing = 8.0
		};
		header.Children.Add(heading);
		header.Children.Add(description);
		page.Children.Add(header);
		StackPanel source = new StackPanel
		{
			Spacing = 16.0
		};
		StackPanel sourceHead = new StackPanel
		{
			Spacing = 4.0
		};
		sourceHead.Children.Add(Text("素材", 18.0, semibold: true));
		sourceHead.Children.Add(fileCount);
		source.Children.Add(sourceHead);
		StackPanel commands = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0
		};
		Button add = new Button
		{
			Content = ((operation == "merge") ? "＋ 添加视频" : "＋ 选择媒体文件")
		};
		add.Click += async delegate
		{
			await PickInput(audio: false);
		};
		commands.Children.Add(add);
		commands.Children.Add(secondaryButton);
		secondaryButton.Visibility = ((!(operation == "replace")) ? Visibility.Collapsed : Visibility.Visible);
		source.Children.Add(commands);
		source.Children.Add(files);
		editable.Children.Add(Card(source));
		Border? videoPreviewCard = null;
		if (UsesVideoPreview())
		{
			AddSharedVideoPreview();
			if (operation is "trim" or "text") AddTrimPreview();
			if (operation == "text") videoPreviewSection.Children.Add(Text("拖动画面中的文字调整位置。预览字号为近似值；导出文字含 2 px 黑色描边，实际效果以成片为准。", 12.0));
			videoPreviewCard = Card(videoPreviewSection);
			if (operation != "text") editable.Children.Add(videoPreviewCard);
		}
		settings.Children.Add(Text(operation == "text" ? "文字设置" : "处理设置", 18.0, semibold: true));
		switch (operation)
		{
		case "extract":
			Choice("format", "音频格式", new(string, string)[4]
			{
				("m4a", "M4A · 通用高质量"),
				("mp3", "MP3 · 广泛兼容"),
				("wav", "WAV · 无损未压缩"),
				("flac", "FLAC · 无损压缩")
			});
			AddAudioWaveforms();
			break;
		case "replace":
			settings.Children.Add(Text("新音轨将编码为 AAC 192 kbps，视频画面直接复制。"));
			AddAudioWaveforms();
			break;
		case "denoise":
			settings.Children.Add(Text("RNNoise · AI 语音降噪", 14.0, semibold: true));
			Choice("preset", "降噪模式", new(string, string)[3]
			{
				("gentle", "轻柔 · 保留更多原声"),
				("balanced", "均衡 · 推荐"),
				("strong", "强力 · 优先抑制噪声")
			}, 1);
			Choice("denoiseFormat", "输出类型", new(string, string)[3]
			{
				("mp4", "MP4 · 净化音轨并保留视频"),
				("m4a", "M4A · 仅净化音频"),
				("wav", "WAV · 未压缩音频")
			});
			AddAudioWaveforms();
			break;
		case "trim":
			Times("10");
			break;
		case "merge":
			Choice("size", "输出画布", new(string, string)[4]
			{
				("1920x1080", "1920 × 1080 · 横屏"),
				("1280x720", "1280 × 720 · 横屏"),
				("1080x1920", "1080 × 1920 · 竖屏"),
				("720x1280", "720 × 1280 · 竖屏")
			});
			break;
		case "text":
			StackPanel textSettings = new StackPanel { Spacing = 14.0 };
			Input("text", "文字内容", "示例文字", textSettings);
			Grid coordinates = Columns(2, textSettings);
			Numbers(new(string, string, int)[2]
			{
				("x", "X 坐标", 50),
				("y", "Y 坐标", 50)
			}, coordinates);
			Grid typography = Columns(2, textSettings);
			AddTextFontSizeControl(typography);
			AddTextFontSelector(typography);
			AddTextColorControls(textSettings);
			settings.Children.Add(textSettings);
			break;
		case "erase":
			Choice("mode", "处理方式", new(string, string)[2]
			{
				("blur", "区域模糊"),
				("cover", "黑色遮盖")
			});
			Times("5");
			Numbers(new(string, string, int)[2]
			{
				("x", "X 坐标", 20),
				("y", "Y 坐标", 20)
			});
			Numbers(new(string, string, int)[2]
			{
				("width", "区域宽度", 240),
				("height", "区域高度", 80)
			});
			break;
		}
		note.Text = op.Item5;
		note.Opacity = 0.7;
		settings.Children.Add(note);
		Border settingsCard = Card(settings);
		if (operation == "text" && videoPreviewCard != null)
		{
			settingsCard.HorizontalAlignment = HorizontalAlignment.Stretch;
			settingsCard.VerticalAlignment = VerticalAlignment.Top;
			videoPreviewCard.HorizontalAlignment = HorizontalAlignment.Stretch;
			videoPreviewCard.VerticalAlignment = VerticalAlignment.Top;
			Grid editorWorkspace = new Grid
			{
				ColumnSpacing = 20.0,
				RowSpacing = 20.0,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Top
			};
			editorWorkspace.Children.Add(videoPreviewCard);
			editorWorkspace.Children.Add(settingsCard);
			editorWorkspace.SizeChanged += (_, _) => ArrangeTextEditorColumns(editorWorkspace);
			ArrangeTextEditorColumns(editorWorkspace);
			editable.Children.Add(editorWorkspace);
		}
		else editable.Children.Add(settingsCard);
		StackPanel save = new StackPanel
		{
			Spacing = 12.0
		};
		save.Children.Add(Text("输出文件", 18.0, semibold: true));
		save.Children.Add(outputButton);
		editable.Children.Add(Card(save));
		page.Children.Add(editable);
		progressPanel.Children.Clear();
		progressPanel.Children.Add(progressText);
		progressPanel.Children.Add(progress);
		progressPanel.Visibility = Visibility.Collapsed;
		RenderFiles();
		UpdateStart();
		ResetPageScrollPosition();
	}

	private static void ArrangeTextEditorColumns(Grid grid)
	{
		int columns = grid.ActualWidth >= 940.0 ? 2 : 1;
		if (grid.Tag is int previousColumns && previousColumns == columns) return;
		grid.Tag = columns;
		grid.ColumnDefinitions.Clear();
		grid.RowDefinitions.Clear();
		if (columns == 2)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.88, GridUnitType.Star) });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		}
		else
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		}
		for (int child = 0; child < grid.Children.Count; child++)
		{
			Grid.SetRow((FrameworkElement)grid.Children[child], columns == 2 ? 0 : child);
			Grid.SetColumn((FrameworkElement)grid.Children[child], columns == 2 ? child : 0);
		}
	}

	private void ResetPageScrollPosition()
	{
		base.DispatcherQueue.TryEnqueue(() => pageScrollViewer.ChangeView(0.0, 0.0, null, true));
	}

	private void DetachReusableControls()
	{
		FrameworkElement[] elements = new FrameworkElement[10] { heading, description, fileCount, files, secondaryButton, settings, note, outputButton, videoPreviewSection, editable };
		// previewArea can be nested in the merge-only responsive Grid. Removing
		// videoPreviewSection from its card does not detach that descendant, so
		// explicitly release the shared element before the wrapper is discarded.
		DetachElementFromParent(previewArea);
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

	internal async Task RunNavigationCheckAsync(string? samplePath)
	{
		// Exercise the same SelectionChanged path as repeated tool clicks on the UI thread.
		await Task.Delay(500);
		bool mergeMediaPreviewOpened = false;
		for (int pass = 0; pass < 3; pass++)
		{
			foreach (object item in navigation.MenuItems)
			{
				try { navigation.SelectedItem = item; }
				catch (Exception ex) { throw new InvalidOperationException($"Navigation pass {pass + 1}, tool {((NavigationViewItem)item).Tag}", ex); }
				if (samplePath != null && ((NavigationViewItem)item).Tag is ("trim" or "merge"))
				{
					inputs.Add(samplePath);
					RenderFiles();
					if (((NavigationViewItem)item).Tag is "merge")
					{
						await WaitForMergePreviewOpenAsync();
						mergeMediaPreviewOpened = true;
					}
					else await Task.Delay(250);
				}
				await Task.Delay(150);
			}
			try { navigation.SelectedItem = navigation.SettingsItem; }
			catch (Exception ex) { throw new InvalidOperationException($"Navigation pass {pass + 1}, Settings", ex); }
			await Task.Delay(150);
		}
		if (samplePath != null && !mergeMediaPreviewOpened)
			throw new InvalidOperationException("The navigation check did not open its merge preview sample.");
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

	private void Choice(string key, string label, (string Value, string Label)[] choices, int selected = 0, bool numeric = false)
	{
		ComboBox box = new ComboBox
		{
			Header = label,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			SelectedIndex = selected
		};
		(string, string)[] array = choices;
		for (int i = 0; i < array.Length; i++)
		{
			(string, string) choice = array[i];
			box.Items.Add(choice.Item2);
		}
		box.SelectedIndex = selected;
		values[key] = () => (!numeric) ? choices[box.SelectedIndex].Value : ((object)int.Parse(choices[box.SelectedIndex].Value));
		box.SelectionChanged += delegate
		{
			string text = key;
			bool flag = ((text == "format" || text == "denoiseFormat") ? true : false);
			if (flag && output.Length > 0)
			{
				output = "";
				UpdateStart();
			}
		};
		settings.Children.Add(box);
	}

	private void Input(string key, string label, string initial, Panel? parent = null)
	{
		TextBox box = new TextBox
		{
			Header = label,
			Text = initial,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		values[key] = () => box.Text;
		if (key == "start")
		{
			trimStartBox = box;
			box.TextChanged += delegate { OnTrimInputChanged(isStart: true); };
		}
		else if (key == "end")
		{
			trimEndBox = box;
			box.TextChanged += delegate { OnTrimInputChanged(isStart: false); };
		}
		else if (key == "text")
		{
			box.TextChanged += (_, _) => UpdateTextPreviewOverlay();
		}
		(parent ?? settings).Children.Add(box);
	}

	private Grid Columns(int count, Panel? parent = null)
	{
		Grid grid = new Grid
		{
			ColumnSpacing = 12.0,
			RowSpacing = 12.0,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		grid.SizeChanged += (_, _) => ArrangeResponsiveColumns(grid, count);
		ArrangeResponsiveColumns(grid, count);
		(parent ?? settings).Children.Add(grid);
		return grid;
	}

	private static void ArrangeResponsiveColumns(Grid grid, int requestedColumns)
	{
		int columns = requestedColumns > 1 && grid.ActualWidth < 680.0 ? 1 : requestedColumns;
		int rows = Math.Max(1, (grid.Children.Count + columns - 1) / columns);
		grid.ColumnDefinitions.Clear();
		grid.RowDefinitions.Clear();
		for (int column = 0; column < columns; column++)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
		}
		for (int row = 0; row < rows; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		for (int child = 0; child < grid.Children.Count; child++)
		{
			Grid.SetRow((FrameworkElement)grid.Children[child], child / columns);
			Grid.SetColumn((FrameworkElement)grid.Children[child], child % columns);
		}
	}

	private void Times(string end)
	{
		Grid row = Columns(2);
		Input("start", "开始时间", "0", row);
		Input("end", "结束时间", end, row);
		Grid.SetColumn((FrameworkElement)row.Children[1], 1);
	}

	private void AddSharedVideoPreview()
	{
		// previewArea is intentionally shared across operations. Detach it from
		// any previous responsive wrapper before adding it to this page's tree.
		DetachElementFromParent(previewArea);
		videoPreviewSection.Children.Add(Text("视频预览", 16.0, semibold: true));
		if (operation == "merge")
		{
			Grid previewAndChoices = new Grid
			{
				ColumnSpacing = 14.0,
				RowSpacing = 14.0,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			previewAndChoices.Children.Add(previewArea);
			previewAndChoices.Children.Add(BuildMergePreviewChoicePanel());
			previewAndChoices.SizeChanged += (_, _) => ArrangeMergePreviewColumns(previewAndChoices);
			ArrangeMergePreviewColumns(previewAndChoices);
			videoPreviewSection.Children.Add(previewAndChoices);
		}
		else videoPreviewSection.Children.Add(previewArea);
		UpdatePreviewViewportSize();
	}

	private Border BuildMergePreviewChoicePanel()
	{
		StackPanel content = new StackPanel { Spacing = 8.0 };
		content.Children.Add(Text("合并顺序", 14.0, semibold: true));
		mergePreviewCurrentLabel = Text("当前预览：尚未选择素材", 12.0, semibold: true);
		mergePreviewCurrentLabel.TextWrapping = TextWrapping.Wrap;
		mergePreviewCurrentLabel.Foreground = ThemeBrush("TextFillColorPrimaryBrush", Colors.White);
		content.Children.Add(mergePreviewCurrentLabel);
		mergePreviewChoiceList = new StackPanel { Spacing = 6.0 };
		mergePreviewChoiceList.Children.Add(Text("添加视频后，可在此选择要核对的素材。", 12.0));
		ScrollViewer choicesScroll = new ScrollViewer
		{
			Content = mergePreviewChoiceList,
			MaxHeight = 440.0,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		content.Children.Add(choicesScroll);
		return new Border
		{
			Padding = new Thickness(12.0),
			CornerRadius = new CornerRadius(10.0),
			BorderThickness = new Thickness(1.0),
			BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 48, 58, 69)),
			Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 20, 25, 31)),
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Child = content
		};
	}

	private static void ArrangeMergePreviewColumns(Grid grid)
	{
		int columns = grid.ActualWidth >= 820.0 ? 2 : 1;
		if (grid.Tag is int previousColumns && previousColumns == columns) return;
		grid.Tag = columns;
		grid.ColumnDefinitions.Clear();
		grid.RowDefinitions.Clear();
		if (columns == 2)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(284.0) });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		}
		else
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		}
		for (int child = 0; child < grid.Children.Count; child++)
		{
			Grid.SetRow((FrameworkElement)grid.Children[child], columns == 2 ? 0 : child);
			Grid.SetColumn((FrameworkElement)grid.Children[child], columns == 2 ? child : 0);
		}
	}

	private void RefreshMergePreviewChoices()
	{
		if (mergePreviewChoiceList == null) return;
		mergePreviewListGeneration++;
		mergePreviewEntries.Clear();
		mergePreviewChoiceList.Children.Clear();
		if (inputs.Count == 0)
		{
			mergePreviewChoiceList.Children.Add(Text("添加视频后，可在此选择要核对的素材。", 12.0));
			UpdateMergePreviewChoiceHighlight();
			return;
		}

		selectedMergePreviewIndex = Math.Clamp(selectedMergePreviewIndex, 0, inputs.Count - 1);
		long generation = mergePreviewListGeneration;
		for (int index = 0; index < inputs.Count; index++)
		{
			string path = inputs[index];
			TextBlock ordinal = Text((index + 1).ToString("00", CultureInfo.InvariantCulture), 12.0, semibold: true);
			ordinal.HorizontalTextAlignment = TextAlignment.Center;
			ordinal.VerticalAlignment = VerticalAlignment.Center;
			Border badge = new Border
			{
				Width = 30.0,
				Height = 30.0,
				CornerRadius = new CornerRadius(15.0),
				Child = ordinal
			};
			StackPanel details = new StackPanel { Spacing = 3.0, VerticalAlignment = VerticalAlignment.Center };
			TextBlock fileName = Text(Path.GetFileName(path), 12.0, semibold: true);
			fileName.TextTrimming = TextTrimming.CharacterEllipsis;
			fileName.TextWrapping = TextWrapping.NoWrap;
			ToolTipService.SetToolTip(fileName, path);
			TextBlock metadata = Text(mergeMetadataCache.TryGetValue(path, out string? cached) ? cached : "正在读取视频信息…", 11.0);
			metadata.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 151, 166, 181));
			metadata.TextTrimming = TextTrimming.CharacterEllipsis;
			metadata.TextWrapping = TextWrapping.NoWrap;
			details.Children.Add(fileName);
			details.Children.Add(metadata);
			Grid row = new Grid { ColumnSpacing = 9.0, VerticalAlignment = VerticalAlignment.Center };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			row.Children.Add(badge);
			Grid.SetColumn(details, 1);
			row.Children.Add(details);
			Border surface = new Border
			{
				Padding = new Thickness(8.0),
				CornerRadius = new CornerRadius(8.0),
				BorderThickness = new Thickness(1.0),
				Child = row
			};
			int itemIndex = index;
			Button button = new Button
			{
				Content = surface,
				Padding = new Thickness(0.0),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Background = new SolidColorBrush(Colors.Transparent),
				BorderThickness = new Thickness(0.0)
			};
			button.Click += (_, _) => SelectMergePreviewItem(itemIndex);
			mergePreviewChoiceList.Children.Add(button);
			mergePreviewEntries.Add(new MergePreviewEntry(path, button, surface, badge, metadata));
			if (!mergeMetadataCache.ContainsKey(path)) _ = LoadMergeMetadataForItemAsync(path, metadata, generation);
		}
		UpdateMergePreviewChoiceHighlight();
	}

	private void UpdateMergePreviewChoiceHighlight()
	{
		for (int index = 0; index < mergePreviewEntries.Count; index++)
		{
			bool selected = index == selectedMergePreviewIndex;
			MergePreviewEntry entry = mergePreviewEntries[index];
			entry.Surface.Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 27, 32, 39));
			entry.Surface.BorderBrush = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush", selected ? Color.FromArgb(255, 83, 157, 211) : Color.FromArgb(255, 54, 63, 73));
			entry.Badge.Background = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "ControlFillColorSecondaryBrush", selected ? Color.FromArgb(255, 46, 124, 181) : Color.FromArgb(255, 48, 57, 67));
			((TextBlock)entry.Badge.Child).Foreground = ThemeBrush(selected ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush", Colors.White);
		}
		if (mergePreviewCurrentLabel != null)
		{
			mergePreviewCurrentLabel.Text = inputs.Count == 0
				? "当前预览：尚未选择素材"
				: $"当前预览：第 {selectedMergePreviewIndex + 1} 条 / 共 {inputs.Count} 条 · {Path.GetFileName(inputs[selectedMergePreviewIndex])}";
		}
	}

	private void SelectMergePreviewItem(int index)
	{
		if (operation != "merge" || index < 0 || index >= inputs.Count) return;
		selectedMergePreviewIndex = index;
		UpdateMergePreviewChoiceHighlight();
		UpdateMergePreviewSource();
	}

	private void UpdateMergePreviewSource()
	{
		if (operation != "merge") return;
		if (inputs.Count == 0)
		{
			StopVideoPreview();
			return;
		}
		selectedMergePreviewIndex = Math.Clamp(selectedMergePreviewIndex, 0, inputs.Count - 1);
		string path = inputs[selectedMergePreviewIndex];
		if (IsAudioPath(path))
		{
			StopVideoPreview();
			previewHint.Text = "该素材没有视频画面可供预览。";
			previewPlaceholder.Text = "仅含音频的素材无法预览";
			return;
		}
		if (previewPlayer == null || !string.Equals(previewSourcePath, path, StringComparison.OrdinalIgnoreCase))
			_ = LoadVideoPreviewAsync(path);
	}

	private async Task LoadMergeMetadataForItemAsync(string path, TextBlock target, long generation)
	{
		string metadata;
		try
		{
			if (mergeMetadataCache.TryGetValue(path, out string? cached)) metadata = cached;
			else
			{
				if (!mergeMetadataTasks.TryGetValue(path, out Task<string>? task))
				{
					task = ReadMergeVideoMetadataAsync(path);
					mergeMetadataTasks[path] = task;
				}
				metadata = await task;
				mergeMetadataCache[path] = metadata;
				mergeMetadataTasks.Remove(path);
			}
		}
		catch
		{
			metadata = "无法读取视频信息";
		}
		if (generation != mergePreviewListGeneration || operation != "merge") return;
		target.Text = metadata;
	}

	private static async Task<string> ReadMergeVideoMetadataAsync(string path)
	{
		try
		{
			StorageFile file = await StorageFile.GetFileFromPathAsync(path);
			VideoProperties properties = await file.Properties.GetVideoPropertiesAsync();
			List<string> details = new List<string>(2);
			if (properties.Duration > TimeSpan.Zero) details.Add(FormatTimelineTime(properties.Duration.TotalSeconds));
			if (properties.Width > 0 && properties.Height > 0) details.Add($"{properties.Width} × {properties.Height}");
			return details.Count > 0 ? string.Join(" · ", details) : "未提供时长或分辨率";
		}
		catch
		{
			return "无法读取视频信息";
		}
	}

	private void AddAudioWaveforms()
	{
		if (sourceWaveformView == null)
		{
			sourceWaveformView = new AudioWaveformView("素材音频");
			secondaryWaveformView = new AudioWaveformView("替换音轨");
			outputWaveformView = new AudioWaveformView("降噪后");
		}

		if (operation == "replace")
		{
			sourceWaveformView.Title = "原视频音轨";
			sourceWaveformView.SetMessage("选择带声音的视频后显示采样波形");
			secondaryWaveformView!.Title = "替换音轨";
			secondaryWaveformView.SetMessage("添加替换音轨后显示采样波形");
			settings.Children.Add(sourceWaveformView);
			settings.Children.Add(secondaryWaveformView);
		}
		else if (operation == "denoise")
		{
			sourceWaveformView.Title = "降噪前";
			sourceWaveformView.SetMessage("选择含音频的素材后提取波形");
			outputWaveformView!.Title = "降噪后";
			outputWaveformView.SetMessage("处理完成后显示输出波形");
			settings.Children.Add(sourceWaveformView);
			settings.Children.Add(outputWaveformView);
			settings.Children.Add(Text("两条波形使用相同的时间与振幅刻度。波形只展示采样电平，不能单独判断听感或音质。", 12.0));
		}
		else
		{
			sourceWaveformView.Title = "素材音频";
			sourceWaveformView.SetMessage("选择含音频的素材后提取波形");
			settings.Children.Add(sourceWaveformView);
		}
	}

	private void UpdatePreviewViewportSize()
	{
		double availableWidth = previewArea.ActualWidth;
		if (!double.IsFinite(availableWidth) || availableWidth < 64.0) availableWidth = 900.0;
		double windowHeight = root.ActualHeight;
		if (!double.IsFinite(windowHeight) || windowHeight < 240.0) windowHeight = 900.0;
		double ratio = double.IsFinite(previewAspectRatio) && previewAspectRatio > 0.1 && previewAspectRatio < 5.0
			? previewAspectRatio
			: 16.0 / 9.0;
		availableWidth = Math.Min(1080.0, availableWidth);
		double heightCap = Math.Clamp(windowHeight * 0.45, 260.0, 460.0);
		double height = Math.Min(heightCap, availableWidth / ratio);
		double width = height * ratio;
		previewViewport.Width = Math.Max(1.0, width);
		previewViewport.Height = Math.Max(1.0, height);
	}

	private static TextBlock[] CreateTextOverlayOutline()
	{
		return Enumerable.Range(0, TextOverlayOutlineOffsets.Length)
			.Select(_ => new TextBlock
			{
				Foreground = new SolidColorBrush(Color.FromArgb(191, 0, 0, 0)),
				FontFamily = new FontFamily("Microsoft YaHei"),
				TextWrapping = TextWrapping.NoWrap,
				IsHitTestVisible = false,
				Visibility = Visibility.Collapsed
			})
			.ToArray();
	}

	private void HideTextPreviewOverlay()
	{
		textOverlay.Visibility = Visibility.Collapsed;
		foreach (TextBlock outline in textOverlayOutline) outline.Visibility = Visibility.Collapsed;
		textOverlayCanvas.Visibility = Visibility.Collapsed;
	}

	private bool TryGetPreviewImageRect(out Rect imageRect, out double scale)
	{
		double viewportWidth = previewViewport.ActualWidth;
		double viewportHeight = previewViewport.ActualHeight;
		if (previewSourceWidth == 0 || previewSourceHeight == 0 || viewportWidth <= 0.0 || viewportHeight <= 0.0)
		{
			imageRect = default;
			scale = 0.0;
			return false;
		}

		scale = Math.Min(viewportWidth / previewSourceWidth, viewportHeight / previewSourceHeight);
		if (!double.IsFinite(scale) || scale <= 0.0)
		{
			imageRect = default;
			return false;
		}

		double imageWidth = previewSourceWidth * scale;
		double imageHeight = previewSourceHeight * scale;
		imageRect = new Rect((viewportWidth - imageWidth) / 2.0, (viewportHeight - imageHeight) / 2.0, imageWidth, imageHeight);
		return true;
	}

	private int TextOption(string key, int fallback)
	{
		NumberBox? box = key switch
		{
			"x" => textXBox,
			"y" => textYBox,
			"fontSize" => textFontSizeBox,
			_ => null
		};
		if (box == null || !double.IsFinite(box.Value) || box.Value < int.MinValue || box.Value > int.MaxValue)
			return key == "fontSize" ? currentTextFontSize : fallback;
		return (int)box.Value;
	}

	private void UpdateTextPreviewOverlay(double? playbackSeconds = null)
	{
		if (operation != "text" || previewPlayer == null || mediaDurationSeconds <= 0.0 || !values.TryGetValue("text", out Func<object>? getText) || !TryGetPreviewImageRect(out Rect imageRect, out double scale))
		{
			HideTextPreviewOverlay();
			return;
		}
		string text = getText()?.ToString() ?? string.Empty;
		if (text.Length == 0)
		{
			HideTextPreviewOverlay();
			return;
		}

		double position = playbackSeconds ?? previewPlayer.PlaybackSession.Position.TotalSeconds;
		if (position < trimStartSeconds || position > trimEndSeconds)
		{
			HideTextPreviewOverlay();
			return;
		}

		int x = Math.Clamp(TextOption("x", 50), 0, (int)Math.Min((uint)int.MaxValue, previewSourceWidth - 1));
		int y = Math.Clamp(TextOption("y", 50), 0, (int)Math.Min((uint)int.MaxValue, previewSourceHeight - 1));
		int fontSize = Math.Max(1, TextOption("fontSize", 42));
		textOverlay.Text = text;
		textOverlay.FontSize = Math.Max(1.0, fontSize * scale);
		double left = imageRect.X + x * scale;
		double top = imageRect.Y + y * scale;
		foreach (int index in Enumerable.Range(0, textOverlayOutline.Length))
		{
			TextBlock outline = textOverlayOutline[index];
			(double offsetX, double offsetY) = TextOverlayOutlineOffsets[index];
			outline.Text = text;
			outline.FontSize = textOverlay.FontSize;
			Canvas.SetLeft(outline, left + offsetX * scale);
			Canvas.SetTop(outline, top + offsetY * scale);
			outline.Visibility = Visibility.Visible;
		}
		Canvas.SetLeft(textOverlay, left);
		Canvas.SetTop(textOverlay, top);
		textOverlay.Visibility = Visibility.Visible;
		textOverlayCanvas.Visibility = Visibility.Visible;
	}

	private void TextOverlayPointerPressed(object sender, PointerRoutedEventArgs e)
	{
		if (operation != "text" || previewSourceWidth == 0 || previewSourceHeight == 0 || textOverlayCanvas.Visibility != Visibility.Visible) return;
		Point point = e.GetCurrentPoint(textOverlayCanvas).Position;
		textDragOffset = new Point(point.X - Canvas.GetLeft(textOverlay), point.Y - Canvas.GetTop(textOverlay));
		textDragPointerId = e.Pointer.PointerId;
		textOverlay.CapturePointer(e.Pointer);
		e.Handled = true;
	}

	private void TextOverlayPointerMoved(object sender, PointerRoutedEventArgs e)
	{
		if (textDragPointerId != e.Pointer.PointerId || !TryGetPreviewImageRect(out Rect imageRect, out double scale)) return;
		Point point = e.GetCurrentPoint(textOverlayCanvas).Position;
		double maxX = Math.Min(int.MaxValue, previewSourceWidth - 1.0);
		double maxY = Math.Min(int.MaxValue, previewSourceHeight - 1.0);
		int x = (int)Math.Round(Math.Clamp((point.X - textDragOffset.X - imageRect.X) / scale, 0.0, maxX));
		int y = (int)Math.Round(Math.Clamp((point.Y - textDragOffset.Y - imageRect.Y) / scale, 0.0, maxY));
		updatingTextControls = true;
		if (textXBox != null) textXBox.Value = x;
		if (textYBox != null) textYBox.Value = y;
		updatingTextControls = false;
		UpdateTextPreviewOverlay();
		e.Handled = true;
	}

	private void TextOverlayPointerReleased(object sender, PointerRoutedEventArgs e)
	{
		if (textDragPointerId == e.Pointer.PointerId)
		{
			textOverlay.ReleasePointerCaptures();
			textDragPointerId = null;
			e.Handled = true;
		}
	}

	private void AddTrimPreview()
	{
		// These controls belong to one page render. Reusing their disconnected WinUI
		// peers across several tool switches can throw 0x800F1000.
		previewSeek = new Slider { Minimum = 0.0, Maximum = 1.0, IsEnabled = false };
		previewClock = Text("播放位置 00:00.000 / 00:00.000", 12.0, semibold: true);
		previewClock.FontFamily = new FontFamily("Segoe UI");
		previewClock.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 185, 198, 212));
		previewClock.TextAlignment = TextAlignment.Right;
		previewClock.HorizontalAlignment = HorizontalAlignment.Right;
		trimRangeCanvas = new Canvas
		{
			Height = 48.0,
			MinWidth = 80.0,
			Background = new SolidColorBrush(Colors.Transparent),
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		trimTrack = new Border
		{
			Height = 6.0,
			CornerRadius = new CornerRadius(3.0),
			Background = ThemeBrush("ControlFillColorSecondaryBrush", Color.FromArgb(255, 50, 58, 68)),
			IsHitTestVisible = false
		};
		trimSelection = new Border
		{
			Height = 6.0,
			CornerRadius = new CornerRadius(3.0),
			Background = ThemeBrush("AccentFillColorDefaultBrush", Color.FromArgb(255, 48, 119, 175)),
			IsHitTestVisible = false
		};
		trimStartThumb = CreateTrimThumb();
		trimEndThumb = CreateTrimThumb();
		trimPlayhead = new Border
		{
			Width = 2.0,
			Height = 28.0,
			CornerRadius = new CornerRadius(1.0),
			Background = ThemeBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 239, 245, 251)),
			IsHitTestVisible = false
		};
		trimPlayheadCap = new Microsoft.UI.Xaml.Shapes.Ellipse
		{
			Width = 8.0,
			Height = 8.0,
			Fill = ThemeBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 239, 245, 251)),
			Stroke = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 22, 28, 35)),
			StrokeThickness = 1.0,
			IsHitTestVisible = false
		};
		trimRangeLabel = Text("选区 00:00.000 → 00:10.000 · 时长 00:10.000", 12.0, semibold: true);
		trimRangeLabel.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 218, 226, 235));
		previewSeekEventAttached = false;
		trimRangeEventsAttached = false;
		Grid timelineHeader = new Grid { ColumnSpacing = 12.0, VerticalAlignment = VerticalAlignment.Center };
		timelineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		timelineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		TextBlock rangeHeading = Text("时间范围", 14.0, semibold: true);
		rangeHeading.Foreground = ThemeBrush("TextFillColorPrimaryBrush", Colors.White);
		timelineHeader.Children.Add(rangeHeading);
		Grid.SetColumn(previewClock, 1);
		timelineHeader.Children.Add(previewClock);
		Grid seekRow = new Grid { ColumnSpacing = 10.0, VerticalAlignment = VerticalAlignment.Center };
		seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		TextBlock seekLabel = Text("预览", 12.0);
		seekLabel.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 155, 169, 184));
		seekRow.Children.Add(seekLabel);
		Grid.SetColumn(previewSeek, 1);
		previewSeek.HorizontalAlignment = HorizontalAlignment.Stretch;
		previewSeek.VerticalAlignment = VerticalAlignment.Center;
		ToolTipService.SetToolTip(previewSeek, "拖动以定位预览播放位置");
		if (!previewSeekEventAttached)
		{
			previewSeek.ValueChanged += (_, e) =>
			{
				if (!updatingTrimControls && previewPlayer != null && mediaDurationSeconds > 0.0)
				{
					double position = Math.Clamp(e.NewValue, 0.0, mediaDurationSeconds);
					previewPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(position);
					UpdatePreviewClock(position);
					UpdateTextPreviewOverlay(position);
				}
			};
			previewSeekEventAttached = true;
		}
		seekRow.Children.Add(previewSeek);
		trimRangeCanvas.Children.Clear();
		trimRangeCanvas.Children.Add(trimTrack);
		trimRangeCanvas.Children.Add(trimSelection);
		trimRangeCanvas.Children.Add(trimPlayhead);
		trimRangeCanvas.Children.Add(trimPlayheadCap);
		trimRangeCanvas.Children.Add(trimStartThumb);
		trimRangeCanvas.Children.Add(trimEndThumb);
		if (!trimRangeEventsAttached)
		{
			trimRangeCanvas.SizeChanged += (_, _) => UpdateTrimRangeVisual();
			trimRangeCanvas.PointerPressed += (_, e) =>
			{
				if (mediaDurationSeconds <= 0.0) return;
				Point p = e.GetCurrentPoint(trimRangeCanvas).Position;
				double trackWidth = Math.Max(1.0, trimRangeCanvas.ActualWidth - TrimThumbWidth);
				double thumbCenter = TrimThumbWidth / 2.0;
				double startX = thumbCenter + trimStartSeconds / mediaDurationSeconds * trackWidth;
				double endX = thumbCenter + trimEndSeconds / mediaDurationSeconds * trackWidth;
				draggingTrimStart = Math.Abs(p.X - startX) <= Math.Abs(p.X - endX);
				trimPointerId = e.Pointer.PointerId;
				trimRangeCanvas.CapturePointer(e.Pointer);
				UpdateTrimAtX(p.X);
				e.Handled = true;
			};
			trimRangeCanvas.PointerMoved += (_, e) =>
			{
				if (trimPointerId == e.Pointer.PointerId)
				{
					UpdateTrimAtX(e.GetCurrentPoint(trimRangeCanvas).Position.X);
					e.Handled = true;
				}
			};
			trimRangeCanvas.PointerReleased += (_, e) => ReleaseTrimPointer(e.Pointer.PointerId);
			trimRangeCanvas.PointerCanceled += (_, e) => ReleaseTrimPointer(e.Pointer.PointerId);
			trimRangeCanvas.PointerCaptureLost += (_, _) => trimPointerId = null;
			trimRangeEventsAttached = true;
		}
		StackPanel timelineContent = new StackPanel { Spacing = 8.0 };
		timelineContent.Children.Add(timelineHeader);
		timelineContent.Children.Add(trimRangeCanvas);
		timelineContent.Children.Add(seekRow);
		timelineContent.Children.Add(trimRangeLabel);
		UIElement timelineSurfaceContent = timelineContent;
		if (operation == "text")
		{
			StackPanel timeInputs = new StackPanel { Spacing = 8.0 };
			TextBlock timeHeading = Text("时间精调", 14.0, semibold: true);
			timeHeading.Foreground = ThemeBrush("TextFillColorPrimaryBrush", Colors.White);
			timeInputs.Children.Add(timeHeading);
			Input("start", "开始时间（秒）", "0", timeInputs);
			Input("end", "结束时间（秒）", "5", timeInputs);
			foreach (TextBox box in timeInputs.Children.OfType<TextBox>())
			{
				box.MinWidth = 176.0;
				box.HorizontalAlignment = HorizontalAlignment.Stretch;
			}
			Border timeInputsSurface = new Border
			{
				Padding = new Thickness(12.0),
				CornerRadius = new CornerRadius(8.0),
				BorderThickness = new Thickness(1.0),
				BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 45, 54, 64)),
				Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 19, 24, 30)),
				Child = timeInputs
			};
			Grid timelineAndTimes = new Grid
			{
				ColumnSpacing = 16.0,
				RowSpacing = 12.0,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			timelineAndTimes.Children.Add(timelineContent);
			timelineAndTimes.Children.Add(timeInputsSurface);
			timelineAndTimes.SizeChanged += (_, _) => ArrangeTimelineAndTimeInputs(timelineAndTimes);
			ArrangeTimelineAndTimeInputs(timelineAndTimes);
			timelineSurfaceContent = timelineAndTimes;
		}
		trimTimelineSurface = new Border
		{
			MaxWidth = operation == "text" ? 1080.0 : 760.0,
			HorizontalAlignment = operation == "text" ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
			Margin = new Thickness(0.0, 4.0, 0.0, 0.0),
			Padding = new Thickness(16.0, 14.0, 16.0, 14.0),
			CornerRadius = new CornerRadius(12.0),
			BorderThickness = new Thickness(1.0),
			BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 52, 61, 72)),
			Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 23, 28, 35)),
			Child = timelineSurfaceContent
		};
		videoPreviewSection.Children.Add(trimTimelineSurface);
		trimRangeCanvas.IsHitTestVisible = false;
		UpdateTrimRangeVisual();
	}

	private static void ArrangeTimelineAndTimeInputs(Grid grid)
	{
		int columns = grid.ActualWidth >= 760.0 ? 2 : 1;
		int rows = columns == 2 ? 1 : 2;
		grid.ColumnDefinitions.Clear();
		grid.RowDefinitions.Clear();
		if (columns == 2)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232.0) });
		}
		else
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		}
		for (int row = 0; row < rows; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		for (int child = 0; child < grid.Children.Count; child++)
		{
			Grid.SetRow((FrameworkElement)grid.Children[child], columns == 2 ? 0 : child);
			Grid.SetColumn((FrameworkElement)grid.Children[child], columns == 2 ? child : 0);
		}
	}

	private static Border CreateTrimThumb()
	{
		return new Border
		{
			Width = TrimThumbWidth,
			Height = TrimThumbHeight,
			CornerRadius = new CornerRadius(6.0),
			Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 29, 38, 48)),
			BorderBrush = ThemeBrush("AccentFillColorDefaultBrush", Color.FromArgb(255, 119, 176, 220)),
			BorderThickness = new Thickness(1.0),
			IsHitTestVisible = false,
			Child = new Border
			{
				Width = 2.0,
				Height = 10.0,
				CornerRadius = new CornerRadius(1.0),
				Background = ThemeBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 208, 223, 238)),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center
			}
		};
	}

	private void ReleaseTrimPointer(uint pointerId)
	{
		if (trimPointerId == pointerId)
		{
			trimRangeCanvas.ReleasePointerCaptures();
			trimPointerId = null;
		}
	}

	private void UpdateTrimAtX(double x)
	{
		double duration = mediaDurationSeconds;
		if (duration <= 0.0) return;
		double ratio = Math.Clamp((x - TrimThumbWidth / 2.0) / Math.Max(1.0, trimRangeCanvas.ActualWidth - TrimThumbWidth), 0.0, 1.0);
		double value = ratio * duration;
		double gap = Math.Min(0.05, duration);
		if (draggingTrimStart) trimStartSeconds = Math.Min(value, Math.Max(0.0, trimEndSeconds - gap));
		else trimEndSeconds = Math.Max(value, Math.Min(duration, trimStartSeconds + gap));
		SyncTrimBoxes();
		UpdateTrimRangeVisual();
		SeekPreview(draggingTrimStart ? trimStartSeconds : trimEndSeconds);
	}

	private void OnTrimInputChanged(bool isStart)
	{
		if (updatingTrimControls || mediaDurationSeconds <= 0.0) return;
		TextBox? box = isStart ? trimStartBox : trimEndBox;
		if (box == null || !double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double raw))
		{
			try { raw = ParseSeconds(box?.Text ?? ""); } catch { return; }
		}
		double value = Math.Clamp(raw, 0.0, mediaDurationSeconds);
		double gap = Math.Min(0.05, mediaDurationSeconds);
		if (isStart) trimStartSeconds = Math.Min(value, Math.Max(0.0, trimEndSeconds - gap));
		else trimEndSeconds = Math.Max(value, Math.Min(mediaDurationSeconds, trimStartSeconds + gap));
		SyncTrimBoxes();
		UpdateTrimRangeVisual();
	}

	private void SyncTrimBoxes()
	{
		updatingTrimControls = true;
		if (trimStartBox != null) trimStartBox.Text = trimStartSeconds.ToString("0.###", CultureInfo.InvariantCulture);
		if (trimEndBox != null) trimEndBox.Text = trimEndSeconds.ToString("0.###", CultureInfo.InvariantCulture);
		updatingTrimControls = false;
		UpdateTrimRangeLabel();
		UpdateTextPreviewOverlay();
	}

	private void UpdateTrimRangeLabel() => trimRangeLabel.Text = $"选区  {FormatTimelineTime(trimStartSeconds)}  →  {FormatTimelineTime(trimEndSeconds)}     ·     时长 {FormatTimelineTime(Math.Max(0.0, trimEndSeconds - trimStartSeconds))}";

	private void UpdateTrimRangeVisual()
	{
		double width = trimRangeCanvas.ActualWidth;
		if (width <= TrimThumbWidth) return;
		double thumbCenter = TrimThumbWidth / 2.0;
		double trackWidth = width - TrimThumbWidth;
		double centerY = trimRangeCanvas.Height / 2.0;
		double trackTop = centerY - trimTrack.Height / 2.0;
		Canvas.SetLeft(trimTrack, thumbCenter);
		Canvas.SetTop(trimTrack, trackTop);
		trimTrack.Width = trackWidth;
		trimSelection.Height = trimTrack.Height;
		Canvas.SetTop(trimSelection, trackTop);
		double startRatio = mediaDurationSeconds > 0.0 ? Math.Clamp(trimStartSeconds / mediaDurationSeconds, 0.0, 1.0) : 0.0;
		double endRatio = mediaDurationSeconds > 0.0 ? Math.Clamp(trimEndSeconds / mediaDurationSeconds, 0.0, 1.0) : 1.0;
		double startX = thumbCenter + startRatio * trackWidth;
		double endX = thumbCenter + endRatio * trackWidth;
		Canvas.SetLeft(trimSelection, startX);
		trimSelection.Width = Math.Max(0.0, endX - startX);
		double thumbTop = centerY - TrimThumbHeight / 2.0;
		Canvas.SetLeft(trimStartThumb, startX - TrimThumbWidth / 2.0);
		Canvas.SetTop(trimStartThumb, thumbTop);
		Canvas.SetLeft(trimEndThumb, endX - TrimThumbWidth / 2.0);
		Canvas.SetTop(trimEndThumb, thumbTop);
		double playheadX = thumbCenter + Math.Clamp(previewPositionSeconds / Math.Max(mediaDurationSeconds, 0.001), 0.0, 1.0) * trackWidth;
		Canvas.SetLeft(trimPlayhead, playheadX - trimPlayhead.Width / 2.0);
		Canvas.SetTop(trimPlayhead, centerY - trimPlayhead.Height / 2.0);
		Canvas.SetLeft(trimPlayheadCap, playheadX - trimPlayheadCap.Width / 2.0);
		Canvas.SetTop(trimPlayheadCap, centerY - TrimThumbHeight / 2.0);
		UpdateTrimRangeLabel();
	}

	private async Task LoadVideoPreviewAsync(string path)
	{
		StopVideoPreview();
		previewSourcePath = path;
		previewHint.Text = "正在加载视频预览…";
		previewPlaceholder.Text = "正在载入视频画面…";
		long generation = previewGeneration;
		MediaPlayer player = new MediaPlayer { AutoPlay = false };
		previewPlayer = player;
		try
		{
			videoPreview.SetMediaPlayer(player);
			player.MediaOpened += (_, _) =>
			{
				base.DispatcherQueue.TryEnqueue(() =>
				{
					if (generation != previewGeneration || previewPlayer != player) return;
					try
					{
						mediaDurationSeconds = Math.Max(0.0, player.PlaybackSession.NaturalDuration.TotalSeconds);
						uint videoWidth = player.PlaybackSession.NaturalVideoWidth;
						uint videoHeight = player.PlaybackSession.NaturalVideoHeight;
						if (videoWidth > 0 && videoHeight > 0)
						{
							previewSourceWidth = videoWidth;
							previewSourceHeight = videoHeight;
							previewAspectRatio = (double)videoWidth / videoHeight;
							UpdatePreviewViewportSize();
						}
						previewHint.Visibility = Visibility.Collapsed;
						previewPlaceholder.Visibility = Visibility.Collapsed;

						if (operation is not ("trim" or "text") || mediaDurationSeconds <= 0.0)
						{
							UpdateTextPreviewOverlay();
							return;
						}
					if (operation == "trim")
					{
						trimStartSeconds = 0.0;
						trimEndSeconds = mediaDurationSeconds;
					}
					else
					{
						double requestedStart = ReadSecondsOr(trimStartBox, 0.0);
						double requestedEnd = ReadSecondsOr(trimEndBox, Math.Min(5.0, mediaDurationSeconds));
						trimStartSeconds = Math.Clamp(requestedStart, 0.0, mediaDurationSeconds);
						trimEndSeconds = Math.Clamp(requestedEnd, 0.0, mediaDurationSeconds);
						double minGap = Math.Min(0.05, mediaDurationSeconds);
						if (trimEndSeconds - trimStartSeconds < minGap)
						{
							trimEndSeconds = Math.Min(mediaDurationSeconds, trimStartSeconds + minGap);
							trimStartSeconds = Math.Max(0.0, trimEndSeconds - minGap);
						}
					}
					if (textXBox != null) textXBox.Maximum = Math.Max(0.0, previewSourceWidth - 1.0);
					if (textYBox != null) textYBox.Maximum = Math.Max(0.0, previewSourceHeight - 1.0);
					trimRangeCanvas.IsHitTestVisible = true;
					updatingTrimControls = true;
					previewSeek.Maximum = mediaDurationSeconds;
					previewSeek.Value = 0.0;
					previewSeek.IsEnabled = true;
					updatingTrimControls = false;
					SyncTrimBoxes();
					UpdatePreviewClock(0.0);
					UpdateTrimRangeVisual();
					UpdateTextPreviewOverlay(0.0);
					previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
					previewTimer.Tick += (_, _) =>
					{
						if (generation != previewGeneration || previewPlayer != player || mediaDurationSeconds <= 0.0) return;
						double position = player.PlaybackSession.Position.TotalSeconds;
						if (operation == "trim" && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing && position < trimStartSeconds)
						{
							player.PlaybackSession.Position = TimeSpan.FromSeconds(trimStartSeconds);
							position = trimStartSeconds;
						}
						if (operation == "trim" && position >= trimEndSeconds && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
						{
							player.Pause();
								player.PlaybackSession.Position = TimeSpan.FromSeconds(trimStartSeconds);
								position = trimStartSeconds;
							}
							updatingTrimControls = true;
							previewSeek.Value = Math.Clamp(position, 0.0, mediaDurationSeconds);
						updatingTrimControls = false;
						UpdatePreviewClock(position);
						UpdateTextPreviewOverlay(position);
					};
						previewTimer.Start();
					}
					catch (Exception ex)
					{
						if (operation is "trim" or "text") Error("无法读取预览信息：" + ex.Message);
					}
				});
			};
			player.MediaFailed += (_, _) =>
			{
				base.DispatcherQueue.TryEnqueue(() =>
				{
					if (generation != previewGeneration || previewPlayer != player) return;
					previewHint.Text = "无法载入该视频的预览画面。";
					previewHint.Visibility = Visibility.Visible;
					previewPlaceholder.Text = "无法载入视频画面";
					previewPlaceholder.Visibility = Visibility.Visible;
				});
			};

			StorageFile file = await StorageFile.GetFileFromPathAsync(path);
			if (generation != previewGeneration || previewPlayer != player) return;
			player.Source = MediaSource.CreateFromStorageFile(file);
		}
		catch (Exception ex)
		{
			if (generation == previewGeneration && previewPlayer == player)
			{
				Error("无法载入视频预览：" + ex.Message);
				StopVideoPreview();
				previewHint.Text = "无法显示预览，请选择其他视频文件。";
				previewPlaceholder.Text = "无法显示预览";
			}
		}
	}

	private void SeekPreview(double seconds)
	{
		if (previewPlayer == null || mediaDurationSeconds <= 0.0) return;
		double position = Math.Clamp(seconds, 0.0, mediaDurationSeconds);
		previewPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(position);
		updatingTrimControls = true;
		previewSeek.Value = position;
		updatingTrimControls = false;
		UpdatePreviewClock(position);
		UpdateTextPreviewOverlay(position);
	}

	private void UpdatePreviewClock(double position)
	{
		previewPositionSeconds = mediaDurationSeconds > 0.0
			? Math.Clamp(double.IsFinite(position) ? position : 0.0, 0.0, mediaDurationSeconds)
			: 0.0;
		previewClock.Text = $"播放位置 {FormatTimelineTime(previewPositionSeconds)} / {FormatTimelineTime(mediaDurationSeconds)}";
		if (mediaDurationSeconds > 0.0) UpdateTrimRangeVisual();
	}

	private static string FormatTimelineTime(double seconds)
	{
		if (!double.IsFinite(seconds) || seconds < 0.0) seconds = 0.0;
		TimeSpan time = TimeSpan.FromSeconds(seconds);
		return time.TotalHours >= 1.0
			? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}"
			: $"{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
	}

	private static string FormatTime(double seconds)
	{
		if (!double.IsFinite(seconds) || seconds < 0.0) seconds = 0.0;
		TimeSpan t = TimeSpan.FromSeconds(seconds);
		return t.TotalHours >= 1.0 ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
	}

	private static double ParseSeconds(string value)
	{
		if (value.Contains(':'))
		{
			if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out TimeSpan time) || time < TimeSpan.Zero)
				throw new ArgumentException("时间格式无效。");
			return time.TotalSeconds;
		}
		return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
	}

	private static double ReadSecondsOr(TextBox? box, double fallback)
	{
		if (box == null || string.IsNullOrWhiteSpace(box.Text)) return fallback;
		try
		{
			double value = ParseSeconds(box.Text.Trim());
			return double.IsFinite(value) && value >= 0.0 ? value : fallback;
		}
		catch
		{
			return fallback;
		}
	}

	private void StopVideoPreview()
	{
		previewGeneration++;
		previewSourcePath = null;
		previewTimer?.Stop();
		previewTimer = null;
		mediaDurationSeconds = 0.0;
		previewPositionSeconds = 0.0;
		previewSourceWidth = 0;
		previewSourceHeight = 0;
		textDragPointerId = null;
		HideTextPreviewOverlay();
		try { textOverlay.ReleasePointerCaptures(); } catch { }
		try { trimRangeCanvas.ReleasePointerCaptures(); } catch { }
		trimPointerId = null;
		if (previewPlayer != null)
		{
			MediaPlayer retiring = previewPlayer;
			previewPlayer = null;
			try { videoPreview.SetMediaPlayer(null); } catch { }
			try { retiring.Pause(); } catch { }
			try { retiring.Source = null; } catch { }
			try { retiring.Dispose(); } catch { }
		}
		previewAspectRatio = 16.0 / 9.0;
		UpdatePreviewViewportSize();
		previewHint.Text = "选择视频后，画面会在这里按原始比例预览。";
		previewHint.Visibility = Visibility.Visible;
		previewPlaceholder.Text = "暂无预览\n选择视频后显示画面";
		previewPlaceholder.Visibility = Visibility.Visible;
		previewSeek.IsEnabled = false;
		trimRangeCanvas.IsHitTestVisible = false;
		previewSeek.Maximum = 1.0;
		updatingTrimControls = true;
		previewSeek.Value = 0.0;
		updatingTrimControls = false;
		previewClock.Text = $"播放位置 {FormatTimelineTime(0.0)} / {FormatTimelineTime(0.0)}";
	}

	private void Numbers((string Key, string Label, int Value)[] fields, Panel? parent = null)
	{
		Grid row = Columns(fields.Length, parent);
		for (int i = 0; i < fields.Length; i++)
		{
			(string Key, string Label, int Value) f = fields[i];
			NumberBox numberBox = new NumberBox();
			numberBox.Header = f.Label;
			numberBox.Value = f.Value;
			NumberBox numberBox2 = numberBox;
			string item = f.Key;
			bool flag = ((item == "width" || item == "height") ? true : false);
			numberBox2.Minimum = (flag ? 2 : ((f.Key == "fontSize") ? 1 : 0));
			numberBox.Maximum = 16384.0;
			numberBox.SmallChange = 1.0;
			numberBox.SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact;
			numberBox.HorizontalAlignment = HorizontalAlignment.Stretch;
			NumberBox n = numberBox;
			values[f.Key] = delegate
			{
				if (!double.IsFinite(n.Value))
				{
					throw new ArgumentException("请填写" + f.Label + "。");
				}
				return checked((int)n.Value);
			};
			if (operation == "text")
			{
				switch (f.Key)
				{
					case "x": textXBox = n; break;
					case "y": textYBox = n; break;
					case "fontSize": textFontSizeBox = n; break;
				}
				n.ValueChanged += (_, _) =>
				{
					if (!updatingTextControls) UpdateTextPreviewOverlay();
				};
			}
			Grid.SetColumn(n, i);
			row.Children.Add(n);
		}
	}

	private void AddTextFontSizeControl(Panel? parent = null)
	{
		const int minimum = 8;
		const int maximum = 192;
		StackPanel section = new StackPanel { Spacing = 6.0 };
		Grid heading = new Grid { ColumnSpacing = 12.0 };
		heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		heading.Children.Add(Text("字号", 14.0, semibold: true));
		TextBlock range = Text("8–192 px", 12.0);
		range.Foreground = new SolidColorBrush(Color.FromArgb(255, 145, 158, 173));
		Grid.SetColumn(range, 1);
		heading.Children.Add(range);
		section.Children.Add(heading);

		Grid row = new Grid { ColumnSpacing = 12.0, VerticalAlignment = VerticalAlignment.Center };
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		Slider slider = new Slider
		{
			Minimum = minimum,
			Maximum = maximum,
			Value = currentTextFontSize,
			StepFrequency = 1.0,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Center
		};
		NumberBox numeric = new NumberBox
		{
			Header = "像素",
			Minimum = minimum,
			Maximum = maximum,
			Value = currentTextFontSize,
			SmallChange = 1.0,
			SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
			Width = 132.0,
			HorizontalAlignment = HorizontalAlignment.Right
		};
		Grid.SetColumn(slider, 0);
		Grid.SetColumn(numeric, 1);
		row.Children.Add(slider);
		row.Children.Add(numeric);
		section.Children.Add(row);
		(parent ?? settings).Children.Add(section);

		textFontSizeSlider = slider;
		textFontSizeBox = numeric;
		values["fontSize"] = () =>
		{
			if (!double.IsFinite(numeric.Value)) throw new ArgumentException("字号应为 8 到 192 之间的整数。");
			return Math.Clamp((int)Math.Round(numeric.Value), minimum, maximum);
		};
		slider.ValueChanged += (_, e) =>
		{
			if (updatingFontSizeControls) return;
			SetTextFontSize((int)Math.Round(e.NewValue));
		};
		numeric.ValueChanged += (_, _) =>
		{
			if (updatingFontSizeControls || !double.IsFinite(numeric.Value)) return;
			SetTextFontSize((int)Math.Round(numeric.Value));
		};
		SetTextFontSize(currentTextFontSize);
	}

	private void AddTextFontSelector(Panel? parent = null)
	{
		StackPanel section = new StackPanel { Spacing = 6.0 };
		ComboBox combo = new ComboBox
		{
			Header = "字体家族",
			HorizontalAlignment = HorizontalAlignment.Stretch,
			MinWidth = 180.0
		};
		foreach (TextFontChoice choice in TextFontCatalog.Choices)
		{
			ComboBoxItem item = new ComboBoxItem
			{
				Content = choice.Label,
				Tag = choice.Id,
				IsEnabled = TextFontCatalog.IsAvailable(choice.Id)
			};
			combo.Items.Add(item);
		}
		currentTextFontId = TextFontCatalog.ResolveAvailableId(currentTextFontId);
		int selectedIndex = TextFontCatalog.Choices.ToList().FindIndex(choice => choice.Id == currentTextFontId);
		combo.SelectedIndex = Math.Max(0, selectedIndex);
		bool hasInstalledFont = TextFontCatalog.Choices.Any(choice => TextFontCatalog.IsAvailable(choice.Id));
		combo.IsEnabled = hasInstalledFont;
		TextBlock availability = Text(hasInstalledFont
			? (TextFontCatalog.Choices.Any(choice => !TextFontCatalog.IsAvailable(choice.Id)) ? "缺失字体已禁用；预览和导出使用相同字体。" : "预览和导出使用相同字体。")
			: "未找到可用字体；预览使用系统回退字体，导出使用 FFmpeg 默认字体。", 12.0);
		availability.TextWrapping = TextWrapping.Wrap;
		availability.Foreground = new SolidColorBrush(Color.FromArgb(255, 145, 158, 173));
		section.Children.Add(combo);
		section.Children.Add(availability);
		(parent ?? settings).Children.Add(section);

		values["fontFamily"] = () => currentTextFontId;
		combo.SelectionChanged += (_, _) =>
		{
			if (combo.SelectedItem is ComboBoxItem { Tag: string id } && TextFontCatalog.IsAvailable(id))
			{
				currentTextFontId = id;
				ApplyTextFontChoice(id);
			}
		};
		ApplyTextFontChoice(currentTextFontId);
	}

	private void ApplyTextFontChoice(string id)
	{
		string family = TextFontCatalog.GetUiFamily(id);
		textOverlay.FontFamily = new FontFamily(family);
		foreach (TextBlock outline in textOverlayOutline) outline.FontFamily = new FontFamily(family);
		UpdateTextPreviewOverlay();
	}

	private void SetTextFontSize(int value)
	{
		currentTextFontSize = Math.Clamp(value, 8, 192);
		updatingFontSizeControls = true;
		if (textFontSizeSlider != null) textFontSizeSlider.Value = currentTextFontSize;
		if (textFontSizeBox != null) textFontSizeBox.Value = currentTextFontSize;
		updatingFontSizeControls = false;
		UpdateTextPreviewOverlay();
	}

	private void AddTextColorControls(Panel? parent = null)
	{
		StackPanel section = new StackPanel { Spacing = 8.0 };
		Grid heading = new Grid { ColumnSpacing = 12.0 };
		heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		heading.Children.Add(Text("文字颜色", 14.0, semibold: true));
		textColorHexLabel = Text(FormatTextColor(textColor), 12.0);
		textColorHexLabel.FontFamily = new FontFamily("Segoe UI");
		textColorHexLabel.Foreground = new SolidColorBrush(Color.FromArgb(255, 160, 174, 189));
		Grid.SetColumn(textColorHexLabel, 1);
		heading.Children.Add(textColorHexLabel);
		section.Children.Add(heading);

		StackPanel choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
		textColorSwatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4.0 };
		foreach ((string name, Color color) in TextColorPresets)
		{
			Border swatch = new Border
			{
				Width = 24.0,
				Height = 24.0,
				CornerRadius = new CornerRadius(12.0),
				Background = new SolidColorBrush(color)
			};
			Button button = new Button
			{
				Content = swatch,
				Width = 36.0,
				Height = 36.0,
				Padding = new Thickness(0.0),
				CornerRadius = new CornerRadius(18.0),
				Background = new SolidColorBrush(Colors.Transparent),
				BorderThickness = new Thickness(0.0)
			};
			ToolTipService.SetToolTip(button, $"{name} {FormatTextColor(color)}");
			button.Click += (_, _) => SetTextColor(color);
			textColorSwatches.Children.Add(button);
			textColorSwatchBorders.Add((swatch, color));
		}
		Button custom = new Button
		{
			Content = "自定义…",
			MinWidth = 84.0,
			Height = 36.0,
			Padding = new Thickness(10.0, 0.0, 10.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center
		};
		custom.Click += async (_, _) => await ShowCustomTextColorDialogAsync();
		choices.Children.Add(textColorSwatches);
		choices.Children.Add(custom);
		section.Children.Add(choices);
		(parent ?? settings).Children.Add(section);
		values["textColor"] = () => FormatTextColor(textColor);
		SetTextColor(textColor);
	}

	private void SetTextColor(Color color)
	{
		textColor = Color.FromArgb(byte.MaxValue, color.R, color.G, color.B);
		textOverlay.Foreground = new SolidColorBrush(textColor);
		if (textColorHexLabel != null) textColorHexLabel.Text = FormatTextColor(textColor);
		foreach ((Border swatch, Color preset) in textColorSwatchBorders)
		{
			bool selected = preset == textColor;
			swatch.BorderBrush = new SolidColorBrush(selected
				? Color.FromArgb(255, 82, 163, 227)
				: Color.FromArgb(150, 191, 203, 216));
			swatch.BorderThickness = new Thickness(selected ? 2.0 : 1.0);
		}
		UpdateTextPreviewOverlay();
	}

	private async Task ShowCustomTextColorDialogAsync()
	{
		if (root.XamlRoot == null) return;
		Color previousColor = textColor;
		ColorPicker picker = new ColorPicker { Color = textColor, IsAlphaEnabled = false };
		picker.ColorChanged += (_, e) => SetTextColor(e.NewColor);
		ContentDialog dialog = new ContentDialog
		{
			Title = "自定义文字颜色",
			Content = picker,
			PrimaryButtonText = "应用",
			CloseButtonText = "取消",
			DefaultButton = ContentDialogButton.Primary,
			XamlRoot = root.XamlRoot
		};
		try
		{
			if (await dialog.ShowAsync() != ContentDialogResult.Primary) SetTextColor(previousColor);
		}
		catch (Exception ex)
		{
			SetTextColor(previousColor);
			Error("无法打开颜色选择器：" + ex.Message);
		}
	}

	private static string FormatTextColor(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

	private async Task PickInput(bool audio)
	{
		_ = 1;
		try
		{
			FileOpenPicker picker = new FileOpenPicker();
			InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
			string[] array = ((!audio) ? new string[13]
			{
				".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".ts", ".mp3", ".m4a", ".wav",
				".flac", ".aac", ".ogg"
			} : new string[6] { ".mp3", ".m4a", ".wav", ".flac", ".aac", ".ogg" });
			foreach (string ext in array)
			{
				picker.FileTypeFilter.Add(ext);
			}
			if (operation == "merge" && !audio)
			{
				foreach (StorageFile file in await picker.PickMultipleFilesAsync())
				{
					inputs.Add(file.Path);
				}
			}
			else
			{
				StorageFile file2 = await picker.PickSingleFileAsync();
				if ((object)file2 == null)
				{
					return;
				}
				if (audio)
				{
					secondary = file2.Path;
				}
				else
				{
					inputs.Clear();
					inputs.Add(file2.Path);
				}
			}
			RenderFiles();
			UpdateStart();
		}
		catch (Exception ex)
		{
			Error(ex.Message);
		}
	}

	private void RenderFiles()
	{
		files.Children.Clear();
		fileCount.Text = ((inputs.Count == 0) ? "尚未添加素材" : $"已添加 {inputs.Count} 个素材");
		if (inputs.Count == 0)
		{
			StackPanel empty = new StackPanel
			{
				Spacing = 8.0,
				Padding = new Thickness(12.0, 20.0, 12.0, 20.0),
				HorizontalAlignment = HorizontalAlignment.Center
			};
			empty.Children.Add(new FontIcon
			{
				Glyph = "\ue714",
				FontSize = 32.0,
				Opacity = 0.5
			});
			empty.Children.Add(Text((operation == "merge") ? "添加两个或更多视频以开始合并" : "选择本机文件，开始处理"));
			files.Children.Add(empty);
		}
		for (int i = 0; i < inputs.Count; i++)
		{
			int index = i;
			Grid row = new Grid
			{
				ColumnSpacing = 12.0
			};
			row.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			row.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			TextBlock name = Text($"{i + 1}.  {Path.GetFileName(inputs[i])}");
			ToolTipService.SetToolTip(name, inputs[i]);
			row.Children.Add(name);
			StackPanel buttons = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 4.0
			};
			if (operation == "merge")
			{
				Button up = Action("上移", delegate
				{
					if (selectedMergePreviewIndex == index) selectedMergePreviewIndex = index - 1;
				else if (selectedMergePreviewIndex == index - 1) selectedMergePreviewIndex = index;
					List<string> list = inputs;
					int index2 = index - 1;
					List<string> list2 = inputs;
					int index3 = index;
					string value = inputs[index];
					string value2 = inputs[index - 1];
					list[index2] = value;
					list2[index3] = value2;
					RenderFiles();
				});
				up.IsEnabled = i > 0;
				buttons.Children.Add(up);
			}
			buttons.Children.Add(Action("移除", delegate
			{
				if (operation == "merge")
				{
					if (index < selectedMergePreviewIndex) selectedMergePreviewIndex--;
					else if (index == selectedMergePreviewIndex) selectedMergePreviewIndex = Math.Min(index, inputs.Count - 2);
				}
				inputs.RemoveAt(index);
				if (inputs.Count == 0) selectedMergePreviewIndex = 0;
				else selectedMergePreviewIndex = Math.Clamp(selectedMergePreviewIndex, 0, inputs.Count - 1);
				RenderFiles();
				UpdateStart();
			}));
			Grid.SetColumn(buttons, 1);
			row.Children.Add(buttons);
			files.Children.Add(row);
		}
		if (secondary.Length > 0)
		{
			files.Children.Add(Text("替换音轨：" + Path.GetFileName(secondary)));
		}
		if (operation == "merge")
		{
			if (inputs.Count == 0) selectedMergePreviewIndex = 0;
			else selectedMergePreviewIndex = Math.Clamp(selectedMergePreviewIndex, 0, inputs.Count - 1);
			RefreshMergePreviewChoices();
			UpdateMergePreviewSource();
		}
		else if (UsesVideoPreview())
		{
			if (inputs.Count > 0 && !IsAudioPath(inputs[0])) _ = LoadVideoPreviewAsync(inputs[0]);
			else StopVideoPreview();
		}
		RefreshAudioWaveforms();
	}

	private bool UsesVideoPreview() => operation is "replace" or "trim" or "merge" or "text" or "erase";

	private static bool IsAudioPath(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".m4a" or ".wav" or ".flac" or ".aac" or ".ogg";

	private void CancelWaveformLoad()
	{
		CancellationTokenSource? previous = waveformCancellation;
		waveformCancellation = null;
		if (previous != null)
		{
			try { previous.Cancel(); } catch { }
			previous.Dispose();
		}
		sourceWaveformTask = null;
		sourceWaveform = null;
		secondaryWaveform = null;
		outputWaveform = null;
	}

	private void RefreshAudioWaveforms()
	{
		CancelWaveformLoad();
		if (operation is not ("extract" or "replace" or "denoise")) return;
		waveformCancellation = new CancellationTokenSource();
		CancellationToken token = waveformCancellation.Token;
		if (sourceWaveformView != null) sourceWaveformView.SetMessage(inputs.Count == 0 ? "选择含音频的素材后提取波形" : "正在读取素材音频…");
		if (secondaryWaveformView != null) secondaryWaveformView.SetMessage(secondary.Length == 0 ? "添加替换音轨后显示采样波形" : "正在读取替换音轨…");
		if (outputWaveformView != null) outputWaveformView.SetMessage("处理完成后显示输出波形");

		if (inputs.Count > 0 && sourceWaveformView != null)
		{
			string sourcePath = inputs[0];
			sourceWaveformTask = Task.Run(() => ReadWaveformAsync(sourcePath, token), token);
			_ = ApplyWaveformAsync(sourceWaveformTask, sourceWaveformView, isSource: true, token);
		}
		if (operation == "replace" && secondary.Length > 0 && secondaryWaveformView != null)
		{
			string secondaryPath = secondary;
			_ = ApplyWaveformAsync(Task.Run(() => ReadWaveformAsync(secondaryPath, token), token), secondaryWaveformView, isSource: false, token);
		}
	}

	private async Task ApplyWaveformAsync(Task<WaveformData> task, AudioWaveformView view, bool isSource, CancellationToken token)
	{
		try
		{
			WaveformData data = await task;
			if (token.IsCancellationRequested || waveformCancellation?.Token != token) return;
			if (isSource) sourceWaveform = data;
			else secondaryWaveform = data;
			UpdateWaveformViews();
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			if (!token.IsCancellationRequested) view.SetMessage("无法读取音频波形：" + ex.Message);
		}
	}

	private void UpdateWaveformViews()
	{
		WaveformData?[] data = { sourceWaveform, secondaryWaveform, outputWaveform };
		double commonDuration = data.Where(x => x != null).Select(x => x!.DurationSeconds).DefaultIfEmpty(0.0).Max();
		float commonPeak = data.Where(x => x != null).Select(x => x!.Peak).DefaultIfEmpty(0.0f).Max();
		sourceWaveformView?.SetWaveform(sourceWaveform, commonPeak, commonDuration);
		secondaryWaveformView?.SetWaveform(secondaryWaveform, commonPeak, commonDuration);
		outputWaveformView?.SetWaveform(outputWaveform, commonPeak, commonDuration);
	}

	private async Task RefreshDenoiseOutputWaveformAsync(string outputPath)
	{
		CancellationToken token = waveformCancellation?.Token ?? CancellationToken.None;
		if (outputWaveformView == null || token.IsCancellationRequested) return;
		outputWaveformView.SetMessage("正在读取降噪后的音频…");
		try
		{
			if (sourceWaveformTask != null)
			{
				try { sourceWaveform = await sourceWaveformTask; } catch { }
			}
			WaveformData data = await Task.Run(() => ReadWaveformAsync(outputPath, token), token);
			if (token.IsCancellationRequested || outputWaveformView == null) return;
			outputWaveform = data;
			UpdateWaveformViews();
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			if (!token.IsCancellationRequested) outputWaveformView?.SetMessage("无法读取输出波形：" + ex.Message);
		}
	}

	private static async Task<WaveformData> ReadWaveformAsync(string path, CancellationToken token)
	{
		string ffmpeg = new[]
		{
			Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"),
			Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")
		}.FirstOrDefault(File.Exists) ?? (Environment.GetEnvironmentVariable("PATH") ?? "")
			.Split(Path.PathSeparator)
			.Select(folder => Path.Combine(folder, "ffmpeg.exe"))
			.FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("未找到本地 FFmpeg，无法提取音频波形。");

		ProcessStartInfo startInfo = new ProcessStartInfo(ffmpeg)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardErrorEncoding = System.Text.Encoding.UTF8
		};
		foreach (string argument in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", path, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "4000", "-f", "s16le", "pipe:1" })
			startInfo.ArgumentList.Add(argument);
		using Process process = new Process { StartInfo = startInfo };
		if (!process.Start()) throw new InvalidOperationException("无法启动本地 FFmpeg 波形读取。");
		Task<string> errorTask = process.StandardError.ReadToEndAsync(token);
		using CancellationTokenRegistration registration = token.Register(() =>
		{
			try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
		});

		List<float> peaks = new List<float>();
		byte[] buffer = new byte[65536];
		long sampleCount = 0;
		int bucketSamples = 0;
		int pendingByte = -1;
		float bucketPeak = 0.0f;
		Stream outputStream = process.StandardOutput.BaseStream;
		while (true)
		{
			int bytesRead = await outputStream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
			if (bytesRead == 0) break;
			for (int index = 0; index < bytesRead; index++)
			{
				if (pendingByte < 0)
				{
					pendingByte = buffer[index];
					continue;
				}
				short sample = unchecked((short)(pendingByte | (buffer[index] << 8)));
				pendingByte = -1;
				bucketPeak = Math.Max(bucketPeak, Math.Abs((float)sample) / 32768.0f);
				bucketSamples++;
				sampleCount++;
				if (bucketSamples >= 512)
				{
					peaks.Add(bucketPeak);
					bucketSamples = 0;
					bucketPeak = 0.0f;
				}
			}
		}
		if (bucketSamples > 0) peaks.Add(bucketPeak);
		await process.WaitForExitAsync(token).ConfigureAwait(false);
		string error = await errorTask.ConfigureAwait(false);
		if (process.ExitCode != 0 || sampleCount == 0)
			throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "素材中没有可读取的音频。" : error.Trim());

		const int maxBins = 1400;
		if (peaks.Count > maxBins)
		{
			List<float> compact = new List<float>(maxBins);
			for (int bin = 0; bin < maxBins; bin++)
			{
				int first = (int)((long)bin * peaks.Count / maxBins);
				int last = Math.Max(first + 1, (int)((long)(bin + 1) * peaks.Count / maxBins));
				float peak = 0.0f;
				for (int sample = first; sample < Math.Min(last, peaks.Count); sample++) peak = Math.Max(peak, peaks[sample]);
				compact.Add(peak);
			}
			peaks = compact;
		}
		return new WaveformData(peaks.ToArray(), sampleCount / 4000.0);
	}

	private string Extension()
	{
		if (!(operation == "extract"))
		{
			if (!(operation == "denoise"))
			{
				return ".mp4";
			}
			return "." + values["denoiseFormat"]();
		}
		return "." + values["format"]();
	}

	private async Task PickOutput()
	{
		try
		{
			FileSavePicker obj = new FileSavePicker
			{
				SuggestedFileName = ((inputs.Count > 0) ? Path.GetFileNameWithoutExtension(inputs[0]) : "Stillward") + "-" + operation
			};
			InitializeWithWindow.Initialize(obj, WindowNative.GetWindowHandle(this));
			obj.FileTypeChoices.Add("输出媒体", new List<string> { Extension() });
			StorageFile file = await obj.PickSaveFileAsync();
			if ((object)file != null)
			{
				output = file.Path;
			}
			UpdateStart();
		}
		catch (Exception ex)
		{
			Error(ex.Message);
		}
	}

	private void UpdateStart()
	{
		start.IsEnabled = !running && inputs.Count >= ((!(operation == "merge")) ? 1 : 2) && (operation != "replace" || secondary.Length > 0) && output.Length > 0;
		outputLabel.Text = ((output.Length > 0) ? output : "选择保存位置…");
	}

	private void Error(string message)
	{
		result.Title = "无法开始处理";
		result.Message = message;
		result.Severity = InfoBarSeverity.Error;
		result.ActionButton = null;
		result.IsOpen = true;
	}

	private static void SetEditing(DependencyObject parent, bool enabled)
	{
		if (parent is Control control)
		{
			control.IsEnabled = enabled;
		}
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
		{
			SetEditing(VisualTreeHelper.GetChild(parent, i), enabled);
		}
	}

	private async Task Run()
	{
		try
		{
			Dictionary<string, object> options = values.ToDictionary<KeyValuePair<string, Func<object>>, string, object>((KeyValuePair<string, Func<object>> p) => p.Key, (KeyValuePair<string, Func<object>> p) => p.Value());
			if (options.Remove("size", out var size))
			{
				string[] parts = ((string)size).Split('x');
				options["width"] = int.Parse(parts[0]);
				options["height"] = int.Parse(parts[1]);
			}
			if ((from x in inputs.Append(secondary)
				where x.Length > 0
				select x).Any((string x) => Path.GetFullPath(x).Equals(Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase)))
			{
				throw new ArgumentException("输出位置不能与输入文件相同，请选择新的文件名。");
			}
			if (options.ContainsKey("start"))
			{
				double from = Seconds(options["start"]);
				double to = Seconds(options["end"]);
				if (operation == "trim" && mediaDurationSeconds > 0.0)
				{
					from = Math.Clamp(from, 0.0, mediaDurationSeconds);
					to = Math.Clamp(to, 0.0, mediaDurationSeconds);
				}
				if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0.0 || to <= from)
				{
					throw new ArgumentException("结束时间必须大于开始时间，且时间不能为负数。");
				}
				options["start"] = from.ToString(CultureInfo.InvariantCulture);
				options["end"] = to.ToString(CultureInfo.InvariantCulture);
			}
			running = true;
			SetEditing(editable, enabled: false);
			foreach (NavigationViewItem menuItem in navigation.MenuItems)
			{
				menuItem.IsEnabled = false;
			}
			((NavigationViewItem)navigation.SettingsItem).IsEnabled = false;
			cancel.Visibility = Visibility.Visible;
			cancel.IsEnabled = true;
			cancel.Content = "取消任务";
			result.IsOpen = false;
			progressPanel.Visibility = Visibility.Visible;
			progress.Value = 0.0;
			progressText.Text = "准备本地任务…";
			UpdateStart();
			JobResult completed = null;
			engine.Completed += Capture;
			try
			{
				MediaEngine mediaEngine = engine;
				string text = operation;
				List<string> list = inputs;
				List<string> list2 = new List<string>(list.Count);
				list2.AddRange(list);
				await mediaEngine.RunAsync(new JobRequest(text, list2, secondary, output, JsonSerializer.SerializeToElement(options)));
			}
			finally
			{
				engine.Completed -= Capture;
			}
			if (operation == "denoise" && completed?.Success == true && !string.IsNullOrWhiteSpace(completed.Output))
				await RefreshDenoiseOutputWaveformAsync(completed.Output);
			if ((object)completed != null)
			{
				result.Title = completed.Title;
				result.Message = completed.Detail;
				result.Severity = (completed.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
				result.ActionButton = (completed.Success ? Action("打开文件位置", delegate
				{
					Process.Start(new ProcessStartInfo("explorer.exe")
					{
						UseShellExecute = false,
						ArgumentList = { "/select," + completed.Output }
					});
				}) : null);
				result.IsOpen = true;
			}
			void Capture(JobResult r)
			{
				completed = r;
			}
		}
		catch (Exception ex)
		{
			Error(ex.Message);
		}
		finally
		{
			running = false;
			SetEditing(editable, enabled: true);
			foreach (NavigationViewItem menuItem2 in navigation.MenuItems)
			{
				menuItem2.IsEnabled = true;
			}
			((NavigationViewItem)navigation.SettingsItem).IsEnabled = true;
			cancel.Visibility = Visibility.Collapsed;
			progressPanel.Visibility = Visibility.Collapsed;
			UpdateStart();
		}
		static double Seconds(object v)
		{
			string s = (string)v;
			if (s.Contains(':'))
			{
				string[] array = s.Split(':');
				int num = array.Length;
				if ((num < 2 || num > 3) ? true : false)
				{
					throw new ArgumentException("时间格式无效。");
				}
				double total = 0.0;
				string[] array2 = array;
				foreach (string p in array2)
				{
					total = total * 60.0 + double.Parse(p, CultureInfo.InvariantCulture);
				}
				return total;
			}
			return double.Parse(s, CultureInfo.InvariantCulture);
		}
	}

	private void RenderPreferences()
	{
		StopVideoPreview();
		CancelWaveformLoad();
		DetachReusableControls();
		commandArea.Visibility = Visibility.Collapsed;
		page.Children.Clear();
		page.Children.Add(Text("设置", 28.0, semibold: true));
		StackPanel appearance = new StackPanel
		{
			Spacing = 16.0
		};
		appearance.Children.Add(Text("外观", 18.0, semibold: true));
		ComboBox theme = new ComboBox
		{
			Header = "应用主题",
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		string[] array = new string[3] { "跟随 Windows", "浅色", "深色" };
		foreach (string label in array)
		{
			theme.Items.Add(label);
		}
		theme.SelectedIndex = (int)root.RequestedTheme;
		theme.SelectionChanged += delegate
		{
			root.RequestedTheme = (ElementTheme)theme.SelectedIndex;
		};
		appearance.Children.Add(theme);
		appearance.Children.Add(Text("使用 Windows 原生控件，支持系统主题、高对比度与键盘导航。", 13.0));
		page.Children.Add(Card(appearance));
		StackPanel about = new StackPanel
		{
			Spacing = 12.0
		};
		about.Children.Add(Text("Stillward VideoWorkbench", 20.0, semibold: true));
		about.Children.Add(Text("本地媒体工作台 · WinUI 3"));
		about.Children.Add(Text(engine.DescribeFfmpeg(), 13.0));
		about.Children.Add(Text("文件仅在本机处理，不会上传。", 13.0));
		page.Children.Add(Card(about));
		ResetPageScrollPosition();
	}
}

internal sealed record WaveformData(float[] Peaks, double DurationSeconds)
{
	public float Peak => Peaks.Length == 0 ? 0.0f : Peaks.Max();
}

internal sealed class AudioWaveformView : Grid
{
	private readonly TextBlock titleText = new TextBlock { FontSize = 15.0, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
	private readonly TextBlock messageText = new TextBlock { FontSize = 12.0, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
	private readonly TextBlock footerText = new TextBlock { FontSize = 11.0, Opacity = 0.65 };
	private readonly Canvas plot = new Canvas { Height = 84.0, MinHeight = 72.0 };
	private readonly Border plotBackground = new Border
	{
		Background = new SolidColorBrush(Color.FromArgb(255, 20, 22, 25)),
		CornerRadius = new CornerRadius(6.0),
		Child = null
	};
	private readonly Microsoft.UI.Xaml.Shapes.Polygon waveform = new Microsoft.UI.Xaml.Shapes.Polygon
	{
		Fill = new SolidColorBrush(Color.FromArgb(70, 52, 183, 235)),
		Stroke = new SolidColorBrush(Color.FromArgb(235, 72, 195, 245)),
		StrokeThickness = 1.2
	};
	private float[]? samples;
	private float amplitudeScale = 1.0f;
	private double sampleDuration;
	private double durationScale = 0.0;
	private string title;

	public AudioWaveformView(string title)
	{
		this.title = title;
		RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		RowSpacing = 7.0;
		HorizontalAlignment = HorizontalAlignment.Stretch;
		titleText.Text = title;
		plot.Children.Add(waveform);
		plotBackground.Child = plot;
		plotBackground.Padding = new Thickness(8.0, 5.0, 8.0, 5.0);
		Children.Add(titleText);
		Grid.SetRow(plotBackground, 1);
		Children.Add(plotBackground);
		messageText.Text = "选择媒体后提取波形";
		Grid.SetRow(messageText, 2);
		Children.Add(messageText);
		Grid.SetRow(footerText, 3);
		Children.Add(footerText);
		SizeChanged += (_, _) => Redraw();
	}

	public string Title
	{
		get => title;
		set
		{
			title = value;
			titleText.Text = value;
		}
	}

	public void SetMessage(string message)
	{
		samples = null;
		sampleDuration = 0.0;
		messageText.Text = message;
		messageText.Visibility = Visibility.Visible;
		footerText.Text = string.Empty;
		waveform.Points.Clear();
	}

	public void SetWaveform(WaveformData? data, float commonPeak, double commonDuration)
	{
		if (data == null || data.Peaks.Length == 0)
		{
			SetMessage("选择含音频的素材后显示采样波形");
			return;
		}
		samples = data.Peaks;
		sampleDuration = data.DurationSeconds;
		amplitudeScale = commonPeak > 0.00001f ? commonPeak : 1.0f;
		durationScale = Math.Max(data.DurationSeconds, commonDuration);
		messageText.Visibility = Visibility.Collapsed;
		footerText.Text = $"00:00 – {FormatTime(data.DurationSeconds)}   ·   共同峰值刻度 {amplitudeScale:0.00}";
		Redraw();
	}

	private void Redraw()
	{
		waveform.Points.Clear();
		if (samples == null || samples.Length == 0 || plot.ActualWidth <= 8.0 || plot.ActualHeight <= 8.0) return;
		double availableWidth = Math.Max(1.0, plot.ActualWidth - 4.0);
		// Sample bins span the source duration; shorter sources share the same seconds-per-pixel scale.
		double fraction = durationScale > 0.0 ? Math.Clamp(sampleDuration / durationScale, 0.01, 1.0) : 1.0;
		double width = availableWidth * fraction;
		double center = plot.ActualHeight / 2.0;
		double amplitude = Math.Max(2.0, center - 3.0);
		Microsoft.UI.Xaml.Media.PointCollection points = new Microsoft.UI.Xaml.Media.PointCollection();
		for (int index = 0; index < samples.Length; index++)
		{
			double x = samples.Length == 1 ? 0.0 : (double)index / (samples.Length - 1) * width;
			double y = center - Math.Clamp(samples[index] / amplitudeScale, 0.0f, 1.0f) * amplitude;
			points.Add(new Point(x, y));
		}
		for (int index = samples.Length - 1; index >= 0; index--)
		{
			double x = samples.Length == 1 ? 0.0 : (double)index / (samples.Length - 1) * width;
			double y = center + Math.Clamp(samples[index] / amplitudeScale, 0.0f, 1.0f) * amplitude;
			points.Add(new Point(x, y));
		}
		if (points.Count > 0) points.Add(points[0]);
		waveform.Points = points;
	}

	private static string FormatTime(double seconds)
	{
		TimeSpan value = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
		return value.TotalHours >= 1.0 ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes:00}:{value.Seconds:00}";
	}
}
