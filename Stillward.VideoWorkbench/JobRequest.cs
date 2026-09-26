using System.Collections.Generic;
using System.Text.Json;

namespace Stillward.VideoWorkbench;

public sealed record JobRequest(string Operation, List<string> Inputs, string? Secondary, string Output, JsonElement Options);
