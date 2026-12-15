using System.Text.Json.Serialization;

namespace MegaCrit.Sts2.Core.Assets;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TpSheetData))]
[JsonSerializable(typeof(TpSheetTexture))]
[JsonSerializable(typeof(TpSheetSprite))]
[JsonSerializable(typeof(TpSheetRect))]
[JsonSerializable(typeof(TpSheetSize))]
internal sealed partial class TpSheetSerializerContext : JsonSerializerContext
{
}
