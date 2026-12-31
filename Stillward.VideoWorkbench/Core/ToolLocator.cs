using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Stillward.VideoWorkbench;

public static class ToolLocator
{
    public static string FindFfmpeg(string? customPath = null)
    {
        string? configured = (!string.IsNullOrWhiteSpace(customPath)
            ? customPath
            : AppSettingsStore.Current.CustomFfmpegPath)?.Trim().Trim('"');

        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured)) return Path.GetFullPath(configured);
            string nested = Path.Combine(configured, "ffmpeg.exe");
            if (File.Exists(nested)) return Path.GetFullPath(nested);
        }

        string? found = CandidatePaths("ffmpeg.exe").FirstOrDefault(File.Exists);
        if (found != null) return found;

        throw new FileNotFoundException("未找到 FFmpeg。请将 ffmpeg.exe 放在程序旁的 tools 文件夹、加入系统 PATH，或在设置中手动指定路径。");
    }

    public static string? TryFindFfmpeg(string? customPath = null)
    {
        try
        {
            return FindFfmpeg(customPath);
        }
        catch
        {
            return null;
        }
    }

    public static string? TryFindFfprobe(string? customFfmpegPath = null)
    {
        string? ffmpeg = TryFindFfmpeg(customFfmpegPath);
        if (!string.IsNullOrWhiteSpace(ffmpeg))
        {
            string? dir = Path.GetDirectoryName(ffmpeg);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                string sibling = Path.Combine(dir, "ffprobe.exe");
                if (File.Exists(sibling)) return sibling;
            }
        }
        return CandidatePaths("ffprobe.exe").FirstOrDefault(File.Exists);
    }

    public static bool IsRnnoiseAvailable(out string runtimeDirectory)
    {
        runtimeDirectory = Path.Combine(AppContext.BaseDirectory, "tools", "rnnoise");
        string[] required =
        {
            Path.Combine(runtimeDirectory, "node.exe"),
            Path.Combine(runtimeDirectory, "denoise.mjs"),
            Path.Combine(runtimeDirectory, "rnnoise.js"),
            Path.Combine(runtimeDirectory, "package.json")
        };
        return required.All(File.Exists);
    }

    public static string DescribeToolchain()
    {
        string? ffmpeg = TryFindFfmpeg();
        string? ffprobe = TryFindFfprobe();
        bool rnnoise = IsRnnoiseAvailable(out _);
        string ffmpegStatus = ffmpeg != null ? $"FFmpeg 就绪 ({Path.GetFileName(ffmpeg)})" : "未找到 FFmpeg";
        string probeStatus = ffprobe != null ? "FFprobe 就绪" : "FFprobe 缺失（降级模式）";
        string rnnoiseStatus = rnnoise ? "RNNoise AI 已安装" : "RNNoise 未安装（使用内置 FFT 降噪）";
        return $"{ffmpegStatus} · {probeStatus} · {rnnoiseStatus}";
    }

    private static IEnumerable<string> CandidatePaths(string fileName)
    {
        yield return Path.Combine(AppContext.BaseDirectory, "tools", fileName);
        yield return Path.Combine(AppContext.BaseDirectory, fileName);

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = segment.Trim().Trim('"');
            if (trimmed.Length > 0)
            {
                yield return Path.Combine(trimmed, fileName);
            }
        }
    }
}
