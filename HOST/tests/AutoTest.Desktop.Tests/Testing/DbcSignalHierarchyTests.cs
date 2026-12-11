using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Testing;
using AutoTest.Projects.Dbc;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

/// <summary>DBC browse projections, not simulated CAN traffic.</summary>
public sealed class DbcSignalHierarchyTests
{
    private const string Source = """
        VERSION ""

        NS_ :

        BS_:

        BU_: ECU Tester

        BO_ 291 Status: 8 ECU
         SG_ Speed : 0|16@1+ (0.1,0) [0|6553.5] "km/h" Tester
         SG_ Temp : 16|16@1+ (1,0) [0|65535] "degC" Tester

        BO_ 292 Motor: 8 ECU
         SG_ Current : 0|16@1+ (1,0) [0|65535] "A" Tester
        """;

    private static IReadOnlyList<MappingChoice> Choices()
    {
        var dbc = DbcParserAdapter.Parse(Source);
        var names = DbcDisplayNames.Parse(Source);
        var asset = AssetId.New();
        return dbc.Messages.SelectMany(message =>
            message.Signals.Select(signal => new MappingChoice(
                message.Name + "/" + signal.Name,
                new TestTargetMapping(message.Name + "." + signal.Name,
                    TestTargetKind.Signal, asset, 1, new string('A', 64),
                    BusRole.DutCan, message.ArbitrationId, message.IsExtended,
                    signal.Name, signal.Unit),
                message, names))).ToArray();
    }

    [Fact]
    public void MessageListGroupsSignalsByPhysicalCanFrame()
    {
        var groups = DbcSignalHierarchy.GroupSignals(Choices());
        Assert.Equal(2, groups.Count);
        Assert.Equal("0x123", groups[0].Title.Split(' ')[0]);
        Assert.Equal(2, groups[0].Signals.Count);
        Assert.Equal("0x124", groups[1].Title.Split(' ')[0]);
        Assert.Single(groups[1].Signals);
    }

    [Fact]
    public void SearchByIdShowsMessageAndSearchBySignalNarrowsWithinIt()
    {
        var groups = DbcSignalHierarchy.GroupSignals(Choices());
        var status = groups[0];
        Assert.Equal(2, DbcSignalHierarchy.VisibleSignals(status, "0x123").Count);
        var speed = Assert.Single(DbcSignalHierarchy.VisibleSignals(status, "Speed"));
        Assert.Equal("Speed", speed.Mapping.SignalName);
        Assert.Single(DbcSignalHierarchy.VisibleSignals(status, "0x123 Speed"));
        Assert.Empty(DbcSignalHierarchy.VisibleSignals(status, "Current"));
        Assert.Single(groups, x =>
            DbcSignalHierarchy.VisibleSignals(x, "Current").Count > 0);
    }

    [Theory]
    [InlineData("0x123 Speed")]
    [InlineData("0x123,Speed")]
    [InlineData("0x123，Speed")]
    [InlineData("0X123\tSpeed")]
    public void PreparedSearchTermsPreserveCombinedIdAndSignalMatching(string query)
    {
        var group = DbcSignalHierarchy.GroupSignals(Choices())[0];
        var terms = DbcSignalHierarchy.SearchTerms(query);
        var signal = group.Signals.Single(x => x.Mapping.SignalName == "Speed");
        var candidate = group.SearchText + " " +
            DbcSignalHierarchy.SignalSearchText(signal);
        Assert.True(DbcSignalHierarchy.MatchesTerms(candidate, terms));
        Assert.Equal(DbcSignalHierarchy.Matches(candidate, query),
            DbcSignalHierarchy.MatchesTerms(candidate, terms));
        var other = group.Signals.Single(x => x.Mapping.SignalName == "Temp");
        Assert.False(DbcSignalHierarchy.MatchesTerms(
            group.SearchText + " " + DbcSignalHierarchy.SignalSearchText(other),
            terms));
    }

    [Fact]
    public void BrowsingKeepsAssetSignalAndFrameIdentity()
    {
        var signal = Choices().Single(x => x.Mapping.SignalName == "Temp");
        var selection = DbcSignalHierarchy.GroupSignals([signal])[0].Signals[0];
        Assert.Equal(signal.Mapping, selection.Mapping);
        Assert.Equal(signal.Mapping.AssetRevision, selection.Mapping.AssetRevision);
        Assert.Equal(signal.Mapping.AssetSha256, selection.Mapping.AssetSha256);
    }
}
