using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stillward.VideoWorkbench;

public static class JsonOptions
{
	public static readonly JsonSerializerOptions Default = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		PropertyNameCaseInsensitive = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};
}
