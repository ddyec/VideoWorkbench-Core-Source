using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Stillward.VideoWorkbench;

public static partial class MediaProbeService
{
    private readonly record struct CacheKey(string FullPath, long Length, long LastWriteTicks);
    private static readonly ConcurrentDictionary<CacheKey, MediaInfo> Cache = new();

    public static async Task<MediaInfo> ProbeAsync(string filePath, CancellationToken token = default)
    {
        string fullPath = Path.GetFullPath(filePath);
        FileInfo fi = new FileInfo(fullPath);
        if (!fi.Exists)
        {
            throw new FileNotFoundException("找不到媒体文件。", fullPath);
        }

        CacheKey key = new CacheKey(fullPath.ToUpperInvariant(), fi.Length, fi.LastWriteTimeUtc.Ticks);
        if (Cache.TryGetValue(key, out MediaInfo? cached))
        {
            return cached;
        }

        string? ffprobe = ToolLocator.TryFindFfprobe();
        MediaInfo info = ffprobe != null
            ? await ProbeWithFfprobeAsync(ffprobe, fullPath, fi.Length, token).ConfigureAwait(false)
            : await ProbeWithFfmpegFallbackAsync(fullPath, fi.Length, token).ConfigureAwait(false);

        if (Cache.Count > 256) Cache.Clear();
        Cache[key] = info;
        return info;
    }

    private static async Task<MediaInfo> ProbeWithFfprobeAsync(string ffprobePath, string fullPath, long fileSize, CancellationToken token)
    {
        ProcessStartInfo psi = new ProcessStartInfo(ffprobePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", fullPath })
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 ffprobe 读取媒体信息。");
        }

        using CancellationTokenRegistration reg = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        string json = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
        {
            return new MediaInfo(fullPath, 0, 0, 0, 0, "", "", 0, 0, 0, fileSize, false, false, 0, Path.GetExtension(fullPath).TrimStart('.'));
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        double duration = 0.0;
        long bitrate = 0;
        string formatName = Path.GetExtension(fullPath).TrimStart('.');

        if (root.TryGetProperty("format", out JsonElement formatEl))
        {
            if (formatEl.TryGetProperty("duration", out JsonElement durEl) &&
                double.TryParse(durEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
                double.IsFinite(d) && d > 0)
            {
                duration = d;
            }
            if (formatEl.TryGetProperty("bit_rate", out JsonElement brEl) &&
                long.TryParse(brEl.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long br) && br > 0)
            {
                bitrate = br;
            }
            if (formatEl.TryGetProperty("format_name", out JsonElement fnEl))
            {
                formatName = fnEl.GetString() ?? formatName;
            }
        }

        bool hasVideo = false;
        bool hasAudio = false;
        int width = 0;
        int height = 0;
        double fps = 0.0;
        string videoCodec = "";
        string audioCodec = "";
        int audioChannels = 0;
        int audioSampleRate = 0;
        int rotation = 0;

        if (root.TryGetProperty("streams", out JsonElement streamsEl) && streamsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stream in streamsEl.EnumerateArray())
            {
                string codecType = stream.TryGetProperty("codec_type", out JsonElement ct) ? ct.GetString() ?? "" : "";
                if (codecType == "video" && !hasVideo)
                {
                    // Skip attached cover art pictures (e.g., MP3 album art)
                    if (stream.TryGetProperty("disposition", out JsonElement disp) &&
                        disp.TryGetProperty("attached_pic", out JsonElement attached) &&
                        attached.TryGetInt32(out int isAttached) && isAttached == 1)
                    {
                        continue;
                    }

                    hasVideo = true;
                    width = stream.TryGetProperty("width", out JsonElement wEl) && wEl.TryGetInt32(out int w) ? w : 0;
                    height = stream.TryGetProperty("height", out JsonElement hEl) && hEl.TryGetInt32(out int h) ? h : 0;
                    videoCodec = stream.TryGetProperty("codec_name", out JsonElement vc) ? vc.GetString() ?? "" : "";
                    fps = ParseFrameRate(stream, "avg_frame_rate");
                    if (fps <= 0.1 || fps > 240.0)
                    {
                        fps = ParseFrameRate(stream, "r_frame_rate");
                    }
                    if (duration <= 0.0 && stream.TryGetProperty("duration", out JsonElement sd) &&
                        double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sDur) && sDur > 0)
                    {
                        duration = sDur;
                    }
                    rotation = ParseRotation(stream);
                }
                else if (codecType == "audio" && !hasAudio)
                {
                    hasAudio = true;
                    audioCodec = stream.TryGetProperty("codec_name", out JsonElement ac) ? ac.GetString() ?? "" : "";
                    audioChannels = stream.TryGetProperty("channels", out JsonElement ch) && ch.TryGetInt32(out int c) ? c : 2;
                    if (stream.TryGetProperty("sample_rate", out JsonElement sr) &&
                        int.TryParse(sr.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int srVal))
                    {
                        audioSampleRate = srVal;
                    }
                    if (duration <= 0.0 && stream.TryGetProperty("duration", out JsonElement sd) &&
                        double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sDur) && sDur > 0)
                    {
                        duration = sDur;
                    }
                }
            }
        }

        if (bitrate <= 0 && duration > 0.0 && fileSize > 0)
        {
            bitrate = (long)(fileSize * 8.0 / duration);
        }

        return new MediaInfo(
            fullPath,
            duration,
            width,
            height,
            fps,
            videoCodec,
            audioCodec,
            audioChannels,
            audioSampleRate,
            bitrate,
            fileSize,
            hasVideo,
            hasAudio,
            rotation,
            formatName);
    }

    private static async Task<MediaInfo> ProbeWithFfmpegFallbackAsync(string fullPath, long fileSize, CancellationToken token)
    {
        string? ffmpeg = ToolLocator.TryFindFfmpeg();
        if (ffmpeg == null)
        {
            return new MediaInfo(fullPath, 0, 0, 0, 0, "", "", 0, 0, 0, fileSize, false, false, 0, Path.GetExtension(fullPath).TrimStart('.'));
        }

        ProcessStartInfo psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(fullPath);

        using Process process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            return new MediaInfo(fullPath, 0, 0, 0, 0, "", "", 0, 0, 0, fileSize, false, false, 0, Path.GetExtension(fullPath).TrimStart('.'));
        }
        using CancellationTokenRegistration reg = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        string stderr = await process.StandardError.ReadToEndAsync(token).ConfigureAwait(false);
        await process.WaitForExitAsync(token).ConfigureAwait(false);

        double duration = 0.0;
        Match durMatch = DurationRegex().Match(stderr);
        if (durMatch.Success && TimeSpan.TryParse(durMatch.Groups[1].Value, CultureInfo.InvariantCulture, out TimeSpan ts))
        {
            duration = ts.TotalSeconds;
        }

        bool hasVideo = VideoStreamRegex().IsMatch(stderr);
        bool hasAudio = AudioStreamRegex().IsMatch(stderr);
        int width = 0, height = 0;
        Match resMatch = ResolutionRegex().Match(stderr);
        if (resMatch.Success)
        {
            int.TryParse(resMatch.Groups[1].Value, out width);
            int.TryParse(resMatch.Groups[2].Value, out height);
        }

        double fps = 0.0;
        Match fpsMatch = FpsRegex().Match(stderr);
        if (fpsMatch.Success)
        {
            double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fps);
        }

        int rotation = 0;
        Match rotMatch = DisplayMatrixRotationRegex().Match(stderr);
        if (rotMatch.Success && double.TryParse(rotMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double rDeg))
        {
            rotation = (int)Math.Round(rDeg);
        }

        long bitrate = duration > 0 ? (long)(fileSize * 8.0 / duration) : 0;
        return new MediaInfo(fullPath, duration, width, height, fps, hasVideo ? "video" : "", hasAudio ? "audio" : "", hasAudio ? 2 : 0, 48000, bitrate, fileSize, hasVideo, hasAudio, rotation, Path.GetExtension(fullPath).TrimStart('.'));
    }

    private static double ParseFrameRate(JsonElement stream, string propName)
    {
        if (!stream.TryGetProperty(propName, out JsonElement el)) return 0.0;
        string? raw = el.GetString();
        if (string.IsNullOrWhiteSpace(raw) || raw == "0/0") return 0.0;
        string[] parts = raw.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double den) &&
            den > 0.0)
        {
            double rate = num / den;
            return double.IsFinite(rate) ? rate : 0.0;
        }
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double plain) ? plain : 0.0;
    }

    private static int ParseRotation(JsonElement stream)
    {
        if (stream.TryGetProperty("tags", out JsonElement tags) &&
            tags.TryGetProperty("rotate", out JsonElement rot) &&
            int.TryParse(rot.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int deg))
        {
            return deg;
        }
        if (stream.TryGetProperty("side_data_list", out JsonElement sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in sideData.EnumerateArray())
            {
                if (item.TryGetProperty("rotation", out JsonElement r))
                {
                    if (r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out double sideDeg) && double.IsFinite(sideDeg))
                    {
                        return (int)Math.Round(sideDeg);
                    }
                    if (r.ValueKind == JsonValueKind.String && double.TryParse(r.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double strDeg) && double.IsFinite(strDeg))
                    {
                        return (int)Math.Round(strDeg);
                    }
                }
            }
        }
        return 0;
    }

    [GeneratedRegex(@"displaymatrix:\s*rotation of\s*(-?\d+(?:\.\d+)?)\s*degrees", RegexOptions.IgnoreCase)]
    private static partial Regex DisplayMatrixRotationRegex();

    [GeneratedRegex(@"Duration:\s*(\d{2}:\d{2}:\d{2}\.\d+)")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+.*:\s*Video:")]
    private static partial Regex VideoStreamRegex();

    [GeneratedRegex(@"Stream\s+#\d+:\d+.*:\s*Audio:")]
    private static partial Regex AudioStreamRegex();

    [GeneratedRegex(@"Video:.*?\b(\d{2,5})x(\d{2,5})\b")]
    private static partial Regex ResolutionRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*fps")]
    private static partial Regex FpsRegex();
}
