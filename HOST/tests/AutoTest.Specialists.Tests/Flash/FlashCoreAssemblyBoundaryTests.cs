using AutoTest.Specialists.Flash;
using Xunit;

namespace AutoTest.Specialists.Tests.Flash;

public sealed class FlashCoreAssemblyBoundaryTests
{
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
