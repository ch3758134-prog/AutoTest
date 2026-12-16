using AutoTest.Specialists.Flash;
using Xunit;

namespace AutoTest.Specialists.Tests.Flash;

public sealed class FlashCoreAssemblyBoundaryTests
{
    [Theory]
    [InlineData(128 * 1024 + 1, 128 * 1024)]
    [InlineData(16 * 1024 * 1024 + 1, 16 * 1024 * 1024)]
    [InlineData(32 * 1024 * 1024 + 1, 32 * 1024 * 1024)]
    public async Task FlashProfileDllAndFirmwareShareActualBoundedDiskReaders(
        int fileBytes, int maximum)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-flash-input-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            using (var file = File.Create(path))
                file.SetLength(fileBytes);
            var type = typeof(FirmwareSelectionService).Assembly.GetType(
                "AutoTest.Specialists.Flash.FlashFileReader", throwOnError: true)!;
            var flags = System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic;
            var read = type.GetMethod("Read", flags);
            var readAsync = type.GetMethod("ReadAsync", flags);
            Assert.NotNull(read);
            Assert.NotNull(readAsync);
            var synchronous = Assert.Throws<System.Reflection.TargetInvocationException>(
                () => read!.Invoke(null, [path, maximum]));
            Assert.IsType<InvalidDataException>(synchronous.InnerException);
            var pending = (Task<byte[]>)readAsync!.Invoke(
                null, [path, maximum, CancellationToken.None])!;
            await Assert.ThrowsAsync<InvalidDataException>(() => pending);
            Assert.Equal(fileBytes, new FileInfo(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FlashProtocolAndFixedSafetyResourceAreOwnedBySpecialists()
    {
        var assembly = typeof(CanToolFlashJob).Assembly;
        Assert.Equal("AutoTest.Specialists", assembly.GetName().Name);
        Assert.Contains("AutoTest.Specialists.Flash.FixedSafetyFileGzip",
            assembly.GetManifestResourceNames());

        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("AutoTest.FlashLab", references);
        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.DoesNotContain("PresentationFramework", references);
        Assert.DoesNotContain("PresentationCore", references);
        Assert.DoesNotContain("WindowsBase", references);
    }

    [Theory]
    [InlineData("747", 0x747u)]
    [InlineData("0x18DA50F1", 0x18DA50F1u)]
    public void SharedHexParserAcceptsDocumentedCanIdForms(string text, uint expected)
    {
        Assert.Equal(expected, FlashValueParser.ParseHexUInt(text, "CAN ID"));
    }

    [Fact]
    public void SharedHexParserRejectsMissingAndNonHexValues()
    {
        Assert.Throws<FormatException>(() => FlashValueParser.ParseHexUInt("", "CAN ID"));
        Assert.Throws<FormatException>(() => FlashValueParser.ParseHexUInt("0xGG", "CAN ID"));
    }
}
