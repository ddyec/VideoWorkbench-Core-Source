using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Stillward.VideoWorkbench;

public static class OutputPathHelper
{
    public static string SuggestOutputPath(
        string? primaryInput,
        string operation,
        string extension,
        IEnumerable<string>? reservedPaths = null)
    {
        AppSettings settings = AppSettingsStore.Current;
        string normalizedExt = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();

        string baseDir;
        if (settings.UseCustomOutputDirectory && !string.IsNullOrWhiteSpace(settings.CustomOutputDirectory))
        {
            baseDir = settings.CustomOutputDirectory;
        }
        else if (!string.IsNullOrWhiteSpace(primaryInput))
        {
            baseDir = Path.GetDirectoryName(Path.GetFullPath(primaryInput))
                ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }
        else
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        string stem = !string.IsNullOrWhiteSpace(primaryInput)
            ? Path.GetFileNameWithoutExtension(primaryInput)
            : "Stillward";

        string suffix = operation switch
        {
            "extract" => "audio",
            "replace" => "audio-mix",
            "denoise" => "clean",
            "trim" => "clip",
            "merge" => "merged",
            "text" => "text",
            "erase" => "masked",
            "compress" => normalizedExt == ".gif" ? "animated" : "compressed",
            "transform" => "edited",
            "snapshot" => "frame",
            _ => operation
        };

        string cleanStem = SanitizeFileName($"{stem}-{suffix}");
        HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(primaryInput))
        {
            reserved.Add(Path.GetFullPath(primaryInput));
        }
        if (reservedPaths != null)
        {
            foreach (string path in reservedPaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    reserved.Add(Path.GetFullPath(path));
                }
            }
        }

        string candidate = Path.Combine(baseDir, cleanStem + normalizedExt);
        int counter = 2;
        while (File.Exists(candidate) || reserved.Contains(Path.GetFullPath(candidate)))
        {
            candidate = Path.Combine(baseDir, $"{cleanStem}_{counter}{normalizedExt}");
            counter++;
        }
        return candidate;
    }

    public static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        string cleaned = new string(chars).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "output" : cleaned;
    }
}
