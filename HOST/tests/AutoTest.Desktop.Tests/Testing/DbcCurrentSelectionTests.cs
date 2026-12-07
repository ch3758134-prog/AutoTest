using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Projects.Dbc;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

public sealed class DbcCurrentSelectionTests
{
    private const string Source = """
        VERSION ""

        NS_ :

        BS_:

        BU_: ECU Tester

        BO_ 1794 Debug_702: 8 ECU
         SG_ KeyStat : 0|8@1+ (1,0) [0|255] "" Tester
         SG_ Temp : 8|8@1+ (1,0) [0|255] "C" Tester
        """;

    [Fact]
    public void PreviouslyConfiguredSignalFindsCurrentDbcWithoutVersionMatching()
    {
        var message = Assert.Single(DbcParserAdapter.Parse(Source).Messages);
        var asset = AssetId.New();
        var saved = new TestTargetMapping("HydEPB.Debug_702.KeyStat",
            TestTargetKind.Signal, asset, 1, new string('A', 64),
            BusRole.DutCan, message.ArbitrationId, message.IsExtended, "KeyStat", "");
        var current = saved with { AssetRevision = 7,
            AssetSha256 = new string('F', 64), Unit = "new-unit" };
        var choice = new MappingChoice("当前工程 KeyStat", current, message);
        Assert.True(DbcCurrentSelection.SameOperation(saved, current));
        Assert.Equal(choice, DbcCurrentSelection.Find([choice], saved));
        Assert.Equal("KeyStat", ProjectDbcDefinition.Signal(
            ProjectDbcDefinition.Message(DbcParserAdapter.Parse(Source), saved),
            saved).Name);
    }

    [Fact]
    public void AReallyMissingCanIdOrSignalIsNotMislabeledAsPresent()
    {
        var message = Assert.Single(DbcParserAdapter.Parse(Source).Messages);
        var saved = new TestTargetMapping("HydEPB.Debug_702.KeyStat",
            TestTargetKind.Signal, AssetId.New(), 1, new string('A', 64),
            BusRole.DutCan, message.ArbitrationId, message.IsExtended, "KeyStat");
        var choice = new MappingChoice("KeyStat", saved, message);
        Assert.Null(DbcCurrentSelection.Find([choice with
            { Mapping = saved with { SignalName = "NotKeyStat" } }], saved));
        Assert.Null(DbcCurrentSelection.Find([choice with
            { Mapping = saved with { CanId = 1795u } }], saved));
        Assert.Null(DbcCurrentSelection.Find([choice with { Message = null }], saved));
    }
}
