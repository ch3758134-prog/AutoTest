using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Uds.Workbench;
using Xunit;

namespace AutoTest.Specialists.Tests.Uds;

public sealed class UdsOperationAnalysisTests
{
    private static UdsExchangeResult Exchange(byte[] request, byte[] response, Outcome outcome) =>
        new(outcome, request.ToImmutableArray(), response.ToImmutableArray(), null, [],
            TimePoint.FromHostArrival(DateTimeOffset.UtcNow, 0));

    [Fact]
    public void NegativeResponseRequiresExplicitMatchingTerminalNrc()
    {
        var request = new byte[] { 0x22, 0x12, 0x34 };
        var result = Exchange(request, [0x7F, 0x22, 0x31], Outcome.Rejected);
        var ordinary = new UdsServiceDefinition("read", "22 12 34", "");
        Assert.False(UdsOperationAnalysis.Assess(ordinary, result).ExpectedProtocolOutcome);
        var expected = ordinary with { ExpectedHex = "7F 22 31" };
        var assessment = UdsOperationAnalysis.Assess(expected, result);
        Assert.Equal("Negative", assessment.Kind);
        Assert.True(assessment.ExpectedProtocolOutcome);
        Assert.False(UdsOperationAnalysis.Assess(expected,
            Exchange(request, [0x7F, 0x22, 0x22], Outcome.Rejected)).ExpectedProtocolOutcome);
        Assert.Throws<InvalidDataException>(() =>
            UdsOperationAnalysis.ExpectedNegative(expected with { ExpectedHex = "7F 19 31" }));
        Assert.Throws<InvalidDataException>(() =>
            UdsOperationAnalysis.ExpectedNegative(expected with { ExpectedHex = "7F 22 78" }));
    }

    [Fact]
    public void PendingIncompleteTimeoutAndWrongRequestNeverBecomeSuccess()
    {
        var definition = new UdsServiceDefinition("read", "22 12 34", "");
        byte[] request = [0x22, 0x12, 0x34];
        Assert.Equal("Pending", UdsOperationAnalysis.Assess(definition,
            Exchange(request, [0x7F, 0x22, 0x78], Outcome.Uncertain)).Kind);
        Assert.Equal("Incomplete", UdsOperationAnalysis.Assess(definition,
            Exchange(request, [0x7F, 0x22], Outcome.Uncertain)).Kind);
        Assert.Equal("Timeout", UdsOperationAnalysis.Assess(definition,
            Exchange(request, [], Outcome.Uncertain), "TimeoutException").Kind);
        Assert.False(UdsOperationAnalysis.Assess(definition,
            Exchange([0x22, 0x12, 0x35], [0x62, 0x12, 0x35], Outcome.Accepted)).ExpectedProtocolOutcome);
    }

    [Fact]
    public void PositiveResponseIsAnExactProtocolExpectation()
    {
        var definition = new UdsServiceDefinition("read", "22 12 34", "62 12 34 41 20");
        var result = Exchange([0x22, 0x12, 0x34], [0x62, 0x12, 0x34, 0x41, 0x20], Outcome.Accepted);
        Assert.True(UdsOperationAnalysis.Assess(definition, result).ExpectedProtocolOutcome);
        Assert.False(UdsOperationAnalysis.Assess(definition with { ExpectedHex = "62 12 34 41" },
            result).ExpectedProtocolOutcome);
    }
}
