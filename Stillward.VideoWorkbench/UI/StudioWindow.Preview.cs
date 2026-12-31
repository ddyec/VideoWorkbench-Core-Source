using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Text;

namespace Stillward.VideoWorkbench;

public sealed partial class StudioWindow
{
    private const double TrimThumbWidth = 16.0;
    private const double TrimThumbHeight = 28.0;

    private readonly Grid previewArea = new Grid
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        MinHeight = 210.0
    };

    private readonly TextBlock previewHint = new TextBlock
    {
        Text = "选择或拖入视频后，画面会在此按原始比例预览。",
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

    private readonly Border textOverlayBox = new Border
    {
        CornerRadius = new CornerRadius(4.0),
        Padding = new Thickness(6.0, 2.0, 6.0, 2.0),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock textOverlay = new TextBlock
    {
        Foreground = new SolidColorBrush(Colors.White),
        FontFamily = new FontFamily("Microsoft YaHei"),
        TextWrapping = TextWrapping.NoWrap,
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock[] textOverlayOutline = CreateTextOverlayOutline();

    private readonly VisualBoxOverlay visualBoxOverlay = new VisualBoxOverlay();

    private static readonly (double X, double Y)[] TextOverlayOutlineOffsets =
    {
        (-2.0, 0.0), (2.0, 0.0), (0.0, -2.0), (0.0, 2.0),
        (-1.414, -1.414), (-1.414, 1.414), (1.414, -1.414), (1.414, 1.414)
    };

    private readonly TextBlock previewPlaceholder = new TextBlock
    {
        Text = "暂无预览\n选择或拖入视频后显示画面",
        FontSize = 15.0,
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

    private Slider previewSeek = new Slider { Minimum = 0.0, Maximum = 1.0, IsEnabled = false };
    private TextBlock previewClock = Text("播放位置 00:00.000 / 00:00.000", 12.0);
    private Canvas trimRangeCanvas = new Canvas { Height = 46.0, MinWidth = 80.0 };
    private Border trimTrack = new Border();
    private Border trimSelection = new Border();
    private Border trimStartThumb = new Border();
    private Border trimEndThumb = new Border();
    private Border trimPlayhead = new Border();
    private Microsoft.UI.Xaml.Shapes.Ellipse trimPlayheadCap = new Microsoft.UI.Xaml.Shapes.Ellipse();
    private TextBlock trimRangeLabel = Text("选区 00:00.000 → 00:10.000 · 时长 00:10.000", 12.0, semibold: true);
    private Border? trimTimelineSurface;
    private TextBox? trimStartBox;
    private TextBox? trimEndBox;

    // Active layer/region box bindings
    private TextBox? textContentBox;
    private NumberBox? textXBox;
    private NumberBox? textYBox;
    private NumberBox? textFontSizeBox;
    private Slider? textFontSizeSlider;
    private TextBlock? textColorHexLabel;
    private readonly List<(Border Swatch, Color Color)> textColorSwatchBorders = new List<(Border, Color)>();
    private bool updatingFontSizeControls;

    private NumberBox? eraseXBox;
    private NumberBox? eraseYBox;
    private NumberBox? eraseWBox;
    private NumberBox? eraseHBox;
    private bool updatingEraseBoxes;

    private MediaPlayer? previewPlayer;
    private MediaSource? previewMediaSource;
    private IRandomAccessStream? previewRandomAccessStream;
    private FileStream? previewFileStream;
    private string? previewSourcePath;
    private DispatcherTimer? previewTimer;
    private long previewGeneration;
    private double lastSyncedSnapshotPosition = double.NaN;
    private DateTime lastTrimLoopSeekUtc = DateTime.MinValue;
    private double previewAspectRatio = 16.0 / 9.0;
    private uint previewSourceWidth;
    private uint previewSourceHeight;
    private double mediaDurationSeconds;
    private double previewPositionSeconds;
    private double trimStartSeconds;
    private double trimEndSeconds = 10.0;
    private bool loopTrimPreview = true;
    private bool updatingTrimControls;
    private bool updatingTextControls;
    private bool draggingTrimStart;
    private uint? textDragPointerId;
    private Point textDragOffset;
    private uint? trimPointerId;

    private AudioWaveformView? sourceWaveformView;
    private AudioWaveformView? secondaryWaveformView;
    private AudioWaveformView? outputWaveformView;
    private CancellationTokenSource? waveformCancellation;
    private Task<WaveformData>? sourceWaveformTask;
    private WaveformData? sourceWaveform;
    private WaveformData? secondaryWaveform;
    private WaveformData? outputWaveform;

    private void InitPreviewInfrastructure()
    {
        previewArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewArea.Children.Add(previewHint);
        Grid.SetRow(previewViewport, 1);
        previewViewport.Children.Add(videoPreview);
        previewViewport.Children.Add(previewPlaceholder);

        textOverlayCanvas.Children.Add(textOverlayBox);
        foreach (TextBlock outline in textOverlayOutline) textOverlayCanvas.Children.Add(outline);
        textOverlayCanvas.Children.Add(textOverlay);
        previewViewport.Children.Add(textOverlayCanvas);
        previewViewport.Children.Add(visualBoxOverlay);
        previewArea.Children.Add(previewViewport);

        previewArea.SizeChanged += (_, _) => UpdatePreviewViewportSize();
        root.SizeChanged += (_, _) => UpdatePreviewViewportSize();
        previewViewport.SizeChanged += (_, _) =>
        {
            UpdateTextPreviewOverlay();
            UpdateVisualBoxesOverlay();
        };

        ToolTipService.SetToolTip(textOverlay, "拖动文字直接调整画面坐标");
        textOverlay.PointerPressed += TextOverlayPointerPressed;
        textOverlay.PointerMoved += TextOverlayPointerMoved;
        textOverlay.PointerReleased += TextOverlayPointerReleased;
        textOverlay.PointerCanceled += TextOverlayPointerReleased;
        textOverlay.PointerCaptureLost += (_, _) => textDragPointerId = null;

        visualBoxOverlay.BoxSelected += OnVisualBoxSelected;
        visualBoxOverlay.BoxChanged += OnVisualBoxChanged;
    }

    private void AddSharedVideoPreview()
    {
        DetachElementFromParent(previewArea);
        Grid headerRow = new Grid { ColumnSpacing = 10.0 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.Children.Add(Text("视频预览", 16.0, semibold: true));

        // Quick playback & frame-step toolbar right above preview!
        StackPanel quickControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4.0 };
        Button back1 = MakeMiniBtn("-1s", "后退 1 秒 (←)", () => NudgePreviewPosition(-1.0));
        Button back01 = MakeMiniBtn("-0.1s", "微调后退 0.1 秒 (Shift+←)", () => NudgePreviewPosition(-0.1));
        Button playPause = MakeMiniBtn("播放/暂停", "播放 / 暂停 (Space)", TogglePreviewPlayback);
        Button fwd01 = MakeMiniBtn("+0.1s", "微调前进 0.1 秒 (Shift+→)", () => NudgePreviewPosition(0.1));
        Button fwd1 = MakeMiniBtn("+1s", "前进 1 秒 (→)", () => NudgePreviewPosition(1.0));
        Button snapBtn = MakeMiniBtn("截当前帧", "立即截取当前画面为高清 PNG 并打开所在目录", () => QuickCaptureCurrentFrame());
        quickControls.Children.Add(back1);
        quickControls.Children.Add(back01);
        quickControls.Children.Add(playPause);
        quickControls.Children.Add(fwd01);
        quickControls.Children.Add(fwd1);
        quickControls.Children.Add(snapBtn);
        Grid.SetColumn(quickControls, 1);
        headerRow.Children.Add(quickControls);

        videoPreviewSection.Children.Add(headerRow);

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
        else
        {
            videoPreviewSection.Children.Add(previewArea);
        }

        UpdatePreviewViewportSize();
    }

    private static Button MakeMiniBtn(string label, string tooltip, Action onClick)
    {
        Button btn = new Button
        {
            Content = label,
            Padding = new Thickness(8.0, 3.0, 8.0, 3.0),
            FontSize = 12.0,
            MinHeight = 28.0
        };
        ToolTipService.SetToolTip(btn, tooltip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void TogglePreviewPlayback()
    {
        if (previewPlayer == null) return;
        if (previewPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            previewPlayer.Pause();
        }
        else
        {
            previewPlayer.Play();
        }
    }

    private void NudgePreviewPosition(double deltaSeconds)
    {
        if (previewPlayer == null || mediaDurationSeconds <= 0.0) return;
        double current = previewPlayer.PlaybackSession.Position.TotalSeconds;
        SeekPreview(Math.Clamp(current + deltaSeconds, 0.0, mediaDurationSeconds));
    }

    private void SetRangePointFromPlayhead(bool isStart)
    {
        if (mediaDurationSeconds <= 0.0) return;
        double pos = previewPlayer?.PlaybackSession.Position.TotalSeconds ?? previewPositionSeconds;
        double gap = Math.Min(0.05, mediaDurationSeconds);
        if (isStart)
        {
            trimStartSeconds = Math.Clamp(pos, 0.0, Math.Max(0.0, trimEndSeconds - gap));
        }
        else
        {
            trimEndSeconds = Math.Clamp(pos, Math.Min(mediaDurationSeconds, trimStartSeconds + gap), mediaDurationSeconds);
        }
        SyncTrimBoxes();
        UpdateTrimRangeVisual();
        PushTimelineToActiveItem();
    }

    private void QuickCaptureCurrentFrame()
    {
        string? targetPath = operation == "merge" && selectedMergePreviewIndex >= 0 && selectedMergePreviewIndex < inputs.Count
            ? inputs[selectedMergePreviewIndex]
            : (inputs.Count > 0 ? inputs[0] : null);
        if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath) || IsAudioPath(targetPath))
        {
            ShowNotice("无法截帧", "请先选择一个包含视频画面的素材。", InfoBarSeverity.Warning);
            return;
        }
        double ts = Math.Max(0.0, previewPlayer?.PlaybackSession.Position.TotalSeconds ?? previewPositionSeconds);
        string outPath = OutputPathHelper.SuggestOutputPath(targetPath, "snapshot", ".png", GetReservedOutputPaths());
        Dictionary<string, object> opts = new Dictionary<string, object>
        {
            ["snapshotMode"] = "single",
            ["timestamp"] = ts,
            ["imageFormat"] = "png"
        };
        JobRequest req = new JobRequest("snapshot", new List<string> { targetPath }, null, outPath, System.Text.Json.JsonSerializer.SerializeToElement(opts, JsonOptions.Default));
        queueManager.Enqueue("快速截帧", req);
    }

    private Border BuildMergePreviewChoicePanel()
    {
        StackPanel content = new StackPanel { Spacing = 8.0 };
        content.Children.Add(Text("合并顺序与预览", 14.0, semibold: true));
        mergePreviewCurrentLabel = Text("当前预览：尚未选择素材", 12.0, semibold: true);
        mergePreviewCurrentLabel.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(mergePreviewCurrentLabel);
        mergePreviewChoiceList = new StackPanel { Spacing = 6.0 };
        mergePreviewChoiceList.Children.Add(Text("添加视频后，点击任意片段即可核对画面与分辨率。", 12.0));
        ScrollViewer choicesScroll = new ScrollViewer
        {
            Content = mergePreviewChoiceList,
            MaxHeight = 390.0,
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
            mergePreviewChoiceList.Children.Add(Text("添加视频后，点击任意片段即可核对画面与分辨率。", 12.0));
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
                Width = 28.0,
                Height = 28.0,
                CornerRadius = new CornerRadius(14.0),
                Child = ordinal
            };
            StackPanel details = new StackPanel { Spacing = 2.0, VerticalAlignment = VerticalAlignment.Center };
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
            entry.Surface.BorderBrush = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush",
                selected ? Color.FromArgb(255, 83, 157, 211) : Color.FromArgb(255, 54, 63, 73));
            entry.Badge.Background = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "ControlFillColorSecondaryBrush",
                selected ? Color.FromArgb(255, 46, 124, 181) : Color.FromArgb(255, 48, 57, 67));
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
        {
            _ = LoadVideoPreviewAsync(path);
        }
    }

    private async Task LoadMergeMetadataForItemAsync(string path, TextBlock target, long generation)
    {
        string metadata;
        try
        {
            if (mergeMetadataCache.TryGetValue(path, out string? cached))
            {
                metadata = cached;
            }
            else
            {
                if (!mergeMetadataTasks.TryGetValue(path, out Task<string>? task))
                {
                    task = ReadMergeVideoMetadataAsync(path);
                    mergeMetadataTasks[path] = task;
                }
                metadata = await task;
                if (metadata != "无法读取视频信息")
                {
                    mergeMetadataCache[path] = metadata;
                }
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
            MediaInfo info = await MediaProbeService.ProbeAsync(path);
            List<string> details = new List<string>(3);
            if (info.DurationSeconds > 0.0) details.Add(FormatTimelineTime(info.DurationSeconds));
            if (info.DisplayWidth > 0 && info.DisplayHeight > 0) details.Add($"{info.DisplayWidth}×{info.DisplayHeight}");
            if (!info.HasAudio) details.Add("无音轨(将自动补静音)");
            return details.Count > 0 ? string.Join(" · ", details) : "媒体已就绪";
        }
        catch
        {
            return "无法读取视频信息";
        }
    }

    private void UpdatePreviewViewportSize()
    {
        double availableWidth = previewArea.ActualWidth;
        if (!double.IsFinite(availableWidth) || availableWidth < 64.0) availableWidth = 860.0;
        double windowHeight = root.ActualHeight;
        if (!double.IsFinite(windowHeight) || windowHeight < 240.0) windowHeight = 900.0;
        double ratio = double.IsFinite(previewAspectRatio) && previewAspectRatio > 0.1 && previewAspectRatio < 5.0
            ? previewAspectRatio
            : 16.0 / 9.0;
        availableWidth = Math.Min(1080.0, availableWidth);
        double heightCap = Math.Clamp(windowHeight * 0.44, 250.0, 440.0);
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
                Foreground = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)),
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
        textOverlayBox.Visibility = Visibility.Collapsed;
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

    private TextLayerItem? GetSelectedTextLayer()
    {
        if (textLayers.Count == 0) return null;
        selectedTextLayerIndex = Math.Clamp(selectedTextLayerIndex, 0, textLayers.Count - 1);
        return textLayers[selectedTextLayerIndex];
    }

    private EraseRegionItem? GetSelectedEraseRegion()
    {
        if (eraseRegions.Count == 0) return null;
        selectedEraseRegionIndex = Math.Clamp(selectedEraseRegionIndex, 0, eraseRegions.Count - 1);
        return eraseRegions[selectedEraseRegionIndex];
    }

    private void UpdateTextPreviewOverlay(double? playbackSeconds = null)
    {
        TextLayerItem? layer = GetSelectedTextLayer();
        if (operation != "text" || layer == null || previewPlayer == null || mediaDurationSeconds <= 0.0 ||
            string.IsNullOrEmpty(layer.Text) || !TryGetPreviewImageRect(out Rect imageRect, out double scale))
        {
            HideTextPreviewOverlay();
            return;
        }

        double position = playbackSeconds ?? previewPlayer.PlaybackSession.Position.TotalSeconds;
        if (!textDragPointerId.HasValue && (position < layer.StartSeconds || position > layer.EndSeconds))
        {
            HideTextPreviewOverlay();
            return;
        }

        int x = Math.Clamp(layer.X, 0, (int)Math.Min((uint)int.MaxValue, previewSourceWidth - 1));
        int y = Math.Clamp(layer.Y, 0, (int)Math.Min((uint)int.MaxValue, previewSourceHeight - 1));
        int fontSize = Math.Max(8, layer.FontSize);
        string uiFamily = TextFontCatalog.GetUiFamily(layer.FontFamily);
        FontWeight weight = TextFontCatalog.IsBoldFont(layer.FontFamily) ? FontWeights.Bold : FontWeights.Normal;
        Color fgColor = ParseHexColorOrDefault(layer.TextColor, Colors.White);

        textOverlay.Text = layer.Text;
        textOverlay.FontSize = Math.Max(1.0, fontSize * scale);
        textOverlay.FontFamily = new FontFamily(uiFamily);
        textOverlay.FontWeight = weight;
        textOverlay.Foreground = new SolidColorBrush(fgColor);

        double left = imageRect.X + x * scale;
        double top = imageRect.Y + y * scale;
        double outlinePx = Math.Clamp(layer.OutlineWidth, 0, 8);

        for (int index = 0; index < textOverlayOutline.Length; index++)
        {
            TextBlock outline = textOverlayOutline[index];
            if (outlinePx <= 0)
            {
                outline.Visibility = Visibility.Collapsed;
                continue;
            }
            (double offsetX, double offsetY) = TextOverlayOutlineOffsets[index];
            double mult = outlinePx / 2.0;
            outline.Text = layer.Text;
            outline.FontSize = textOverlay.FontSize;
            outline.FontFamily = textOverlay.FontFamily;
            outline.FontWeight = weight;
            Canvas.SetLeft(outline, left + offsetX * mult * scale);
            Canvas.SetTop(outline, top + offsetY * mult * scale);
            outline.Visibility = Visibility.Visible;
        }

        Canvas.SetLeft(textOverlay, left);
        Canvas.SetTop(textOverlay, top);
        textOverlay.Visibility = Visibility.Visible;

        if (layer.BoxEnabled)
        {
            textOverlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size measured = textOverlay.DesiredSize;
            Color boxC = ParseHexColorOrDefault(layer.BoxColor, Colors.Black);
            byte alpha = (byte)Math.Clamp((int)Math.Round(layer.BoxOpacity * 255.0), 25, 255);
            double pad = Math.Max(4.0, 10.0 * scale);
            textOverlayBox.Background = new SolidColorBrush(Color.FromArgb(alpha, boxC.R, boxC.G, boxC.B));
            textOverlayBox.Width = measured.Width + pad * 2.0;
            textOverlayBox.Height = measured.Height + pad * 1.4;
            Canvas.SetLeft(textOverlayBox, left - pad);
            Canvas.SetTop(textOverlayBox, top - pad * 0.7);
            textOverlayBox.Visibility = Visibility.Visible;
        }
        else
        {
            textOverlayBox.Visibility = Visibility.Collapsed;
        }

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
        TextLayerItem? layer = GetSelectedTextLayer();
        if (layer == null || textDragPointerId != e.Pointer.PointerId || !TryGetPreviewImageRect(out Rect imageRect, out double scale)) return;
        Point point = e.GetCurrentPoint(textOverlayCanvas).Position;
        double maxX = Math.Min(int.MaxValue, previewSourceWidth - 1.0);
        double maxY = Math.Min(int.MaxValue, previewSourceHeight - 1.0);
        int x = (int)Math.Round(Math.Clamp((point.X - textDragOffset.X - imageRect.X) / scale, 0.0, maxX));
        int y = (int)Math.Round(Math.Clamp((point.Y - textDragOffset.Y - imageRect.Y) / scale, 0.0, maxY));
        layer.X = x;
        layer.Y = y;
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

    private void UpdateVisualBoxesOverlay()
    {
        if (previewPlayer == null || !TryGetPreviewImageRect(out Rect imageRect, out double scale))
        {
            visualBoxOverlay.Clear();
            return;
        }

        if (operation == "erase" && eraseRegions.Count > 0)
        {
            visualBoxOverlay.LockedAspectRatio = null;
            visualBoxOverlay.EvenDimensionsOnly = false;
            visualBoxOverlay.UpdateGeometry(imageRect, scale, (int)previewSourceWidth, (int)previewSourceHeight);
            List<VisualBoxModel> models = new List<VisualBoxModel>(eraseRegions.Count);
            for (int i = 0; i < eraseRegions.Count; i++)
            {
                EraseRegionItem r = eraseRegions[i];
                Color accent = r.Mode switch
                {
                    "mosaic" => Color.FromArgb(255, 250, 176, 5),
                    "delogo" => Color.FromArgb(255, 168, 85, 247),
                    "cover" => Color.FromArgb(255, 244, 63, 94),
                    _ => Color.FromArgb(255, 56, 189, 248)
                };
                string modeLabel = r.Mode switch
                {
                    "mosaic" => "马赛克",
                    "delogo" => "去台标",
                    "cover" => "遮盖",
                    _ => "模糊"
                };
                models.Add(new VisualBoxModel(r.Id, r.X, r.Y, r.Width, r.Height, $"#{i + 1} {modeLabel}", accent, i == selectedEraseRegionIndex));
            }
            visualBoxOverlay.SetBoxes(models);
        }
        else if (operation == "transform" && cropEnabled)
        {
            visualBoxOverlay.LockedAspectRatio = cropAspectLock;
            visualBoxOverlay.EvenDimensionsOnly = true;
            visualBoxOverlay.UpdateGeometry(imageRect, scale, (int)previewSourceWidth, (int)previewSourceHeight);
            visualBoxOverlay.SetBoxes(new[]
            {
                new VisualBoxModel("crop", cropX, cropY, cropWidth, cropHeight, "画面裁剪", Color.FromArgb(255, 52, 211, 153), true)
            });
        }
        else
        {
            visualBoxOverlay.Clear();
        }
    }

    private void OnVisualBoxSelected(string boxId)
    {
        if (operation == "erase")
        {
            int idx = eraseRegions.FindIndex(r => r.Id == boxId);
            if (idx >= 0 && idx != selectedEraseRegionIndex)
            {
                selectedEraseRegionIndex = idx;
                SyncTimelineFromActiveEraseRegion();
                RebuildEraseRegionsUi();
                UpdateVisualBoxesOverlay();
            }
        }
    }

    private void OnVisualBoxChanged(string boxId, int x, int y, int width, int height)
    {
        if (operation == "erase")
        {
            EraseRegionItem? region = eraseRegions.FirstOrDefault(r => r.Id == boxId);
            if (region != null)
            {
                region.X = x;
                region.Y = y;
                region.Width = width;
                region.Height = height;
                if (GetSelectedEraseRegion()?.Id == boxId)
                {
                    updatingEraseBoxes = true;
                    if (eraseXBox != null) eraseXBox.Value = x;
                    if (eraseYBox != null) eraseYBox.Value = y;
                    if (eraseWBox != null) eraseWBox.Value = width;
                    if (eraseHBox != null) eraseHBox.Value = height;
                    updatingEraseBoxes = false;
                }
                RefreshEraseRegionListLabelsOnly();
            }
        }
        else if (operation == "transform" && boxId == "crop")
        {
            cropX = x;
            cropY = y;
            cropWidth = Math.Max(2, (width / 2) * 2);
            cropHeight = Math.Max(2, (height / 2) * 2);
            updatingCropBoxes = true;
            if (cropXBox != null) cropXBox.Value = cropX;
            if (cropYBox != null) cropYBox.Value = cropY;
            if (cropWBox != null) cropWBox.Value = cropWidth;
            if (cropHBox != null) cropHBox.Value = cropHeight;
            updatingCropBoxes = false;
        }
    }

    private void AddTrimPreview(bool includeInlineTimeBoxes)
    {
        previewSeek = new Slider { Minimum = 0.0, Maximum = 1.0, IsEnabled = false };
        previewClock = Text("播放位置 00:00.000 / 00:00.000", 12.0, semibold: true);
        previewClock.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 185, 198, 212));
        previewClock.HorizontalAlignment = HorizontalAlignment.Right;

        trimRangeCanvas = new Canvas
        {
            Height = 46.0,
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

        Grid timelineHeader = new Grid { ColumnSpacing = 12.0, VerticalAlignment = VerticalAlignment.Center };
        timelineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        timelineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        timelineHeader.Children.Add(Text("时间范围", 14.0, semibold: true));
        Grid.SetColumn(previewClock, 1);
        timelineHeader.Children.Add(previewClock);

        // Quick In/Out打点 toolbar
        StackPanel inOutBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        inOutBar.Children.Add(MakeMiniBtn("设为起点 [I]", "将当前播放位置设为选区起点 (快捷键 I)", () => SetRangePointFromPlayhead(true)));
        inOutBar.Children.Add(MakeMiniBtn("设为终点 [O]", "将当前播放位置设为选区终点 (快捷键 O)", () => SetRangePointFromPlayhead(false)));
        inOutBar.Children.Add(MakeMiniBtn("跳到起点", "跳转至选区起点", () => SeekPreview(trimStartSeconds)));
        inOutBar.Children.Add(MakeMiniBtn("跳到终点", "跳转至选区终点", () => SeekPreview(trimEndSeconds)));
        if (operation == "trim")
        {
            CheckBox loopBox = new CheckBox { Content = "循环预览选区", IsChecked = loopTrimPreview, MinWidth = 0, Margin = new Thickness(6.0, 0, 0, 0) };
            loopBox.Checked += (_, _) => loopTrimPreview = true;
            loopBox.Unchecked += (_, _) => loopTrimPreview = false;
            inOutBar.Children.Add(loopBox);
        }

        Grid seekRow = new Grid { ColumnSpacing = 10.0, VerticalAlignment = VerticalAlignment.Center };
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        TextBlock seekLabel = Text("定位", 12.0);
        seekLabel.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 155, 169, 184));
        seekRow.Children.Add(seekLabel);
        Grid.SetColumn(previewSeek, 1);
        previewSeek.HorizontalAlignment = HorizontalAlignment.Stretch;
        previewSeek.VerticalAlignment = VerticalAlignment.Center;
        previewSeek.ValueChanged += (_, e) =>
        {
            if (!updatingTrimControls && previewPlayer != null && mediaDurationSeconds > 0.0)
            {
                double pos = Math.Clamp(e.NewValue, 0.0, mediaDurationSeconds);
                previewPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(pos);
                UpdatePreviewClock(pos);
                UpdateTextPreviewOverlay(pos);
                SyncSnapshotTimestamp(pos);
            }
        };
        seekRow.Children.Add(previewSeek);

        trimRangeCanvas.Children.Add(trimTrack);
        trimRangeCanvas.Children.Add(trimSelection);
        trimRangeCanvas.Children.Add(trimPlayhead);
        trimRangeCanvas.Children.Add(trimPlayheadCap);
        trimRangeCanvas.Children.Add(trimStartThumb);
        trimRangeCanvas.Children.Add(trimEndThumb);

        trimRangeCanvas.SizeChanged += (_, _) => UpdateTrimRangeVisual();
        trimRangeCanvas.PointerPressed += (_, e) =>
        {
            if (mediaDurationSeconds <= 0.0) return;
            Point p = e.GetCurrentPoint(trimRangeCanvas).Position;
            double trackWidth = Math.Max(1.0, trimRangeCanvas.ActualWidth - TrimThumbWidth);
            double thumbCenter = TrimThumbWidth / 2.0;
            double startX = thumbCenter + trimStartSeconds / mediaDurationSeconds * trackWidth;
            double endX = thumbCenter + trimEndSeconds / mediaDurationSeconds * trackWidth;
            if (Math.Abs(endX - startX) < 4.0)
            {
                double mid = (startX + endX) / 2.0;
                if (trimStartSeconds <= 0.01) draggingTrimStart = false;
                else if (trimEndSeconds >= mediaDurationSeconds - 0.01) draggingTrimStart = true;
                else draggingTrimStart = p.X < mid;
            }
            else
            {
                draggingTrimStart = Math.Abs(p.X - startX) <= Math.Abs(p.X - endX);
            }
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

        StackPanel timelineContent = new StackPanel { Spacing = 8.0 };
        timelineContent.Children.Add(timelineHeader);
        timelineContent.Children.Add(trimRangeCanvas);
        timelineContent.Children.Add(seekRow);
        timelineContent.Children.Add(inOutBar);
        timelineContent.Children.Add(trimRangeLabel);

        UIElement timelineSurfaceContent = timelineContent;
        if (includeInlineTimeBoxes)
        {
            StackPanel timeInputs = new StackPanel { Spacing = 8.0 };
            timeInputs.Children.Add(Text("时间精调", 13.5, semibold: true));
            Input("start", "开始时间（秒或 MM:SS）", trimStartSeconds.ToString("0.###", CultureInfo.InvariantCulture), timeInputs);
            Input("end", "结束时间（秒或 MM:SS）", trimEndSeconds.ToString("0.###", CultureInfo.InvariantCulture), timeInputs);
            foreach (TextBox box in timeInputs.Children.OfType<TextBox>())
            {
                box.MinWidth = 172.0;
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
                ColumnSpacing = 14.0,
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
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0.0, 4.0, 0.0, 0.0),
            Padding = new Thickness(14.0, 12.0, 14.0, 12.0),
            CornerRadius = new CornerRadius(10.0),
            BorderThickness = new Thickness(1.0),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 52, 61, 72)),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 23, 28, 35)),
            Child = timelineSurfaceContent
        };
        videoPreviewSection.Children.Add(trimTimelineSurface);
        trimRangeCanvas.IsHitTestVisible = mediaDurationSeconds > 0.0;
        UpdateTrimRangeVisual();
    }

    private static void ArrangeTimelineAndTimeInputs(Grid grid)
    {
        int columns = grid.ActualWidth >= 680.0 ? 2 : 1;
        int rows = columns == 2 ? 1 : 2;
        if (grid.Tag is ValueTuple<int, int> prev && prev.Item1 == columns && prev.Item2 == rows) return;
        grid.Tag = (columns, rows);
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        if (columns == 2)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220.0) });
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

    private static Border CreateTrimThumb() => new Border
    {
        Width = TrimThumbWidth,
        Height = TrimThumbHeight,
        CornerRadius = new CornerRadius(6.0),
        Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 29, 38, 48)),
        BorderBrush = ThemeBrush("AccentFillColorDefaultBrush", Color.FromArgb(255, 119, 176, 220)),
        BorderThickness = new Thickness(1.5),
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
        PushTimelineToActiveItem();
        SeekPreview(draggingTrimStart ? trimStartSeconds : trimEndSeconds);
    }

    private void OnTrimInputChanged(bool isStart)
    {
        if (updatingTrimControls) return;
        TextBox? box = isStart ? trimStartBox : trimEndBox;
        if (box == null) return;
        double raw;
        try { raw = FfmpegCommandBuilder.ParseTimeSeconds(box.Text); }
        catch { return; }

        double effectiveDuration = mediaDurationSeconds;
        if (effectiveDuration <= 0.0 && inputs.Count > 0 && probedMediaCache.TryGetValue(inputs[0], out MediaInfo? probed) && probed.DurationSeconds > 0.0)
        {
            effectiveDuration = probed.DurationSeconds;
        }

        if (effectiveDuration > 0.0)
        {
            double value = Math.Clamp(raw, 0.0, effectiveDuration);
            double gap = Math.Min(0.05, effectiveDuration);
            if (isStart) trimStartSeconds = Math.Min(value, Math.Max(0.0, trimEndSeconds - gap));
            else trimEndSeconds = Math.Max(value, Math.Min(effectiveDuration, trimStartSeconds + gap));
        }
        else
        {
            if (isStart) trimStartSeconds = Math.Max(0.0, raw);
            else trimEndSeconds = Math.Max(trimStartSeconds + 0.05, raw);
        }

        UpdateTrimRangeVisual();
        PushTimelineToActiveItem();
        UpdateTextPreviewOverlay();
    }

    private void PushTimelineToActiveItem()
    {
        if (operation == "text")
        {
            TextLayerItem? layer = GetSelectedTextLayer();
            if (layer != null)
            {
                layer.StartSeconds = trimStartSeconds;
                layer.EndSeconds = trimEndSeconds;
                RefreshTextLayerListLabelsOnly();
            }
        }
        else if (operation == "erase")
        {
            EraseRegionItem? region = GetSelectedEraseRegion();
            if (region != null)
            {
                region.StartSeconds = trimStartSeconds;
                region.EndSeconds = trimEndSeconds;
                RefreshEraseRegionListLabelsOnly();
            }
        }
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

    private void UpdateTrimRangeLabel() =>
        trimRangeLabel.Text = $"选区  {FormatTimelineTime(trimStartSeconds)}  →  {FormatTimelineTime(trimEndSeconds)}     ·     时长 {FormatTimelineTime(Math.Max(0.0, trimEndSeconds - trimStartSeconds))}";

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
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation != previewGeneration || previewPlayer != player) return;
                    try
                    {
                        mediaDurationSeconds = Math.Max(0.0, player.PlaybackSession.NaturalDuration.TotalSeconds);
                        uint videoWidth = player.PlaybackSession.NaturalVideoWidth;
                        uint videoHeight = player.PlaybackSession.NaturalVideoHeight;
                        if (probedMediaCache.TryGetValue(path, out MediaInfo? probed) &&
                            probed.DisplayWidth > 0 && probed.DisplayHeight > 0 &&
                            Math.Abs(probed.RotationDegrees) % 180 == 90)
                        {
                            videoWidth = (uint)probed.DisplayWidth;
                            videoHeight = (uint)probed.DisplayHeight;
                        }

                        if (videoWidth > 0 && videoHeight > 0)
                        {
                            previewSourceWidth = videoWidth;
                            previewSourceHeight = videoHeight;
                            previewAspectRatio = (double)videoWidth / videoHeight;
                            UpdatePreviewViewportSize();
                            if (operation == "transform")
                            {
                                ResetCropToFullFrame((int)videoWidth, (int)videoHeight);
                            }
                            if (operation == "erase" && eraseRegions.Count > 0)
                            {
                                ClampEraseRegionsToSource((int)videoWidth, (int)videoHeight);
                            }
                            previewHint.Visibility = Visibility.Collapsed;
                            previewPlaceholder.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            previewSourceWidth = 0;
                            previewSourceHeight = 0;
                            previewHint.Text = "音频文件（无视频画面），可使用下方时间轴播放和截取。";
                            previewHint.Visibility = Visibility.Visible;
                            previewPlaceholder.Text = "纯音频媒体\n可使用下方时间轴控制播放与选区";
                            previewPlaceholder.Visibility = Visibility.Visible;
                        }

                        if (mediaDurationSeconds > 0.0)
                        {
                            InitializeTimelineForLoadedMedia();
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
                            UpdateVisualBoxesOverlay();

                            previewTimer?.Stop();
                            previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                            previewTimer.Tick += (_, _) =>
                            {
                                if (isClosed || generation != previewGeneration || previewPlayer != player || mediaDurationSeconds <= 0.0) return;
                                try
                                {
                                    double pos = player.PlaybackSession.Position.TotalSeconds;
                                    if (operation == "trim" && loopTrimPreview && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                                    {
                                        bool canSeekAgain = (DateTime.UtcNow - lastTrimLoopSeekUtc).TotalMilliseconds >= 350;
                                        if (canSeekAgain && (pos < trimStartSeconds - 0.25 || pos >= trimEndSeconds))
                                        {
                                            lastTrimLoopSeekUtc = DateTime.UtcNow;
                                            player.PlaybackSession.Position = TimeSpan.FromSeconds(trimStartSeconds);
                                            pos = trimStartSeconds;
                                        }
                                    }
                                    updatingTrimControls = true;
                                    previewSeek.Value = Math.Clamp(pos, 0.0, mediaDurationSeconds);
                                    updatingTrimControls = false;
                                    UpdatePreviewClock(pos);
                                    UpdateTextPreviewOverlay(pos);
                                    if (Math.Abs(pos - lastSyncedSnapshotPosition) >= 0.02)
                                    {
                                        SyncSnapshotTimestamp(pos);
                                    }
                                }
                                catch
                                {
                                }
                            };
                            previewTimer.Start();
                        }
                    }
                    catch (Exception ex)
                    {
                        Error("无法读取预览信息：" + ex.Message);
                    }
                });
            };
            player.MediaEnded += (_, _) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (isClosed || generation != previewGeneration || previewPlayer != player) return;
                    if (operation == "trim" && loopTrimPreview && mediaDurationSeconds > 0.0)
                    {
                        try
                        {
                            lastTrimLoopSeekUtc = DateTime.UtcNow;
                            player.PlaybackSession.Position = TimeSpan.FromSeconds(trimStartSeconds);
                            player.Play();
                        }
                        catch
                        {
                        }
                    }
                });
            };
            player.MediaFailed += (_, _) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (isClosed || generation != previewGeneration || previewPlayer != player) return;
                    previewHint.Text = "系统播放器暂不支持此编码的预览，但 FFmpeg 仍可正常处理。";
                    previewHint.Visibility = Visibility.Visible;
                    previewPlaceholder.Text = "暂不支持预览此格式\n仍可直接使用 FFmpeg 处理";
                    previewPlaceholder.Visibility = Visibility.Visible;
                });
            };

            string fullPath = Path.GetFullPath(path);
            FileStream fileStream = await Task.Run(() =>
            {
                if (!File.Exists(fullPath))
                {
                    throw new FileNotFoundException("找不到视频文件。", fullPath);
                }
                return new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 65536,
                    useAsync: true);
            });
            IRandomAccessStream ras = fileStream.AsRandomAccessStream();
            if (isClosed || generation != previewGeneration || previewPlayer != player)
            {
                try { ras.Dispose(); } catch { }
                try { fileStream.Dispose(); } catch { }
                return;
            }
            MediaSource mediaSource = MediaSource.CreateFromStream(ras, GuessPreviewMimeType(fullPath));
            previewMediaSource = mediaSource;
            previewRandomAccessStream = ras;
            previewFileStream = fileStream;
            player.Source = mediaSource;
        }
        catch (Exception ex)
        {
            if (generation == previewGeneration && previewPlayer == player)
            {
                StopVideoPreview();
                previewHint.Text = "无法加载视频预览：" + (string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
                previewPlaceholder.Text = "无法显示预览";
            }
        }
    }

    private static string GuessPreviewMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        ".wmv" => "video/x-ms-wmv",
        ".ts" => "video/mp2t",
        ".flv" => "video/x-flv",
        ".mp3" => "audio/mpeg",
        ".m4a" or ".aac" => "audio/mp4",
        ".wav" => "audio/wav",
        ".flac" => "audio/flac",
        ".ogg" or ".opus" => "audio/ogg",
        _ => string.Empty
    };

    private void InitializeTimelineForLoadedMedia()
    {
        double gap = Math.Min(0.05, mediaDurationSeconds * 0.5);
        double maxStart = Math.Max(0.0, mediaDurationSeconds - gap);

        if (operation == "trim")
        {
            trimStartSeconds = 0.0;
            trimEndSeconds = mediaDurationSeconds;
        }
        else if (operation == "text")
        {
            foreach (TextLayerItem layer in textLayers)
            {
                layer.StartSeconds = Math.Clamp(layer.StartSeconds, 0.0, maxStart);
                double desiredEnd = layer.EndSeconds <= layer.StartSeconds ? Math.Min(5.0, mediaDurationSeconds) : layer.EndSeconds;
                layer.EndSeconds = Math.Clamp(desiredEnd, Math.Min(mediaDurationSeconds, layer.StartSeconds + gap), mediaDurationSeconds);
            }
            TextLayerItem? active = GetSelectedTextLayer();
            if (active != null)
            {
                trimStartSeconds = active.StartSeconds;
                trimEndSeconds = active.EndSeconds;
            }
            if (previewSourceWidth > 0 && previewSourceHeight > 0)
            {
                if (textXBox != null) textXBox.Maximum = Math.Max(0.0, previewSourceWidth - 1.0);
                if (textYBox != null) textYBox.Maximum = Math.Max(0.0, previewSourceHeight - 1.0);
            }
        }
        else if (operation == "erase")
        {
            foreach (EraseRegionItem reg in eraseRegions)
            {
                reg.StartSeconds = Math.Clamp(reg.StartSeconds, 0.0, maxStart);
                double desiredEnd = reg.EndSeconds <= reg.StartSeconds ? mediaDurationSeconds : Math.Min(reg.EndSeconds, mediaDurationSeconds);
                reg.EndSeconds = Math.Clamp(desiredEnd, Math.Min(mediaDurationSeconds, reg.StartSeconds + gap), mediaDurationSeconds);
            }
            EraseRegionItem? active = GetSelectedEraseRegion();
            if (active != null)
            {
                trimStartSeconds = active.StartSeconds;
                trimEndSeconds = active.EndSeconds;
            }
        }
        else
        {
            trimStartSeconds = 0.0;
            trimEndSeconds = mediaDurationSeconds;
        }
    }

    private void SyncSnapshotTimestamp(double position)
    {
        if (operation == "snapshot" && snapshotTimestampBox != null)
        {
            object? focused = root.XamlRoot != null ? FocusManager.GetFocusedElement(root.XamlRoot) : null;
            if (snapshotTimestampBox.FocusState == FocusState.Unfocused && !IsDescendantOf(focused as DependencyObject, snapshotTimestampBox))
            {
                lastSyncedSnapshotPosition = position;
                snapshotTimestampBox.Value = Math.Round(position, 2);
            }
        }
    }

    private static bool IsDescendantOf(DependencyObject? child, DependencyObject ancestor)
    {
        DependencyObject? cur = child;
        while (cur != null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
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
        SyncSnapshotTimestamp(position);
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
        visualBoxOverlay.Clear();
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
        if (previewMediaSource != null)
        {
            MediaSource retiringSource = previewMediaSource;
            previewMediaSource = null;
            try { retiringSource.Dispose(); } catch { }
        }
        if (previewRandomAccessStream != null)
        {
            IRandomAccessStream retiringStream = previewRandomAccessStream;
            previewRandomAccessStream = null;
            try { retiringStream.Dispose(); } catch { }
        }
        if (previewFileStream != null)
        {
            FileStream retiringFile = previewFileStream;
            previewFileStream = null;
            try { retiringFile.Dispose(); } catch { }
        }
        lastSyncedSnapshotPosition = double.NaN;
        previewAspectRatio = 16.0 / 9.0;
        UpdatePreviewViewportSize();
        previewHint.Text = "选择或拖入视频后，画面会在此按原始比例预览。";
        previewHint.Visibility = Visibility.Visible;
        previewPlaceholder.Text = "暂无预览\n选择或拖入视频后显示画面";
        previewPlaceholder.Visibility = Visibility.Visible;
        previewSeek.IsEnabled = false;
        trimRangeCanvas.IsHitTestVisible = false;
        previewSeek.Maximum = 1.0;
        updatingTrimControls = true;
        previewSeek.Value = 0.0;
        updatingTrimControls = false;
        previewClock.Text = $"播放位置 {FormatTimelineTime(0.0)} / {FormatTimelineTime(0.0)}";
    }

    private void AddAudioWaveforms()
    {
        sourceWaveformView = new AudioWaveformView("素材音频");
        secondaryWaveformView = new AudioWaveformView("替换/背景音轨");
        outputWaveformView = new AudioWaveformView("净化后");

        if (operation == "replace")
        {
            sourceWaveformView.Title = "原视频音轨";
            sourceWaveformView.SetMessage("选择带声音的视频后显示采样波形");
            secondaryWaveformView.Title = "替换 / 背景音轨";
            secondaryWaveformView.SetMessage("选择新音轨后显示采样波形");
            settings.Children.Add(sourceWaveformView);
            settings.Children.Add(secondaryWaveformView);
        }
        else if (operation == "denoise")
        {
            sourceWaveformView.Title = "降噪前";
            sourceWaveformView.SetMessage("选择含音频的素材后提取波形");
            outputWaveformView.Title = "降噪后";
            outputWaveformView.SetMessage("处理完成后自动绘制对比波形");
            settings.Children.Add(sourceWaveformView);
            settings.Children.Add(outputWaveformView);
            settings.Children.Add(Text("两条波形使用相同的时间与振幅刻度，方便直观对比底噪抑制与响度变化。", 12.0));
        }
        else
        {
            sourceWaveformView.Title = "素材音频";
            sourceWaveformView.SetMessage("选择含音频的素材后提取波形");
            settings.Children.Add(sourceWaveformView);
        }
    }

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
        if (sourceWaveformView != null) sourceWaveformView.SetMessage(inputs.Count == 0 ? "选择含音频的素材后提取波形" : "正在读取素材音频波形…");
        if (secondaryWaveformView != null) secondaryWaveformView.SetMessage(secondary.Length == 0 ? "选择替换/背景音轨后显示波形" : "正在读取替换音轨波形…");
        if (outputWaveformView != null) outputWaveformView.SetMessage("处理完成后自动显示输出波形");

        if (inputs.Count > 0 && sourceWaveformView != null)
        {
            string sourcePath = inputs[0];
            sourceWaveformTask = Task.Run(() => WaveformService.ReadWaveformAsync(sourcePath, token), token);
            _ = ApplyWaveformAsync(sourceWaveformTask, sourceWaveformView, isSource: true, token);
        }
        if (operation == "replace" && secondary.Length > 0 && secondaryWaveformView != null)
        {
            string secondaryPath = secondary;
            _ = ApplyWaveformAsync(Task.Run(() => WaveformService.ReadWaveformAsync(secondaryPath, token), token), secondaryWaveformView, isSource: false, token);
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
        if (sourceWaveform != null) sourceWaveformView?.SetWaveform(sourceWaveform, commonPeak, commonDuration);
        if (secondaryWaveform != null) secondaryWaveformView?.SetWaveform(secondaryWaveform, commonPeak, commonDuration);
        if (outputWaveform != null) outputWaveformView?.SetWaveform(outputWaveform, commonPeak, commonDuration);
    }

    private async Task RefreshDenoiseOutputWaveformAsync(string outputPath)
    {
        CancellationToken token = waveformCancellation?.Token ?? CancellationToken.None;
        if (outputWaveformView == null || token.IsCancellationRequested) return;
        outputWaveformView.SetMessage("正在读取降噪后的音频波形…");
        try
        {
            if (sourceWaveformTask != null)
            {
                try { sourceWaveform = await sourceWaveformTask; } catch { }
            }
            WaveformData data = await Task.Run(() => WaveformService.ReadWaveformAsync(outputPath, token), token);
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

    private static Color ParseHexColorOrDefault(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 7 || hex[0] != '#') return fallback;
        try
        {
            byte r = Convert.ToByte(hex.Substring(1, 2), 16);
            byte g = Convert.ToByte(hex.Substring(3, 2), 16);
            byte b = Convert.ToByte(hex.Substring(5, 2), 16);
            return Color.FromArgb(255, r, g, b);
        }
        catch
        {
            return fallback;
        }
    }

    private static string FormatTextColor(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
