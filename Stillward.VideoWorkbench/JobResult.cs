namespace Stillward.VideoWorkbench;

public sealed record JobResult(bool Success, string Title, string Detail, string? Output);
