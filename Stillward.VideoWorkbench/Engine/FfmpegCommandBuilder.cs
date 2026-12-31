using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Stillward.VideoWorkbench;

public sealed record BuiltFfmpegPlan(
    List<string> Arguments,
    double ExpectedDurationSeconds,
    bool UsedHardwareEncoder,
    string EncoderLabel,
    bool WritesSingleOutputFile = true);

public static class FfmpegCommandBuilder
{
    public static BuiltFfmpegPlan Build(
        JobRequest request,
        string tempOutputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability resolvedEncoder,
        List<string> tempFiles)
    {
        return request.Operation switch
        {
            "extract" => BuildExtract(request, tempOutputPath, probedInputs),
            "replace" => BuildReplaceOrMix(request, tempOutputPath, probedInputs),
            "denoise" => BuildFfmpegDenoise(request, tempOutputPath, probedInputs),
            "trim" => BuildTrim(request, tempOutputPath, probedInputs, resolvedEncoder),
            "merge" => BuildMerge(request, tempOutputPath, probedInputs, resolvedEncoder, tempFiles),
            "text" => BuildTextOverlay(request, tempOutputPath, probedInputs, resolvedEncoder, tempFiles),
            "erase" => BuildEraseRegions(request, tempOutputPath, probedInputs, resolvedEncoder),
            "compress" => BuildCompressOrConvert(request, tempOutputPath, probedInputs, resolvedEncoder),
            "transform" => BuildTransform(request, tempOutputPath, probedInputs, resolvedEncoder),
            "snapshot" => BuildSnapshot(request, tempOutputPath, probedInputs),
            _ => throw new ArgumentException($"未知的处理操作：{request.Operation}")
        };
    }

    public static string ResolveCodecFamily(JobRequest request)
    {
        if (request.Operation == "compress")
        {
            string codec = GetString(request.Options, "codec", "h264").ToLowerInvariant();
            string format = GetString(request.Options, "container", "mp4").ToLowerInvariant();
            if (format == "webm" || codec == "vp9") return "vp9";
            if (codec == "hevc" || codec == "h265") return "hevc";
            return "h264";
        }
        return "h264";
    }

    private static BuiltFfmpegPlan BuildExtract(JobRequest request, string outputPath, IReadOnlyList<MediaInfo?> probedInputs)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string format = GetString(request.Options, "format", "m4a").ToLowerInvariant();
        string bitrate = GetString(request.Options, "bitrate", "192k");
        bool normalize = GetBool(request.Options, "normalize", false);
        bool useRange = GetBool(request.Options, "useRange", false);

        List<string> args = new List<string>();
        double expectedDuration = primary?.DurationSeconds ?? 0.0;

        if (useRange)
        {
            (double start, double end) = ParseRange(request.Options);
            args.AddRange(new[] { "-ss", Fmt(start), "-to", Fmt(end) });
            expectedDuration = Math.Max(0.1, end - start);
        }

        args.AddRange(new[] { "-i", request.Inputs[0], "-map", "0:a:0", "-vn" });

        if (format == "copy" && !normalize)
        {
            args.AddRange(new[] { "-c:a", "copy", outputPath });
            return new BuiltFfmpegPlan(args, expectedDuration, false, "无损流复制");
        }

        if (normalize)
        {
            args.AddRange(new[] { "-af", "loudnorm=I=-16:TP=-1.5:LRA=11" });
        }

        string effectiveFormat = format == "copy"
            ? Path.GetExtension(outputPath).TrimStart('.').ToLowerInvariant()
            : format;

        string[] codecArgs = effectiveFormat switch
        {
            "wav" => new[] { "-c:a", "pcm_s16le" },
            "flac" => new[] { "-c:a", "flac" },
            "mp3" => new[] { "-c:a", "libmp3lame", "-b:a", bitrate },
            "opus" or "ogg" => new[] { "-c:a", "libopus", "-b:a", bitrate },
            _ => new[] { "-c:a", "aac", "-b:a", bitrate }
        };
        args.AddRange(codecArgs);
        args.Add(outputPath);
        return new BuiltFfmpegPlan(args, expectedDuration, false, effectiveFormat.ToUpperInvariant());
    }

    private static BuiltFfmpegPlan BuildReplaceOrMix(JobRequest request, string outputPath, IReadOnlyList<MediaInfo?> probedInputs)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string mode = GetString(request.Options, "mode", "replace").ToLowerInvariant();
        double expectedDuration = primary?.DurationSeconds ?? 0.0;

        if (mode == "mute")
        {
            List<string> muteArgs = new List<string>
            {
                "-i", request.Inputs[0],
                "-map", "0:v:0",
                "-an",
                "-c:v", "copy",
                "-movflags", "+faststart",
                outputPath
            };
            return new BuiltFfmpegPlan(muteArgs, expectedDuration, false, "画面直通复制（静音）");
        }

        if (string.IsNullOrWhiteSpace(request.Secondary) || !File.Exists(request.Secondary))
        {
            throw new ArgumentException("请选择要替换或混音的音轨文件。");
        }

        double origVol = Math.Clamp(GetDouble(request.Options, "originalVolume", 1.0), 0.0, 2.5);
        double secVol = Math.Clamp(GetDouble(request.Options, "secondaryVolume", 1.0), 0.0, 2.5);
        int offsetMs = Math.Clamp(GetInt(request.Options, "offsetMs", 0), -10000, 10000);
        bool loopSecondary = GetBool(request.Options, "loopSecondary", false);
        bool fadeOut = GetBool(request.Options, "fadeOut", false);
        string durationMode = GetString(request.Options, "durationMode", "shortest").ToLowerInvariant();

        bool canMix = mode == "mix" && (primary == null || primary.HasAudio);

        List<string> args = new List<string> { "-i", request.Inputs[0] };
        if (loopSecondary)
        {
            args.AddRange(new[] { "-stream_loop", "-1" });
        }
        if (offsetMs != 0 && !canMix)
        {
            args.AddRange(new[] { "-itsoffset", Fmt(offsetMs / 1000.0) });
        }
        args.AddRange(new[] { "-i", request.Secondary });

        if (!canMix)
        {
            List<string> af = new List<string>();
            if (Math.Abs(secVol - 1.0) > 0.01)
            {
                af.Add($"volume={Fmt(secVol)}");
            }
            if (fadeOut && expectedDuration > 2.5)
            {
                double fadeStart = Math.Max(0.0, expectedDuration - 2.0);
                af.Add($"afade=t=out:st={Fmt(fadeStart)}:d=2");
            }

            args.AddRange(new[] { "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy" });
            if (af.Count > 0)
            {
                args.AddRange(new[] { "-af", string.Join(',', af) });
            }
            args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
            if (offsetMs < 0)
            {
                args.AddRange(new[] { "-avoid_negative_ts", "make_zero" });
            }
            if (durationMode == "shortest" || loopSecondary)
            {
                args.Add("-shortest");
            }
            if (Path.GetExtension(outputPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(outputPath).Equals(".mov", StringComparison.OrdinalIgnoreCase))
            {
                args.AddRange(new[] { "-movflags", "+faststart" });
            }
            args.Add(outputPath);
            return new BuiltFfmpegPlan(args, expectedDuration, false, "画面直通复制");
        }

        // Mix mode: keep original voice + mix background music
        List<string> filterParts = new List<string>();
        filterParts.Add($"[0:a:0]volume={Fmt(origVol)},aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo[a0]");

        List<string> secChain = new List<string> { $"volume={Fmt(secVol)}", "aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo" };
        if (offsetMs > 0)
        {
            secChain.Add($"adelay={offsetMs}|{offsetMs}");
        }
        else if (offsetMs < 0)
        {
            secChain.Add($"atrim=start={Fmt(Math.Abs(offsetMs) / 1000.0)},asetpts=PTS-STARTPTS");
        }
        filterParts.Add($"[1:a:0]{string.Join(',', secChain)}[a1]");

        string mixDuration = durationMode == "longest" && !loopSecondary ? "longest" : "first";
        string mixedLabel = fadeOut && expectedDuration > 2.5 ? "[amix_raw]" : "[amix]";
        filterParts.Add($"[a0][a1]amix=inputs=2:duration={mixDuration}:dropout_transition=2:normalize=0{mixedLabel}");
        if (fadeOut && expectedDuration > 2.5)
        {
            double fadeStart = Math.Max(0.0, expectedDuration - 2.0);
            filterParts.Add($"[amix_raw]afade=t=out:st={Fmt(fadeStart)}:d=2[amix]");
        }

        args.AddRange(new[]
        {
            "-filter_complex", string.Join(';', filterParts),
            "-map", "0:v:0",
            "-map", "[amix]",
            "-c:v", "copy",
            "-c:a", "aac",
            "-b:a", "192k"
        });
        if (durationMode != "longest" || loopSecondary)
        {
            args.Add("-shortest");
        }
        if (Path.GetExtension(outputPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(outputPath).Equals(".mov", StringComparison.OrdinalIgnoreCase))
        {
            args.AddRange(new[] { "-movflags", "+faststart" });
        }
        args.Add(outputPath);
        return new BuiltFfmpegPlan(args, expectedDuration, false, "画面直通复制 + 双轨混音");
    }

    private static BuiltFfmpegPlan BuildFfmpegDenoise(JobRequest request, string outputPath, IReadOnlyList<MediaInfo?> probedInputs)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string preset = GetString(request.Options, "preset", "balanced").ToLowerInvariant();
        bool highpass = GetBool(request.Options, "highpass", true);
        bool loudnorm = GetBool(request.Options, "loudnorm", true);
        bool voiceCompress = GetBool(request.Options, "voiceEnhance", false);
        string ext = Path.GetExtension(outputPath).ToLowerInvariant();

        List<string> filters = new List<string>();
        if (highpass)
        {
            filters.Add("highpass=f=85");
        }

        string afftdn = preset switch
        {
            "gentle" => "afftdn=nr=10:nf=-30:tn=1",
            "strong" => "afftdn=nr=26:nf=-20:tn=1",
            _ => "afftdn=nr=18:nf=-25:tn=1"
        };
        filters.Add(afftdn);

        if (voiceCompress)
        {
            filters.Add("acompressor=threshold=-20dB:ratio=3:attack=5:release=80:makeup=2");
        }
        if (loudnorm)
        {
            filters.Add("loudnorm=I=-16:TP=-1.5:LRA=11");
        }
        else
        {
            filters.Add("alimiter=limit=0.95");
        }

        List<string> args = new List<string> { "-i", request.Inputs[0] };
        bool keepVideo = ext is ".mp4" or ".mkv" or ".mov";
        if (keepVideo)
        {
            args.AddRange(new[] { "-map", "0:V:0?", "-map", "0:a:0", "-c:v", "copy" });
        }
        else
        {
            args.AddRange(new[] { "-map", "0:a:0", "-vn" });
        }

        args.AddRange(new[] { "-af", string.Join(',', filters) });
        args.AddRange(ext switch
        {
            ".wav" => new[] { "-c:a", "pcm_s16le" },
            ".flac" => new[] { "-c:a", "flac" },
            ".mp3" => new[] { "-c:a", "libmp3lame", "-b:a", "192k" },
            ".opus" or ".ogg" => new[] { "-c:a", "libopus", "-b:a", "192k" },
            ".mp4" or ".mov" or ".m4a" => new[] { "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" },
            _ => new[] { "-c:a", "aac", "-b:a", "192k" }
        });
        args.Add(outputPath);
        return new BuiltFfmpegPlan(args, primary?.DurationSeconds ?? 0.0, false, "FFmpeg FFT 频谱降噪");
    }

    private static BuiltFfmpegPlan BuildTrim(
        JobRequest request,
        string outputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability encoder)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string mode = GetString(request.Options, "trimMode", "accurate").ToLowerInvariant();
        string quality = GetString(request.Options, "quality", AppSettingsStore.Current.DefaultQualityPreset);
        bool hasVideo = primary == null || primary.HasVideo;
        bool hasAudio = primary == null || primary.HasAudio;

        if (mode == "multi_concat")
        {
            List<TrimSegmentItem> segments = ReadSegments(request.Options);
            if (segments.Count == 0)
            {
                throw new ArgumentException("请至少添加一个有效的时间片段。");
            }
            return BuildMultiSegmentConcat(request.Inputs[0], outputPath, segments, hasVideo, hasAudio, encoder, quality);
        }

        (double start, double end) = ParseRange(request.Options);
        double clipDuration = Math.Max(0.05, end - start);

        if (mode == "cut_middle")
        {
            double totalDuration = primary?.DurationSeconds ?? 0.0;
            if (totalDuration <= 0.0)
            {
                throw new InvalidOperationException("无法读取视频总时长，无法执行删去中间片段操作。");
            }
            List<TrimSegmentItem> keepSegments = new List<TrimSegmentItem>();
            if (start > 0.05)
            {
                keepSegments.Add(new TrimSegmentItem { StartSeconds = 0.0, EndSeconds = start });
            }
            if (end < totalDuration - 0.05)
            {
                keepSegments.Add(new TrimSegmentItem { StartSeconds = end, EndSeconds = totalDuration });
            }
            if (keepSegments.Count == 0)
            {
                throw new ArgumentException("删去区间覆盖了整个视频，没有可保留的片段。");
            }
            return BuildMultiSegmentConcat(request.Inputs[0], outputPath, keepSegments, hasVideo, hasAudio, encoder, quality);
        }

        if (mode == "copy")
        {
            List<string> copyArgs = new List<string>
            {
                "-ss", Fmt(start),
                "-to", Fmt(end),
                "-i", request.Inputs[0],
                "-map", "0:V:0?",
                "-map", "0:a:0?",
                "-c", "copy",
                "-avoid_negative_ts", "make_zero"
            };
            if (Path.GetExtension(outputPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(outputPath).Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(outputPath).Equals(".m4a", StringComparison.OrdinalIgnoreCase))
            {
                copyArgs.AddRange(new[] { "-movflags", "+faststart" });
            }
            copyArgs.Add(outputPath);
            return new BuiltFfmpegPlan(copyArgs, clipDuration, false, "极速无损剪切 (Stream Copy)");
        }

        // Frame-accurate re-encode
        List<string> args = new List<string>
        {
            "-ss", Fmt(start),
            "-to", Fmt(end),
            "-i", request.Inputs[0]
        };
        if (hasVideo)
        {
            args.AddRange(new[] { "-map", "0:V:0?", "-vf", "scale='trunc(iw/2)*2':'trunc(ih/2)*2'" });
            args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality));
        }
        else
        {
            args.Add("-vn");
        }
        if (hasAudio)
        {
            args.AddRange(new[] { "-map", "0:a:0?", "-c:a", "aac", "-b:a", "192k" });
        }
        else
        {
            args.Add("-an");
        }
        args.AddRange(new[] { "-movflags", "+faststart", outputPath });
        return new BuiltFfmpegPlan(args, clipDuration, hasVideo && encoder.IsHardware, hasVideo ? encoder.DisplayName : "音频重编码");
    }

    private static BuiltFfmpegPlan BuildMultiSegmentConcat(
        string inputPath,
        string outputPath,
        List<TrimSegmentItem> segments,
        bool hasVideo,
        bool hasAudio,
        VideoEncoderCapability encoder,
        string quality)
    {
        if (!hasVideo && !hasAudio)
        {
            throw new ArgumentException("输入文件没有可用的视频或音频轨道。");
        }

        List<string> filters = new List<string>();
        StringBuilder concatInputs = new StringBuilder();
        double totalDuration = 0.0;

        for (int i = 0; i < segments.Count; i++)
        {
            TrimSegmentItem seg = segments[i];
            if (!double.IsFinite(seg.StartSeconds) || !double.IsFinite(seg.EndSeconds) || seg.StartSeconds < 0.0 || seg.EndSeconds <= seg.StartSeconds)
            {
                throw new ArgumentException($"第 {i + 1} 个片段的时间区间无效（结束时间必须大于开始时间且不能为负）。");
            }
            totalDuration += seg.EndSeconds - seg.StartSeconds;
            if (hasVideo)
            {
                filters.Add($"[0:v]trim=start={Fmt(seg.StartSeconds)}:end={Fmt(seg.EndSeconds)},setpts=PTS-STARTPTS[v{i}]");
            }
            if (hasAudio)
            {
                filters.Add($"[0:a]atrim=start={Fmt(seg.StartSeconds)}:end={Fmt(seg.EndSeconds)},asetpts=PTS-STARTPTS[a{i}]");
            }
            if (hasVideo && hasAudio) concatInputs.Append($"[v{i}][a{i}]");
            else if (hasVideo) concatInputs.Append($"[v{i}]");
            else concatInputs.Append($"[a{i}]");
        }

        if (hasVideo && hasAudio)
        {
            filters.Add($"{concatInputs}concat=n={segments.Count}:v=1:a=1[vraw][a]");
            filters.Add("[vraw]scale='trunc(iw/2)*2':'trunc(ih/2)*2'[v]");
        }
        else if (hasVideo)
        {
            filters.Add($"{concatInputs}concat=n={segments.Count}:v=1:a=0[vraw]");
            filters.Add("[vraw]scale='trunc(iw/2)*2':'trunc(ih/2)*2'[v]");
        }
        else
        {
            filters.Add($"{concatInputs}concat=n={segments.Count}:v=0:a=1[a]");
        }

        List<string> args = new List<string>
        {
            "-i", inputPath,
            "-filter_complex", string.Join(';', filters)
        };
        if (hasVideo)
        {
            args.AddRange(new[] { "-map", "[v]" });
            args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality));
        }
        if (hasAudio)
        {
            args.AddRange(new[] { "-map", "[a]", "-c:a", "aac", "-b:a", "192k" });
        }
        args.AddRange(new[] { "-movflags", "+faststart", outputPath });
        return new BuiltFfmpegPlan(args, totalDuration, hasVideo && encoder.IsHardware, hasVideo ? encoder.DisplayName : "音频拼接");
    }

    private static BuiltFfmpegPlan BuildMerge(
        JobRequest request,
        string outputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability encoder,
        List<string> tempFiles)
    {
        string mergeMode = GetString(request.Options, "mergeMode", "reencode").ToLowerInvariant();
        string quality = GetString(request.Options, "quality", AppSettingsStore.Current.DefaultQualityPreset);
        double totalDuration = probedInputs.Where(x => x != null).Sum(x => x!.DurationSeconds);

        if (mergeMode == "fast_copy")
        {
            string listPath = Path.Combine(Path.GetTempPath(), $"stillward-concat-{Guid.NewGuid():N}.txt");
            StringBuilder sb = new StringBuilder();
            foreach (string input in request.Inputs)
            {
                string escaped = Path.GetFullPath(input).Replace("\\", "/").Replace("'", "'\\''");
                sb.AppendLine($"file '{escaped}'");
            }
            File.WriteAllText(listPath, sb.ToString(), new UTF8Encoding(false));
            tempFiles.Add(listPath);

            List<string> copyArgs = new List<string>
            {
                "-f", "concat",
                "-safe", "0",
                "-i", listPath,
                "-c", "copy",
                "-movflags", "+faststart",
                outputPath
            };
            return new BuiltFfmpegPlan(copyArgs, totalDuration, false, "极速无损合并 (Concat Copy)");
        }

        MediaInfo? first = probedInputs.FirstOrDefault(x => x != null && x.DisplayWidth > 0 && x.DisplayHeight > 0);
        int width = GetInt(request.Options, "width", first?.DisplayWidth ?? 1920);
        int height = GetInt(request.Options, "height", first?.DisplayHeight ?? 1080);
        width = Math.Max(16, (width / 2) * 2);
        height = Math.Max(16, (height / 2) * 2);
        int blurRadius = Math.Min(20, Math.Max(1, Math.Min(width, height) / 4 - 1));

        int fps = Math.Clamp(GetInt(request.Options, "fps", 30), 10, 120);
        string fitMode = GetString(request.Options, "fitMode", "pad").ToLowerInvariant();
        string transition = GetString(request.Options, "transition", "none").ToLowerInvariant();
        double transitionDuration = Math.Clamp(GetDouble(request.Options, "transitionDuration", 0.6), 0.2, 2.5);

        bool anyAudio = probedInputs.Any(x => x == null || x.HasAudio);
        bool useTransition = transition != "none" && request.Inputs.Count >= 2 &&
                             probedInputs.Count == request.Inputs.Count &&
                             probedInputs.All(x => x != null && x.DurationSeconds > 0.6);

        if (useTransition)
        {
            double minClipDur = probedInputs.Min(x => x!.DurationSeconds);
            transitionDuration = Math.Min(transitionDuration, Math.Max(0.2, minClipDur * 0.4));
        }

        List<string> args = new List<string>();
        foreach (string input in request.Inputs)
        {
            args.AddRange(new[] { "-i", input });
        }

        List<string> filters = new List<string>();
        for (int i = 0; i < request.Inputs.Count; i++)
        {
            MediaInfo? info = i < probedInputs.Count ? probedInputs[i] : null;
            string videoFilter = fitMode switch
            {
                "crop" =>
                    $"[{i}:v]setpts=PTS-STARTPTS,scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},setsar=1,fps={fps},format=yuv420p,settb=1/1000[v{i}]",
                "blur_pad" =>
                    $"[{i}:v]setpts=PTS-STARTPTS,split=2[bg{i}][fg{i}];" +
                    $"[bg{i}]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},boxblur={blurRadius}:2,setsar=1[bgb{i}];" +
                    $"[fg{i}]scale={width}:{height}:force_original_aspect_ratio=decrease,setsar=1[fgs{i}];" +
                    $"[bgb{i}][fgs{i}]overlay=(W-w)/2:(H-h)/2,fps={fps},format=yuv420p,settb=1/1000[v{i}]",
                _ =>
                    $"[{i}:v]setpts=PTS-STARTPTS,scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:black,setsar=1,fps={fps},format=yuv420p,settb=1/1000[v{i}]"
            };
            filters.Add(videoFilter);

            if (anyAudio)
            {
                if (info == null || info.HasAudio)
                {
                    filters.Add($"[{i}:a:0]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,aresample=async=1:first_pts=0[a{i}]");
                }
                else
                {
                    double silentDur = info.DurationSeconds > 0.05 ? info.DurationSeconds : 1.0;
                    filters.Add($"anullsrc=r=48000:cl=stereo:d={Fmt(silentDur)}[a{i}]");
                }
            }
        }

        string finalV;
        string finalA = "[a]";
        double expectedOutDuration = totalDuration;

        if (!useTransition)
        {
            StringBuilder links = new StringBuilder();
            for (int i = 0; i < request.Inputs.Count; i++)
            {
                links.Append(anyAudio ? $"[v{i}][a{i}]" : $"[v{i}]");
            }
            filters.Add(anyAudio
                ? $"{links}concat=n={request.Inputs.Count}:v=1:a=1[v][a]"
                : $"{links}concat=n={request.Inputs.Count}:v=1:a=0[v]");
            finalV = "[v]";
        }
        else
        {
            string prevV = "[v0]";
            string prevA = "[a0]";
            double runningDur = probedInputs[0]!.DurationSeconds;
            for (int i = 1; i < request.Inputs.Count; i++)
            {
                double offset = Math.Max(0.05, runningDur - transitionDuration);
                string nextV = i == request.Inputs.Count - 1 ? "[v]" : $"[xv{i}]";
                filters.Add($"{prevV}[v{i}]xfade=transition={transition}:duration={Fmt(transitionDuration)}:offset={Fmt(offset)}{nextV}");
                prevV = nextV;

                if (anyAudio)
                {
                    string nextA = i == request.Inputs.Count - 1 ? "[a]" : $"[xa{i}]";
                    filters.Add($"{prevA}[a{i}]acrossfade=d={Fmt(transitionDuration)}:c1=tri:c2=tri{nextA}");
                    prevA = nextA;
                }
                runningDur = offset + probedInputs[i]!.DurationSeconds;
            }
            finalV = "[v]";
            expectedOutDuration = runningDur;
        }

        args.AddRange(new[] { "-filter_complex", string.Join(';', filters), "-map", finalV });
        if (anyAudio)
        {
            args.AddRange(new[] { "-map", finalA });
        }
        args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality));
        if (anyAudio)
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        }
        args.AddRange(new[] { "-movflags", "+faststart", outputPath });
        return new BuiltFfmpegPlan(args, expectedOutDuration, encoder.IsHardware, encoder.DisplayName);
    }

    private static BuiltFfmpegPlan BuildTextOverlay(
        JobRequest request,
        string outputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability encoder,
        List<string> tempFiles)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string quality = GetString(request.Options, "quality", AppSettingsStore.Current.DefaultQualityPreset);
        List<TextLayerItem> layers = ReadTextLayers(request.Options);
        string subtitlePath = GetString(request.Options, "subtitlePath", "");

        List<string> vfChain = new List<string>();

        if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
        {
            string escapedSub = EscapeFilterPath(subtitlePath);
            string subExt = Path.GetExtension(subtitlePath).ToLowerInvariant();
            if (subExt == ".ass" || subExt == ".ssa")
            {
                vfChain.Add($"ass=filename='{escapedSub}'");
            }
            else
            {
                int subSize = Math.Clamp(GetInt(request.Options, "subtitleFontSize", 24), 10, 72);
                vfChain.Add($"subtitles=filename='{escapedSub}':force_style='FontName=Microsoft YaHei,FontSize={subSize},Outline=2,Shadow=1'");
            }
        }

        foreach (TextLayerItem layer in layers)
        {
            if (string.IsNullOrWhiteSpace(layer.Text)) continue;
            if (layer.EndSeconds <= layer.StartSeconds)
            {
                throw new ArgumentException($"文字图层“{layer.Text}”的结束时间必须大于开始时间。");
            }

            string textPath = Path.Combine(Path.GetTempPath(), $"stillward-text-{Guid.NewGuid():N}.txt");
            string normalizedText = layer.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            File.WriteAllText(textPath, normalizedText, new UTF8Encoding(false));
            tempFiles.Add(textPath);

            string? fontPath = TextFontCatalog.GetFontFilePath(layer.FontFamily);
            string fontPart = fontPath == null ? "" : $"fontfile='{EscapeFilterPath(fontPath)}':";
            string color = ParseHexToFfmpegColor(layer.TextColor, "#FFFFFF");
            int outline = Math.Clamp(layer.OutlineWidth, 0, 8);
            int fontSize = Math.Clamp(layer.FontSize, 8, 240);
            string s = Fmt(layer.StartSeconds);
            string e = Fmt(layer.EndSeconds);

            StringBuilder draw = new StringBuilder();
            draw.Append($"drawtext={fontPart}textfile='{EscapeFilterPath(textPath)}':expansion=none:x={layer.X}:y={layer.Y}:fontsize={fontSize}:fontcolor={color}");
            if (outline > 0)
            {
                draw.Append($":borderw={outline}:bordercolor=black@0.8");
            }
            if (layer.BoxEnabled)
            {
                string boxColor = ParseHexToFfmpegColor(layer.BoxColor, "#000000");
                double opacity = Math.Clamp(layer.BoxOpacity, 0.1, 1.0);
                draw.Append($":box=1:boxcolor={boxColor}@{Fmt(opacity)}:boxborderw=10");
            }
            if (layer.FadeSeconds > 0.01)
            {
                double fade = Math.Min(layer.FadeSeconds, (layer.EndSeconds - layer.StartSeconds) / 2.0);
                if (fade >= 0.005)
                {
                    string f = Fmt(fade);
                    draw.Append($":alpha='if(lt(t,{s}+{f}),(t-{s})/{f},if(gt(t,{e}-{f}),({e}-t)/{f},1))'");
                }
            }
            draw.Append($":enable='between(t,{s},{e})'");
            vfChain.Add(draw.ToString());
        }

        if (vfChain.Count == 0)
        {
            throw new ArgumentException("请至少输入一条文字内容或选择外部字幕文件。");
        }

        vfChain.Add("scale='trunc(iw/2)*2':'trunc(ih/2)*2'");

        List<string> args = new List<string>
        {
            "-i", request.Inputs[0],
            "-vf", string.Join(',', vfChain),
            "-map", "0:v:0",
            "-map", "0:a:0?"
        };
        args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality));
        args.AddRange(BuildCompatibleAudioArgs(primary, outputPath));
        args.AddRange(new[] { "-movflags", "+faststart", outputPath });
        return new BuiltFfmpegPlan(args, primary?.DurationSeconds ?? 0.0, encoder.IsHardware, encoder.DisplayName);
    }

    private static BuiltFfmpegPlan BuildEraseRegions(
        JobRequest request,
        string outputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability encoder)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string quality = GetString(request.Options, "quality", AppSettingsStore.Current.DefaultQualityPreset);
        List<EraseRegionItem> regions = ReadEraseRegions(request.Options);
        if (regions.Count == 0)
        {
            throw new ArgumentException("请至少添加一个处理区域。");
        }

        int srcW = primary?.DisplayWidth ?? 0;
        int srcH = primary?.DisplayHeight ?? 0;

        List<string> filterParts = new List<string>();
        string currentLabel = "[0:v]";

        for (int i = 0; i < regions.Count; i++)
        {
            EraseRegionItem reg = regions[i];
            if (reg.EndSeconds <= reg.StartSeconds)
            {
                throw new ArgumentException($"第 {i + 1} 个区域的结束时间必须大于开始时间。");
            }
            if (reg.X < 0 || reg.Y < 0 || reg.Width < 4 || reg.Height < 4)
            {
                throw new ArgumentException($"第 {i + 1} 个区域的坐标或尺寸无效。");
            }

            int x = reg.X;
            int y = reg.Y;
            int w = reg.Width;
            int h = reg.Height;
            if (srcW > 4 && srcH > 4)
            {
                x = Math.Clamp(x, 0, Math.Max(0, srcW - 4));
                y = Math.Clamp(y, 0, Math.Max(0, srcH - 4));
                w = Math.Clamp(w, 4, srcW - x);
                h = Math.Clamp(h, 4, srcH - y);
            }

            string s = Fmt(reg.StartSeconds);
            string e = Fmt(reg.EndSeconds);
            string nextLabel = i == regions.Count - 1 ? "[vout]" : $"[vstep{i}]";
            string mode = reg.Mode.ToLowerInvariant();

            if (mode == "cover")
            {
                string color = ParseHexToFfmpegColor(reg.CoverColor, "#000000");
                filterParts.Add($"{currentLabel}drawbox=x={x}:y={y}:w={w}:h={h}:color={color}@1:t=fill:enable='between(t,{s},{e})'{nextLabel}");
            }
            else if (mode == "delogo")
            {
                int dx = Math.Max(1, x);
                int dy = Math.Max(1, y);
                int dw = srcW > 4 ? Math.Clamp(w, 2, Math.Max(2, srcW - dx - 1)) : w;
                int dh = srcH > 4 ? Math.Clamp(h, 2, Math.Max(2, srcH - dy - 1)) : h;
                filterParts.Add($"{currentLabel}delogo=x={dx}:y={dy}:w={dw}:h={dh}:enable='between(t,{s},{e})'{nextLabel}");
            }
            else if (mode == "mosaic")
            {
                int blockSize = Math.Clamp(reg.Strength, 6, 36);
                int smallW = Math.Max(2, w / blockSize);
                int smallH = Math.Max(2, h / blockSize);
                filterParts.Add(
                    $"{currentLabel}split=2[b{i}][a{i}];" +
                    $"[a{i}]crop={w}:{h}:{x}:{y},scale={smallW}:{smallH}:flags=neighbor,scale={w}:{h}:flags=neighbor[m{i}];" +
                    $"[b{i}][m{i}]overlay={x}:{y}:enable='between(t,{s},{e})'{nextLabel}");
            }
            else
            {
                int maxSafeRadius = Math.Max(1, Math.Min(w, h) / 4);
                int radius = Math.Clamp(reg.Strength, 1, Math.Min(25, maxSafeRadius));
                int chromaRadius = Math.Max(1, Math.Min(radius, Math.Min(w, h) / 4));
                filterParts.Add(
                    $"{currentLabel}split=2[b{i}][a{i}];" +
                    $"[a{i}]crop={w}:{h}:{x}:{y},boxblur=luma_radius={radius}:luma_power=2:chroma_radius={chromaRadius}:chroma_power=1[m{i}];" +
                    $"[b{i}][m{i}]overlay={x}:{y}:enable='between(t,{s},{e})'{nextLabel}");
            }

            currentLabel = nextLabel;
        }

        filterParts.Add($"{currentLabel}scale='trunc(iw/2)*2':'trunc(ih/2)*2'[vfinal]");

        List<string> args = new List<string>
        {
            "-i", request.Inputs[0],
            "-filter_complex", string.Join(';', filterParts),
            "-map", "[vfinal]",
            "-map", "0:a:0?"
        };
        args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality));
        args.AddRange(BuildCompatibleAudioArgs(primary, outputPath));
        args.AddRange(new[] { "-movflags", "+faststart", outputPath });
        return new BuiltFfmpegPlan(args, primary?.DurationSeconds ?? 0.0, encoder.IsHardware, encoder.DisplayName);
    }

    private static BuiltFfmpegPlan BuildCompressOrConvert(
        JobRequest request,
        string outputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability encoder)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string container = GetString(request.Options, "container", "mp4").ToLowerInvariant();
        string mode = GetString(request.Options, "compressMode", "quality").ToLowerInvariant();
        string quality = GetString(request.Options, "quality", "balanced").ToLowerInvariant();
        int maxHeight = GetInt(request.Options, "maxHeight", 0);
        int maxFps = GetInt(request.Options, "maxFps", 0);
        bool muteAudio = GetBool(request.Options, "muteAudio", false);
        bool useRange = GetBool(request.Options, "useRange", false);

        double expectedDuration = primary?.DurationSeconds ?? 0.0;
        List<string> args = new List<string>();

        if (useRange)
        {
            (double start, double end) = ParseRange(request.Options);
            args.AddRange(new[] { "-ss", Fmt(start), "-to", Fmt(end) });
            expectedDuration = Math.Max(0.1, end - start);
        }

        args.AddRange(new[] { "-i", request.Inputs[0] });

        if (container == "gif")
        {
            int gifWidth = Math.Clamp(GetInt(request.Options, "gifWidth", 480), 160, 1280);
            int gifFps = Math.Clamp(GetInt(request.Options, "gifFps", 12), 5, 30);
            string gifFilter =
                $"fps={gifFps},scale='min({gifWidth},iw)':-1:flags=lanczos," +
                "split[s0][s1];[s0]palettegen=stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=5";
            args.AddRange(new[] { "-vf", gifFilter, "-loop", "0", outputPath });
            return new BuiltFfmpegPlan(args, expectedDuration, false, "GIF 调色板高精度编码");
        }

        List<string> vf = new List<string>();
        if (maxHeight > 0)
        {
            if (primary != null && primary.DisplayWidth > 0 && primary.DisplayHeight > 0)
            {
                if (primary.DisplayHeight > maxHeight)
                {
                    int targetH = Math.Max(2, (maxHeight / 2) * 2);
                    int targetW = Math.Max(2, ((int)Math.Round(primary.DisplayWidth * (double)targetH / primary.DisplayHeight) / 2) * 2);
                    vf.Add($"scale={targetW}:{targetH}:flags=lanczos");
                }
                else
                {
                    vf.Add("scale='trunc(iw/2)*2':'trunc(ih/2)*2'");
                }
            }
            else
            {
                vf.Add($"scale=-2:'trunc(min({maxHeight},ih)/2)*2'");
            }
        }
        else
        {
            vf.Add("scale='trunc(iw/2)*2':'trunc(ih/2)*2'");
        }
        if (maxFps > 0)
        {
            double effectiveFps = (primary != null && primary.FrameRate > 0.5)
                ? Math.Min(maxFps, primary.FrameRate)
                : maxFps;
            vf.Add($"fps={effectiveFps.ToString("0.###", CultureInfo.InvariantCulture)}");
        }

        int? targetVideoBitrateKbps = null;
        int audioBitrateKbps = muteAudio || (primary != null && !primary.HasAudio)
            ? 0
            : Math.Max(0, GetInt(request.Options, "audioBitrateKbps", 128));

        if (mode == "target_size")
        {
            if (expectedDuration <= 0.05)
            {
                throw new InvalidOperationException("无法读取视频总时长，无法按目标体积计算码率。");
            }
            double targetMb = Math.Clamp(GetDouble(request.Options, "targetSizeMb", 25.0), 1.0, 20000.0);
            double totalBits = targetMb * 1024.0 * 1024.0 * 8.0 * 0.93;
            double totalKbps = totalBits / expectedDuration / 1000.0;
            if (audioBitrateKbps > 0 && totalKbps < 320.0)
            {
                audioBitrateKbps = Math.Min(audioBitrateKbps, 64);
            }
            targetVideoBitrateKbps = Math.Max(150, (int)Math.Floor(totalKbps - audioBitrateKbps));
        }

        args.AddRange(new[] { "-map", "0:v:0" });
        if (!muteAudio)
        {
            args.AddRange(new[] { "-map", "0:a:0?" });
        }
        if (vf.Count > 0)
        {
            args.AddRange(new[] { "-vf", string.Join(',', vf) });
        }

        args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality, targetVideoBitrateKbps));

        if (muteAudio)
        {
            args.Add("-an");
        }
        else if (container == "webm")
        {
            args.AddRange(new[] { "-c:a", "libopus", "-b:a", $"{Math.Max(64, audioBitrateKbps)}k" });
        }
        else
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{Math.Max(64, audioBitrateKbps)}k" });
        }

        if (container is "mp4" or "mov")
        {
            args.AddRange(new[] { "-movflags", "+faststart" });
        }
        args.Add(outputPath);

        string label = targetVideoBitrateKbps.HasValue
            ? $"{encoder.DisplayName} · 目标码率 {targetVideoBitrateKbps} kbps"
            : encoder.DisplayName;
        return new BuiltFfmpegPlan(args, expectedDuration, encoder.IsHardware, label);
    }

    private static BuiltFfmpegPlan BuildTransform(
        JobRequest request,
        string outputPath,
        IReadOnlyList<MediaInfo?> probedInputs,
        VideoEncoderCapability encoder)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string quality = GetString(request.Options, "quality", AppSettingsStore.Current.DefaultQualityPreset);
        double speed = Math.Clamp(GetDouble(request.Options, "speed", 1.0), 0.25, 8.0);
        string rotate = GetString(request.Options, "rotate", "none").ToLowerInvariant();
        bool reverse = GetBool(request.Options, "reverse", false);
        bool muteAudio = GetBool(request.Options, "muteAudio", false);
        bool cropEnabled = GetBool(request.Options, "cropEnabled", false);
        double brightness = Math.Clamp(GetDouble(request.Options, "brightness", 0.0), -0.5, 0.5);
        double contrast = Math.Clamp(GetDouble(request.Options, "contrast", 1.0), 0.5, 2.0);
        double saturation = Math.Clamp(GetDouble(request.Options, "saturation", 1.0), 0.0, 2.5);

        List<string> vf = new List<string>();
        List<string> af = new List<string>();

        if (cropEnabled)
        {
            int cx = Math.Max(0, GetInt(request.Options, "cropX", 0));
            int cy = Math.Max(0, GetInt(request.Options, "cropY", 0));
            int cw = Math.Max(4, GetInt(request.Options, "cropWidth", primary?.DisplayWidth ?? 640));
            int ch = Math.Max(4, GetInt(request.Options, "cropHeight", primary?.DisplayHeight ?? 360));
            if (primary != null && primary.DisplayWidth > 4 && primary.DisplayHeight > 4)
            {
                cx = Math.Clamp(cx, 0, primary.DisplayWidth - 4);
                cy = Math.Clamp(cy, 0, primary.DisplayHeight - 4);
                cw = Math.Clamp(cw, 4, primary.DisplayWidth - cx);
                ch = Math.Clamp(ch, 4, primary.DisplayHeight - cy);
            }
            cw = Math.Max(2, (cw / 2) * 2);
            ch = Math.Max(2, (ch / 2) * 2);
            vf.Add($"crop={cw}:{ch}:{cx}:{cy}");
        }

        switch (rotate)
        {
            case "cw90":
                vf.Add("transpose=1");
                break;
            case "ccw90":
                vf.Add("transpose=2");
                break;
            case "180":
                vf.Add("hflip,vflip");
                break;
            case "hflip":
                vf.Add("hflip");
                break;
            case "vflip":
                vf.Add("vflip");
                break;
        }

        if (Math.Abs(brightness) > 0.01 || Math.Abs(contrast - 1.0) > 0.01 || Math.Abs(saturation - 1.0) > 0.01)
        {
            vf.Add($"eq=brightness={Fmt(brightness)}:contrast={Fmt(contrast)}:saturation={Fmt(saturation)}");
        }

        if (Math.Abs(speed - 1.0) > 0.01)
        {
            vf.Add($"setpts=(PTS-STARTPTS)/{Fmt(speed)}");
            if (!muteAudio)
            {
                af.AddRange(BuildAtempoChain(speed));
            }
        }

        if (reverse)
        {
            vf.Add("reverse");
            if (!muteAudio)
            {
                af.Add("areverse");
            }
        }

        vf.Add("scale='trunc(iw/2)*2':'trunc(ih/2)*2'");

        bool hasAudio = !muteAudio && (primary == null || primary.HasAudio);
        List<string> args = new List<string>
        {
            "-i", request.Inputs[0],
            "-map", "0:v:0"
        };
        if (hasAudio)
        {
            args.AddRange(new[] { "-map", "0:a:0?" });
        }
        if (vf.Count > 0)
        {
            args.AddRange(new[] { "-vf", string.Join(',', vf) });
        }

        args.AddRange(HardwareEncoderDetector.BuildVideoEncoderArgs(encoder, quality));

        if (!hasAudio)
        {
            args.Add("-an");
        }
        else if (af.Count > 0)
        {
            args.AddRange(new[] { "-af", string.Join(',', af), "-c:a", "aac", "-b:a", "192k" });
        }
        else
        {
            args.AddRange(BuildCompatibleAudioArgs(primary, outputPath));
        }

        args.AddRange(new[] { "-movflags", "+faststart", outputPath });
        double expectedDuration = (primary?.DurationSeconds ?? 0.0) / speed;
        return new BuiltFfmpegPlan(args, expectedDuration, encoder.IsHardware, encoder.DisplayName);
    }

    private static BuiltFfmpegPlan BuildSnapshot(JobRequest request, string outputPath, IReadOnlyList<MediaInfo?> probedInputs)
    {
        MediaInfo? primary = probedInputs.FirstOrDefault();
        string mode = GetString(request.Options, "snapshotMode", "single").ToLowerInvariant();
        string ext = Path.GetExtension(outputPath).ToLowerInvariant();
        double duration = primary?.DurationSeconds ?? 0.0;

        if (mode == "contact_sheet")
        {
            int cols = Math.Clamp(GetInt(request.Options, "cols", 4), 2, 8);
            int rows = Math.Clamp(GetInt(request.Options, "rows", 4), 2, 8);
            int thumbW = Math.Clamp(GetInt(request.Options, "thumbWidth", 320), 160, 640);
            int totalTiles = cols * rows;
            double fpsVal = duration > 0.5 ? totalTiles / duration : 1.0;

            List<string> sheetArgs = new List<string>
            {
                "-i", request.Inputs[0],
                "-vf", $"fps={fpsVal.ToString("0.######", CultureInfo.InvariantCulture)},scale={thumbW}:-1:flags=lanczos,tile={cols}x{rows}:padding=6:margin=10:color=0x161A20",
                "-frames:v", "1"
            };
            AddImageQualityArgs(sheetArgs, ext);
            sheetArgs.Add(outputPath);
            return new BuiltFfmpegPlan(sheetArgs, duration, false, $"缩略图总览墙 ({cols}×{rows})");
        }

        if (mode == "interval")
        {
            double intervalSec = Math.Clamp(GetDouble(request.Options, "intervalSeconds", 5.0), 0.2, 3600.0);
            string targetDir = Path.GetDirectoryName(outputPath) ?? AppContext.BaseDirectory;
            Directory.CreateDirectory(targetDir);
            string stem = Path.GetFileNameWithoutExtension(outputPath);
            string effExt = string.IsNullOrEmpty(ext) ? ".jpg" : ext;
            string escapedPrefix = Path.Combine(targetDir, stem).Replace("%", "%%");
            string pattern = $"{escapedPrefix}_%04d{effExt}";

            List<string> batchArgs = new List<string>
            {
                "-i", request.Inputs[0],
                "-vf", $"fps=1/{Fmt(intervalSec)}"
            };
            if (effExt == ".webp")
            {
                batchArgs.AddRange(new[] { "-f", "image2", "-c:v", "libwebp" });
            }
            AddImageQualityArgs(batchArgs, effExt);
            batchArgs.Add(pattern);
            return new BuiltFfmpegPlan(batchArgs, duration, false, $"每 {Fmt(intervalSec)} 秒抽帧", WritesSingleOutputFile: false);
        }

        // Single frame at specified timestamp
        double timestamp = Math.Max(0.0, GetDouble(request.Options, "timestamp", 0.0));
        if (duration > 0.1 && timestamp >= duration)
        {
            timestamp = Math.Max(0.0, duration - 0.1);
        }
        List<string> singleArgs = new List<string>
        {
            "-ss", Fmt(timestamp),
            "-i", request.Inputs[0],
            "-frames:v", "1"
        };
        AddImageQualityArgs(singleArgs, ext);
        singleArgs.Add(outputPath);
        return new BuiltFfmpegPlan(singleArgs, 0.5, false, "单帧高清截取");
    }

    private static void AddImageQualityArgs(List<string> args, string ext)
    {
        if (ext is ".jpg" or ".jpeg")
        {
            args.AddRange(new[] { "-q:v", "2" });
        }
        else if (ext == ".webp")
        {
            args.AddRange(new[] { "-quality", "90" });
        }
    }

    public static IEnumerable<string> BuildAtempoChain(double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(speed), "播放倍率必须为正数。");
        }
        List<string> filters = new List<string>();
        double remaining = speed;
        while (remaining > 2.0)
        {
            filters.Add("atempo=2.0");
            remaining /= 2.0;
        }
        while (remaining < 0.5)
        {
            filters.Add("atempo=0.5");
            remaining /= 0.5;
        }
        filters.Add($"atempo={remaining.ToString("0.####", CultureInfo.InvariantCulture)}");
        return filters;
    }

    private static string[] BuildCompatibleAudioArgs(MediaInfo? primary, string outputPath)
    {
        string outExt = Path.GetExtension(outputPath).ToLowerInvariant();
        if (outExt is ".mp4" or ".mov")
        {
            string codec = primary?.AudioCodec.ToLowerInvariant() ?? "";
            bool mp4Compatible = codec is "aac" or "mp3" or "ac3" or "eac3" or "alac" or "mp2";
            return mp4Compatible
                ? new[] { "-c:a", "copy" }
                : new[] { "-c:a", "aac", "-b:a", "192k" };
        }
        return new[] { "-c:a", "copy" };
    }

    public static List<TrimSegmentItem> ReadSegments(JsonElement options)
    {
        List<TrimSegmentItem> list = new List<TrimSegmentItem>();
        if (options.TryGetProperty("segments", out JsonElement el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in el.EnumerateArray())
            {
                double s = GetDouble(item, "startSeconds", GetDouble(item, "start", 0.0));
                double e = GetDouble(item, "endSeconds", GetDouble(item, "end", 0.0));
                string label = GetString(item, "label", "片段");
                list.Add(new TrimSegmentItem { StartSeconds = s, EndSeconds = e, Label = label });
            }
        }
        return list;
    }

    public static List<TextLayerItem> ReadTextLayers(JsonElement options)
    {
        if (options.TryGetProperty("layers", out JsonElement layersEl) && layersEl.ValueKind == JsonValueKind.Array)
        {
            List<TextLayerItem>? parsed = JsonSerializer.Deserialize<List<TextLayerItem>>(layersEl.GetRawText(), JsonOptions.Default);
            if (parsed != null && parsed.Count > 0) return parsed;
        }

        // Backwards-compatible single-layer format
        string text = GetString(options, "text", "");
        if (string.IsNullOrWhiteSpace(text)) return new List<TextLayerItem>();

        (double start, double end) = ParseRange(options);
        return new List<TextLayerItem>
        {
            new TextLayerItem
            {
                Text = text,
                StartSeconds = start,
                EndSeconds = end,
                X = GetInt(options, "x", 50),
                Y = GetInt(options, "y", 50),
                FontSize = GetInt(options, "fontSize", 42),
                FontFamily = GetString(options, "fontFamily", TextFontCatalog.DefaultId),
                TextColor = GetString(options, "textColor", "#FFFFFF"),
                OutlineWidth = GetInt(options, "outlineWidth", 2),
                BoxEnabled = GetBool(options, "boxEnabled", false),
                BoxColor = GetString(options, "boxColor", "#000000"),
                BoxOpacity = GetDouble(options, "boxOpacity", 0.55),
                FadeSeconds = GetDouble(options, "fadeSeconds", 0.0)
            }
        };
    }

    public static List<EraseRegionItem> ReadEraseRegions(JsonElement options)
    {
        if (options.TryGetProperty("regions", out JsonElement regEl) && regEl.ValueKind == JsonValueKind.Array)
        {
            return JsonSerializer.Deserialize<List<EraseRegionItem>>(regEl.GetRawText(), JsonOptions.Default)
                ?? new List<EraseRegionItem>();
        }

        // Backwards-compatible single-region format
        (double start, double end) = ParseRange(options);
        return new List<EraseRegionItem>
        {
            new EraseRegionItem
            {
                Mode = GetString(options, "mode", "blur"),
                StartSeconds = start,
                EndSeconds = end,
                X = GetInt(options, "x", 20),
                Y = GetInt(options, "y", 20),
                Width = GetInt(options, "width", 240),
                Height = GetInt(options, "height", 80),
                Strength = GetInt(options, "strength", 10),
                CoverColor = GetString(options, "coverColor", "#000000")
            }
        };
    }

    public static string ExportLayersToSrt(IEnumerable<TextLayerItem> layers)
    {
        StringBuilder sb = new StringBuilder();
        int idx = 1;
        foreach (TextLayerItem layer in layers.OrderBy(l => l.StartSeconds))
        {
            if (string.IsNullOrWhiteSpace(layer.Text) || layer.EndSeconds <= layer.StartSeconds) continue;
            sb.AppendLine(idx.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine($"{FormatSrtTime(layer.StartSeconds)} --> {FormatSrtTime(layer.EndSeconds)}");
            sb.AppendLine(layer.Text.Trim());
            sb.AppendLine();
            idx++;
        }
        return sb.ToString();
    }

    private static string FormatSrtTime(double seconds)
    {
        TimeSpan t = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
    }

    public static (double Start, double End) ParseRange(JsonElement options)
    {
        double start = ParseTimeSeconds(GetString(options, "start", "0"));
        double end = ParseTimeSeconds(GetString(options, "end", "5"));
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0.0 || end <= start)
        {
            throw new ArgumentException("结束时间必须大于开始时间，且不能为负数。");
        }
        return (start, end);
    }

    public static double ParseTimeSeconds(string raw)
    {
        string value = (raw ?? string.Empty).Trim();
        if (value.Contains(':'))
        {
            string[] parts = value.Split(':');
            if (parts.Length is < 2 or > 3) throw new ArgumentException("时间格式应为秒、MM:SS 或 HH:MM:SS。");
            double total = 0.0;
            foreach (string part in parts)
            {
                if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double seg) || seg < 0.0)
                {
                    throw new ArgumentException("时间格式应为秒、MM:SS 或 HH:MM:SS。");
                }
                total = total * 60.0 + seg;
            }
            return total;
        }
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds >= 0.0)
        {
            return seconds;
        }
        throw new ArgumentException("时间格式应为秒、MM:SS 或 HH:MM:SS。");
    }

    public static string ParseHexToFfmpegColor(string raw, string fallback)
    {
        string value = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        if (value.Length == 7 && value[0] == '#')
        {
            bool valid = true;
            for (int i = 1; i < 7; i++)
            {
                char c = value[i];
                if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')))
                {
                    valid = false;
                    break;
                }
            }
            if (valid) return "0x" + value[1..].ToUpperInvariant();
        }
        return "0x" + fallback.TrimStart('#').ToUpperInvariant();
    }

    public static string EscapeFilterPath(string path)
    {
        return Path.GetFullPath(path)
            .Replace('\\', '/')
            .Replace(":", "\\:")
            .Replace("'", "'\\\\\\''")
            .Replace("=", "\\=")
            .Replace("[", "\\[")
            .Replace("]", "\\]");
    }

    public static string GetString(JsonElement o, string name, string fallback)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out JsonElement v)) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? fallback,
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    public static int GetInt(JsonElement o, string name, int fallback)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)) return i;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d)) return (int)Math.Round(d);
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) return s;
        return fallback;
    }

    public static double GetDouble(JsonElement o, string name, double fallback)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && double.IsFinite(s)) return s;
        return fallback;
    }

    public static bool GetBool(JsonElement o, string name, bool fallback)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        if (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out bool b)) return b;
        return fallback;
    }

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
