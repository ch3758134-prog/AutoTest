using System.IO;
using System.Security.Cryptography;

namespace AutoTest.Specialists.Flash;

public sealed record FirmwareSelection(string FileName,string Format,long Bytes,
    int Segments,ulong Start,ulong EndExclusive,string Sha256,string AddressRanges)
{
    public string Summary => $"{FileName} | {Format} | {Bytes:N0} 字节 / {Segments} 段 | "+
        $"0x{Start:X8}..0x{EndExclusive-1:X8} | SHA256={Sha256}";
}

public static class FirmwareSelectionService
{
    /// <summary>Offline-only, strict image parsing. No flash commands or implicit EEPROM writes.</summary>
    public static FirmwareSelection Load(string filename,string? binBaseAddress,
        IFlashParameterSource? configuration = null)
    {
        var path=Path.GetFullPath(filename);
        var info=new FileInfo(path);
        if(!info.Exists) throw new FileNotFoundException("固件文件不存在。",path);
        if(info.Length<=0 || info.Length>32L*1024*1024)
            throw new FormatException("固件文件必须非空且不超过32MiB原始文件上限。");
        byte[] data=FlashFileReader.Read(path,32*1024*1024);
        string ext=Path.GetExtension(path).ToLowerInvariant();
        FirmwareImage image=ext switch
        {
            ".hex" or ".h86" => FirmwareImageParser.ParseHex(
                System.Text.Encoding.UTF8.GetString(data).TrimStart('\uFEFF')),
            ".s19" or ".s28" or ".s37" or ".sx" or ".mot" => FirmwareImageParser.ParseS19(
                System.Text.Encoding.UTF8.GetString(data).TrimStart('\uFEFF')),
            ".bin" => FirmwareImageParser.ParseBin(data,
                FlashValueParser.ParseHexUInt(binBaseAddress ?? "","BIN 起始地址")),
            _ => throw new NotSupportedException("仅支持 HEX/H86、S19/S28/S37/SX/MOT、BIN。")
        };
        ulong minimum=image.Segments.Min(x=>(ulong)x.Address);
        ulong maximum=image.Segments.Max(x=>x.EndExclusive);
        if (configuration is not null)
        {
            configuration.ValidateConfiguredRange();
            string startText = configuration.Get("FlashStartAddr");
            string endText = configuration.Get("FlashEndAddr");
            if (startText.Length > 0 && endText.Length > 0)
            {
                ulong allowedStart = FlashValueParser.ParseHexUInt(startText, "FlashStartAddr");
                ulong allowedEndExclusive =
                    (ulong)FlashValueParser.ParseHexUInt(endText, "FlashEndAddr") + 1UL;
                if (image.Segments.Any(x =>
                        x.Address < allowedStart || x.EndExclusive > allowedEndExclusive))
                    throw new FormatException(
                        "镜像地址段超出当前配置的 Flash 起止边界，拒绝继续。");
            }
        }
        string ranges=string.Join("  |  ",image.Segments.Select(x=>
            $"0x{x.Address:X8}..0x{x.EndExclusive-1:X8} ({x.Data.Length:N0}B)"));
        return new(Path.GetFileName(path),image.Format,image.ByteCount,image.Segments.Length,
            minimum,maximum,Convert.ToHexString(SHA256.HashData(data)),ranges);
    }
}


/// <summary>
/// Shared strict offline FLASH file boundary. It reads only a declared,
/// bounded source image, including after a file is replaced or grows while
/// under inspection. No input is authorized for hardware on size alone.
/// </summary>
internal static class FlashFileReader
{
    internal const int MaximumFirmwareBytes = 32 * 1024 * 1024;
    internal const int MaximumProfileBytes = 128 * 1024;
    internal const int MaximumKeyLibraryBytes = 16 * 1024 * 1024;

    internal static byte[] Read(string path, int maximumBytes)
    {
        using var input = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.SequentialScan);
        if (input.Length is < 1 || input.Length > maximumBytes)
            throw new InvalidDataException(
                "烧录输入文件为空或超出大小上限：" + Path.GetFileName(path));
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidDataException(
                "烧录输入在读取期间发生增长：" + Path.GetFileName(path));
        return bytes;
    }

    internal static async Task<byte[]> ReadAsync(
        string path, int maximumBytes, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is < 1 || input.Length > maximumBytes)
            throw new InvalidDataException(
                "烧录输入文件为空或超出大小上限：" + Path.GetFileName(path));
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes.AsMemory(), ct);
        var extra = new byte[1];
        if (await input.ReadAsync(extra.AsMemory(), ct) != 0)
            throw new InvalidDataException(
                "烧录输入在读取期间发生增长：" + Path.GetFileName(path));
        return bytes;
    }
}
