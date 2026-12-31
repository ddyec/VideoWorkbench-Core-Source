using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stillward.VideoWorkbench;

public sealed record JobRequest(
    string Operation,
    List<string> Inputs,
    string? Secondary,
    string Output,
    JsonElement Options);

public sealed record JobProgress(
    int Percent,
    string Title,
    string Detail,
    string Stage,
    double? SpeedRatio = null,
    double? Fps = null,
    double? EtaSeconds = null,
    long? OutputSizeBytes = null);

public sealed record JobResult(
    bool Success,
    string Title,
    string Detail,
    string? Output,
    IReadOnlyList<string>? Outputs = null,
    double ElapsedSeconds = 0.0,
    long InputTotalBytes = 0,
    long OutputTotalBytes = 0)
{
    public string FormatSizeSummary()
    {
        if (OutputTotalBytes <= 0) return string.Empty;
        string outSize = MediaInfo.FormatBytes(OutputTotalBytes);
        if (InputTotalBytes > 0)
        {
            double deltaPct = (OutputTotalBytes - InputTotalBytes) * 100.0 / InputTotalBytes;
            string sign = deltaPct >= 0 ? "+" : "";
            return $"{MediaInfo.FormatBytes(InputTotalBytes)} → {outSize} ({sign}{deltaPct:0.0}%)";
        }
        return outSize;
    }
}

public sealed record MediaInfo(
    string FilePath,
    double DurationSeconds,
    int Width,
    int Height,
    double FrameRate,
    string VideoCodec,
    string AudioCodec,
    int AudioChannels,
    int AudioSampleRate,
    long BitrateBps,
    long FileSizeBytes,
    bool HasVideo,
    bool HasAudio,
    int RotationDegrees,
    string FormatName)
{
    public int DisplayWidth => (Math.Abs(RotationDegrees) % 180 == 90 && Height > 0) ? Height : Width;
    public int DisplayHeight => (Math.Abs(RotationDegrees) % 180 == 90 && Width > 0) ? Width : Height;

    public string FormatCompactSummary()
    {
        List<string> parts = new List<string>(5);
        if (HasVideo && DisplayWidth > 0 && DisplayHeight > 0)
        {
            string fpsPart = FrameRate > 0.5 ? $" · {FrameRate:0.##} fps" : "";
            parts.Add($"{DisplayWidth}×{DisplayHeight}{fpsPart}");
        }
        if (DurationSeconds > 0.0)
        {
            parts.Add(FormatDuration(DurationSeconds));
        }
        if (HasVideo && !string.IsNullOrWhiteSpace(VideoCodec))
        {
            parts.Add(VideoCodec.ToUpperInvariant());
        }
        if (HasAudio)
        {
            string ch = AudioChannels switch
            {
                1 => "单声道",
                2 => "立体声",
                > 2 => $"{AudioChannels}声道",
                _ => "音频"
            };
            string codec = string.IsNullOrWhiteSpace(AudioCodec) ? "音频" : AudioCodec.ToUpperInvariant();
            parts.Add($"{codec} {ch}");
        }
        else if (HasVideo)
        {
            parts.Add("无音轨");
        }
        if (FileSizeBytes > 0)
        {
            parts.Add(FormatBytes(FileSizeBytes));
        }
        return parts.Count > 0 ? string.Join("  |  ", parts) : Path.GetFileName(FilePath);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unitIndex = 0;
        while (value >= 1024.0 && unitIndex < units.Length - 1)
        {
            value /= 1024.0;
            unitIndex++;
        }
        return unitIndex == 0
            ? $"{bytes} B"
            : string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1}", value, units[unitIndex]);
    }

    public static string FormatDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0.0) seconds = 0.0;
        TimeSpan t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1.0
            ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100:0}"
            : $"{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100:0}";
    }
}

public sealed record VideoEncoderCapability(
    string Id,
    string DisplayName,
    string FfmpegCodec,
    string Family,
    string Vendor,
    bool IsHardware);

public sealed record WaveformData(float[] Peaks, double DurationSeconds)
{
    public float Peak => Peaks.Length == 0 ? 0.0f : Peaks.Max();
}

public sealed class TextLayerItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Text { get; set; } = "示例文字";
    public double StartSeconds { get; set; } = 0.0;
    public double EndSeconds { get; set; } = 5.0;
    public int X { get; set; } = 60;
    public int Y { get; set; } = 60;
    public int FontSize { get; set; } = 44;
    public string FontFamily { get; set; } = TextFontCatalog.DefaultId;
    public string TextColor { get; set; } = "#FFFFFF";
    public int OutlineWidth { get; set; } = 2;
    public bool BoxEnabled { get; set; } = false;
    public string BoxColor { get; set; } = "#000000";
    public double BoxOpacity { get; set; } = 0.55;
    public double FadeSeconds { get; set; } = 0.0;

    public TextLayerItem Clone() => new TextLayerItem
    {
        Id = Guid.NewGuid().ToString("N")[..8],
        Text = Text,
        StartSeconds = StartSeconds,
        EndSeconds = EndSeconds,
        X = X,
        Y = Y,
        FontSize = FontSize,
        FontFamily = FontFamily,
        TextColor = TextColor,
        OutlineWidth = OutlineWidth,
        BoxEnabled = BoxEnabled,
        BoxColor = BoxColor,
        BoxOpacity = BoxOpacity,
        FadeSeconds = FadeSeconds
    };
}

public sealed class EraseRegionItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Mode { get; set; } = "blur"; // blur, mosaic, delogo, cover
    public double StartSeconds { get; set; } = 0.0;
    public double EndSeconds { get; set; } = 10.0;
    public int X { get; set; } = 40;
    public int Y { get; set; } = 40;
    public int Width { get; set; } = 240;
    public int Height { get; set; } = 90;
    public int Strength { get; set; } = 12;
    public string CoverColor { get; set; } = "#000000";

    public EraseRegionItem Clone() => new EraseRegionItem
    {
        Id = Guid.NewGuid().ToString("N")[..8],
        Mode = Mode,
        StartSeconds = StartSeconds,
        EndSeconds = EndSeconds,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        Strength = Strength,
        CoverColor = CoverColor
    };
}

public sealed class TrimSegmentItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "片段";
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
}

public enum QueuedJobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

public sealed class QueuedJob
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string Operation { get; init; } = "";
    public string OperationLabel { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public JobRequest Request { get; init; } = null!;
    public QueuedJobStatus Status { get; set; } = QueuedJobStatus.Queued;
    public JobProgress Progress { get; set; } = new JobProgress(0, "等待执行", "排队中", "queued");
    public JobResult? Result { get; set; }
    public DateTimeOffset EnqueuedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

public sealed class AppSettings
{
    public int ThemeIndex { get; set; } = 0; // 0 = Default, 1 = Light, 2 = Dark
    public string PreferredEncoderId { get; set; } = "auto";
    public string DefaultQualityPreset { get; set; } = "balanced"; // high, balanced, compact
    public int MaxConcurrentJobs { get; set; } = 1;
    public bool UseCustomOutputDirectory { get; set; } = false;
    public string CustomOutputDirectory { get; set; } = "";
    public bool KeepMediaOnToolSwitch { get; set; } = true;
    public bool AutoOpenFolderOnComplete { get; set; } = false;
    public string CustomFfmpegPath { get; set; } = "";
    public List<string> RecentFiles { get; set; } = new List<string>();
}
