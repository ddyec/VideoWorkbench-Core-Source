using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.UI;

namespace Stillward.VideoWorkbench;

public sealed partial class StudioWindow
{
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
        textContentBox = null;
        textXBox = null;
        textYBox = null;
        textFontSizeBox = null;
        textFontSizeSlider = null;
        textColorHexLabel = null;
        textColorSwatchBorders.Clear();
        eraseXBox = null;
        eraseYBox = null;
        eraseWBox = null;
        eraseHBox = null;
        cropXBox = null;
        cropYBox = null;
        cropWBox = null;
        cropHBox = null;
        cropToggle = null;
        trimSegmentsListPanel = null;
        textLayersListPanel = null;
        textLayerEditorPanel = null;
        subtitlePathLabel = null;
        eraseRegionsListPanel = null;
        eraseRegionEditorPanel = null;
        compressEstimateLabel = null;
        snapshotTimestampBox = null;
        queueCardRefs.Clear();
        queuePageListPanel = null;
        queueSummaryText = null;
        settingsHardwareStatusText = null;
        settingsEncoderCombo = null;
        sourceWaveformView = null;
        secondaryWaveformView = null;
        outputWaveformView = null;

        DetachReusableControls();
        commandButtonsRow.Visibility = Visibility.Visible;

        OperationDefinition op = GetCurrentOp();
        page.Children.Clear();
        editable.Children.Clear();
        settings.Children.Clear();
        videoPreviewSection.Children.Clear();
        values.Clear();

        // Keep or clear media according to user setting (unless preserving sent output)
        bool preserveNow = preserveInputsForNextRender;
        preserveInputsForNextRender = false;
        if (!preserveNow && !appSettings.KeepMediaOnToolSwitch)
        {
            inputs.Clear();
            secondary = "";
            externalSubtitlePath = "";
            trimSegments.Clear();
            cropEnabled = false;
            cropAspectLock = null;
        }
        else if (!op.SupportsBatch && operation != "merge" && inputs.Count > 1)
        {
            string first = inputs[0];
            inputs.Clear();
            inputs.Add(first);
        }

        if (!OperationAcceptsAudioAsPrimary(operation))
        {
            inputs.RemoveAll(IsAudioPath);
        }

        batchOutputDirectory = "";
        userPickedOutputManually = false;
        output = "";
        result.IsOpen = false;

        // Ensure default item exists for multi-layer tools
        if (operation == "text" && textLayers.Count == 0)
        {
            textLayers.Add(new TextLayerItem
            {
                Text = "示例文字",
                StartSeconds = 0.0,
                EndSeconds = 5.0,
                X = 60,
                Y = 60,
                FontSize = 44,
                FontFamily = TextFontCatalog.ResolveAvailableId(TextFontCatalog.DefaultId)
            });
            selectedTextLayerIndex = 0;
        }
        if (operation == "erase" && eraseRegions.Count == 0)
        {
            eraseRegions.Add(new EraseRegionItem
            {
                Mode = "blur",
                StartSeconds = 0.0,
                EndSeconds = 10.0,
                X = 40,
                Y = 40,
                Width = 240,
                Height = 90,
                Strength = 12
            });
            selectedEraseRegionIndex = 0;
        }

        mediaDurationSeconds = 0.0;
        trimStartSeconds = 0.0;
        trimEndSeconds = operation == "text" ? 5.0 : 10.0;

        // Header
        heading.Text = op.Label;
        description.Text = op.Description;
        description.Opacity = 0.75;
        StackPanel header = new StackPanel { Spacing = 6.0 };
        header.Children.Add(heading);
        header.Children.Add(description);
        page.Children.Add(header);

        // Source Card
        StackPanel source = new StackPanel { Spacing = 12.0 };
        Grid sourceHead = new Grid();
        sourceHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        sourceHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        StackPanel sourceTitles = new StackPanel { Spacing = 3.0 };
        sourceTitles.Children.Add(Text(op.SupportsBatch ? "素材（支持批量拖入多文件）" : "素材", 17.0, semibold: true));
        sourceTitles.Children.Add(fileCount);
        sourceHead.Children.Add(sourceTitles);

        StackPanel sourceActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, VerticalAlignment = VerticalAlignment.Center };
        Button addBtn = new Button
        {
            Content = operation == "merge" ? "＋ 添加多个视频" : (op.SupportsBatch ? "＋ 选择文件（可多选）" : "＋ 选择媒体文件")
        };
        addBtn.Click += async (_, _) => await PickInputAsync(audioOnly: false);
        sourceActions.Children.Add(addBtn);
        secondaryButton.Visibility = operation == "replace" ? Visibility.Visible : Visibility.Collapsed;
        sourceActions.Children.Add(secondaryButton);
        sourceActions.Children.Add(recentFilesButton);
        sourceActions.Children.Add(clearFilesButton);
        Grid.SetColumn(sourceActions, 1);
        sourceHead.Children.Add(sourceActions);

        source.Children.Add(sourceHead);
        source.Children.Add(mediaInfoCard);
        source.Children.Add(files);
        editable.Children.Add(Card(source));

        // Video Preview Card
        Border? videoPreviewCard = null;
        if (UsesVideoPreview())
        {
            AddSharedVideoPreview();
            if (operation is "trim" or "text" or "erase")
            {
                AddTrimPreview(includeInlineTimeBoxes: operation is "text" or "erase");
            }
            if (operation == "text")
            {
                videoPreviewSection.Children.Add(Text("提示：直接拖拽预览中的文字定位，或用右侧九宫格一键居中/置底。", 12.0));
            }
            else if (operation == "erase")
            {
                videoPreviewSection.Children.Add(Text("提示：直接在画面上拖拽和缩放彩色框选区，支持同时遮盖多个区域。", 12.0));
            }
            else if (operation == "transform")
            {
                videoPreviewSection.Children.Add(Text("提示：开启右侧“可视化画面裁剪”后，可直接在画面上拖拽绿框并锁定 16:9 / 9:16 / 1:1 比例。", 12.0));
            }
            videoPreviewCard = Card(videoPreviewSection);
            if (operation is not ("text" or "erase" or "transform"))
            {
                editable.Children.Add(videoPreviewCard);
            }
        }

        // Settings Card
        settings.Children.Add(Text(operation switch
        {
            "text" => "多图层文字与字幕",
            "erase" => "区域列表与遮挡参数",
            "transform" => "裁剪 / 变速 / 旋转 / 调色",
            "compress" => "压缩策略与导出编码",
            _ => "处理设置"
        }, 17.0, semibold: true));

        BuildOperationSettings(operation);

        note.Text = op.Note;
        note.Opacity = 0.7;
        settings.Children.Add(note);
        Border settingsCard = Card(settings);

        if (operation is ("text" or "erase" or "transform") && videoPreviewCard != null)
        {
            settingsCard.HorizontalAlignment = HorizontalAlignment.Stretch;
            settingsCard.VerticalAlignment = VerticalAlignment.Top;
            videoPreviewCard.HorizontalAlignment = HorizontalAlignment.Stretch;
            videoPreviewCard.VerticalAlignment = VerticalAlignment.Top;
            Grid editorWorkspace = new Grid
            {
                ColumnSpacing = 18.0,
                RowSpacing = 18.0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top
            };
            editorWorkspace.Children.Add(videoPreviewCard);
            editorWorkspace.Children.Add(settingsCard);
            editorWorkspace.SizeChanged += (_, _) => ArrangeSideBySideColumns(editorWorkspace);
            ArrangeSideBySideColumns(editorWorkspace);
            editable.Children.Add(editorWorkspace);
        }
        else
        {
            editable.Children.Add(settingsCard);
        }

        // Output Card (Auto-suggested path + click to customize + reset auto name)
        StackPanel save = new StackPanel { Spacing = 10.0 };
        save.Children.Add(Text("输出位置（已自动防重名，点击可自定义）", 16.0, semibold: true));
        Grid outRow = new Grid { ColumnSpacing = 8.0 };
        outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outRow.Children.Add(outputButton);
        Grid.SetColumn(resetOutputButton, 1);
        outRow.Children.Add(resetOutputButton);
        save.Children.Add(outRow);
        editable.Children.Add(Card(save));

        page.Children.Add(editable);

        RefreshAutoOutputPath();
        RenderFiles();
        UpdateStart();
        ResetPageScrollPosition();
    }

    private void BuildOperationSettings(string op)
    {
        switch (op)
        {
            case "trim":
                BuildTrimSettings();
                break;
            case "merge":
                BuildMergeSettings();
                break;
            case "transform":
                BuildTransformSettings();
                break;
            case "text":
                BuildTextSettings();
                break;
            case "erase":
                BuildEraseSettings();
                break;
            case "snapshot":
                BuildSnapshotSettings();
                break;
            case "extract":
                BuildExtractSettings();
                break;
            case "replace":
                BuildReplaceSettings();
                break;
            case "denoise":
                BuildDenoiseSettings();
                break;
            case "compress":
                BuildCompressSettings();
                break;
        }
    }

    // ==================== 1. TRIM & SPLIT ====================
    private void BuildTrimSettings()
    {
        Choice("trimMode", "剪辑模式", new[]
        {
            ("copy", "极速无损剪切 · 不重编码秒出（关键帧对齐）"),
            ("accurate", "精确帧级剪辑 · 支持 GPU 加速重编码"),
            ("cut_middle", "删去中间选区 · 保留前后两段并自动拼接"),
            ("multi_split", "多段分别导出 · 将下方片段列表拆分为多个文件"),
            ("multi_concat", "多段精华拼接 · 将下方片段列表合成为一个视频")
        }, selected: 0);

        Times("10");

        // Multi-segment list card
        StackPanel segSection = new StackPanel { Spacing = 8.0 };
        Grid segHeader = new Grid { ColumnSpacing = 10.0 };
        segHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        segHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        segHeader.Children.Add(Text("多段剪辑列表（用于“多段分别导出”或“多段精华拼接”）", 13.5, semibold: true));

        StackPanel segBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        segBtns.Children.Add(Action("＋ 将当前选区加入列表", () =>
        {
            double s = trimStartSeconds;
            double e = trimEndSeconds;
            if (mediaDurationSeconds <= 0.0 && trimStartBox != null && trimEndBox != null)
            {
                try
                {
                    s = FfmpegCommandBuilder.ParseTimeSeconds(trimStartBox.Text);
                    e = FfmpegCommandBuilder.ParseTimeSeconds(trimEndBox.Text);
                }
                catch
                {
                    Error("起止时间格式无效，请输入秒数或 MM:SS。");
                    return;
                }
            }
            if (!double.IsFinite(s) || !double.IsFinite(e) || s < 0.0 || e <= s)
            {
                Error("请先在时间轴或输入框设置有效的起止时间（结束时间须大于开始时间）。");
                return;
            }
            trimSegments.Add(new TrimSegmentItem
            {
                Label = $"片段{trimSegments.Count + 1}",
                StartSeconds = Math.Round(s, 3),
                EndSeconds = Math.Round(e, 3)
            });
            RebuildTrimSegmentsList();
        }));
        segBtns.Children.Add(Action("清空片段", () =>
        {
            trimSegments.Clear();
            RebuildTrimSegmentsList();
        }));
        Grid.SetColumn(segBtns, 1);
        segHeader.Children.Add(segBtns);
        segSection.Children.Add(segHeader);

        trimSegmentsListPanel = new StackPanel { Spacing = 6.0 };
        segSection.Children.Add(trimSegmentsListPanel);
        settings.Children.Add(segSection);
        RebuildTrimSegmentsList();

        Check("splitCopyMode", "多段分别导出时优先使用极速无损剪切", initial: false);
    }

    private void RebuildTrimSegmentsList()
    {
        if (trimSegmentsListPanel == null) return;
        trimSegmentsListPanel.Children.Clear();
        if (trimSegments.Count == 0)
        {
            TextBlock empty = Text("尚未添加片段。拖动上方时间轴选好区间后，点击“＋ 将当前选区加入列表”。", 12.0);
            empty.Opacity = 0.65;
            trimSegmentsListPanel.Children.Add(empty);
            return;
        }
        for (int i = 0; i < trimSegments.Count; i++)
        {
            int idx = i;
            TrimSegmentItem seg = trimSegments[i];
            Grid row = new Grid { ColumnSpacing = 8.0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            double dur = Math.Max(0.0, seg.EndSeconds - seg.StartSeconds);
            row.Children.Add(Text($"#{i + 1}  {FormatTimelineTime(seg.StartSeconds)} → {FormatTimelineTime(seg.EndSeconds)}  （时长 {FormatTimelineTime(dur)}）", 12.5));

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4.0 };
            actions.Children.Add(Action("预览", () =>
            {
                trimStartSeconds = seg.StartSeconds;
                trimEndSeconds = seg.EndSeconds;
                SyncTrimBoxes();
                UpdateTrimRangeVisual();
                SeekPreview(seg.StartSeconds);
            }));
            actions.Children.Add(Action("删除", () =>
            {
                trimSegments.RemoveAt(idx);
                RebuildTrimSegmentsList();
            }));
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            trimSegmentsListPanel.Children.Add(new Border
            {
                Padding = new Thickness(10.0, 6.0, 10.0, 6.0),
                CornerRadius = new CornerRadius(6.0),
                BorderThickness = new Thickness(1.0),
                BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 50, 58, 68)),
                Child = row
            });
        }
    }

    // ==================== 2. MERGE ====================
    private void BuildMergeSettings()
    {
        Choice("mergeMode", "合并引擎", new[]
        {
            ("reencode", "智能兼容合并 · 自动统一分辨率/帧率/补齐无音轨"),
            ("fast_copy", "极速无损合并 · 不重编码秒拼（需同编码与同分辨率素材）")
        }, selected: 0);

        Grid row1 = Columns(2);
        Choice("size", "输出画布分辨率", new[]
        {
            ("source", "自动跟随第一段视频"),
            ("1920x1080", "1920 × 1080 · 1080p 横屏"),
            ("1280x720", "1280 × 720 · 720p 横屏"),
            ("1080x1920", "1080 × 1920 · 1080p 竖屏"),
            ("720x1280", "720 × 1280 · 720p 竖屏"),
            ("3840x2160", "3840 × 2160 · 4K 横屏")
        }, selected: 0, parent: row1);

        Choice("fps", "输出帧率", new[]
        {
            ("30", "30 fps · 通用流畅"),
            ("60", "60 fps · 高帧率丝滑"),
            ("24", "24 fps · 电影感")
        }, selected: 0, numeric: true, parent: row1);
        Grid.SetColumn((FrameworkElement)row1.Children[1], 1);

        Grid row2 = Columns(2);
        Choice("fitMode", "画面比例适配方式", new[]
        {
            ("pad", "黑边等比缩放（保留完整画面）"),
            ("blur_pad", "模糊背景填充（竖屏转横屏）"),
            ("crop", "居中裁切铺满（无黑边）")
        }, selected: 0, parent: row2);

        Choice("transition", "片段转场效果", new[]
        {
            ("none", "无转场 · 直接衔接"),
            ("fade", "交叉淡化 (Crossfade)"),
            ("fadeblack", "黑场淡入淡出"),
            ("wipeleft", "向左擦除"),
            ("slideleft", "向左推入")
        }, selected: 0, parent: row2);
        Grid.SetColumn((FrameworkElement)row2.Children[1], 1);

        SliderControl("transitionDuration", "转场时长（秒）", 0.2, 2.0, 0.6, 0.1, v => $"{v:0.0} 秒");
    }

    // ==================== 3. TRANSFORM (CROP / SPEED / ROTATE / COLOR) ====================
    private void BuildTransformSettings()
    {
        // Visual Crop section
        StackPanel cropSection = new StackPanel { Spacing = 8.0 };
        cropToggle = new CheckBox
        {
            Content = "启用可视化画面裁剪（在左侧预览直接拖绿框）",
            IsChecked = cropEnabled
        };
        cropToggle.Checked += (_, _) =>
        {
            cropEnabled = true;
            if (previewSourceWidth > 0 && previewSourceHeight > 0 && (cropWidth <= 16 || cropHeight <= 16))
            {
                ResetCropToFullFrame((int)previewSourceWidth, (int)previewSourceHeight);
            }
            UpdateVisualBoxesOverlay();
        };
        cropToggle.Unchecked += (_, _) =>
        {
            cropEnabled = false;
            UpdateVisualBoxesOverlay();
        };
        cropSection.Children.Add(cropToggle);

        StackPanel ratioRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        ratioRow.Children.Add(MakeMiniBtn("自由", "自由裁剪比例", () => ApplyCropAspectPreset(null)));
        ratioRow.Children.Add(MakeMiniBtn("16:9", "横屏 16:9", () => ApplyCropAspectPreset(16.0 / 9.0)));
        ratioRow.Children.Add(MakeMiniBtn("9:16", "竖屏 9:16", () => ApplyCropAspectPreset(9.0 / 16.0)));
        ratioRow.Children.Add(MakeMiniBtn("1:1", "方形 1:1", () => ApplyCropAspectPreset(1.0)));
        ratioRow.Children.Add(MakeMiniBtn("4:3", "经典 4:3", () => ApplyCropAspectPreset(4.0 / 3.0)));
        ratioRow.Children.Add(MakeMiniBtn("还原", "恢复全画面", () =>
        {
            cropAspectLock = null;
            if (previewSourceWidth > 0 && previewSourceHeight > 0)
            {
                ResetCropToFullFrame((int)previewSourceWidth, (int)previewSourceHeight);
            }
        }));
        cropSection.Children.Add(ratioRow);

        Grid cropCoords = Columns(4, cropSection);
        cropXBox = MakeCoordNumberBox("X", cropX, 0, 16384, v =>
        {
            if (updatingCropBoxes) return;
            cropX = previewSourceWidth > 16 ? Math.Clamp(v, 0, (int)previewSourceWidth - 16) : v;
            if (previewSourceWidth > 16 && cropX + cropWidth > previewSourceWidth)
            {
                cropWidth = Math.Max(16, (((int)previewSourceWidth - cropX) / 2) * 2);
            }
            UpdateVisualBoxesOverlay();
        });
        cropYBox = MakeCoordNumberBox("Y", cropY, 0, 16384, v =>
        {
            if (updatingCropBoxes) return;
            cropY = previewSourceHeight > 16 ? Math.Clamp(v, 0, (int)previewSourceHeight - 16) : v;
            if (previewSourceHeight > 16 && cropY + cropHeight > previewSourceHeight)
            {
                cropHeight = Math.Max(16, (((int)previewSourceHeight - cropY) / 2) * 2);
            }
            UpdateVisualBoxesOverlay();
        });
        cropWBox = MakeCoordNumberBox("宽", cropWidth, 16, 16384, v =>
        {
            if (updatingCropBoxes) return;
            int maxW = previewSourceWidth > 16 ? Math.Max(16, (int)previewSourceWidth - cropX) : 16384;
            cropWidth = Math.Max(16, (Math.Clamp(v, 16, maxW) / 2) * 2);
            UpdateVisualBoxesOverlay();
        });
        cropHBox = MakeCoordNumberBox("高", cropHeight, 16, 16384, v =>
        {
            if (updatingCropBoxes) return;
            int maxH = previewSourceHeight > 16 ? Math.Max(16, (int)previewSourceHeight - cropY) : 16384;
            cropHeight = Math.Max(16, (Math.Clamp(v, 16, maxH) / 2) * 2);
            UpdateVisualBoxesOverlay();
        });
        cropCoords.Children.Add(cropXBox);
        cropCoords.Children.Add(cropYBox);
        cropCoords.Children.Add(cropWBox);
        cropCoords.Children.Add(cropHBox);
        ArrangeResponsiveColumns(cropCoords, 4);
        settings.Children.Add(cropSection);

        // Speed & quick preset chips
        Slider speedSlider = SliderControl("speed", "播放倍速（自动级联音频变调校正）", 0.25, 4.0, 1.0, 0.05, v => $"{v:0.00}x");
        StackPanel speedPresets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        foreach (double sp in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0 })
        {
            double captured = sp;
            speedPresets.Children.Add(MakeMiniBtn($"{sp:0.##}x", $"设为 {sp:0.##} 倍速", () => speedSlider.Value = captured));
        }
        settings.Children.Add(speedPresets);

        // Rotate / Flip
        Choice("rotate", "画面旋转与镜像", new[]
        {
            ("none", "保持原方向"),
            ("cw90", "顺时针旋转 90°"),
            ("ccw90", "逆时针旋转 90°"),
            ("180", "旋转 180°"),
            ("hflip", "水平镜像翻转"),
            ("vflip", "垂直上下翻转")
        }, selected: 0);

        StackPanel flagsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16.0 };
        Check("reverse", "视频与音频倒放（适合短片段）", false, flagsRow);
        Check("muteAudio", "移除原音频（静音输出）", false, flagsRow);
        settings.Children.Add(flagsRow);

        // Color grading sliders
        SliderControl("brightness", "亮度微调", -0.4, 0.4, 0.0, 0.02, v => $"{v:+0.00;-0.00;0.00}");
        SliderControl("contrast", "对比度", 0.5, 1.8, 1.0, 0.05, v => $"{v:0.00}");
        SliderControl("saturation", "饱和度", 0.0, 2.2, 1.0, 0.05, v => $"{v:0.00}");
    }

    private void ResetCropToFullFrame(int w, int h)
    {
        cropX = 0;
        cropY = 0;
        cropWidth = Math.Max(2, (w / 2) * 2);
        cropHeight = Math.Max(2, (h / 2) * 2);
        updatingCropBoxes = true;
        if (cropXBox != null) cropXBox.Value = cropX;
        if (cropYBox != null) cropYBox.Value = cropY;
        if (cropWBox != null) cropWBox.Value = cropWidth;
        if (cropHBox != null) cropHBox.Value = cropHeight;
        updatingCropBoxes = false;
        UpdateVisualBoxesOverlay();
    }

    private void ApplyCropAspectPreset(double? ratio)
    {
        cropAspectLock = ratio;
        cropEnabled = true;
        if (cropToggle != null && cropToggle.IsChecked != true)
        {
            cropToggle.IsChecked = true;
        }
        if (ratio.HasValue && previewSourceWidth > 0 && previewSourceHeight > 0)
        {
            int srcW = (int)previewSourceWidth;
            int srcH = (int)previewSourceHeight;
            int targetW = srcW;
            int targetH = (int)Math.Round(targetW / ratio.Value);
            if (targetH > srcH)
            {
                targetH = srcH;
                targetW = (int)Math.Round(targetH * ratio.Value);
            }
            cropWidth = Math.Max(2, (targetW / 2) * 2);
            cropHeight = Math.Max(2, (targetH / 2) * 2);
            cropX = Math.Max(0, (srcW - cropWidth) / 2);
            cropY = Math.Max(0, (srcH - cropHeight) / 2);
            updatingCropBoxes = true;
            if (cropXBox != null) cropXBox.Value = cropX;
            if (cropYBox != null) cropYBox.Value = cropY;
            if (cropWBox != null) cropWBox.Value = cropWidth;
            if (cropHBox != null) cropHBox.Value = cropHeight;
            updatingCropBoxes = false;
        }
        UpdateVisualBoxesOverlay();
    }

    // ==================== 4. MULTI-LAYER TEXT & SUBTITLES ====================
    private void BuildTextSettings()
    {
        // Layer toolbar
        Grid layerHeader = new Grid { ColumnSpacing = 8.0 };
        layerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        layerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layerHeader.Children.Add(Text("文字图层列表", 14.0, semibold: true));

        StackPanel layerBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        layerBtns.Children.Add(Action("＋ 新增文字", () =>
        {
            double start = Math.Round(previewPositionSeconds, 2);
            double end = mediaDurationSeconds > 0 ? Math.Min(mediaDurationSeconds, start + 5.0) : start + 5.0;
            if (end <= start + 0.1) start = Math.Max(0.0, end - 3.0);
            textLayers.Add(new TextLayerItem
            {
                Text = $"文字图层 {textLayers.Count + 1}",
                StartSeconds = start,
                EndSeconds = Math.Max(start + 0.5, end),
                X = 60,
                Y = 60 + (textLayers.Count % 4) * 56,
                FontSize = 44,
                FontFamily = TextFontCatalog.ResolveAvailableId(TextFontCatalog.DefaultId)
            });
            selectedTextLayerIndex = textLayers.Count - 1;
            SyncTimelineFromActiveTextLayer();
            RebuildTextLayersUi();
            UpdateTextPreviewOverlay();
        }));
        layerBtns.Children.Add(Action("导出 SRT", async () => await ExportTextLayersToSrtAsync()));
        Grid.SetColumn(layerBtns, 1);
        layerHeader.Children.Add(layerBtns);
        settings.Children.Add(layerHeader);

        textLayersListPanel = new StackPanel { Spacing = 6.0 };
        settings.Children.Add(textLayersListPanel);

        textLayerEditorPanel = new StackPanel { Spacing = 12.0 };
        settings.Children.Add(textLayerEditorPanel);

        // External SRT/ASS Subtitle burn-in section
        StackPanel subPanel = new StackPanel { Spacing = 8.0 };
        subPanel.Children.Add(Text("外部字幕硬烧录（SRT / ASS，可选）", 13.5, semibold: true));
        subtitlePathLabel = Text(string.IsNullOrWhiteSpace(externalSubtitlePath) ? "未加载外部字幕文件" : $"已加载：{Path.GetFileName(externalSubtitlePath)}", 12.0);
        subtitlePathLabel.Opacity = 0.78;
        StackPanel subBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0 };
        subBtns.Children.Add(Action("选择 SRT / ASS 字幕…", async () => await PickSubtitleFileAsync()));
        subBtns.Children.Add(Action("清除字幕", () =>
        {
            externalSubtitlePath = "";
            if (subtitlePathLabel != null) subtitlePathLabel.Text = "未加载外部字幕文件";
        }));
        subPanel.Children.Add(subtitlePathLabel);
        subPanel.Children.Add(subBtns);
        settings.Children.Add(new Border
        {
            Padding = new Thickness(12.0),
            CornerRadius = new CornerRadius(8.0),
            BorderThickness = new Thickness(1.0),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 50, 58, 68)),
            Child = subPanel
        });

        RebuildTextLayersUi();
        SyncTimelineFromActiveTextLayer();
    }

    private void SyncTimelineFromActiveTextLayer()
    {
        TextLayerItem? layer = GetSelectedTextLayer();
        if (layer == null) return;
        trimStartSeconds = layer.StartSeconds;
        trimEndSeconds = layer.EndSeconds;
        SyncTrimBoxes();
        UpdateTrimRangeVisual();
    }

    private void RebuildTextLayersUi()
    {
        if (textLayersListPanel == null || textLayerEditorPanel == null) return;
        textLayersListPanel.Children.Clear();
        textLayerEditorPanel.Children.Clear();

        for (int i = 0; i < textLayers.Count; i++)
        {
            int idx = i;
            TextLayerItem layer = textLayers[i];
            bool selected = i == selectedTextLayerIndex;

            Grid row = new Grid { ColumnSpacing = 8.0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string previewText = string.IsNullOrWhiteSpace(layer.Text) ? "(空文字)" : layer.Text.Replace('\n', ' ');
            if (previewText.Length > 20) previewText = previewText[..20] + "…";
            TextBlock label = Text($"#{i + 1} {previewText}  [{FormatTimelineTime(layer.StartSeconds)}–{FormatTimelineTime(layer.EndSeconds)}]", 12.0, semibold: selected);
            label.Tag = "layer-label";
            row.Children.Add(label);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4.0 };
            actions.Children.Add(MakeMiniBtn("复制", "复制此图层", () =>
            {
                TextLayerItem copy = layer.Clone();
                copy.Y += 40;
                textLayers.Insert(idx + 1, copy);
                selectedTextLayerIndex = idx + 1;
                SyncTimelineFromActiveTextLayer();
                RebuildTextLayersUi();
                UpdateTextPreviewOverlay();
            }));
            Button del = MakeMiniBtn("删", "删除此图层", () =>
            {
                textLayers.RemoveAt(idx);
                selectedTextLayerIndex = Math.Clamp(selectedTextLayerIndex, 0, Math.Max(0, textLayers.Count - 1));
                SyncTimelineFromActiveTextLayer();
                RebuildTextLayersUi();
                UpdateTextPreviewOverlay();
            });
            del.IsEnabled = textLayers.Count > 1;
            actions.Children.Add(del);
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            Border card = new Border
            {
                Padding = new Thickness(10.0, 6.0, 10.0, 6.0),
                CornerRadius = new CornerRadius(7.0),
                BorderThickness = new Thickness(selected ? 1.5 : 1.0),
                BorderBrush = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush",
                    selected ? Color.FromArgb(255, 56, 189, 248) : Color.FromArgb(255, 50, 58, 68)),
                Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 24, 30, 38)),
                Child = row
            };
            card.PointerPressed += (_, _) =>
            {
                if (selectedTextLayerIndex != idx)
                {
                    selectedTextLayerIndex = idx;
                    SyncTimelineFromActiveTextLayer();
                    RebuildTextLayersUi();
                    UpdateTextPreviewOverlay();
                }
            };
            textLayersListPanel.Children.Add(card);
        }

        TextLayerItem? active = GetSelectedTextLayer();
        if (active == null) return;

        // Layer editor controls bound directly to active TextLayerItem
        textContentBox = new TextBox
        {
            Header = $"当前图层 #{selectedTextLayerIndex + 1} 文字内容",
            Text = active.Text,
            AcceptsReturn = true,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        textContentBox.TextChanged += (_, _) =>
        {
            active.Text = textContentBox.Text;
            RefreshTextLayerListLabelsOnly();
            UpdateTextPreviewOverlay();
        };
        textLayerEditorPanel.Children.Add(textContentBox);

        // Quick 9-position alignment strip
        StackPanel alignRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        alignRow.Children.Add(Text("快捷定位：", 12.0));
        alignRow.Children.Add(MakeMiniBtn("左上", "左上角", () => PositionActiveText(0.05, 0.06)));
        alignRow.Children.Add(MakeMiniBtn("顶部居中", "顶部标题位", () => PositionActiveText(0.35, 0.06)));
        alignRow.Children.Add(MakeMiniBtn("画面正中", "居中大标题", () => PositionActiveText(0.35, 0.44)));
        alignRow.Children.Add(MakeMiniBtn("底部字幕", "电影底部字幕位", () => PositionActiveText(0.32, 0.84)));
        alignRow.Children.Add(MakeMiniBtn("右下角标", "右下角水印位", () => PositionActiveText(0.72, 0.86)));
        textLayerEditorPanel.Children.Add(alignRow);

        Grid xyGrid = Columns(2, textLayerEditorPanel);
        textXBox = MakeCoordNumberBox("X 坐标", active.X, 0, 16384, v => { if (!updatingTextControls) { active.X = v; UpdateTextPreviewOverlay(); } });
        textYBox = MakeCoordNumberBox("Y 坐标", active.Y, 0, 16384, v => { if (!updatingTextControls) { active.Y = v; UpdateTextPreviewOverlay(); } });
        xyGrid.Children.Add(textXBox);
        xyGrid.Children.Add(textYBox);
        ArrangeResponsiveColumns(xyGrid, 2);

        // Font size + font family
        Grid fontRow = Columns(2, textLayerEditorPanel);
        StackPanel sizeSec = new StackPanel { Spacing = 4.0 };
        sizeSec.Children.Add(Text("字号 (8–200 px)", 13.0, semibold: true));
        Grid sizeControls = new Grid { ColumnSpacing = 8.0 };
        sizeControls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        sizeControls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        textFontSizeSlider = new Slider { Minimum = 8, Maximum = 200, Value = active.FontSize, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        textFontSizeBox = new NumberBox { Minimum = 8, Maximum = 200, Value = active.FontSize, Width = 96.0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        textFontSizeSlider.ValueChanged += (_, e) =>
        {
            if (updatingFontSizeControls) return;
            updatingFontSizeControls = true;
            active.FontSize = (int)Math.Round(e.NewValue);
            textFontSizeBox.Value = active.FontSize;
            updatingFontSizeControls = false;
            UpdateTextPreviewOverlay();
        };
        textFontSizeBox.ValueChanged += (_, _) =>
        {
            if (updatingFontSizeControls || !double.IsFinite(textFontSizeBox.Value)) return;
            updatingFontSizeControls = true;
            active.FontSize = Math.Clamp((int)Math.Round(textFontSizeBox.Value), 8, 200);
            textFontSizeSlider.Value = active.FontSize;
            updatingFontSizeControls = false;
            UpdateTextPreviewOverlay();
        };
        sizeControls.Children.Add(textFontSizeSlider);
        Grid.SetColumn(textFontSizeBox, 1);
        sizeControls.Children.Add(textFontSizeBox);
        sizeSec.Children.Add(sizeControls);
        fontRow.Children.Add(sizeSec);

        ComboBox fontCombo = new ComboBox { Header = "字体（预览与导出一致）", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (TextFontChoice choice in TextFontCatalog.Choices)
        {
            fontCombo.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice.Id, IsEnabled = TextFontCatalog.IsAvailable(choice.Id) });
        }
        active.FontFamily = TextFontCatalog.ResolveAvailableId(active.FontFamily);
        int fontIdx = TextFontCatalog.Choices.ToList().FindIndex(c => c.Id == active.FontFamily);
        fontCombo.SelectedIndex = Math.Max(0, fontIdx);
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (fontCombo.SelectedItem is ComboBoxItem { Tag: string id } && TextFontCatalog.IsAvailable(id))
            {
                active.FontFamily = id;
                UpdateTextPreviewOverlay();
            }
        };
        fontRow.Children.Add(fontCombo);
        ArrangeResponsiveColumns(fontRow, 2);

        // Color swatches + Custom Color Picker
        AddLayerColorControls(active, textLayerEditorPanel);

        // Style extras: Outline, Box background, Fade
        Grid styleGrid = Columns(3, textLayerEditorPanel);
        NumberBox outlineBox = MakeCoordNumberBox("描边粗细 (px)", active.OutlineWidth, 0, 8, v => { active.OutlineWidth = v; UpdateTextPreviewOverlay(); });
        NumberBox fadeBox = new NumberBox
        {
            Header = "淡入淡出 (秒)",
            Minimum = 0.0,
            Maximum = 3.0,
            SmallChange = 0.1,
            Value = active.FadeSeconds,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        fadeBox.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(fadeBox.Value)) active.FadeSeconds = Math.Clamp(fadeBox.Value, 0.0, 3.0);
        };
        CheckBox boxCheck = new CheckBox
        {
            Content = "半透明底框背景",
            IsChecked = active.BoxEnabled,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        boxCheck.Checked += (_, _) => { active.BoxEnabled = true; UpdateTextPreviewOverlay(); };
        boxCheck.Unchecked += (_, _) => { active.BoxEnabled = false; UpdateTextPreviewOverlay(); };
        styleGrid.Children.Add(outlineBox);
        styleGrid.Children.Add(fadeBox);
        styleGrid.Children.Add(boxCheck);
        ArrangeResponsiveColumns(styleGrid, 3);
    }

    private void RefreshTextLayerListLabelsOnly()
    {
        if (textLayersListPanel == null) return;
        for (int i = 0; i < Math.Min(textLayers.Count, textLayersListPanel.Children.Count); i++)
        {
            if (textLayersListPanel.Children[i] is Border { Child: Grid g } && g.Children.FirstOrDefault() is TextBlock tb)
            {
                TextLayerItem layer = textLayers[i];
                string previewText = string.IsNullOrWhiteSpace(layer.Text) ? "(空文字)" : layer.Text.Replace('\n', ' ');
                if (previewText.Length > 20) previewText = previewText[..20] + "…";
                tb.Text = $"#{i + 1} {previewText}  [{FormatTimelineTime(layer.StartSeconds)}–{FormatTimelineTime(layer.EndSeconds)}]";
            }
        }
    }

    private void PositionActiveText(double normX, double normY)
    {
        TextLayerItem? layer = GetSelectedTextLayer();
        if (layer == null) return;
        int w = previewSourceWidth > 0 ? (int)previewSourceWidth : 1920;
        int h = previewSourceHeight > 0 ? (int)previewSourceHeight : 1080;
        layer.X = Math.Clamp((int)Math.Round(w * normX), 0, Math.Max(0, w - 20));
        layer.Y = Math.Clamp((int)Math.Round(h * normY), 0, Math.Max(0, h - 20));
        updatingTextControls = true;
        if (textXBox != null) textXBox.Value = layer.X;
        if (textYBox != null) textYBox.Value = layer.Y;
        updatingTextControls = false;
        UpdateTextPreviewOverlay();
    }

    private void AddLayerColorControls(TextLayerItem layer, Panel parent)
    {
        textColorSwatchBorders.Clear();
        StackPanel section = new StackPanel { Spacing = 6.0 };
        Grid head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Text("文字颜色", 13.0, semibold: true));
        textColorHexLabel = Text(layer.TextColor, 12.0);
        textColorHexLabel.Opacity = 0.78;
        Grid.SetColumn(textColorHexLabel, 1);
        head.Children.Add(textColorHexLabel);
        section.Children.Add(head);

        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        foreach ((string name, Color color) in TextColorPresets)
        {
            Border swatch = new Border
            {
                Width = 24.0,
                Height = 24.0,
                CornerRadius = new CornerRadius(12.0),
                Background = new SolidColorBrush(color)
            };
            Button btn = new Button
            {
                Content = swatch,
                Width = 34.0,
                Height = 34.0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(17.0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(btn, $"{name} {FormatTextColor(color)}");
            Color captured = color;
            btn.Click += (_, _) => ApplyLayerColor(layer, captured);
            row.Children.Add(btn);
            textColorSwatchBorders.Add((swatch, color));
        }
        Button custom = new Button { Content = "自定义…", Height = 34.0 };
        custom.Click += async (_, _) => await ShowCustomLayerColorDialogAsync(layer);
        row.Children.Add(custom);
        section.Children.Add(row);
        parent.Children.Add(section);
        ApplyLayerColor(layer, ParseHexColorOrDefault(layer.TextColor, Colors.White));
    }

    private void ApplyLayerColor(TextLayerItem layer, Color color)
    {
        Color solid = Color.FromArgb(255, color.R, color.G, color.B);
        layer.TextColor = FormatTextColor(solid);
        if (textColorHexLabel != null) textColorHexLabel.Text = layer.TextColor;
        foreach ((Border swatch, Color preset) in textColorSwatchBorders)
        {
            bool sel = preset == solid;
            swatch.BorderBrush = new SolidColorBrush(sel ? Color.FromArgb(255, 82, 163, 227) : Color.FromArgb(140, 180, 195, 210));
            swatch.BorderThickness = new Thickness(sel ? 2.0 : 1.0);
        }
        UpdateTextPreviewOverlay();
    }

    private async Task ShowCustomLayerColorDialogAsync(TextLayerItem layer)
    {
        if (root.XamlRoot == null || isColorDialogOpen) return;
        isColorDialogOpen = true;
        Color prev = ParseHexColorOrDefault(layer.TextColor, Colors.White);
        try
        {
            ColorPicker picker = new ColorPicker { Color = prev, IsAlphaEnabled = false };
            picker.ColorChanged += (_, e) => ApplyLayerColor(layer, e.NewColor);
            ContentDialog dialog = new ContentDialog
            {
                Title = "自定义文字颜色",
                Content = picker,
                PrimaryButtonText = "应用",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = root.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                ApplyLayerColor(layer, prev);
            }
        }
        catch
        {
            ApplyLayerColor(layer, prev);
        }
        finally
        {
            isColorDialogOpen = false;
        }
    }

    private async Task PickSubtitleFileAsync()
    {
        try
        {
            FileOpenPicker picker = new FileOpenPicker(AppWindow.Id);
            foreach (string ext in SubtitleExtensions) picker.FileTypeFilter.Add(ext);
            PickFileResult? file = await picker.PickSingleFileAsync();
            if (file != null && !string.IsNullOrWhiteSpace(file.Path))
            {
                externalSubtitlePath = file.Path;
                if (subtitlePathLabel != null) subtitlePathLabel.Text = $"已加载：{Path.GetFileName(file.Path)}";
            }
        }
        catch (Exception ex)
        {
            Error(string.IsNullOrWhiteSpace(ex.Message) ? $"打开字幕文件失败 (0x{ex.HResult:X8})" : ex.Message);
        }
    }

    private async Task ExportTextLayersToSrtAsync()
    {
        try
        {
            string srt = FfmpegCommandBuilder.ExportLayersToSrt(textLayers);
            if (string.IsNullOrWhiteSpace(srt))
            {
                Error("当前没有可导出的有效文字图层。");
                return;
            }
            FileSavePicker picker = new FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = (inputs.Count > 0 ? Path.GetFileNameWithoutExtension(inputs[0]) : "subtitles"),
                DefaultFileExtension = ".srt"
            };
            picker.FileTypeChoices.Add("SRT 字幕文件", new List<string> { ".srt" });
            PickFileResult? file = await picker.PickSaveFileAsync();
            if (file != null && !string.IsNullOrWhiteSpace(file.Path))
            {
                await File.WriteAllTextAsync(file.Path, srt, new UTF8Encoding(false));
                ShowNotice("SRT 字幕已导出", $"已保存至 {file.Path}", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            Error("导出 SRT 失败：" + (string.IsNullOrWhiteSpace(ex.Message) ? $"0x{ex.HResult:X8}" : ex.Message));
        }
    }

    // ==================== 5. MULTI-REGION ERASE / MOSAIC / DELOGO ====================
    private void BuildEraseSettings()
    {
        Grid header = new Grid { ColumnSpacing = 8.0 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("遮挡 / 去水印区域列表", 14.0, semibold: true));

        Button addBtn = Action("＋ 添加区域", () =>
        {
            int srcW = previewSourceWidth > 0 ? (int)previewSourceWidth : 1280;
            int srcH = previewSourceHeight > 0 ? (int)previewSourceHeight : 720;
            eraseRegions.Add(new EraseRegionItem
            {
                Mode = "mosaic",
                StartSeconds = 0.0,
                EndSeconds = mediaDurationSeconds > 0 ? mediaDurationSeconds : 10.0,
                X = Math.Clamp(60 + eraseRegions.Count * 40, 10, Math.Max(10, srcW - 220)),
                Y = Math.Clamp(60 + eraseRegions.Count * 30, 10, Math.Max(10, srcH - 100)),
                Width = Math.Min(220, Math.Max(40, srcW / 4)),
                Height = Math.Min(90, Math.Max(40, srcH / 6)),
                Strength = 14
            });
            selectedEraseRegionIndex = eraseRegions.Count - 1;
            SyncTimelineFromActiveEraseRegion();
            RebuildEraseRegionsUi();
            UpdateVisualBoxesOverlay();
        });
        Grid.SetColumn(addBtn, 1);
        header.Children.Add(addBtn);
        settings.Children.Add(header);

        eraseRegionsListPanel = new StackPanel { Spacing = 6.0 };
        settings.Children.Add(eraseRegionsListPanel);

        eraseRegionEditorPanel = new StackPanel { Spacing = 12.0 };
        settings.Children.Add(eraseRegionEditorPanel);

        RebuildEraseRegionsUi();
        SyncTimelineFromActiveEraseRegion();
    }

    private void SyncTimelineFromActiveEraseRegion()
    {
        EraseRegionItem? reg = GetSelectedEraseRegion();
        if (reg == null) return;
        trimStartSeconds = reg.StartSeconds;
        trimEndSeconds = reg.EndSeconds;
        SyncTrimBoxes();
        UpdateTrimRangeVisual();
    }

    private void ClampEraseRegionsToSource(int srcW, int srcH)
    {
        foreach (EraseRegionItem reg in eraseRegions)
        {
            reg.X = Math.Clamp(reg.X, 0, Math.Max(0, srcW - 16));
            reg.Y = Math.Clamp(reg.Y, 0, Math.Max(0, srcH - 16));
            reg.Width = Math.Clamp(reg.Width, 16, Math.Max(16, srcW - reg.X));
            reg.Height = Math.Clamp(reg.Height, 16, Math.Max(16, srcH - reg.Y));
        }
        RebuildEraseRegionsUi();
        UpdateVisualBoxesOverlay();
    }

    private void RebuildEraseRegionsUi()
    {
        if (eraseRegionsListPanel == null || eraseRegionEditorPanel == null) return;
        eraseRegionsListPanel.Children.Clear();
        eraseRegionEditorPanel.Children.Clear();

        for (int i = 0; i < eraseRegions.Count; i++)
        {
            int idx = i;
            EraseRegionItem reg = eraseRegions[i];
            bool selected = i == selectedEraseRegionIndex;
            string modeLabel = reg.Mode switch { "mosaic" => "马赛克", "delogo" => "去台标", "cover" => "纯色遮盖", _ => "模糊" };

            Grid row = new Grid { ColumnSpacing = 8.0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Text($"#{i + 1} {modeLabel} · ({reg.X},{reg.Y}) {reg.Width}×{reg.Height}  [{FormatTimelineTime(reg.StartSeconds)}–{FormatTimelineTime(reg.EndSeconds)}]", 12.0, semibold: selected));

            Button del = MakeMiniBtn("删", "删除此区域", () =>
            {
                eraseRegions.RemoveAt(idx);
                selectedEraseRegionIndex = Math.Clamp(selectedEraseRegionIndex, 0, Math.Max(0, eraseRegions.Count - 1));
                SyncTimelineFromActiveEraseRegion();
                RebuildEraseRegionsUi();
                UpdateVisualBoxesOverlay();
            });
            del.IsEnabled = eraseRegions.Count > 1;
            Grid.SetColumn(del, 1);
            row.Children.Add(del);

            Border card = new Border
            {
                Padding = new Thickness(10.0, 6.0, 10.0, 6.0),
                CornerRadius = new CornerRadius(7.0),
                BorderThickness = new Thickness(selected ? 1.5 : 1.0),
                BorderBrush = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush",
                    selected ? Color.FromArgb(255, 56, 189, 248) : Color.FromArgb(255, 50, 58, 68)),
                Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 24, 30, 38)),
                Child = row
            };
            card.PointerPressed += (_, _) =>
            {
                if (selectedEraseRegionIndex != idx)
                {
                    selectedEraseRegionIndex = idx;
                    SyncTimelineFromActiveEraseRegion();
                    RebuildEraseRegionsUi();
                    UpdateVisualBoxesOverlay();
                }
            };
            eraseRegionsListPanel.Children.Add(card);
        }

        EraseRegionItem? active = GetSelectedEraseRegion();
        if (active == null) return;

        ComboBox modeCombo = new ComboBox { Header = $"区域 #{selectedEraseRegionIndex + 1} 处理方式", HorizontalAlignment = HorizontalAlignment.Stretch };
        (string Val, string Label)[] modes =
        {
            ("blur", "高斯/盒式模糊（平滑柔化隐私区域）"),
            ("mosaic", "马赛克像素打码（经典方块打码）"),
            ("delogo", "智能去台标（周围像素插值消除水印）"),
            ("cover", "纯色矩形遮盖（完全覆盖黑框）")
        };
        foreach (var m in modes) modeCombo.Items.Add(m.Label);
        int modeIdx = Array.FindIndex(modes, m => m.Val == active.Mode);
        modeCombo.SelectedIndex = Math.Max(0, modeIdx);
        modeCombo.SelectionChanged += (_, _) =>
        {
            if (modeCombo.SelectedIndex >= 0)
            {
                active.Mode = modes[modeCombo.SelectedIndex].Val;
                RefreshEraseRegionListLabelsOnly();
                UpdateVisualBoxesOverlay();
            }
        };
        eraseRegionEditorPanel.Children.Add(modeCombo);

        Slider strengthSlider = new Slider
        {
            Header = $"模糊 / 马赛克强度（当前：{active.Strength}）",
            Minimum = 4,
            Maximum = 32,
            StepFrequency = 1,
            Value = active.Strength,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        strengthSlider.ValueChanged += (_, e) =>
        {
            active.Strength = (int)Math.Round(e.NewValue);
            strengthSlider.Header = $"模糊 / 马赛克强度（当前：{active.Strength}）";
        };
        eraseRegionEditorPanel.Children.Add(strengthSlider);

        Grid xywh = Columns(2, eraseRegionEditorPanel);
        eraseXBox = MakeCoordNumberBox("X 坐标", active.X, 0, 16384, v =>
        {
            if (updatingEraseBoxes) return;
            active.X = previewSourceWidth > 16 ? Math.Clamp(v, 0, (int)previewSourceWidth - 16) : v;
            if (previewSourceWidth > 16 && active.X + active.Width > previewSourceWidth)
            {
                active.Width = Math.Max(16, (int)previewSourceWidth - active.X);
            }
            RefreshEraseRegionListLabelsOnly();
            UpdateVisualBoxesOverlay();
        });
        eraseYBox = MakeCoordNumberBox("Y 坐标", active.Y, 0, 16384, v =>
        {
            if (updatingEraseBoxes) return;
            active.Y = previewSourceHeight > 16 ? Math.Clamp(v, 0, (int)previewSourceHeight - 16) : v;
            if (previewSourceHeight > 16 && active.Y + active.Height > previewSourceHeight)
            {
                active.Height = Math.Max(16, (int)previewSourceHeight - active.Y);
            }
            RefreshEraseRegionListLabelsOnly();
            UpdateVisualBoxesOverlay();
        });
        eraseWBox = MakeCoordNumberBox("区域宽度", active.Width, 16, 16384, v =>
        {
            if (updatingEraseBoxes) return;
            int maxW = previewSourceWidth > 16 ? Math.Max(16, (int)previewSourceWidth - active.X) : 16384;
            active.Width = Math.Clamp(v, 16, maxW);
            RefreshEraseRegionListLabelsOnly();
            UpdateVisualBoxesOverlay();
        });
        eraseHBox = MakeCoordNumberBox("区域高度", active.Height, 16, 16384, v =>
        {
            if (updatingEraseBoxes) return;
            int maxH = previewSourceHeight > 16 ? Math.Max(16, (int)previewSourceHeight - active.Y) : 16384;
            active.Height = Math.Clamp(v, 16, maxH);
            RefreshEraseRegionListLabelsOnly();
            UpdateVisualBoxesOverlay();
        });
        xywh.Children.Add(eraseXBox);
        xywh.Children.Add(eraseYBox);
        xywh.Children.Add(eraseWBox);
        xywh.Children.Add(eraseHBox);
        ArrangeResponsiveColumns(xywh, 2);
    }

    private void RefreshEraseRegionListLabelsOnly()
    {
        if (eraseRegionsListPanel == null) return;
        for (int i = 0; i < Math.Min(eraseRegions.Count, eraseRegionsListPanel.Children.Count); i++)
        {
            if (eraseRegionsListPanel.Children[i] is Border { Child: Grid g } && g.Children.FirstOrDefault() is TextBlock tb)
            {
                EraseRegionItem reg = eraseRegions[i];
                string modeLabel = reg.Mode switch { "mosaic" => "马赛克", "delogo" => "去台标", "cover" => "纯色遮盖", _ => "模糊" };
                tb.Text = $"#{i + 1} {modeLabel} · ({reg.X},{reg.Y}) {reg.Width}×{reg.Height}  [{FormatTimelineTime(reg.StartSeconds)}–{FormatTimelineTime(reg.EndSeconds)}]";
            }
        }
    }

    // ==================== 6. SNAPSHOT & CONTACT SHEET ====================
    private void BuildSnapshotSettings()
    {
        Grid topRow = Columns(2);
        Choice("snapshotMode", "截取模式", new[]
        {
            ("single", "单帧高清封面（截取指定时间点）"),
            ("contact_sheet", "缩略图总览墙（自动等距拼图 Contact Sheet）"),
            ("interval", "等间隔批量抽帧（输出多张序列图片）")
        }, selected: 0, parent: topRow);

        Choice("imageFormat", "图片格式", new[]
        {
            ("jpg", "JPG · 高清通用小体积"),
            ("png", "PNG · 无损原画"),
            ("webp", "WebP · 现代高压缩比")
        }, selected: 0, parent: topRow);
        Grid.SetColumn((FrameworkElement)topRow.Children[1], 1);

        Grid tsRow = new Grid { ColumnSpacing = 10.0 };
        tsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        tsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        snapshotTimestampBox = new NumberBox
        {
            Header = "单帧截取时间（秒，拖动预览会自动同步）",
            Minimum = 0.0,
            Maximum = 86400.0,
            SmallChange = 0.5,
            Value = 0.0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        values["timestamp"] = () => double.IsFinite(snapshotTimestampBox.Value) ? Math.Max(0.0, snapshotTimestampBox.Value) : 0.0;
        Button grabNow = Action("读取当前播放时间", () =>
        {
            snapshotTimestampBox.Value = Math.Round(previewPositionSeconds, 2);
        });
        grabNow.VerticalAlignment = VerticalAlignment.Bottom;
        tsRow.Children.Add(snapshotTimestampBox);
        Grid.SetColumn(grabNow, 1);
        tsRow.Children.Add(grabNow);
        settings.Children.Add(tsRow);

        Grid extraRow = Columns(3);
        NumberBox intervalBox = new NumberBox { Header = "批量抽帧间隔（秒）", Minimum = 0.2, Maximum = 3600, Value = 5.0, SmallChange = 1.0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
        values["intervalSeconds"] = () => double.IsFinite(intervalBox.Value) ? Math.Max(0.2, intervalBox.Value) : 5.0;
        NumberBox colsBox = new NumberBox { Header = "总览墙列数", Minimum = 2, Maximum = 8, Value = 4, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
        values["cols"] = () => double.IsFinite(colsBox.Value) ? Math.Clamp((int)Math.Round(colsBox.Value), 2, 8) : 4;
        NumberBox rowsBox = new NumberBox { Header = "总览墙行数", Minimum = 2, Maximum = 8, Value = 4, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
        values["rows"] = () => double.IsFinite(rowsBox.Value) ? Math.Clamp((int)Math.Round(rowsBox.Value), 2, 8) : 4;
        extraRow.Children.Add(intervalBox);
        extraRow.Children.Add(colsBox);
        extraRow.Children.Add(rowsBox);
        ArrangeResponsiveColumns(extraRow, 3);
    }

    // ==================== 7. EXTRACT AUDIO ====================
    private void BuildExtractSettings()
    {
        Grid row = Columns(2);
        Choice("format", "音频格式", new[]
        {
            ("copy", "原始音轨无损直出（不重编码秒出）"),
            ("m4a", "M4A (AAC) · 通用高质量"),
            ("mp3", "MP3 · 广泛兼容"),
            ("wav", "WAV · 无损未压缩"),
            ("flac", "FLAC · 无损压缩"),
            ("opus", "Opus · 高压缩语音")
        }, selected: 1, parent: row);

        Choice("bitrate", "音频码率（有损格式生效）", new[]
        {
            ("128k", "128 kbps · 轻量"),
            ("192k", "192 kbps · 推荐均衡"),
            ("256k", "256 kbps · 高品质"),
            ("320k", "320 kbps · 极致听感")
        }, selected: 1, parent: row);
        Grid.SetColumn((FrameworkElement)row.Children[1], 1);

        StackPanel opts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16.0 };
        CheckBox normBox = Check("normalize", "EBU R128 响度标准化（防止音量过小或爆音，会重编码）", false, opts);
        normBox.Checked += (_, _) => { RefreshAutoOutputPath(); UpdateStart(); };
        normBox.Unchecked += (_, _) => { RefreshAutoOutputPath(); UpdateStart(); };
        Check("useRange", "仅导出指定时间区间", false, opts);
        settings.Children.Add(opts);

        Times("30");
        AddAudioWaveforms();
    }

    // ==================== 8. REPLACE / MIX / MUTE AUDIO ====================
    private void BuildReplaceSettings()
    {
        Choice("mode", "音轨处理模式", new[]
        {
            ("replace", "完全替换原视频音轨（画面无损直通）"),
            ("mix", "保留原声并混入 BGM 背景音乐"),
            ("mute", "一键移除视频音轨（快速静音）")
        }, selected: 0, onChanged: UpdateStart);

        Grid volGrid = Columns(2);
        SliderControl("originalVolume", "原视频人声音量（混音模式生效）", 0.0, 2.0, 1.0, 0.05, v => $"{v * 100:0}%", volGrid);
        SliderControl("secondaryVolume", "新音轨 / BGM 音量", 0.0, 2.0, 1.0, 0.05, v => $"{v * 100:0}%", volGrid);
        Grid.SetColumn((FrameworkElement)volGrid.Children[1], 1);

        Grid syncRow = Columns(2);
        NumberBox offsetBox = new NumberBox
        {
            Header = "新音轨时间偏移（毫秒，正值延后 / 负值提前）",
            Minimum = -10000,
            Maximum = 10000,
            SmallChange = 50,
            Value = 0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        values["offsetMs"] = () => double.IsFinite(offsetBox.Value) ? (int)Math.Round(offsetBox.Value) : 0;
        syncRow.Children.Add(offsetBox);

        Choice("durationMode", "输出时长对齐", new[]
        {
            ("shortest", "取较短者 / 匹配视频时长"),
            ("longest", "保留完整较长者")
        }, selected: 0, parent: syncRow);
        Grid.SetColumn((FrameworkElement)syncRow.Children[1], 1);

        StackPanel toggles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16.0 };
        Check("loopSecondary", "BGM 短于视频时自动循环铺满", true, toggles);
        Check("fadeOut", "音频结尾 2 秒平滑淡出", true, toggles);
        settings.Children.Add(toggles);

        AddAudioWaveforms();
    }

    // ==================== 9. AUDIO DENOISE & ENHANCE ====================
    private void BuildDenoiseSettings()
    {
        bool rnnoiseReady = ToolLocator.IsRnnoiseAvailable(out _);
        Choice("denoiseEngine", "降噪引擎", new[]
        {
            ("auto", rnnoiseReady ? "自动推荐（当前优先 RNNoise AI 模型）" : "自动推荐（内置 FFmpeg 频谱降噪，开箱即用）"),
            ("fft", "FFmpeg 频谱降噪 + 人声增强链（支持响度标准化）"),
            ("rnnoise", rnnoiseReady ? "本地 RNNoise 神经网络降噪" : "本地 RNNoise（需先安装 tools\\rnnoise）")
        }, selected: 0);

        Grid row = Columns(2);
        Choice("preset", "降噪强度", new[]
        {
            ("gentle", "轻柔 · 保留更多自然细节"),
            ("balanced", "均衡 · 推荐人声/网课/会议"),
            ("strong", "强力 · 深度抑制风扇与底噪")
        }, selected: 1, parent: row);

        Choice("denoiseFormat", "输出格式", new[]
        {
            ("mp4", "MP4 · 净化音轨并无损保留原视频画面"),
            ("m4a", "M4A · 仅输出净化音频"),
            ("mp3", "MP3 · 兼容净化音频"),
            ("wav", "WAV · 无损未压缩音频")
        }, selected: 0, parent: row);
        Grid.SetColumn((FrameworkElement)row.Children[1], 1);

        StackPanel enh = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16.0 };
        Check("highpass", "去除低频轰鸣/电流嗡声 (Highpass 85Hz)", true, enh);
        Check("loudnorm", "响度标准化 (EBU R128 -16 LUFS)", true, enh);
        Check("voiceEnhance", "播客级人声动态压缩增强", false, enh);
        settings.Children.Add(enh);

        AddAudioWaveforms();
    }

    // ==================== 10. SMART COMPRESS & CONVERT ====================
    private void BuildCompressSettings()
    {
        Grid topRow = Columns(2);
        Choice("compressMode", "压缩策略", new[]
        {
            ("quality", "智能画质优先（CRF / GPU CQ 模式）"),
            ("target_size", "指定目标文件体积（精准压到指定 MB）")
        }, selected: 0, parent: topRow, onChanged: UpdateCompressSizeEstimate);

        Choice("container", "输出容器格式", new[]
        {
            ("mp4", "MP4 · 全平台最佳兼容"),
            ("mkv", "MKV · 通用高清封装"),
            ("mov", "MOV · Apple / 剪辑软件友好"),
            ("webm", "WebM (VP9) · 网页轻量视频"),
            ("gif", "高清 GIF 动图（两步法调色板）")
        }, selected: 0, parent: topRow, onChanged: UpdateCompressSizeEstimate);
        Grid.SetColumn((FrameworkElement)topRow.Children[1], 1);

        Grid encRow = Columns(2);
        Choice("codec", "视频编码器（MP4/MKV/MOV 生效）", new[]
        {
            ("h264", "H.264 / AVC · 极速解码兼容最好"),
            ("hevc", "H.265 / HEVC · 同画质体积再小 35%+")
        }, selected: 0, parent: encRow);

        int defaultQualityIndex = appSettings.DefaultQualityPreset switch
        {
            "high" => 0,
            "compact" => 2,
            _ => 1
        };
        Choice("quality", "画质档位（画质优先模式生效）", new[]
        {
            ("high", "高画质（几乎肉眼无损）"),
            ("balanced", "均衡推荐（画质与体积最佳平衡）"),
            ("compact", "极致压缩（体积最小，适合快速传输）")
        }, selected: defaultQualityIndex, parent: encRow);
        Grid.SetColumn((FrameworkElement)encRow.Children[1], 1);

        // Target Size MB control + quick preset chips
        StackPanel targetPanel = new StackPanel { Spacing = 6.0 };
        NumberBox sizeBox = new NumberBox
        {
            Header = "目标体积上限（MB，选择“指定目标文件体积”时生效）",
            Minimum = 1,
            Maximum = 10000,
            Value = 25,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        values["targetSizeMb"] = () => double.IsFinite(sizeBox.Value) ? Math.Clamp(sizeBox.Value, 1.0, 10000.0) : 25.0;
        sizeBox.ValueChanged += (_, _) => UpdateCompressSizeEstimate();
        targetPanel.Children.Add(sizeBox);

        StackPanel presetSizes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
        presetSizes.Children.Add(MakeMiniBtn("8 MB", "小附件", () => sizeBox.Value = 8));
        presetSizes.Children.Add(MakeMiniBtn("10 MB · 微信", "微信文件/朋友圈推荐", () => sizeBox.Value = 10));
        presetSizes.Children.Add(MakeMiniBtn("25 MB · 邮件/Discord", "常用平台上限", () => sizeBox.Value = 25));
        presetSizes.Children.Add(MakeMiniBtn("50 MB", "高清分享", () => sizeBox.Value = 50));
        presetSizes.Children.Add(MakeMiniBtn("100 MB", "长视频压缩", () => sizeBox.Value = 100));
        targetPanel.Children.Add(presetSizes);

        compressEstimateLabel = Text("", 12.0);
        compressEstimateLabel.Opacity = 0.78;
        targetPanel.Children.Add(compressEstimateLabel);
        settings.Children.Add(targetPanel);

        // Resolution + FPS + GIF controls
        Grid scaleRow = Columns(3);
        Choice("maxHeight", "分辨率上限（不放大）", new[]
        {
            ("0", "保持原始分辨率"),
            ("2160", "4K (2160p)"),
            ("1080", "1080p 全高清"),
            ("720", "720p 高清（体积大减）"),
            ("480", "480p 轻量小体积")
        }, selected: 0, numeric: true, parent: scaleRow);

        Choice("maxFps", "帧率上限", new[]
        {
            ("0", "保持原始帧率"),
            ("60", "最高 60 fps"),
            ("30", "最高 30 fps"),
            ("24", "最高 24 fps")
        }, selected: 0, numeric: true, parent: scaleRow);

        Choice("gifWidth", "GIF 宽度（导出 GIF 时生效）", new[]
        {
            ("480", "480 px · 均衡推荐"),
            ("320", "320 px · 表情包轻量"),
            ("640", "640 px · 清晰演示"),
            ("800", "800 px · 高清大图")
        }, selected: 0, numeric: true, parent: scaleRow);
        ArrangeResponsiveColumns(scaleRow, 3);

        StackPanel extra = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16.0 };
        CheckBox muteComp = Check("muteAudio", "移除音频以进一步缩小体积", false, extra);
        muteComp.Checked += (_, _) => UpdateCompressSizeEstimate();
        muteComp.Unchecked += (_, _) => UpdateCompressSizeEstimate();
        settings.Children.Add(extra);
        UpdateCompressSizeEstimate();
    }

    private void UpdateCompressSizeEstimate()
    {
        if (compressEstimateLabel == null) return;
        string container = values.TryGetValue("container", out Func<object>? getCont) ? getCont().ToString() ?? "mp4" : "mp4";
        if (container == "gif")
        {
            compressEstimateLabel.Text = "当前为 GIF 动图导出模式，体积由画幅宽度与帧率决定。";
            return;
        }
        string mode = values.TryGetValue("compressMode", out Func<object>? getMode) ? getMode().ToString() ?? "quality" : "quality";
        if (mode != "target_size")
        {
            compressEstimateLabel.Text = "当前为智能画质优先模式（CRF / GPU CQ），按画质档位自适应分配码率。";
            return;
        }
        if (inputs.Count == 0 || !probedMediaCache.TryGetValue(inputs[0], out MediaInfo? info) || info.DurationSeconds <= 0.1)
        {
            compressEstimateLabel.Text = "添加视频后自动计算目标码率与压缩比预估。";
            return;
        }
        bool muteAudio = values.TryGetValue("muteAudio", out Func<object>? getMute) && getMute() is bool m && m;
        double targetMb = values.TryGetValue("targetSizeMb", out Func<object>? getMb) && getMb() is double d ? d : 25.0;
        double totalKbps = targetMb * 1024.0 * 1024.0 * 8.0 * 0.93 / info.DurationSeconds / 1000.0;
        int audioKbps = muteAudio || !info.HasAudio ? 0 : (totalKbps < 320.0 ? 64 : 128);
        double estKbps = Math.Max(150, Math.Floor(totalKbps - audioKbps));
        string ratio = info.FileSizeBytes > 0
            ? (targetMb * 1024.0 * 1024.0 < info.FileSizeBytes
                ? $"（原文件 {MediaInfo.FormatBytes(info.FileSizeBytes)} → 预计缩减至 {targetMb * 1024.0 * 1024.0 * 100.0 / info.FileSizeBytes:0.0}%）"
                : $"（原文件 {MediaInfo.FormatBytes(info.FileSizeBytes)}，已小于目标上限）")
            : "";
        compressEstimateLabel.Text = $"目标体积 {targetMb:0.#} MB 对应视频码率约 {estKbps:0} kbps {ratio}";
    }

    // ==================== SHARED UI BUILDERS ====================
    private void RenderFiles()
    {
        files.Children.Clear();
        clearFilesButton.Visibility = inputs.Count > 0 || secondary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        fileCount.Text = inputs.Count == 0
            ? "尚未添加素材 · 可直接拖放视频/音频文件到此窗口，或按 Ctrl+O"
            : $"已添加 {inputs.Count} 个素材{(GetCurrentOp().SupportsBatch && inputs.Count > 1 ? "（批量队列模式）" : "")}";

        if (inputs.Count == 0)
        {
            mediaInfoCard.Visibility = Visibility.Collapsed;
            StackPanel empty = new StackPanel
            {
                Spacing = 6.0,
                Padding = new Thickness(12.0, 14.0, 12.0, 14.0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            empty.Children.Add(new FontIcon { Glyph = "\ue714", FontSize = 28.0, Opacity = 0.55 });
            empty.Children.Add(Text(operation == "merge" ? "拖入或添加 2 个以上视频以开始合并" : "拖放文件到此处，或点击右上角“选择媒体文件”", 13.0));
            files.Children.Add(empty);
        }

        for (int i = 0; i < inputs.Count; i++)
        {
            int index = i;
            Grid row = new Grid { ColumnSpacing = 10.0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string sizeBadge = TryFormatFileSizeBadge(inputs[i]);
            TextBlock name = Text($"{i + 1}.  {Path.GetFileName(inputs[i])}{sizeBadge}", 13.0);
            ToolTipService.SetToolTip(name, inputs[i]);
            row.Children.Add(name);

            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4.0 };
            if (operation == "merge")
            {
                Button up = MakeMiniBtn("↑", "上移", () =>
                {
                    if (selectedMergePreviewIndex == index) selectedMergePreviewIndex = index - 1;
                    else if (selectedMergePreviewIndex == index - 1) selectedMergePreviewIndex = index;
                    (inputs[index - 1], inputs[index]) = (inputs[index], inputs[index - 1]);
                    RefreshAutoOutputPath();
                    RenderFiles();
                    UpdateStart();
                });
                up.IsEnabled = i > 0;
                Button down = MakeMiniBtn("↓", "下移", () =>
                {
                    if (selectedMergePreviewIndex == index) selectedMergePreviewIndex = index + 1;
                    else if (selectedMergePreviewIndex == index + 1) selectedMergePreviewIndex = index;
                    (inputs[index + 1], inputs[index]) = (inputs[index], inputs[index + 1]);
                    RefreshAutoOutputPath();
                    RenderFiles();
                    UpdateStart();
                });
                down.IsEnabled = i < inputs.Count - 1;
                buttons.Children.Add(up);
                buttons.Children.Add(down);
            }
            buttons.Children.Add(MakeMiniBtn("移除", "从列表移除", () =>
            {
                if (operation == "merge")
                {
                    if (index < selectedMergePreviewIndex) selectedMergePreviewIndex--;
                    else if (index == selectedMergePreviewIndex) selectedMergePreviewIndex = Math.Min(index, inputs.Count - 2);
                }
                inputs.RemoveAt(index);
                selectedMergePreviewIndex = inputs.Count == 0 ? 0 : Math.Clamp(selectedMergePreviewIndex, 0, inputs.Count - 1);
                RefreshAutoOutputPath();
                RenderFiles();
                UpdateStart();
                UpdateCompressSizeEstimate();
            }));
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            files.Children.Add(row);
        }

        if (secondary.Length > 0)
        {
            Grid secRow = new Grid { ColumnSpacing = 8.0 };
            secRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            secRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            secRow.Children.Add(Text("替换 / 背景音轨：" + Path.GetFileName(secondary), 13.0, semibold: true));
            Button clearSec = MakeMiniBtn("移除音轨", "清除替换音轨", () =>
            {
                secondary = "";
                RenderFiles();
                UpdateStart();
            });
            Grid.SetColumn(clearSec, 1);
            secRow.Children.Add(clearSec);
            files.Children.Add(secRow);
        }

        if (inputs.Count > 0)
        {
            _ = ProbePrimaryMediaInfoAsync(inputs[0]);
        }

        if (operation == "merge")
        {
            selectedMergePreviewIndex = inputs.Count == 0 ? 0 : Math.Clamp(selectedMergePreviewIndex, 0, inputs.Count - 1);
            RefreshMergePreviewChoices();
            UpdateMergePreviewSource();
        }
        else if (UsesVideoPreview())
        {
            bool canPreview = inputs.Count > 0 && (!IsAudioPath(inputs[0]) || operation == "trim");
            if (canPreview)
            {
                if (previewPlayer == null || !string.Equals(previewSourcePath, inputs[0], StringComparison.OrdinalIgnoreCase))
                {
                    _ = LoadVideoPreviewAsync(inputs[0]);
                }
            }
            else
            {
                StopVideoPreview();
            }
        }
        RefreshAudioWaveforms();
        if (operation == "compress") UpdateCompressSizeEstimate();
    }

    private static string TryFormatFileSizeBadge(string path)
    {
        try
        {
            FileInfo fi = new FileInfo(path);
            return fi.Exists ? $"  ({MediaInfo.FormatBytes(fi.Length)})" : "";
        }
        catch
        {
            return "";
        }
    }

    private void Choice(
        string key,
        string label,
        (string Value, string Label)[] choices,
        int selected = 0,
        bool numeric = false,
        Panel? parent = null,
        Action? onChanged = null)
    {
        ComboBox box = new ComboBox
        {
            Header = label,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (var choice in choices) box.Items.Add(choice.Label);
        box.SelectedIndex = Math.Clamp(selected, 0, choices.Length - 1);
        values[key] = () =>
        {
            int idx = Math.Clamp(box.SelectedIndex, 0, choices.Length - 1);
            return numeric
                ? int.Parse(choices[idx].Value, CultureInfo.InvariantCulture)
                : choices[idx].Value;
        };
        box.SelectionChanged += (_, _) =>
        {
            if (key is ("format" or "denoiseFormat" or "container" or "imageFormat" or "trimMode" or "mergeMode"))
            {
                if (userPickedOutputManually && !string.IsNullOrWhiteSpace(output))
                {
                    output = Path.ChangeExtension(output, CurrentExtension());
                }
                else
                {
                    RefreshAutoOutputPath();
                }
                UpdateStart();
            }
            onChanged?.Invoke();
        };
        (parent ?? settings).Children.Add(box);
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
            box.TextChanged += (_, _) => OnTrimInputChanged(isStart: true);
            box.LostFocus += (_, _) => SyncTrimBoxes();
        }
        else if (key == "end")
        {
            trimEndBox = box;
            box.TextChanged += (_, _) => OnTrimInputChanged(isStart: false);
            box.LostFocus += (_, _) => SyncTrimBoxes();
        }
        (parent ?? settings).Children.Add(box);
    }

    private CheckBox Check(string key, string label, bool initial, Panel? parent = null)
    {
        CheckBox cb = new CheckBox { Content = label, IsChecked = initial };
        values[key] = () => cb.IsChecked == true;
        (parent ?? settings).Children.Add(cb);
        return cb;
    }

    private Slider SliderControl(string key, string label, double min, double max, double initial, double step, Func<double, string> formatter, Panel? parent = null)
    {
        StackPanel sec = new StackPanel { Spacing = 4.0 };
        TextBlock hdr = Text($"{label}：{formatter(initial)}", 13.0);
        Slider slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = initial,
            StepFrequency = step,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        slider.ValueChanged += (_, e) => hdr.Text = $"{label}：{formatter(e.NewValue)}";
        values[key] = () => Math.Round(slider.Value, 3);
        sec.Children.Add(hdr);
        sec.Children.Add(slider);
        (parent ?? settings).Children.Add(sec);
        return slider;
    }

    private static NumberBox MakeCoordNumberBox(string header, int initial, int min, int max, Action<int> onChanged)
    {
        NumberBox box = new NumberBox
        {
            Header = header,
            Minimum = min,
            Maximum = max,
            Value = initial,
            SmallChange = 2,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        box.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(box.Value))
            {
                onChanged(Math.Clamp((int)Math.Round(box.Value), min, max));
            }
        };
        return box;
    }

    private Grid Columns(int count, Panel? parent = null)
    {
        Grid grid = new Grid
        {
            ColumnSpacing = 12.0,
            RowSpacing = 10.0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        grid.SizeChanged += (_, _) => ArrangeResponsiveColumns(grid, count);
        ArrangeResponsiveColumns(grid, count);
        (parent ?? settings).Children.Add(grid);
        return grid;
    }

    private static void ArrangeResponsiveColumns(Grid grid, int requestedColumns)
    {
        int columns = requestedColumns > 1 && grid.ActualWidth > 0 && grid.ActualWidth < 600.0 ? 1 : requestedColumns;
        int rows = Math.Max(1, (grid.Children.Count + columns - 1) / columns);
        if (grid.Tag is ValueTuple<int, int> prev && prev.Item1 == columns && prev.Item2 == rows) return;
        grid.Tag = (columns, rows);
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        }
        for (int r = 0; r < rows; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (int i = 0; i < grid.Children.Count; i++)
        {
            Grid.SetRow((FrameworkElement)grid.Children[i], i / columns);
            Grid.SetColumn((FrameworkElement)grid.Children[i], i % columns);
        }
    }

    private static void ArrangeSideBySideColumns(Grid grid)
    {
        int columns = grid.ActualWidth >= 960.0 ? 2 : 1;
        if (grid.Tag is int prev && prev == columns) return;
        grid.Tag = columns;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        if (columns == 2)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.08, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.92, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (int i = 0; i < grid.Children.Count; i++)
        {
            Grid.SetRow((FrameworkElement)grid.Children[i], columns == 2 ? 0 : i);
            Grid.SetColumn((FrameworkElement)grid.Children[i], columns == 2 ? i : 0);
        }
    }

    private void Times(string end)
    {
        Grid row = Columns(2);
        Input("start", "开始时间（秒或 MM:SS）", "0", row);
        Input("end", "结束时间（秒或 MM:SS）", end, row);
        Grid.SetColumn((FrameworkElement)row.Children[1], 1);
    }
}
