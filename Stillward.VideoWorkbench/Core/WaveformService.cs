using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Stillward.VideoWorkbench;

public static class WaveformService
{
    private readonly record struct CacheKey(string FullPath, long Length, long LastWriteTicks);
    private static readonly ConcurrentDictionary<CacheKey, WaveformData> Cache = new();

    public static async Task<WaveformData> ReadWaveformAsync(string path, CancellationToken token)
    {
        string fullPath = Path.GetFullPath(path);
        FileInfo fi = new FileInfo(fullPath);
        if (!fi.Exists)
        {
            throw new FileNotFoundException("找不到音频素材。", fullPath);
        }

        CacheKey key = new CacheKey(fullPath.ToUpperInvariant(), fi.Length, fi.LastWriteTimeUtc.Ticks);
        if (Cache.TryGetValue(key, out WaveformData? cached))
        {
            return cached;
        }

        string ffmpeg = ToolLocator.FindFfmpeg();
        ProcessStartInfo startInfo = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in new[]
        {
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-i", fullPath,
            "-map", "0:a:0", "-vn",
            "-ac", "1", "-ar", "4000",
            "-f", "s16le", "pipe:1"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动本地 FFmpeg 波形读取。");
        }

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
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "素材中没有可读取的音频。" : error.Trim());
        }

        const int maxBins = 1400;
        if (peaks.Count > maxBins)
        {
            List<float> compact = new List<float>(maxBins);
            for (int bin = 0; bin < maxBins; bin++)
            {
                int first = (int)((long)bin * peaks.Count / maxBins);
                int last = Math.Max(first + 1, (int)((long)(bin + 1) * peaks.Count / maxBins));
                float peak = 0.0f;
                for (int sample = first; sample < Math.Min(last, peaks.Count); sample++)
                {
                    peak = Math.Max(peak, peaks[sample]);
                }
                compact.Add(peak);
            }
            peaks = compact;
        }

        WaveformData data = new WaveformData(peaks.ToArray(), sampleCount / 4000.0);
        if (Cache.Count > 64) Cache.Clear();
        Cache[key] = data;
        return data;
    }
}
