using System.Collections.Immutable;
using System.Text.Json;
using AutoTest.Desktop.Projects;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class PublicFlowTypedExecutionTests
{
    // No device implementation is supplied. Any physical access fails the test.
    private sealed class NoDevice : ITestSignalPort, ITestActuationPort, ITestWavePort
    {
        public Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
            TimeSpan timeout, TimeSpan maxAge, CancellationToken ct) => throw new InvalidOperationException("Unexpected device access");
        public IAsyncEnumerable<TestSignalResult> ObserveAsync(TestTargetMapping target,
            CancellationToken ct)
        => throw new InvalidOperationException("Unexpected device access");
        public ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target, string action, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected device access");
        public ValueTask CleanupAsync(CancellationToken ct) => ValueTask.CompletedTask;
        Task ITestWavePort.CleanupAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StartAsync(TestTargetMapping target, string captureKey, int durationMs, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected device access");
        public Task<TestWaveResult> StopAsync(string key, CancellationToken ct) => throw new InvalidOperationException("Unexpected device access");
        public Task<TestWaveResult> AnalyzeAsync(string key, string reference, double tolerance, double coverage, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected device access");
    }

    [Fact]
    public async Task TypedCallsHaveIndependentInputsAndReturnOnlyDeclaredOutputs()
    {
        var root = Directory.CreateTempSubdirectory("autotest-typed-flow-").FullName;
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var asset = await workspace.CreatePublicFlowAsync("计算");
            var session = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var assign = StepNode.Create("SetVariable").WithProperty("variable", "result").WithProperty("value", "$input");
            var loop = StepNode.Create("Loop").WithProperty("count", "2").WithSlot("body", StepNode.Create("SetVariable").WithProperty("variable", "result").WithProperty("value", "$input"));
            var saved = await workspace.SavePublicFlowEditorAsync(session, session.Document with
            {
                Body = [assign, loop],
                Parameters = [new("input", "number", true),
                    new("result", "number", true, Direction: PublicFlowParameterDirection.Output)]
            });
            StepNode Call(string value, string output) => StepNode.Create("CallPublicFlow")
                .WithProperty("flowAssetId", asset.Id.Value.ToString("D"))
                .WithProperty("flowRevision", saved.AssetRevision.ToString())
                .WithProperty("flowSha", saved.FileHash)
                .WithProperty("flowInputs", JsonSerializer.Serialize(new Dictionary<string,string> { ["input"] = value }))
                .WithProperty("flowOutputs", JsonSerializer.Serialize(new Dictionary<string,string> { ["result"] = output }));
            var doc = TestDocument.Create("case");
            doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test, [Call("7", "first"), Call("9", "second")]) };
            var expanded = PublicFlowRuntimeExpander.Expand(workspace.Current!, doc);
            var plan = new PlanCompiler().Prepare(expanded);
            Assert.Empty(plan.Diagnostics);
            var ports = new NoDevice();
            var result = await new RealRunCoordinator(ports, ports, ports).StartAsync(plan);
            Assert.Equal("7", result.Variables["first"].Value);
            Assert.Equal("9", result.Variables["second"].Value);
            Assert.DoesNotContain("input", result.Variables.Keys);
            Assert.DoesNotContain("result", result.Variables.Keys);
            Assert.Equal(2, result.Facts.Count(x => x.Type == "FlowReturn"));
            var invalid = doc with { Phases = doc.Phases.SetItem(TestPhase.Test, [Call("not-a-number", "first")]) };
            Assert.Throws<InvalidDataException>(() => PublicFlowRuntimeExpander.Expand(workspace.Current!, invalid));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
