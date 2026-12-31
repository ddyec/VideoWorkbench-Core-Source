using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Stillward.VideoWorkbench;

public static class HardwareEncoderDetector
{
    private static readonly object Sync = new object();
    private static Task<IReadOnlyList<VideoEncoderCapability>>? detectionTask;

    private static readonly VideoEncoderCapability[] HardwareCandidates =
    {
        new("h264_nvenc", "NVIDIA NVENC (H.264 · GPU)", "h264_nvenc", "h264", "NVIDIA", true),
        new("hevc_nvenc", "NVIDIA NVENC (H.265/HEVC · GPU)", "hevc_nvenc", "hevc", "NVIDIA", true),
        new("h264_qsv", "Intel Quick Sync (H.264 · GPU)", "h264_qsv", "h264", "Intel", true),
        new("hevc_qsv", "Intel Quick Sync (H.265/HEVC · GPU)", "hevc_qsv", "hevc", "Intel", true),
        new("h264_amf", "AMD AMF (H.264 · GPU)", "h264_amf", "h264", "AMD", true),
        new("hevc_amf", "AMD AMF (H.265/HEVC · GPU)", "hevc_amf", "hevc", "AMD", true)
    };

    public static readonly VideoEncoderCapability CpuH264 = new("libx264", "CPU 软件编码 (H.264 · libx264)", "libx264", "h264", "CPU", false);
    public static readonly VideoEncoderCapability CpuHevc = new("libx265", "CPU 软件编码 (H.265 · libx265)", "libx265", "hevc", "CPU", false);
    public static readonly VideoEncoderCapability CpuVp9 = new("libvpx-vp9", "CPU 软件编码 (WebM · VP9)", "libvpx-vp9", "vp9", "CPU", false);

    public static Task<IReadOnlyList<VideoEncoderCapability>> GetAvailableEncodersAsync(bool forceRefresh = false)
    {
        lock (Sync)
        {
            if (forceRefresh || detectionTask == null)
            {
                detectionTask = DetectInternalAsync();
            }
            return detectionTask;
        }
    }

    public static IReadOnlyList<VideoEncoderCapability> GetCachedOrFallbackEncoders()
    {
        Task<IReadOnlyList<VideoEncoderCapability>>? current = detectionTask;
        if (current != null && current.IsCompletedSuccessfully)
        {
            return current.Result;
        }
        return new[] { CpuH264, CpuHevc, CpuVp9 };
    }

    public static VideoEncoderCapability ResolveEncoder(string family, string preferredEncoderId, IReadOnlyList<VideoEncoderCapability> available)
    {
        string normalizedFamily = family.ToLowerInvariant();
        if (normalizedFamily == "vp9")
        {
            return CpuVp9;
        }

        if (string.Equals(preferredEncoderId, "cpu", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedFamily == "hevc" ? CpuHevc : CpuH264;
        }

        if (!string.IsNullOrWhiteSpace(preferredEncoderId) && !string.Equals(preferredEncoderId, "auto", StringComparison.OrdinalIgnoreCase))
        {
            VideoEncoderCapability? exact = available.FirstOrDefault(e =>
                string.Equals(e.Id, preferredEncoderId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.Family, normalizedFamily, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            // If user picked e.g. h264_nvenc but chose HEVC output, match same vendor hardware encoder.
            VideoEncoderCapability? selected = available.FirstOrDefault(e => string.Equals(e.Id, preferredEncoderId, StringComparison.OrdinalIgnoreCase));
            if (selected != null && selected.IsHardware)
            {
                VideoEncoderCapability? sameVendor = available.FirstOrDefault(e =>
                    e.IsHardware &&
                    string.Equals(e.Vendor, selected.Vendor, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Family, normalizedFamily, StringComparison.OrdinalIgnoreCase));
                if (sameVendor != null) return sameVendor;
            }
        }

        // Auto mode: prefer verified hardware encoder matching the family, else CPU.
        VideoEncoderCapability? hw = available.FirstOrDefault(e =>
            e.IsHardware && string.Equals(e.Family, normalizedFamily, StringComparison.OrdinalIgnoreCase));
        if (hw != null) return hw;

        return normalizedFamily == "hevc" ? CpuHevc : CpuH264;
    }

    public static List<string> BuildVideoEncoderArgs(
        VideoEncoderCapability encoder,
        string qualityPreset,
        int? targetBitrateKbps = null)
    {
        string quality = (qualityPreset ?? "balanced").ToLowerInvariant();
        List<string> args = new List<string> { "-c:v", encoder.FfmpegCodec, "-pix_fmt", "yuv420p" };

        if (targetBitrateKbps.HasValue && targetBitrateKbps.Value > 0)
        {
            int kbps = Math.Max(150, targetBitrateKbps.Value);
            int maxrate = (int)Math.Round(kbps * 1.25);
            int bufsize = kbps * 2;
            switch (encoder.FfmpegCodec)
            {
                case "h264_nvenc":
                case "hevc_nvenc":
                    args.AddRange(new[] { "-preset", "p4", "-rc", "vbr", "-b:v", $"{kbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k" });
                    break;
                case "h264_qsv":
                case "hevc_qsv":
                    args.AddRange(new[] { "-preset", "medium", "-b:v", $"{kbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k" });
                    break;
                case "h264_amf":
                case "hevc_amf":
                    args.AddRange(new[] { "-quality", "balanced", "-rc", "vbr_peak", "-b:v", $"{kbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k" });
                    break;
                case "libvpx-vp9":
                    args.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-deadline", "good", "-cpu-used", "2" });
                    break;
                default:
                    args.AddRange(new[] { "-preset", "medium", "-b:v", $"{kbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k" });
                    break;
            }
            if (encoder.Family == "hevc")
            {
                args.AddRange(new[] { "-tag:v", "hvc1" });
            }
            return args;
        }

        // Quality / CRF / CQ mode
        int h264Crf = quality switch
        {
            "high" => 18,
            "compact" => 26,
            _ => 21
        };
        int hevcCrf = quality switch
        {
            "high" => 21,
            "compact" => 29,
            _ => 24
        };
        int cq = encoder.Family == "hevc" ? hevcCrf : h264Crf;

        switch (encoder.FfmpegCodec)
        {
            case "h264_nvenc":
            case "hevc_nvenc":
                args.AddRange(new[] { "-preset", quality == "high" ? "p5" : "p4", "-rc", "vbr", "-cq", cq.ToString(), "-b:v", "0" });
                break;
            case "h264_qsv":
            case "hevc_qsv":
                args.AddRange(new[] { "-preset", quality == "high" ? "slower" : "medium", "-global_quality", cq.ToString() });
                break;
            case "h264_amf":
            case "hevc_amf":
                args.AddRange(new[] { "-quality", quality == "high" ? "quality" : "balanced", "-rc", "cqp", "-qp_i", cq.ToString(), "-qp_p", cq.ToString() });
                break;
            case "libvpx-vp9":
                int vp9Crf = quality switch { "high" => 24, "compact" => 36, _ => 30 };
                args.AddRange(new[] { "-crf", vp9Crf.ToString(), "-b:v", "0", "-deadline", "good", "-cpu-used", "3" });
                break;
            case "libx265":
                args.AddRange(new[] { "-preset", quality == "high" ? "medium" : "fast", "-crf", hevcCrf.ToString() });
                break;
            default:
                args.AddRange(new[] { "-preset", quality == "high" ? "medium" : "veryfast", "-crf", h264Crf.ToString() });
                break;
        }

        if (encoder.Family == "hevc")
        {
            args.AddRange(new[] { "-tag:v", "hvc1" });
        }
        return args;
    }

    private static async Task<IReadOnlyList<VideoEncoderCapability>> DetectInternalAsync()
    {
        List<VideoEncoderCapability> results = new List<VideoEncoderCapability>();
        string? ffmpeg = ToolLocator.TryFindFfmpeg();
        if (ffmpeg == null)
        {
            results.Add(CpuH264);
            results.Add(CpuHevc);
            results.Add(CpuVp9);
            return results;
        }

        string listed = await QueryEncoderListAsync(ffmpeg).ConfigureAwait(false);
        List<VideoEncoderCapability> presentCandidates = HardwareCandidates
            .Where(c => listed.Contains(c.FfmpegCodec, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Task<(VideoEncoderCapability Cap, bool Works)>[] probes = presentCandidates
            .Select(async candidate => (candidate, await ProbeEncoderAsync(ffmpeg, candidate.FfmpegCodec).ConfigureAwait(false)))
            .ToArray();

        (VideoEncoderCapability Cap, bool Works)[] probeResults = await Task.WhenAll(probes).ConfigureAwait(false);
        foreach ((VideoEncoderCapability cap, bool works) in probeResults)
        {
            if (works) results.Add(cap);
        }

        results.Add(CpuH264);
        results.Add(CpuHevc);
        results.Add(CpuVp9);
        return results;
    }

    private static async Task<string> QueryEncoderListAsync(string ffmpeg)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-encoders");
            using Process p = new Process { StartInfo = psi };
            p.Start();
            using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string output = await p.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<bool> ProbeEncoderAsync(string ffmpeg, string codec)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string arg in new[]
            {
                "-hide_banner", "-loglevel", "error",
                "-f", "lavfi", "-i", "color=c=black:s=256x256:r=30:d=0.04",
                "-frames:v", "1", "-pix_fmt", "yuv420p",
                "-c:v", codec, "-f", "null", "-"
            })
            {
                psi.ArgumentList.Add(arg);
            }

            using Process p = new Process { StartInfo = psi };
            if (!p.Start()) return false;
            using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(3.5));
            using CancellationTokenRegistration reg = cts.Token.Register(() =>
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            });
            Task<string> errTask = p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            _ = await errTask.ConfigureAwait(false);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
