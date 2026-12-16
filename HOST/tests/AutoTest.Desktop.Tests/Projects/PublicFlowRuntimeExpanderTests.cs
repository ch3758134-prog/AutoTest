using System.Collections.Immutable;
using AutoTest.Desktop.Projects;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class PublicFlowRuntimeExpanderTests
{
    private static StepNode Call(AssetEntryPin pin) =>
        StepNode.Create("CallPublicFlow", "执行共享动作")
            .WithProperty("flowAssetId", pin.Id.ToString("D"))
            .WithProperty("flowRevision", pin.Revision.ToString(
                System.Globalization.CultureInfo.InvariantCulture))
            .WithProperty("flowSha", pin.Sha);

    private sealed record AssetEntryPin(Guid Id, int Revision, string Sha);

    [Fact]
    public async Task ReusedFlowCompilesIntoOneInterpreterWithIndependentStableStepIds()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-runflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var created = await workspace.CreatePublicFlowAsync("公共动作");
            var opened = await workspace.OpenPublicFlowEditorAsync(created.Id);
            var value = StepNode.Create("SetVariable", "私有变量")
                .WithProperty("variable", "sample")
                .WithProperty("value", "7");
            var assert = StepNode.Create("Expect", "检查本地变量")
                .WithProperty("left", "$sample")
                .WithProperty("operator", "==")
                .WithProperty("right", "7");
            var saved = await workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with
                {
                    Body = ImmutableArray.Create(value, assert)
                });
            var pin = new AssetEntryPin(created.Id.Value,
                saved.AssetRevision, saved.FileHash);
            var source = TestDocument.Create("正式用例");
            var first = Call(pin);
            var second = Call(pin);
            source = source with
            {
                Phases = source.Phases.SetItem(TestPhase.Test, [first, second])
            };
            var archivedFlowAssets = new List<Guid>();
            var actual = PublicFlowRuntimeExpander.Expand(workspace.Current!, source,
                reference => archivedFlowAssets.Add(reference.Id.Value));
            var again = PublicFlowRuntimeExpander.Expand(workspace.Current!, source);
            Assert.Equal(new[] { created.Id.Value }, archivedFlowAssets);
            Assert.Equal(TestDocumentCodec.Serialize(actual),
                TestDocumentCodec.Serialize(again));
            var blocks = actual.Get(TestPhase.Test);
            Assert.Equal(2, blocks.Length);
            Assert.All(blocks, b => Assert.Equal("Sequence", b.Type));
            Assert.All(blocks, b => Assert.Equal(saved.FileHash,
                b.Properties["sourceFlowSha256"], ignoreCase: true));
            Assert.Equal(first.Id, blocks[0].Id);
            Assert.Equal(second.Id, blocks[1].Id);
            var left = blocks[0].Slots["body"];
            var right = blocks[1].Slots["body"];
            Assert.NotEqual(left[0].Id, right[0].Id);
            Assert.NotEqual(left[0].Properties["variable"],
                right[0].Properties["variable"]);
            Assert.Equal("$" + left[0].Properties["variable"],
                left[1].Properties["left"]);
            Assert.Equal("$" + right[0].Properties["variable"],
                right[1].Properties["left"]);
            var plan = new PlanCompiler().Prepare(actual, allowRealOperations: true);
            Assert.True(plan.Diagnostics.IsEmpty, string.Join("; ", plan.Diagnostics));
            Assert.Contains("公共流程尚未展开",
                string.Join("; ", new PlanCompiler().Prepare(source,
                    allowRealOperations: true).Diagnostics));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RepeatedCanFlowUsesTwoAliasesInTheSameRealTestResourceScope()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-flow-mapping-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var asset = await workspace.CreatePublicFlowAsync("公共 CAN 动作");
            var opened = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var mapping = new TestTargetMapping("frame", TestTargetKind.RawCan,
                default, 0, "", AutoTest.Contracts.BusRole.DutCan, 0x123);
            var written = StepNode.Create("Write", "发送 ECU CAN")
                .WithProperty("target", "frame")
                .WithProperty("value", "00 00 00 00 00 00 00 00")
                .WithProperty("periodMs", "0")
                .WithProperty("durationMs", "0");
            var saved = await workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with
                {
                    Body = [written],
                    Mappings = ImmutableArray.Create(mapping)
                });
            var pin = new AssetEntryPin(asset.Id.Value,
                saved.AssetRevision, saved.FileHash);
            var source = TestDocument.Create("CASE");
            source = source with
            {
                Phases = source.Phases.SetItem(TestPhase.Test, [Call(pin), Call(pin)])
            };
            var expanded = PublicFlowRuntimeExpander.Expand(workspace.Current!, source);
            Assert.Equal(2, expanded.Mappings.Length);
            Assert.Equal(2, expanded.Mappings.Select(x => x.Name).Distinct().Count());
            Assert.Equal(2, TestRunStepScope.RequiredMappings(expanded).Count);
            Assert.All(expanded.Get(TestPhase.Test), wrapper =>
            {
                var step = Assert.Single(wrapper.Slots["body"]);
                Assert.Equal("Write", step.Type);
                Assert.Contains(expanded.Mappings,
                    x => x.Name == step.Properties["target"]);
            });
            var plan = new PlanCompiler().Prepare(expanded, allowRealOperations: true);
            Assert.True(plan.Diagnostics.IsEmpty, string.Join("; ", plan.Diagnostics));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void DisabledFlowCallDoesNotRequireAResourceOrAuthorizePhysicalWork()
    {
        var source = TestDocument.Create("disabled") with { };
        var notPinned = StepNode.Create("CallPublicFlow", "不用执行的草稿")
            .WithProperty("enabled", "false");
        source = source with
        {
            Phases = source.Phases.SetItem(TestPhase.Test, [notPinned])
        };
        Assert.DoesNotContain("CallPublicFlow",
            string.Join("; ", new PlanCompiler().Prepare(source,
                allowRealOperations: true).Diagnostics));
        Assert.Empty(TestRunStepScope.RequiredMappings(source));
        Assert.False(TestRunStepScope.RequiresPhysicalWrite(source));
    }

    [Fact]
    public async Task ExternalMutationAndRevisionChangeInvalidatePinnedFlow()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-runflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var asset = await workspace.CreatePublicFlowAsync("输出");
            var flow = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var pinned = new AssetEntryPin(asset.Id.Value,
                flow.AssetRevision, flow.FileHash);
            var source = TestDocument.Create("CASE") with
            {
                Phases = TestDocument.Create("unused").Phases
            };
            source = source with
            {
                Phases = source.Phases.SetItem(TestPhase.Test, [Call(pinned)])
            };
            Assert.Single(PublicFlowRuntimeExpander
                .Expand(workspace.Current!, source).Get(TestPhase.Test));
            var newer = await workspace.SavePublicFlowEditorAsync(flow,
                flow.Document with
                {
                    Body = [StepNode.Create("Wait").WithProperty("milliseconds", "1")]
                });
            Assert.NotEqual(pinned.Revision, newer.AssetRevision);
            Assert.Throws<InvalidDataException>(() =>
                PublicFlowRuntimeExpander.Expand(workspace.Current!, source));
            var currentPin = new AssetEntryPin(asset.Id.Value,
                newer.AssetRevision, newer.FileHash);
            source = source with
            {
                Phases = source.Phases.SetItem(TestPhase.Test, [Call(currentPin)])
            };
            await File.AppendAllTextAsync(newer.FilePath, " ");
            Assert.Throws<InvalidDataException>(() =>
                PublicFlowRuntimeExpander.Expand(workspace.Current!, source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task PinnedFlowCannotReadOversizedExternalDiskMutationBeforeRealTest()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-flow-size-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var asset = await workspace.CreatePublicFlowAsync("公共动作");
            var opened = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var source = TestDocument.Create("真实用例");
            source = source with
            {
                Phases = source.Phases.SetItem(TestPhase.Test,
                    [Call(new AssetEntryPin(asset.Id.Value,
                        opened.AssetRevision, opened.FileHash))])
            };
            using (var disk = File.Create(opened.FilePath))
                disk.SetLength(8L * 1024 * 1024 + 1);
            Assert.Throws<InvalidDataException>(() =>
                PublicFlowRuntimeExpander.Expand(workspace.Current!, source));
            Assert.Equal(8L * 1024 * 1024 + 1,
                new FileInfo(opened.FilePath).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ParameterizedFlowIsNotImplicitlyBoundToOtherCaseVariables()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-runflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var asset = await workspace.CreatePublicFlowAsync("有参数流程");
            var opened = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var saved = await workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with
                {
                    Parameters =
                    [
                        new PublicFlowParameter("mode", "string", true)
                    ]
                });
            var source = TestDocument.Create("CASE");
            source = source with
            {
                Phases = source.Phases.SetItem(TestPhase.Test,
                [
                    Call(new AssetEntryPin(asset.Id.Value, saved.AssetRevision, saved.FileHash))
                ])
            };
            var ex = Assert.Throws<InvalidDataException>(() =>
                PublicFlowRuntimeExpander.Expand(workspace.Current!, source));
            Assert.Contains("输入/输出参数", ex.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
