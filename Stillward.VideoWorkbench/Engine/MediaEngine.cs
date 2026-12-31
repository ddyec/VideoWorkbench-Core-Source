using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Stillward.VideoWorkbench;

public sealed class MediaEngine
{
    private Process? activeProcess;
    private CancellationTokenSource? activeCancellation;

    public bool IsRunning => activeCancellation != null;

    public event Action<JobProgress>? Progress;
    public event Action<JobResult>? Completed;

    public string DescribeFfmpeg() => ToolLocator.DescribeToolchain();

    public void Cancel()
    {
        try { activeCancellation?.Cancel(); } catch { }
        try
        {
            Process? p = activeProcess;
            if (p != null && !p.HasExited)
            {
                p.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    public async Task<JobResult> ExecuteAsync(
        JobRequest request,
        IProgress<JobProgress>? progressSink = null,
        CancellationToken externalToken = default)
    {
        Stopwatch sw = Stopwatch.StartNew();
        List<string> temps = new List<string>();
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        activeCancellation = linkedCts;
        CancellationToken token = linkedCts.Token;

        void Emit(JobProgress p)
        {
            progressSink?.Report(p);
            Progress?.Invoke(p);
        }

        long inputBytes = 0;

        try
        {
            Validate(request);
            inputBytes = request.Inputs
                .Where(File.Exists)
                .Sum(p =>
                {
                    try { return new FileInfo(p).Length; } catch { return 0L; }
                });
            Emit(new JobProgress(2, "准备本地引擎", "正在检测媒体元数据与可用编码器", "prepare"));

            // Probe all input files in parallel for accurate progress, silent-track handling, and bitrate math.
            Task<MediaInfo?>[] probeTasks = request.Inputs
                .Select(async p =>
                {
                    try { return await MediaProbeService.ProbeAsync(p, token).ConfigureAwait(false); }
                    catch (Exception) when (!token.IsCancellationRequested) { return null; }
                })
                .ToArray();
            MediaInfo?[] probedInputs = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            // Handle multi-segment individual export
            if (request.Operation == "trim" &&
                string.Equals(FfmpegCommandBuilder.GetString(request.Options, "trimMode", ""), "multi_split", StringComparison.OrdinalIgnoreCase))
            {
                JobResult splitRes = await RunMultiSplitAsync(request, probedInputs, temps, Emit, sw, inputBytes, token).ConfigureAwait(false);
                Completed?.Invoke(splitRes);
                return splitRes;
            }

            // Handle AI RNNoise denoise when requested & installed
            if (request.Operation == "denoise")
            {
                string denoiseEngine = FfmpegCommandBuilder.GetString(request.Options, "denoiseEngine", "auto").ToLowerInvariant();
                bool rnnoiseReady = ToolLocator.IsRnnoiseAvailable(out _);
                string outExt = Path.GetExtension(request.Output).ToLowerInvariant();
                bool rnnoiseExtSupported = outExt is ".mp4" or ".m4a" or ".wav" or ".mp3";
                if (denoiseEngine == "rnnoise" && !rnnoiseReady)
                {
                    throw new FileNotFoundException("未检测到本地 RNNoise 组件（tools\\rnnoise）。请改用“FFmpeg 频谱降噪”或安装 RNNoise 运行时。");
                }
                if (rnnoiseReady && (denoiseEngine == "rnnoise" || (denoiseEngine == "auto" && rnnoiseExtSupported)))
                {
                    await RunRnnoiseAsync(request, temps, Emit, token).ConfigureAwait(false);
                    long outBytes = File.Exists(request.Output) ? new FileInfo(request.Output).Length : 0;
                    JobResult aiResult = new JobResult(
                        true,
                        "AI 降噪完成",
                        $"RNNoise 已完成本地处理 · 耗时 {sw.Elapsed.TotalSeconds:0.1} 秒",
                        request.Output,
                        new[] { request.Output },
                        sw.Elapsed.TotalSeconds,
                        inputBytes,
                        outBytes);
                    Emit(new JobProgress(100, "AI 降噪完成", "输出文件已写入磁盘", "done"));
                    Completed?.Invoke(aiResult);
                    return aiResult;
                }
            }

            // Standard FFmpeg pipeline (with optional GPU acceleration + automatic CPU fallback)
            IReadOnlyList<VideoEncoderCapability> availableEncoders = await HardwareEncoderDetector.GetAvailableEncodersAsync().ConfigureAwait(false);
            string codecFamily = FfmpegCommandBuilder.ResolveCodecFamily(request);
            string requestedEncoder = FfmpegCommandBuilder.GetString(
                request.Options,
                "encoder",
                AppSettingsStore.Current.PreferredEncoderId);

            VideoEncoderCapability encoder = HardwareEncoderDetector.ResolveEncoder(codecFamily, requestedEncoder, availableEncoders);
            JobResult finalResult = await RunFfmpegPlanWithFallbackAsync(
                request,
                probedInputs,
                encoder,
                temps,
                Emit,
                sw,
                inputBytes,
                token).ConfigureAwait(false);

            Completed?.Invoke(finalResult);
            return finalResult;
        }
        catch (OperationCanceledException)
        {
            JobResult cancelled = new JobResult(
                false,
                "任务已取消",
                "处理已安全终止，未损坏目标文件。",
                request.Output,
                null,
                sw.Elapsed.TotalSeconds,
                inputBytes,
                0);
            Completed?.Invoke(cancelled);
            return cancelled;
        }
        catch (Exception ex)
        {
            JobResult failed = new JobResult(
                false,
                "处理失败",
                ex.Message,
                request.Output,
                null,
                sw.Elapsed.TotalSeconds,
                inputBytes,
                0);
            Completed?.Invoke(failed);
            return failed;
        }
        finally
        {
            activeProcess?.Dispose();
            activeProcess = null;
            activeCancellation = null;
            CleanupTempFiles(temps);
        }
    }

    public Task RunAsync(JobRequest request) => ExecuteAsync(request);

    private async Task<JobResult> RunFfmpegPlanWithFallbackAsync(
        JobRequest request,
        MediaInfo?[] probedInputs,
        VideoEncoderCapability encoder,
        List<string> temps,
        Action<JobProgress> emit,
        Stopwatch sw,
        long inputBytes,
        CancellationToken token)
    {
        string outputFull = Path.GetFullPath(request.Output);
        string outputDir = Path.GetDirectoryName(outputFull) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(outputDir);
        string ext = Path.GetExtension(outputFull);
        string tempOutput = Path.Combine(outputDir, $"stillward-tmp-{Guid.NewGuid():N}{ext}");
        temps.Add(tempOutput);

        bool isIntervalSnapshot = request.Operation == "snapshot" &&
            string.Equals(FfmpegCommandBuilder.GetString(request.Options, "snapshotMode", "single"), "interval", StringComparison.OrdinalIgnoreCase);

        string? intervalTempDir = null;
        string planOutput = tempOutput;
        if (isIntervalSnapshot)
        {
            intervalTempDir = Path.Combine(outputDir, $"stillward-frames-{Guid.NewGuid():N}");
            Directory.CreateDirectory(intervalTempDir);
            string effExt = string.IsNullOrEmpty(ext) ? ".jpg" : ext;
            planOutput = Path.Combine(intervalTempDir, Path.GetFileNameWithoutExtension(outputFull) + effExt);
        }

        BuiltFfmpegPlan plan = FfmpegCommandBuilder.Build(request, planOutput, probedInputs, encoder, temps);
        string effectiveOutput = plan.WritesSingleOutputFile ? tempOutput : planOutput;

        emit(new JobProgress(5, OperationTitle(request.Operation), $"编码引擎：{plan.EncoderLabel}", "process"));

        try
        {
            try
            {
                await RunFfmpegProcessAsync(plan, request.Operation, emit, token).ConfigureAwait(false);
            }
            catch (Exception) when (plan.UsedHardwareEncoder && !token.IsCancellationRequested)
            {
                // Automatic fallback to CPU encoder if hardware encoder fails on exotic color spaces or driver limits.
                TryDeleteFile(tempOutput);
                VideoEncoderCapability cpuFallback = encoder.Family == "hevc"
                    ? HardwareEncoderDetector.CpuHevc
                    : HardwareEncoderDetector.CpuH264;
                emit(new JobProgress(8, OperationTitle(request.Operation), "硬件加速不兼容当前素材，已自动回退 CPU 编码", "process"));
                plan = FfmpegCommandBuilder.Build(request, effectiveOutput, probedInputs, cpuFallback, temps);
                await RunFfmpegProcessAsync(plan, request.Operation, emit, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();

            List<string> outputs = new List<string>();
            long outBytes = 0;

            if (plan.WritesSingleOutputFile)
            {
                if (!File.Exists(tempOutput) || new FileInfo(tempOutput).Length == 0)
                {
                    throw new InvalidOperationException("未生成有效的输出文件。");
                }
                File.Move(tempOutput, outputFull, overwrite: true);
                outputs.Add(outputFull);
                outBytes = new FileInfo(outputFull).Length;
            }
            else if (intervalTempDir != null)
            {
                string[] generated = Directory.GetFiles(intervalTempDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
                if (generated.Length == 0)
                {
                    throw new InvalidOperationException("未提取到任何视频帧图像。");
                }
                foreach (string srcFrame in generated)
                {
                    string dstFrame = Path.Combine(outputDir, Path.GetFileName(srcFrame));
                    File.Move(srcFrame, dstFrame, overwrite: true);
                    outputs.Add(dstFrame);
                    outBytes += new FileInfo(dstFrame).Length;
                }
            }
            else
            {
                string stem = Path.GetFileNameWithoutExtension(outputFull);
                string effExt = string.IsNullOrEmpty(ext) ? ".jpg" : ext;
                outputs.AddRange(Directory.GetFiles(outputDir, $"{stem}_*{effExt}").OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
                outBytes = outputs.Sum(f => new FileInfo(f).Length);
                if (outputs.Count == 0)
                {
                    throw new InvalidOperationException("未提取到任何视频帧图像。");
                }
            }

            emit(new JobProgress(100, "处理完成", $"已完成 · 耗时 {sw.Elapsed.TotalSeconds:0.1} 秒", "done"));
            string detail = plan.WritesSingleOutputFile
                ? $"引擎：{plan.EncoderLabel} · 耗时 {sw.Elapsed.TotalSeconds:0.1} 秒"
                : $"共导出 {outputs.Count} 张图片 · 耗时 {sw.Elapsed.TotalSeconds:0.1} 秒";

            return new JobResult(
                true,
                "处理完成",
                detail,
                outputs[0],
                outputs,
                sw.Elapsed.TotalSeconds,
                inputBytes,
                outBytes);
        }
        finally
        {
            if (intervalTempDir != null)
            {
                try { if (Directory.Exists(intervalTempDir)) Directory.Delete(intervalTempDir, recursive: true); } catch { }
            }
        }
    }

    private async Task<JobResult> RunMultiSplitAsync(
        JobRequest request,
        MediaInfo?[] probedInputs,
        List<string> temps,
        Action<JobProgress> emit,
        Stopwatch sw,
        long inputBytes,
        CancellationToken token)
    {
        List<TrimSegmentItem> segments = FfmpegCommandBuilder.ReadSegments(request.Options);
        if (segments.Count == 0)
        {
            throw new ArgumentException("请至少添加一个截取片段。");
        }
        for (int i = 0; i < segments.Count; i++)
        {
            if (!double.IsFinite(segments[i].StartSeconds) || !double.IsFinite(segments[i].EndSeconds) ||
                segments[i].StartSeconds < 0.0 || segments[i].EndSeconds <= segments[i].StartSeconds)
            {
                throw new ArgumentException($"第 {i + 1} 个片段的时间区间无效（结束时间必须大于开始时间且不能为负）。");
            }
        }

        IReadOnlyList<VideoEncoderCapability> availableEncoders = await HardwareEncoderDetector.GetAvailableEncodersAsync().ConfigureAwait(false);
        string requestedEncoder = FfmpegCommandBuilder.GetString(request.Options, "encoder", AppSettingsStore.Current.PreferredEncoderId);
        VideoEncoderCapability encoder = HardwareEncoderDetector.ResolveEncoder("h264", requestedEncoder, availableEncoders);
        bool copyMode = FfmpegCommandBuilder.GetBool(request.Options, "splitCopyMode", false);
        string quality = FfmpegCommandBuilder.GetString(request.Options, "quality", AppSettingsStore.Current.DefaultQualityPreset);

        string inputFull = Path.GetFullPath(request.Inputs[0]);
        string baseOut = Path.GetFullPath(request.Output);
        string dir = Path.GetDirectoryName(baseOut) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(dir);
        string stem = Path.GetFileNameWithoutExtension(baseOut);
        string ext = Path.GetExtension(baseOut);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";

        List<string> produced = new List<string>();
        long totalOutBytes = 0;

        for (int i = 0; i < segments.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            TrimSegmentItem seg = segments[i];
            string safeLabel = string.IsNullOrWhiteSpace(seg.Label) ? $"part{i + 1:00}" : OutputPathHelper.SanitizeFileName(seg.Label);
            string segOut = Path.Combine(dir, $"{stem}-{i + 1:00}-{safeLabel}{ext}");
            if (string.Equals(Path.GetFullPath(segOut), inputFull, StringComparison.OrdinalIgnoreCase))
            {
                segOut = Path.Combine(dir, $"{stem}-{i + 1:00}-{safeLabel}-clip{ext}");
            }
            string tmpOut = Path.Combine(dir, $"stillward-seg-{Guid.NewGuid():N}{ext}");
            temps.Add(tmpOut);

            Dictionary<string, object> segOpts = new Dictionary<string, object>
            {
                ["trimMode"] = copyMode ? "copy" : "accurate",
                ["start"] = seg.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                ["end"] = seg.EndSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                ["quality"] = quality
            };
            JobRequest segReq = new JobRequest("trim", request.Inputs, null, segOut, JsonSerializer.SerializeToElement(segOpts));
            BuiltFfmpegPlan plan = FfmpegCommandBuilder.Build(segReq, tmpOut, probedInputs, encoder, temps);

            int segIndex = i;
            Action<JobProgress> segEmit = p =>
            {
                int overall = Math.Clamp((int)Math.Round(((segIndex + p.Percent / 100.0) / segments.Count) * 100.0), 1, 99);
                emit(new JobProgress(
                    overall,
                    $"多段导出 ({segIndex + 1}/{segments.Count})",
                    p.Detail,
                    "process",
                    p.SpeedRatio,
                    p.Fps,
                    p.EtaSeconds));
            };

            try
            {
                await RunFfmpegProcessAsync(plan, "trim", segEmit, token).ConfigureAwait(false);
            }
            catch (Exception) when (plan.UsedHardwareEncoder && !token.IsCancellationRequested)
            {
                TryDeleteFile(tmpOut);
                encoder = HardwareEncoderDetector.CpuH264;
                emit(new JobProgress(Math.Max(1, segIndex * 100 / segments.Count), $"多段导出 ({segIndex + 1}/{segments.Count})", "硬件加速不兼容当前素材，已自动回退 CPU 编码", "process"));
                plan = FfmpegCommandBuilder.Build(segReq, tmpOut, probedInputs, encoder, temps);
                await RunFfmpegProcessAsync(plan, "trim", segEmit, token).ConfigureAwait(false);
            }

            if (!File.Exists(tmpOut) || new FileInfo(tmpOut).Length == 0)
            {
                throw new InvalidOperationException($"第 {i + 1} 个片段未生成有效输出文件。");
            }
            File.Move(tmpOut, segOut, overwrite: true);
            produced.Add(segOut);
            totalOutBytes += new FileInfo(segOut).Length;
        }

        emit(new JobProgress(100, "多段导出完成", $"共导出 {produced.Count} 个片段", "done"));
        return new JobResult(
            true,
            "多段导出完成",
            $"成功拆分并导出 {produced.Count} 个片段 · 耗时 {sw.Elapsed.TotalSeconds:0.1} 秒",
            produced[0],
            produced,
            sw.Elapsed.TotalSeconds,
            inputBytes,
            totalOutBytes);
    }

    private async Task RunFfmpegProcessAsync(
        BuiltFfmpegPlan plan,
        string operation,
        Action<JobProgress> emit,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string ffmpeg = ToolLocator.FindFfmpeg();

        ProcessStartInfo psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-y");
        foreach (string arg in plan.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }
        psi.ArgumentList.Add("-progress");
        psi.ArgumentList.Add("pipe:1");
        psi.ArgumentList.Add("-nostats");

        using Process child = new Process { StartInfo = psi };
        Queue<string> errorLog = new Queue<string>();
        activeProcess = child;

        try
        {
            if (!child.Start())
            {
                throw new InvalidOperationException("无法启动本地 FFmpeg 进程。");
            }

            using CancellationTokenRegistration reg = token.Register(() =>
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            });

            Task progressTask = ReadStructuredProgressAsync(
                child.StandardOutput,
                operation,
                plan.ExpectedDurationSeconds,
                plan.EncoderLabel,
                emit,
                token);
            Task logTask = ReadErrorLogAsync(child.StandardError, errorLog, token);
            Task waitTask = child.WaitForExitAsync(token);

            await Task.WhenAll(progressTask, logTask, waitTask).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            if (child.ExitCode != 0)
            {
                string tail = string.Join(Environment.NewLine, errorLog.TakeLast(12));
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(tail) ? $"FFmpeg 退出代码 {child.ExitCode}" : tail);
            }
        }
        finally
        {
            try
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch
            {
            }
            activeProcess = null;
        }
    }

    private static async Task ReadStructuredProgressAsync(
        StreamReader reader,
        string operation,
        double expectedDurationSeconds,
        string encoderLabel,
        Action<JobProgress> emit,
        CancellationToken token)
    {
        double? outTimeSec = null;
        double? speed = null;
        double? fps = null;
        long? totalSize = null;
        int fallbackPulse = 10;

        while (true)
        {
            string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line == null) break;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            string val = line[(eq + 1)..].Trim();

            switch (key)
            {
                case "out_time_us":
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us >= 0)
                    {
                        outTimeSec = us / 1_000_000.0;
                    }
                    break;
                case "out_time_ms":
                    // FFmpeg historically outputs microseconds in out_time_ms; only use if out_time_us wasn't set.
                    if (!outTimeSec.HasValue && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms) && ms >= 0)
                    {
                        outTimeSec = ms / 1_000_000.0;
                    }
                    break;
                case "fps":
                    if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedFps) && double.IsFinite(parsedFps) && parsedFps > 0)
                    {
                        fps = parsedFps;
                    }
                    break;
                case "speed":
                    string cleanedSpeed = val.TrimEnd('x', 'X');
                    if (double.TryParse(cleanedSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedSpeed) && double.IsFinite(parsedSpeed) && parsedSpeed > 0.001)
                    {
                        speed = parsedSpeed;
                    }
                    break;
                case "total_size":
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sz) && sz > 0)
                    {
                        totalSize = sz;
                    }
                    break;
                case "progress":
                    bool isEnd = val.Equals("end", StringComparison.OrdinalIgnoreCase);
                    int percent;
                    double? eta = null;

                    if (isEnd)
                    {
                        percent = 99;
                        eta = 0.0;
                    }
                    else if (expectedDurationSeconds > 0.05 && outTimeSec.HasValue)
                    {
                        double rawPct = outTimeSec.Value / expectedDurationSeconds * 100.0;
                        percent = double.IsFinite(rawPct) ? (int)Math.Round(Math.Clamp(rawPct, 1.0, 98.0)) : 50;
                        if (speed.HasValue && speed.Value > 0.01)
                        {
                            eta = Math.Max(0.0, (expectedDurationSeconds - outTimeSec.Value) / speed.Value);
                        }
                    }
                    else
                    {
                        fallbackPulse = Math.Min(94, fallbackPulse + 3);
                        percent = fallbackPulse;
                    }

                    List<string> metrics = new List<string>(4);
                    if (speed.HasValue) metrics.Add($"速度 {speed.Value:0.0}x");
                    if (fps.HasValue) metrics.Add($"{fps.Value:0} fps");
                    if (eta.HasValue && !isEnd) metrics.Add($"预计剩余 {FormatEta(eta.Value)}");
                    if (totalSize.HasValue) metrics.Add($"已输出 {MediaInfo.FormatBytes(totalSize.Value)}");

                    string detail = metrics.Count > 0 ? string.Join(" · ", metrics) : encoderLabel;
                    emit(new JobProgress(percent, OperationTitle(operation), detail, "process", speed, fps, eta, totalSize));
                    outTimeSec = null;
                    break;
            }
        }
    }

    private async Task RunRnnoiseAsync(JobRequest request, List<string> temps, Action<JobProgress> emit, CancellationToken token)
    {
        string output = Path.GetFullPath(request.Output);
        string outputDir = Path.GetDirectoryName(output) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(outputDir);
        string extension = Path.GetExtension(output).ToLowerInvariant();
        if (extension is not (".mp4" or ".m4a" or ".wav" or ".mp3"))
        {
            throw new ArgumentException("AI 降噪输出支持 MP4、M4A、MP3 或 WAV。");
        }

        string preset = FfmpegCommandBuilder.GetString(request.Options, "preset", "balanced").ToLowerInvariant();
        if (preset is not ("gentle" or "balanced" or "strong"))
        {
            preset = "balanced";
        }
        bool highpass = FfmpegCommandBuilder.GetBool(request.Options, "highpass", true);
        bool loudnorm = FfmpegCommandBuilder.GetBool(request.Options, "loudnorm", true);
        bool voiceEnhance = FfmpegCommandBuilder.GetBool(request.Options, "voiceEnhance", false);

        if (!ToolLocator.IsRnnoiseAvailable(out string runtime))
        {
            throw new FileNotFoundException("本地 RNNoise 组件缺失。");
        }

        string node = Path.Combine(runtime, "node.exe");
        string script = Path.Combine(runtime, "denoise.mjs");
        string id = Guid.NewGuid().ToString("N");
        string pcm = Path.Combine(Path.GetTempPath(), $"stillward-{id}-source.pcm");
        string cleaned = Path.Combine(Path.GetTempPath(), $"stillward-{id}-clean.pcm");
        string encoded = Path.Combine(outputDir, $"stillward-tmp-{id}{extension}");
        temps.AddRange(new[] { pcm, cleaned, encoded });

        string ffmpeg = ToolLocator.FindFfmpeg();
        emit(new JobProgress(8, "拆分音轨", "正在读取 48 kHz PCM 音频", "prepare"));
        await RunSimpleChildAsync(ffmpeg, new[]
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
            "-i", request.Inputs[0], "-map", "0:a:0", "-vn",
            "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", "-f", "s16le", pcm
        }, token).ConfigureAwait(false);

        if (!File.Exists(pcm) || new FileInfo(pcm).Length == 0)
        {
            throw new InvalidOperationException("素材中没有可处理的音频。");
        }

        emit(new JobProgress(25, "AI 正在降噪", "RNNoise · 本地神经网络推理", "process"));
        await RunSimpleChildAsync(node, new[] { script, pcm, cleaned, preset, "2" }, token, line =>
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                int pct = Math.Clamp(doc.RootElement.GetProperty("percent").GetInt32(), 0, 100);
                emit(new JobProgress(25 + pct * 60 / 100, "AI 正在降噪", $"RNNoise 推理进度 · {pct}%", "process"));
            }
            catch
            {
            }
        }).ConfigureAwait(false);

        if (!File.Exists(cleaned) || new FileInfo(cleaned).Length != new FileInfo(pcm).Length)
        {
            throw new InvalidOperationException("AI 输出长度异常，未写入目标文件。");
        }

        emit(new JobProgress(88, "正在封装输出", extension == ".mp4" ? "画面无损直通，合并净化音轨" : "正在编码净化音频", "process"));
        List<string> args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
        if (extension == ".mp4")
        {
            args.AddRange(new[] { "-i", request.Inputs[0] });
        }
        args.AddRange(new[] { "-f", "s16le", "-ar", "48000", "-ac", "2", "-i", cleaned });
        if (extension == ".mp4")
        {
            args.AddRange(new[] { "-map", "0:V:0?", "-map", "1:a:0", "-map_metadata", "0", "-c:v", "copy" });
        }
        else
        {
            args.AddRange(new[] { "-map", "0:a:0", "-vn" });
        }

        List<string> postFilters = new List<string>();
        if (highpass) postFilters.Add("highpass=f=85");
        if (voiceEnhance) postFilters.Add("acompressor=threshold=-20dB:ratio=3:attack=5:release=80:makeup=2");
        if (loudnorm) postFilters.Add("loudnorm=I=-16:TP=-1.5:LRA=11");
        if (postFilters.Count > 0)
        {
            args.AddRange(new[] { "-af", string.Join(',', postFilters) });
        }

        args.AddRange(extension switch
        {
            ".wav" => new[] { "-c:a", "pcm_s16le" },
            ".mp3" => new[] { "-c:a", "libmp3lame", "-b:a", "192k" },
            _ => new[] { "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" }
        });
        args.Add(encoded);

        await RunSimpleChildAsync(ffmpeg, args, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!File.Exists(encoded) || new FileInfo(encoded).Length == 0)
        {
            throw new InvalidOperationException("AI 降噪未生成有效输出文件。");
        }
        File.Move(encoded, output, overwrite: true);
    }

    private async Task RunSimpleChildAsync(string executable, IEnumerable<string> arguments, CancellationToken token, Action<string>? onStdout = null)
    {
        token.ThrowIfCancellationRequested();
        ProcessStartInfo psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment.Remove("NODE_OPTIONS");
        psi.Environment.Remove("NODE_PATH");
        foreach (string arg in arguments) psi.ArgumentList.Add(arg);

        using Process child = new Process { StartInfo = psi };
        Queue<string> log = new Queue<string>();
        activeProcess = child;
        try
        {
            child.Start();
            using CancellationTokenRegistration reg = token.Register(() =>
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            });
            Task outTask = Task.Run(async () =>
            {
                while (true)
                {
                    string? line = await child.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
                    if (line == null) break;
                    if (!string.IsNullOrWhiteSpace(line)) onStdout?.Invoke(line);
                }
            }, token);
            Task errTask = ReadErrorLogAsync(child.StandardError, log, token);
            await Task.WhenAll(outTask, errTask, child.WaitForExitAsync(token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (child.ExitCode != 0)
            {
                throw new InvalidOperationException("本地处理失败：\n" + string.Join(Environment.NewLine, log.TakeLast(12)));
            }
        }
        finally
        {
            try
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    using CancellationTokenSource waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await child.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
            }
            activeProcess = null;
        }
    }

    private static async Task ReadErrorLogAsync(StreamReader reader, Queue<string> log, CancellationToken token)
    {
        while (true)
        {
            string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line == null) break;
            if (!string.IsNullOrWhiteSpace(line))
            {
                log.Enqueue(line.Trim());
                while (log.Count > 50) log.Dequeue();
            }
        }
    }

    private static void Validate(JobRequest r)
    {
        if (r.Inputs.Count == 0 || r.Inputs.Any(p => !File.Exists(p)))
        {
            throw new ArgumentException("请选择有效的输入文件。");
        }
        if (string.IsNullOrWhiteSpace(r.Output))
        {
            throw new ArgumentException("请选择输出文件路径。");
        }
        string outFull = Path.GetFullPath(r.Output);
        if (r.Inputs.Any(p => string.Equals(Path.GetFullPath(p), outFull, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(r.Secondary) && string.Equals(Path.GetFullPath(r.Secondary), outFull, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("输出路径不能与输入文件相同，请选择新的文件名。");
        }
        if (r.Operation == "merge" && r.Inputs.Count < 2)
        {
            throw new ArgumentException("视频合并至少需要两个视频素材。");
        }
    }

    private static string OperationTitle(string op) => op switch
    {
        "extract" => "正在导出音轨",
        "replace" => "正在处理音轨",
        "denoise" => "正在净化音频",
        "trim" => "正在剪辑视频",
        "merge" => "正在合并视频",
        "text" => "正在渲染文字与字幕",
        "erase" => "正在处理局部区域",
        "compress" => "正在压缩与转码",
        "transform" => "正在变换与调色",
        "snapshot" => "正在截取视频画面",
        _ => "正在处理"
    };

    private static string FormatEta(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return "--:--";
        TimeSpan t = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        return t.TotalHours >= 1.0
            ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    private static void CleanupTempFiles(IEnumerable<string> temps)
    {
        foreach (string file in temps) TryDeleteFile(file);
    }

    private static void TryDeleteFile(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch
        {
        }
    }
}
