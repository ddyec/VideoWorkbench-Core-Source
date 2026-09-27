using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Stillward.VideoWorkbench;

internal sealed record TextFontChoice(string Id, string Label, string UiFamily, string FileName);

internal static class TextFontCatalog
{
	private static readonly TextFontChoice[] FontChoices =
	{
		new("yahei", "微软雅黑", "Microsoft YaHei", "msyh.ttc"),
		new("simhei", "黑体", "SimHei", "simhei.ttf"),
		new("simsun", "宋体", "SimSun", "simsun.ttc"),
		new("segoe", "Segoe UI", "Segoe UI", "segoeui.ttf"),
		new("arial", "Arial", "Arial", "arial.ttf")
	};

	public static IReadOnlyList<TextFontChoice> Choices => FontChoices;
	public static string DefaultId => FontChoices[0].Id;

	public static bool IsAvailable(string id)
	{
		TextFontChoice? choice = FontChoices.FirstOrDefault(font => string.Equals(font.Id, id, StringComparison.Ordinal));
		return choice != null && File.Exists(GetPath(choice));
	}

	public static string ResolveAvailableId(string? requestedId)
	{
		TextFontChoice? requested = FontChoices.FirstOrDefault(font => string.Equals(font.Id, requestedId, StringComparison.Ordinal));
		if (requested != null && File.Exists(GetPath(requested))) return requested.Id;
		return FontChoices.FirstOrDefault(font => File.Exists(GetPath(font)))?.Id ?? DefaultId;
	}

	public static string GetUiFamily(string id)
	{
		string resolvedId = ResolveAvailableId(id);
		return FontChoices.First(font => string.Equals(font.Id, resolvedId, StringComparison.Ordinal)).UiFamily;
	}

	public static string? GetFontFilePath(string? requestedId)
	{
		string resolvedId = ResolveAvailableId(requestedId);
		TextFontChoice choice = FontChoices.First(font => string.Equals(font.Id, resolvedId, StringComparison.Ordinal));
		string path = GetPath(choice);
		return File.Exists(path) ? path : null;
	}

	private static string GetPath(TextFontChoice choice)
	{
		string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
		return Path.Combine(windows, "Fonts", choice.FileName);
	}
}
