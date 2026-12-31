using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Stillward.VideoWorkbench;

public static class AppSettingsStore
{
    private static readonly object Sync = new object();
    private static AppSettings? cached;

    public static string SettingsPath
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = AppContext.BaseDirectory;
            }
            return Path.Combine(root, "Stillward.VideoWorkbench", "settings.json");
        }
    }

    public static AppSettings Current
    {
        get
        {
            lock (Sync)
            {
                return cached ??= LoadInternal();
            }
        }
    }

    public static AppSettings Load()
    {
        lock (Sync)
        {
            cached = LoadInternal();
            return cached;
        }
    }

    public static void Save(AppSettings settings)
    {
        lock (Sync)
        {
            settings.MaxConcurrentJobs = Math.Clamp(settings.MaxConcurrentJobs, 1, 2);
            settings.ThemeIndex = Math.Clamp(settings.ThemeIndex, 0, 2);
            settings.RecentFiles = settings.RecentFiles
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
            cached = settings;
            try
            {
                string? dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                string temp = SettingsPath + ".tmp";
                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonOptions.Default)
                {
                    WriteIndented = true
                });
                File.WriteAllText(temp, json);
                File.Move(temp, SettingsPath, overwrite: true);
            }
            catch
            {
                // Ignore persistence write errors so app remains functional in restricted environments.
            }
        }
    }

    public static void AddRecentFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        AppSettings settings = Current;
        settings.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        settings.RecentFiles.Insert(0, path);
        if (settings.RecentFiles.Count > 12) settings.RecentFiles.RemoveRange(12, settings.RecentFiles.Count - 12);
        Save(settings);
    }

    private static AppSettings LoadInternal()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions.Default);
                if (loaded != null)
                {
                    loaded.MaxConcurrentJobs = Math.Clamp(loaded.MaxConcurrentJobs, 1, 2);
                    loaded.ThemeIndex = Math.Clamp(loaded.ThemeIndex, 0, 2);
                    loaded.RecentFiles ??= new();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall through to defaults.
        }
        return new AppSettings();
    }
}
