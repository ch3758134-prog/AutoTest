using System.IO;
using System.Text;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProductionTestCurrentDefinitionTests
{
    [Fact]
    public void FormalOrderIncludesOnlyPersistentlyEnabledInvocations()
    {
        var asset = Guid.NewGuid();
        var a = new TestProjectEntry(Guid.NewGuid(), asset, "驻车", Enabled: true);
        var b = new TestProjectEntry(Guid.NewGuid(), asset, "驻车复检", Enabled: false);
        var c = new TestProjectEntry(Guid.NewGuid(), asset, "释放", Enabled: true);
        var project = TestProjectDocument.Create("正式 TEST") with { Packages = [a, b, c] };
        Assert.Equal(new[] { a.ItemId, c.ItemId },
            project.AutomaticRunEntries().Select(x => x.ItemId).ToArray());
        Assert.Equal(new[] { a.ItemId, b.ItemId, c.ItemId },
            project.OrderedExecutionEntries().Select(x => x.ItemId).ToArray());
        var reopened = TestProjectCodec.Decode(TestProjectCodec.Encode(project));
        Assert.False(reopened.Packages[1].Enabled);
        Assert.Equal(TestProjectDocument.CurrentSchema, reopened.SchemaVersion);
    }

    [Fact]
    public void UnsupportedLegacyInvocationPropertiesAreNotAcceptable()
    {
        var input = TestProjectDocument.Create("TEST") with
        {
            Packages = [new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(), "驻车")]
        };
        var json = Encoding.UTF8.GetString(TestProjectCodec.Encode(input));
        var legacy = json.Replace("\"DisplayName\": \"驻车\"",
            "\"DisplayName\": \"驻车\", \"PackageSha256\": \"old\"");
        Assert.NotEqual(json, legacy);
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Decode(Encoding.UTF8.GetBytes(legacy)));
    }
}
