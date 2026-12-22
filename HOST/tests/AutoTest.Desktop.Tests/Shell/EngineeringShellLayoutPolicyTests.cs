using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class EngineeringShellLayoutPolicyTests
{
    [Fact]
    public void AvailableCanWidthLeavesEditorAndBothSplittersRoom()
    {
        var available = EngineeringShellLayoutPolicy.GetAvailableCanWidth(
            shellWidth: 1920,
            treeWidth: 238,
            treeSplitterWidth: 4,
            minimumEditorWidth: 520);

        Assert.Equal(1153, available);
    }

    [Theory]
    [InlineData(84, 1000, 320)]
    [InlineData(450, 1000, 450)]
    [InlineData(450, 340, 340)]
    public void VisibleCanWidthCannotCollapseIntoAnUnreadableStrip(
        double requestedWidth, double availableWidth, double expectedWidth)
    {
        Assert.Equal(expectedWidth,
            EngineeringShellLayoutPolicy.GetVisibleCanWidth(
                requestedWidth, availableWidth));
    }

    [Fact]
    public void InsufficientRoomTemporarilyHidesCanMonitor()
    {
        Assert.Equal(0,
            EngineeringShellLayoutPolicy.GetVisibleCanWidth(400, 319));
    }

    [Fact]
    public void InvalidSavedCanWidthUsesReadableDefault()
    {
        Assert.Equal(EngineeringShellLayoutPolicy.DefaultCanWidth,
            EngineeringShellLayoutPolicy.GetVisibleCanWidth(
                double.NaN, availableWidth: 800));
    }
}
