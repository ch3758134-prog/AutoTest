using System.Globalization;
using System.Numerics;
using System.Text;
using AutoTest.Specialists.Uds.Workbench;

namespace AutoTest.Specialists.Uds;

public sealed record UdsDecodedField(Guid Id, string Name, string Kind, string Unit,
    string? Value, string? Error);

/// <summary>Explicit byte ranges in a correlated positive response. Text is
/// decoded exactly as received, including whitespace and case.</summary>
public static class UdsResponseFields
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public static void Validate(IReadOnlyList<UdsResponseField>? fields)
    {
        if (fields is null) return;
        if (fields.Count > 64) throw new InvalidDataException("响应字段最多 64 个。");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            if (f is null || f.Id == Guid.Empty || !ids.Add(f.Id) ||
                string.IsNullOrWhiteSpace(f.Name) || !names.Add(f.Name) ||
                f.Name.Length > 100 || f.Unit is null || f.Unit.Length > 40 ||
                f.Offset < 0 || f.Length < 1 || f.Offset > 4095 - f.Length ||
                f.Kind is not ("Bytes" or "Ascii" or "Utf8" or "UInt" or "Int") ||
                f.ByteOrder is not ("BigEndian" or "LittleEndian") ||
                f.Kind is "UInt" or "Int" && f.Length > 8 ||
                f.Kind is not ("UInt" or "Int") && f.ByteOrder != "BigEndian")
                throw new InvalidDataException("响应字段名称、类型、字节范围或字节序无效。");
        }
    }

    public static IReadOnlyList<UdsDecodedField> Decode(IReadOnlyList<UdsResponseField>? fields,
        ReadOnlySpan<byte> positiveResponse)
    {
        Validate(fields);
        if (fields is null) return [];
        var result = new List<UdsDecodedField>();
        foreach (var f in fields)
        {
            string? value = null, error = null;
            if (f.Offset > positiveResponse.Length - f.Length)
                error = "响应长度不足。";
            else
            {
                var bytes = positiveResponse.Slice(f.Offset, f.Length);
                try
                {
                    value = f.Kind switch
                    {
                        "Bytes" => Convert.ToHexString(bytes),
                        "Ascii" => bytes.ContainsAnyInRange((byte)128, byte.MaxValue)
                            ? throw new DecoderFallbackException() : Encoding.ASCII.GetString(bytes),
                        "Utf8" => Utf8.GetString(bytes),
                        "UInt" or "Int" => new BigInteger(bytes, isUnsigned: f.Kind == "UInt",
                            isBigEndian: f.ByteOrder == "BigEndian").ToString(CultureInfo.InvariantCulture),
                        _ => throw new InvalidDataException("未知响应字段类型。")
                    };
                }
                catch (DecoderFallbackException) { error = "响应字节不符合声明的文本编码。"; }
            }
            result.Add(new(f.Id, f.Name, f.Kind, f.Unit, value, error));
        }
        return result;
    }
}
