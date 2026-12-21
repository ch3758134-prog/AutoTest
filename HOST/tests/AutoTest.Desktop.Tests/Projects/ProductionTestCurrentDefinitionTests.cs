using System.IO;
using System.Text;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProductionTestCurrentDefinitionTests
{
    [Fact]
    public void FormalOrderIncludesEveryVisibleOrderedInvocation()
    {
        var asset = Guid.NewGuid();
        var a = new TestProjectEntry(Guid.NewGuid(), asset, "驻车");
        var b = new TestProjectEntry(Guid.NewGuid(), asset, "驻车复检");
        var c = new TestProjectEntry(Guid.NewGuid(), asset, "释放");
        var project = TestProjectDocument.Create("正式 TEST") with { Packages = [a, b, c] };
        Assert.Equal(new[] { a.ItemId, b.ItemId, c.ItemId },
            project.AutomaticRunEntries().Select(x => x.ItemId).ToArray());
        Assert.Equal(new[] { a.ItemId, b.ItemId, c.ItemId },
            project.OrderedExecutionEntries().Select(x => x.ItemId).ToArray());
        var reopened = TestProjectCodec.Decode(TestProjectCodec.Encode(project));
        Assert.Equal(3, reopened.AutomaticRunEntries().Count);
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
        var legacyDocument = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        legacyDocument["Packages"]!.AsArray()[0]!.AsObject()["PackageSha256"] = "old";
        var legacy = legacyDocument.ToJsonString();
        Assert.NotEqual(json, legacy);
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Decode(Encoding.UTF8.GetBytes(legacy)));
    }
}
