using System.Text.Json;
using System.Text.Json.Serialization;

namespace XPost32Monitor.Models;

/// <summary>
/// meta.json publishes its file hashes as base64url ("-" and "_" instead of "+" and "/").
/// System.Text.Json only understands standard base64, so without this converter the whole
/// catalogue fails to deserialize.
/// </summary>
public sealed class Base64UrlConverter : JsonConverter<byte[]>
{
    public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var base64 = text.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');

        return Convert.FromBase64String(base64);
    }

    public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
    {
        var base64 = Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        writer.WriteStringValue(base64);
    }
}
