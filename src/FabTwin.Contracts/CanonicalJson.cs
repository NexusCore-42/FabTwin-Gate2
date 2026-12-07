using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FabTwin.Contracts;

public static class CanonicalJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static byte[] Serialize<T>(T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            WriteElement(writer, JsonSerializer.SerializeToElement(value, Options));
        return buffer.WrittenSpan.ToArray();
    }

    public static T Deserialize<T>(ReadOnlySpan<byte> value) =>
        JsonSerializer.Deserialize<T>(value, Options) ?? throw new JsonException("A JSON value is required.");

    public static T Deserialize<T>(JsonElement value) =>
        value.Deserialize<T>(Options) ?? throw new JsonException("A JSON value is required.");

    public static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(Serialize(value)));

    private static void WriteElement(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                string? previous = null;
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (string.Equals(previous, property.Name, StringComparison.Ordinal))
                        throw new JsonException($"Duplicate JSON property '{property.Name}'.");
                    previous = property.Name;
                    writer.WritePropertyName(property.Name);
                    WriteElement(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                    WriteElement(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                if (value.TryGetInt64(out long integer))
                    writer.WriteNumberValue(integer);
                else if (value.TryGetUInt64(out ulong unsigned))
                    writer.WriteNumberValue(unsigned);
                else
                    writer.WriteRawValue(NormalizeNumber(value.GetRawText()));
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static string NormalizeNumber(string token)
    {
        // Keep the exact coefficient so JSON numbers never pass through binary floating-point.
        ReadOnlySpan<char> number = token;
        bool negative = number[0] == '-';
        if (negative)
            number = number[1..];
        int exponentIndex = number.IndexOfAny('e', 'E');
        BigInteger exponent = exponentIndex < 0
            ? BigInteger.Zero
            : BigInteger.Parse(number[(exponentIndex + 1)..], CultureInfo.InvariantCulture);
        ReadOnlySpan<char> coefficient = exponentIndex < 0 ? number : number[..exponentIndex];
        int dot = coefficient.IndexOf('.');
        string digits = dot < 0 ? coefficient.ToString() : string.Concat(coefficient[..dot], coefficient[(dot + 1)..]);
        if (dot >= 0)
            exponent -= coefficient.Length - dot - 1;
        digits = digits.TrimStart('0');
        if (digits.Length == 0)
            return "0";

        string significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length;
        string sign = negative ? "-" : "";
        BigInteger point = exponent + significant.Length;
        if (exponent >= 0 && point <= 20)
            return sign + significant + new string('0', (int)exponent);
        if (exponent < 0 && point > 0)
            return sign + significant.Insert((int)point, ".");
        if (point <= 0 && point >= -6)
            return sign + "0." + new string('0', (int)-point) + significant;

        string mantissa = significant.Length == 1 ? significant : significant.Insert(1, ".");
        return sign + mantissa + "e" + (point - 1).ToString(CultureInfo.InvariantCulture);
    }
}
