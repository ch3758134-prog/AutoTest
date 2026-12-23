using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Uds.Workbench;
using Xunit;

namespace AutoTest.Specialists.Tests.Uds;

public sealed class UdsResponseFieldTests
{
    private static UdsResponseField Field(string name, string kind, int offset, int length,
        string order = "BigEndian") => new(Guid.NewGuid(), name, kind, offset, length, order, "");

    [Fact]
    public void ExactTextAndIntegerByteOrderArePreserved()
    {
        var fields = new[]
        {
            Field("version", "Ascii", 3, 4),
            Field("number", "UInt", 7, 2, "LittleEndian"),
            Field("signed", "Int", 9, 2),
            Field("raw", "Bytes", 3, 4)
        };
        var decoded = UdsResponseFields.Decode(fields,
            [0x62, 0x12, 0x34, 0x20, 0x41, 0x62, 0x20, 0x01, 0x02, 0xFF, 0xFE]);
        Assert.Equal(" Ab ", decoded[0].Value);
        Assert.Equal("513", decoded[1].Value);
        Assert.Equal("-2", decoded[2].Value);
        Assert.Equal("20416220", decoded[3].Value);
        Assert.All(decoded, x => Assert.Null(x.Error));
    }

    [Fact]
    public void MissingAndInvalidTextHaveNoValue()
    {
        var fields = new[] { Field("missing", "Bytes", 8, 2), Field("text", "Utf8", 0, 1),
            Field("ascii", "Ascii", 0, 1) };
        var decoded = UdsResponseFields.Decode(fields, [0xFF]);
        Assert.All(decoded, x => { Assert.Null(x.Value); Assert.NotNull(x.Error); });
        Assert.Throws<InvalidDataException>(() =>
            UdsResponseFields.Validate([Field("too wide", "UInt", 0, 9)]));
        Assert.Throws<InvalidDataException>(() =>
            UdsResponseFields.Validate([Field("wrong", "Ascii", 0, 1, "LittleEndian")]));
    }

    [Fact]
    public void OnlyTheCorrelatedPositiveResponseCanExposeFields()
    {
        var definition = new UdsServiceDefinition("read", "22 12 34", "")
            { ResponseFields = [Field("version", "Ascii", 3, 2)] };
        UdsExchangeResult Exchange(byte[] response, Outcome outcome) => new(outcome,
            ImmutableArray.Create<byte>(0x22, 0x12, 0x34), response.ToImmutableArray(),
            null, [], TimePoint.FromHostArrival(DateTimeOffset.UnixEpoch, 0));
        var good = UdsOperationAnalysis.Assess(definition, Exchange([0x62, 0x12, 0x34, 0x41, 0x20], Outcome.Accepted));
        Assert.Equal("A ", Assert.Single(good.Fields).Value);
        var wrong = UdsOperationAnalysis.Assess(definition, Exchange([0x62, 0x12, 0x35, 0x41, 0x20], Outcome.Accepted));
        Assert.Equal("Uncorrelated", wrong.Kind);
        Assert.Empty(wrong.Fields);
        var negative = UdsOperationAnalysis.Assess(definition, Exchange([0x7F, 0x22, 0x31], Outcome.Rejected));
        Assert.Empty(negative.Fields);
    }
}
