using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Stillward.VideoWorkbench;

public sealed record TextFontChoice(string Id, string Label, string UiFamily, string FileName);

public static class TextFontCatalog
{
    private static readonly TextFontChoice[] FontChoices =
    {
        new("yahei", "微软雅黑 (Microsoft YaHei)", "Microsoft YaHei", "msyh.ttc"),
        new("yahei-bold", "微软雅黑 粗体", "Microsoft YaHei", "msyhbd.ttc"),
        new("simhei", "黑体 (SimHei)", "SimHei", "simhei.ttf"),
        new("simsun", "宋体 (SimSun)", "SimSun", "simsun.ttc"),
        new("kaiti", "楷体 (KaiTi)", "KaiTi", "simkai.ttf"),
        new("fangsong", "仿宋 (FangSong)", "FangSong", "simfang.ttf"),
        new("dengxian", "等线 (DengXian)", "DengXian", "Deng.ttf"),
        new("dengxian-bold", "等线 粗体", "DengXian", "Dengb.ttf"),
        new("segoe", "Segoe UI", "Segoe UI", "segoeui.ttf"),
        new("segoe-bold", "Segoe UI Bold", "Segoe UI", "segoeuib.ttf"),
        new("arial", "Arial", "Arial", "arial.ttf"),
        new("arial-bold", "Arial Bold", "Arial", "arialbd.ttf"),
        new("consolas", "Consolas 等宽", "Consolas", "consola.ttf"),
        new("georgia", "Georgia", "Georgia", "georgia.ttf"),
        new("impact", "Impact 标题粗体", "Impact", "impact.ttf")
    };

    public static IReadOnlyList<TextFontChoice> Choices => FontChoices;
    public static string DefaultId => FontChoices[0].Id;

    public static bool IsAvailable(string id)
    {
        TextFontChoice? choice = FontChoices.FirstOrDefault(font => string.Equals(font.Id, id, StringComparison.OrdinalIgnoreCase));
        return choice != null && File.Exists(GetPath(choice));
    }

    public static string ResolveAvailableId(string? requestedId)
    {
        TextFontChoice? requested = FontChoices.FirstOrDefault(font => string.Equals(font.Id, requestedId, StringComparison.OrdinalIgnoreCase));
        if (requested != null && File.Exists(GetPath(requested))) return requested.Id;
        return FontChoices.FirstOrDefault(font => File.Exists(GetPath(font)))?.Id ?? DefaultId;
    }

    public static string GetUiFamily(string id)
    {
        string resolvedId = ResolveAvailableId(id);
        return FontChoices.First(font => string.Equals(font.Id, resolvedId, StringComparison.OrdinalIgnoreCase)).UiFamily;
    }

    public static bool IsBoldFont(string id)
    {
        return id.EndsWith("-bold", StringComparison.OrdinalIgnoreCase) || string.Equals(id, "impact", StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetFontFilePath(string? requestedId)
    {
        string resolvedId = ResolveAvailableId(requestedId);
        TextFontChoice choice = FontChoices.First(font => string.Equals(font.Id, resolvedId, StringComparison.OrdinalIgnoreCase));
        string path = GetPath(choice);
        return File.Exists(path) ? path : null;
    }

    private static string GetPath(TextFontChoice choice)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return Path.Combine(windows, "Fonts", choice.FileName);
    }
}
