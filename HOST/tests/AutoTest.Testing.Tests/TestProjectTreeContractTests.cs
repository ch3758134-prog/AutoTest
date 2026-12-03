using System.IO;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Testing.Tests;

/// <summary>The TEST folder tree is the single formal production order.</summary>
public sealed class TestProjectTreeContractTests
{
    [Fact]
    public void NestedFoldersAndCasesHaveOneDepthFirstProductionOrder()
    {
        var functions = Guid.NewGuid();
        var fault = Guid.NewGuid();
        var nested = Guid.NewGuid();
        var a = new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(),
            "准备功能测试", functions, 1);
        var b = new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(),
            "故障诊断", nested, 0);
        var c = new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(),
            "中间用例", functions, 2);
        var d = new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(),
            "末尾清理", null, 50);
        var project = TestProjectDocument.Create("功能/故障 TEST") with
        {
            Folders =
            [
                new(functions, null, "功能", 0),
                new(fault, null, "故障", 10),
                new(nested, fault, "诊断细项", 0)
            ],
            // Resource order is deliberately different from the tree.
            Packages = [d, c, b, a]
        };
        project.Validate();
        Assert.Equal(new[] { a.ItemId, c.ItemId, b.ItemId, d.ItemId },
            project.OrderedExecutionEntries().Select(x => x.ItemId).ToArray());
        Assert.Equal(new[] { a.ItemId, c.ItemId, b.ItemId, d.ItemId },
            project.AutomaticRunEntries().Select(x => x.ItemId).ToArray());
        var roundTrip = TestProjectCodec.Decode(TestProjectCodec.Encode(project));
        Assert.Equal(3, roundTrip.Folders.Count);
        Assert.Equal(project.AutomaticRunEntries().Select(x => x.ItemId),
            roundTrip.AutomaticRunEntries().Select(x => x.ItemId));
    }

    [Fact]
    public void FolderCycleAndDanglingCaseCannotSilentlyDropProductionSteps()
    {
        var left = Guid.NewGuid();
        var right = Guid.NewGuid();
        var project = TestProjectDocument.Create("Invalid tree") with
        {
            Folders =
            [
                new(left, right, "A", 0),
                new(right, left, "B", 0)
            ],
            Packages = [new(Guid.NewGuid(), Guid.NewGuid(), "case", left, 0)]
        };
        Assert.Throws<InvalidDataException>(project.Validate);
        var orphan = TestProjectDocument.Create("Orphan") with
        {
            Packages = [new(Guid.NewGuid(), Guid.NewGuid(), "case",
                Guid.NewGuid(), 0)]
        };
        Assert.Throws<InvalidDataException>(orphan.Validate);
    }

    [Fact]
    public void IncompatibleSchemaIsRejectedInsteadOfUpgradedOrRebuilt()
    {
        var current = TestProjectDocument.Create("Current");
        Assert.Equal(TestProjectDocument.CurrentSchema, current.SchemaVersion);
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Encode(current with { SchemaVersion =
                TestProjectDocument.CurrentSchema - 1 }));
    }
}
