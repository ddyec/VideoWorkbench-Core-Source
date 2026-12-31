using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.UI;

namespace Stillward.VideoWorkbench;

public sealed partial class StudioWindow
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ILCreateFromPathW(string pszPath);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr apidl, uint dwFlags);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Detail, TextBlock StatusBadge)> queueCardRefs = new();

    private void OnQueueChangedUi()
    {
        if (isClosed) return;
        IReadOnlyList<QueuedJob> all = queueManager.Snapshot();
        int activeCount = all.Count(j => j.Status is QueuedJobStatus.Running or QueuedJobStatus.Queued);

        if (queueNavBadge != null)
        {
            queueNavBadge.Value = activeCount;
            queueNavBadge.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        QueuedJob? running = all.FirstOrDefault(j => j.Status == QueuedJobStatus.Running);
        if (running != null)
        {
            activeLiveJobId = running.Id;
            int pendingCount = all.Count(j => j.Status == QueuedJobStatus.Queued);
            string suffix = pendingCount > 0 ? $"（另有 {pendingCount} 个任务排队中）" : "";
            liveQueueTitle.Text = $"{running.DisplayName} · {running.Progress.Percent}% {suffix}";
            liveQueueDetail.Text = running.Progress.Detail;
            liveQueueProgress.Value = running.Progress.Percent;
            liveQueueBar.Visibility = Visibility.Visible;
        }
        else
        {
            activeLiveJobId = null;
            liveQueueBar.Visibility = Visibility.Collapsed;
        }

        if (operation == "queue")
        {
            RebuildQueueListUi();
        }
    }

    private void OnJobUpdatedUi(QueuedJob job)
    {
        if (isClosed) return;
        if (job.Id == activeLiveJobId && job.Status == QueuedJobStatus.Running)
        {
            int pendingCount = queueManager.Snapshot().Count(j => j.Status == QueuedJobStatus.Queued);
            string suffix = pendingCount > 0 ? $"（另有 {pendingCount} 个排队）" : "";
            liveQueueTitle.Text = $"{job.DisplayName} · {job.Progress.Percent}% {suffix}";
            liveQueueDetail.Text = job.Progress.Detail;
            liveQueueProgress.Value = job.Progress.Percent;
        }

        if (operation == "queue" && job.Status == QueuedJobStatus.Running && queueCardRefs.TryGetValue(job.Id, out var refs))
        {
            refs.Bar.Value = job.Progress.Percent;
            refs.Detail.Text = $"{job.Progress.Title} · {job.Progress.Percent}% · {job.Progress.Detail}";
            refs.StatusBadge.Text = StatusText(job.Status);
        }
    }

    private void OnJobCompletedUi(QueuedJob job)
    {
        if (isClosed) return;
        JobResult? res = job.Result;
        if (res == null) return;

        if (job.Status == QueuedJobStatus.Completed &&
            job.Operation == "denoise" &&
            operation == "denoise" &&
            res.Success &&
            !string.IsNullOrWhiteSpace(res.Output) &&
            inputs.Count > 0 &&
            job.Request.Inputs.Count > 0 &&
            string.Equals(job.Request.Inputs[0], inputs[0], StringComparison.OrdinalIgnoreCase))
        {
            _ = RefreshDenoiseOutputWaveformAsync(res.Output);
        }

        if (job.Status == QueuedJobStatus.Completed && res.Success && !string.IsNullOrWhiteSpace(res.Output))
        {
            string sizeInfo = res.FormatSizeSummary();
            string msg = string.IsNullOrWhiteSpace(sizeInfo) ? res.Detail : $"{res.Detail} · {sizeInfo}";
            IReadOnlyList<string> producedOutputs = res.Outputs != null && res.Outputs.Count > 0
                ? res.Outputs
                : new[] { res.Output };
            bool isImageOutput = IsImagePath(res.Output);

            Button sendOrOpenBtn = new Button { Content = "打开 / 下一步 ▾" };
            MenuFlyout menu = new MenuFlyout();
            MenuFlyoutItem openLoc = new MenuFlyoutItem { Text = "在资源管理器中显示", Icon = new FontIcon { Glyph = "\ue8da" } };
            openLoc.Click += (_, _) => OpenInExplorer(res.Output);
            MenuFlyoutItem playOut = new MenuFlyoutItem { Text = isImageOutput ? "使用默认查看器打开" : "使用默认播放器播放", Icon = new FontIcon { Glyph = "\ue768" } };
            playOut.Click += (_, _) => OpenWithDefaultApp(res.Output);
            menu.Items.Add(openLoc);
            menu.Items.Add(playOut);

            if (!isImageOutput)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                MenuFlyoutSubItem sendSub = new MenuFlyoutSubItem { Text = "继续发送到其他工具处理…", Icon = new FontIcon { Glyph = "\ue724" } };
                foreach (OperationDefinition op in GetCompatibleTargetOperations(res.Output))
                {
                    MenuFlyoutItem subItem = new MenuFlyoutItem { Text = op.Label, Icon = new FontIcon { Glyph = op.Glyph } };
                    string targetOp = op.Id;
                    subItem.Click += (_, _) => SendOutputsToTool(producedOutputs, targetOp);
                    sendSub.Items.Add(subItem);
                }
                menu.Items.Add(sendSub);
            }
            sendOrOpenBtn.Flyout = menu;

            ShowNotice($"{job.OperationLabel}完成", msg, InfoBarSeverity.Success, sendOrOpenBtn);

            if (appSettings.AutoOpenFolderOnComplete && queueManager.ActiveCount == 0)
            {
                OpenInExplorer(res.Output);
            }
        }
        else if (job.Status == QueuedJobStatus.Cancelled)
        {
            ShowNotice($"{job.OperationLabel}已取消", res.Detail, InfoBarSeverity.Warning);
        }
        else
        {
            ShowNotice($"{job.OperationLabel}失败", res.Detail, InfoBarSeverity.Error);
        }
    }

    private void RenderQueuePage()
    {
        StopVideoPreview();
        CancelWaveformLoad();
        DetachReusableControls();
        commandButtonsRow.Visibility = Visibility.Collapsed;
        settingsHardwareStatusText = null;
        settingsEncoderCombo = null;
        page.Children.Clear();
        queueCardRefs.Clear();

        Grid header = new Grid { ColumnSpacing = 12.0 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel titleStack = new StackPanel { Spacing = 4.0 };
        titleStack.Children.Add(Text("任务队列与历史", 26.0, semibold: true));
        queueSummaryText = Text("", 13.0);
        queueSummaryText.Opacity = 0.75;
        titleStack.Children.Add(queueSummaryText);
        header.Children.Add(titleStack);

        StackPanel topActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, VerticalAlignment = VerticalAlignment.Center };
        topActions.Children.Add(Action("清空已完成", () => queueManager.ClearFinished()));
        topActions.Children.Add(Action("全部取消", () => queueManager.CancelAll()));
        Grid.SetColumn(topActions, 1);
        header.Children.Add(topActions);
        page.Children.Add(header);

        queuePageListPanel = new StackPanel { Spacing = 12.0 };
        page.Children.Add(queuePageListPanel);

        RebuildQueueListUi();
        ResetPageScrollPosition();
    }

    private void RebuildQueueListUi()
    {
        if (queuePageListPanel == null) return;
        queuePageListPanel.Children.Clear();
        queueCardRefs.Clear();

        IReadOnlyList<QueuedJob> snapshot = queueManager.Snapshot();
        int running = snapshot.Count(j => j.Status == QueuedJobStatus.Running);
        int queued = snapshot.Count(j => j.Status == QueuedJobStatus.Queued);
        int done = snapshot.Count(j => j.Status == QueuedJobStatus.Completed);
        int failed = snapshot.Count(j => j.Status == QueuedJobStatus.Failed);

        if (queueSummaryText != null)
        {
            queueSummaryText.Text = $"执行中 {running} · 排队中 {queued} · 已完成 {done} · 失败 {failed}   （最大并行数：{queueManager.MaxConcurrency}，可在设置调整）";
        }

        if (snapshot.Count == 0)
        {
            StackPanel empty = new StackPanel
            {
                Spacing = 8.0,
                Padding = new Thickness(24.0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            empty.Children.Add(new FontIcon { Glyph = "\ue8fd", FontSize = 36.0, Opacity = 0.45 });
            empty.Children.Add(Text("队列为空", 16.0, semibold: true));
            TextBlock hint = Text("在任意工具页面点击“立即处理”或“加入队列”，任务将在此实时显示进度、速度与压缩比。", 13.0);
            hint.Opacity = 0.7;
            empty.Children.Add(hint);
            queuePageListPanel.Children.Add(Card(empty));
            return;
        }

        foreach (QueuedJob job in snapshot)
        {
            StackPanel cardBody = new StackPanel { Spacing = 10.0 };

            Grid topRow = new Grid { ColumnSpacing = 10.0 };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel nameStack = new StackPanel { Spacing = 2.0 };
            nameStack.Children.Add(Text(job.DisplayName, 14.5, semibold: true));
            TextBlock pathText = Text($"输出：{job.Request.Output}", 11.5);
            pathText.Opacity = 0.7;
            nameStack.Children.Add(pathText);
            topRow.Children.Add(nameStack);

            TextBlock statusBadge = Text(StatusText(job.Status), 12.0, semibold: true);
            statusBadge.Foreground = new SolidColorBrush(StatusColor(job.Status));
            Border badgePill = new Border
            {
                Padding = new Thickness(10.0, 3.0, 10.0, 3.0),
                CornerRadius = new CornerRadius(12.0),
                BorderThickness = new Thickness(1.0),
                BorderBrush = new SolidColorBrush(StatusColor(job.Status)),
                VerticalAlignment = VerticalAlignment.Top,
                Child = statusBadge
            };
            Grid.SetColumn(badgePill, 1);
            topRow.Children.Add(badgePill);
            cardBody.Children.Add(topRow);

            ProgressBar bar = new ProgressBar
            {
                Minimum = 0.0,
                Maximum = 100.0,
                Value = job.Status == QueuedJobStatus.Completed ? 100.0 : job.Progress.Percent
            };
            if (job.Status == QueuedJobStatus.Failed) bar.ShowError = true;
            cardBody.Children.Add(bar);

            string detailStr = job.Status == QueuedJobStatus.Completed && job.Result != null
                ? $"{job.Result.Detail}{(string.IsNullOrEmpty(job.Result.FormatSizeSummary()) ? "" : "  ·  " + job.Result.FormatSizeSummary())}"
                : $"{job.Progress.Title} · {job.Progress.Percent}% · {job.Progress.Detail}";
            TextBlock detailText = Text(detailStr, 12.0);
            detailText.Opacity = 0.8;
            cardBody.Children.Add(detailText);

            queueCardRefs[job.Id] = (bar, detailText, statusBadge);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0 };
            string jobId = job.Id;
            if (job.Status is QueuedJobStatus.Running or QueuedJobStatus.Queued)
            {
                actions.Children.Add(Action("取消任务", () => queueManager.CancelJob(jobId)));
            }
            else
            {
                if (job.Status == QueuedJobStatus.Completed && !string.IsNullOrWhiteSpace(job.Result?.Output))
                {
                    string outPath = job.Result.Output;
                    IReadOnlyList<string> allOuts = job.Result.Outputs != null && job.Result.Outputs.Count > 0
                        ? job.Result.Outputs
                        : new[] { outPath };
                    bool isImg = IsImagePath(outPath);
                    actions.Children.Add(Action("打开文件位置", () => OpenInExplorer(outPath)));
                    actions.Children.Add(Action(isImg ? "查看图片" : "播放成片", () => OpenWithDefaultApp(outPath)));

                    if (!isImg)
                    {
                        Button sendBtn = new Button
                        {
                            Content = "发送到其他工具 ▾",
                            Flyout = BuildSendToToolFlyout(allOuts)
                        };
                        actions.Children.Add(sendBtn);
                    }
                }
                if (job.Status is QueuedJobStatus.Failed or QueuedJobStatus.Cancelled)
                {
                    actions.Children.Add(Action("重新执行", () => queueManager.RetryJob(jobId)));
                }
                actions.Children.Add(Action("移除记录", () => queueManager.RemoveJob(jobId)));
            }
            cardBody.Children.Add(actions);

            queuePageListPanel.Children.Add(Card(cardBody));
        }
    }

    private void RenderPreferences()
    {
        StopVideoPreview();
        CancelWaveformLoad();
        DetachReusableControls();
        commandButtonsRow.Visibility = Visibility.Collapsed;
        queueCardRefs.Clear();
        queuePageListPanel = null;
        queueSummaryText = null;
        page.Children.Clear();
        page.Children.Add(Text("设置与硬件加速", 26.0, semibold: true));

        // 1. Hardware Acceleration & Performance Card
        StackPanel perf = new StackPanel { Spacing = 14.0 };
        perf.Children.Add(Text("编码加速与并发性能", 17.0, semibold: true));

        settingsHardwareStatusText = Text("正在检查可用硬件编码器…", 13.0);
        perf.Children.Add(settingsHardwareStatusText);

        Grid perfRow = Columns(2, perf);
        settingsEncoderCombo = new ComboBox { Header = "首选视频编码器", HorizontalAlignment = HorizontalAlignment.Stretch };
        perfRow.Children.Add(settingsEncoderCombo);

        ComboBox qualityCombo = new ComboBox { Header = "默认画质预设", HorizontalAlignment = HorizontalAlignment.Stretch };
        (string Val, string Label)[] qualities =
        {
            ("high", "高画质（CRF 18 / 精细画质）"),
            ("balanced", "均衡推荐（CRF 21 / 速度与画质兼顾）"),
            ("compact", "极致压缩（CRF 26 / 体积最小）")
        };
        foreach (var q in qualities) qualityCombo.Items.Add(q.Label);
        qualityCombo.SelectedIndex = Math.Max(0, Array.FindIndex(qualities, q => q.Val == appSettings.DefaultQualityPreset));
        qualityCombo.SelectionChanged += (_, _) =>
        {
            if (qualityCombo.SelectedIndex >= 0)
            {
                appSettings.DefaultQualityPreset = qualities[qualityCombo.SelectedIndex].Val;
                AppSettingsStore.Save(appSettings);
            }
        };
        perfRow.Children.Add(qualityCombo);
        ArrangeResponsiveColumns(perfRow, 2);

        Grid concRow = Columns(2, perf);
        ComboBox concCombo = new ComboBox { Header = "任务队列最大并行数", HorizontalAlignment = HorizontalAlignment.Stretch };
        concCombo.Items.Add("1 个任务顺序执行（推荐，资源占用稳定）");
        concCombo.Items.Add("2 个任务同时并行（多核 / GPU 吞吐翻倍）");
        concCombo.SelectedIndex = Math.Clamp(appSettings.MaxConcurrentJobs - 1, 0, 1);
        concCombo.SelectionChanged += (_, _) =>
        {
            appSettings.MaxConcurrentJobs = concCombo.SelectedIndex + 1;
            queueManager.MaxConcurrency = appSettings.MaxConcurrentJobs;
            AppSettingsStore.Save(appSettings);
        };
        concRow.Children.Add(concCombo);

        Button rescanBtn = Action("重新探测 GPU 硬件编码器", () =>
        {
            if (settingsHardwareStatusText != null) settingsHardwareStatusText.Text = "正在对本机 GPU 执行真实编码探测…";
            _ = ProbeHardwareEncodersAsync(forceRefresh: true);
        });
        rescanBtn.VerticalAlignment = VerticalAlignment.Bottom;
        concRow.Children.Add(rescanBtn);
        ArrangeResponsiveColumns(concRow, 2);

        page.Children.Add(Card(perf));
        RefreshSettingsHardwareUi();

        // 2. Workflow & Output Preferences Card
        StackPanel workflow = new StackPanel { Spacing = 12.0 };
        workflow.Children.Add(Text("效率与输出偏好", 17.0, semibold: true));

        ToggleSwitch keepMediaSwitch = new ToggleSwitch
        {
            Header = "切换工具时保留当前已导入的素材",
            IsOn = appSettings.KeepMediaOnToolSwitch,
            OnContent = "已开启（免重复选文件）",
            OffContent = "已关闭（切换即清空）"
        };
        keepMediaSwitch.Toggled += (_, _) =>
        {
            appSettings.KeepMediaOnToolSwitch = keepMediaSwitch.IsOn;
            AppSettingsStore.Save(appSettings);
        };
        workflow.Children.Add(keepMediaSwitch);

        ToggleSwitch autoOpenSwitch = new ToggleSwitch
        {
            Header = "任务完成后自动打开输出文件所在文件夹",
            IsOn = appSettings.AutoOpenFolderOnComplete,
            OnContent = "开启",
            OffContent = "关闭"
        };
        autoOpenSwitch.Toggled += (_, _) =>
        {
            appSettings.AutoOpenFolderOnComplete = autoOpenSwitch.IsOn;
            AppSettingsStore.Save(appSettings);
        };
        workflow.Children.Add(autoOpenSwitch);

        bool updatingCustomDirSwitch = false;
        ToggleSwitch customDirSwitch = new ToggleSwitch
        {
            Header = "统一导出到指定默认文件夹（关闭则保存到各源文件同级目录）",
            IsOn = appSettings.UseCustomOutputDirectory && !string.IsNullOrWhiteSpace(appSettings.CustomOutputDirectory)
        };
        string dirDisplay = string.IsNullOrWhiteSpace(appSettings.CustomOutputDirectory)
            ? "未选择自定义目录"
            : (Directory.Exists(appSettings.CustomOutputDirectory)
                ? appSettings.CustomOutputDirectory
                : $"{appSettings.CustomOutputDirectory}（目录当前不存在，导出时将尝试创建或回退）");
        TextBlock customDirLabel = Text(dirDisplay, 12.5);
        customDirLabel.Opacity = 0.8;
        customDirSwitch.Toggled += (_, _) =>
        {
            if (updatingCustomDirSwitch) return;
            if (customDirSwitch.IsOn && string.IsNullOrWhiteSpace(appSettings.CustomOutputDirectory))
            {
                updatingCustomDirSwitch = true;
                customDirSwitch.IsOn = false;
                updatingCustomDirSwitch = false;
                ShowNotice("尚未选择文件夹", "请先点击下方“选择默认导出文件夹…”指定目录。", InfoBarSeverity.Warning);
                return;
            }
            appSettings.UseCustomOutputDirectory = customDirSwitch.IsOn;
            AppSettingsStore.Save(appSettings);
        };
        workflow.Children.Add(customDirSwitch);

        StackPanel dirRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10.0 };
        dirRow.Children.Add(Action("选择默认导出文件夹…", async () =>
        {
            try
            {
                FolderPicker picker = new FolderPicker(AppWindow.Id);
                PickFolderResult? folder = await picker.PickSingleFolderAsync();
                if (folder != null && !string.IsNullOrWhiteSpace(folder.Path))
                {
                    appSettings.CustomOutputDirectory = folder.Path;
                    appSettings.UseCustomOutputDirectory = true;
                    updatingCustomDirSwitch = true;
                    customDirSwitch.IsOn = true;
                    updatingCustomDirSwitch = false;
                    customDirLabel.Text = folder.Path;
                    AppSettingsStore.Save(appSettings);
                }
            }
            catch (Exception ex)
            {
                Error(string.IsNullOrWhiteSpace(ex.Message) ? $"打开文件夹选择器失败 (0x{ex.HResult:X8})" : ex.Message);
            }
        }));
        dirRow.Children.Add(customDirLabel);
        workflow.Children.Add(dirRow);
        page.Children.Add(Card(workflow));

        // 3. Appearance & Toolchain Card
        StackPanel appearance = new StackPanel { Spacing = 12.0 };
        appearance.Children.Add(Text("外观与工具链", 17.0, semibold: true));

        ComboBox theme = new ComboBox { Header = "应用主题（自动保存）", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (string label in new[] { "跟随 Windows 系统", "浅色主题", "深色主题" }) theme.Items.Add(label);
        theme.SelectedIndex = appSettings.ThemeIndex;
        theme.SelectionChanged += (_, _) =>
        {
            appSettings.ThemeIndex = Math.Clamp(theme.SelectedIndex, 0, 2);
            root.RequestedTheme = (ElementTheme)appSettings.ThemeIndex;
            AppSettingsStore.Save(appSettings);
        };
        appearance.Children.Add(theme);

        Grid ffmpegRow = new Grid { ColumnSpacing = 8.0 };
        ffmpegRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        ffmpegRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBox ffmpegBox = new TextBox
        {
            Header = "自定义 FFmpeg 路径（留空则自动查找 tools\\ffmpeg.exe 或系统 PATH）",
            Text = appSettings.CustomFfmpegPath,
            PlaceholderText = @"例如 C:\Tools\ffmpeg\bin\ffmpeg.exe"
        };
        Button saveFfmpeg = Action("保存并生效", () =>
        {
            string cleaned = ffmpegBox.Text.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                string candidate = Directory.Exists(cleaned) ? Path.Combine(cleaned, "ffmpeg.exe") : cleaned;
                if (!File.Exists(candidate))
                {
                    ShowNotice("FFmpeg 路径无效", $"找不到指定文件：{candidate}", InfoBarSeverity.Error);
                    return;
                }
                cleaned = Path.GetFullPath(candidate);
            }
            appSettings.CustomFfmpegPath = cleaned;
            AppSettingsStore.Save(appSettings);
            RenderPreferences();
            if (settingsHardwareStatusText != null) settingsHardwareStatusText.Text = "正在重新探测硬件编码器…";
            _ = ProbeHardwareEncodersAsync(forceRefresh: true);
            ShowNotice("FFmpeg 路径已保存", string.IsNullOrWhiteSpace(cleaned) ? "已恢复自动查找默认 FFmpeg。" : $"已切换为：{cleaned}", InfoBarSeverity.Success);
        });
        saveFfmpeg.VerticalAlignment = VerticalAlignment.Bottom;
        ffmpegRow.Children.Add(ffmpegBox);
        Grid.SetColumn(saveFfmpeg, 1);
        ffmpegRow.Children.Add(saveFfmpeg);
        appearance.Children.Add(ffmpegRow);

        appearance.Children.Add(Text("当前本地工具链状态：" + ToolLocator.DescribeToolchain(), 13.0));
        appearance.Children.Add(Text($"配置文件位置：{AppSettingsStore.SettingsPath}", 12.0));
        appearance.Children.Add(Text("Stillward VideoWorkbench 2.0 · WinUI 3 + .NET 8 · 所有音视频均在本地处理，零云端上传。", 12.0));
        page.Children.Add(Card(appearance));

        ResetPageScrollPosition();
    }

    private void RefreshSettingsHardwareUi()
    {
        if (settingsHardwareStatusText == null || settingsEncoderCombo == null) return;

        List<VideoEncoderCapability> hw = availableEncoders.Where(e => e.IsHardware).ToList();
        settingsHardwareStatusText.Text = hw.Count > 0
            ? $"已实测通过的 GPU 硬件编码器：{string.Join("、", hw.Select(e => e.DisplayName))}"
            : "当前设备未检测到可用的 GPU 硬件编码器，将使用高效 CPU 软件编码（libx264 / libx265）。";

        List<(string Id, string Label)> options = new List<(string, string)>
        {
            ("auto", "自动选择最优编码器（优先实测可用的 GPU 硬件加速）"),
            ("cpu", "强制使用 CPU 软件编码（最佳画质一致性）")
        };
        foreach (VideoEncoderCapability cap in hw)
        {
            options.Add((cap.Id, cap.DisplayName));
        }

        settingsEncoderCombo.SelectionChanged -= OnSettingsEncoderComboChanged;
        settingsEncoderCombo.Items.Clear();
        foreach (var opt in options)
        {
            settingsEncoderCombo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Id });
        }
        int idx = options.FindIndex(o => string.Equals(o.Id, appSettings.PreferredEncoderId, StringComparison.OrdinalIgnoreCase));
        settingsEncoderCombo.SelectedIndex = Math.Max(0, idx);
        settingsEncoderCombo.SelectionChanged += OnSettingsEncoderComboChanged;
    }

    private void OnSettingsEncoderComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (settingsEncoderCombo?.SelectedItem is ComboBoxItem { Tag: string id })
        {
            appSettings.PreferredEncoderId = id;
            AppSettingsStore.Save(appSettings);
        }
    }

    private static string StatusText(QueuedJobStatus status) => status switch
    {
        QueuedJobStatus.Queued => "排队中",
        QueuedJobStatus.Running => "处理中",
        QueuedJobStatus.Completed => "已完成",
        QueuedJobStatus.Failed => "失败",
        QueuedJobStatus.Cancelled => "已取消",
        _ => ""
    };

    private static Color StatusColor(QueuedJobStatus status) => status switch
    {
        QueuedJobStatus.Running => Color.FromArgb(255, 56, 189, 248),
        QueuedJobStatus.Completed => Color.FromArgb(255, 74, 222, 128),
        QueuedJobStatus.Failed => Color.FromArgb(255, 248, 113, 113),
        QueuedJobStatus.Cancelled => Color.FromArgb(255, 250, 204, 21),
        _ => Color.FromArgb(255, 148, 163, 184)
    };

    private void OpenInExplorer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            Error("无法打开文件位置：路径为空。");
            return;
        }
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            if (Directory.Exists(fullPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false,
                    Arguments = $"\"{fullPath}\""
                });
                return;
            }

            if (File.Exists(fullPath))
            {
                IntPtr pidl = ILCreateFromPathW(fullPath);
                if (pidl != IntPtr.Zero)
                {
                    try
                    {
                        int hr = SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0);
                        if (hr == 0) return;
                    }
                    finally
                    {
                        ILFree(pidl);
                    }
                }

                // Fallback: quote ONLY the path, never the /select, prefix
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false,
                    Arguments = $"/select,\"{fullPath}\""
                });
                return;
            }

            string? parentDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parentDir) && Directory.Exists(parentDir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false,
                    Arguments = $"\"{parentDir}\""
                });
                ShowNotice("文件已移动或删除", $"找不到目标文件，已为您打开所在目录：{parentDir}", InfoBarSeverity.Warning);
                return;
            }

            Error($"找不到目标文件或目录：{fullPath}");
        }
        catch (Exception ex)
        {
            Error("无法打开资源管理器：" + (string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message));
        }
    }

    private void OpenWithDefaultApp(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            Error("无法打开文件：路径为空。");
            return;
        }
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
            {
                Error($"文件不存在或已被移动：{fullPath}");
                return;
            }
            Process.Start(new ProcessStartInfo(fullPath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Error("无法使用默认程序打开：" + (string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message));
        }
    }
}
