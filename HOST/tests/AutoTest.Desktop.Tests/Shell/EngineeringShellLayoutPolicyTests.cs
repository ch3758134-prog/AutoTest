using AutoTest.Desktop.Shell;
using System.IO;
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

    [Fact]
    public void SplitterDragReappliesReadableWidthBeforePersistingIt()
    {
        var sourcePath = Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindow.xaml.cs");
        var source = File.ReadAllText(sourcePath);
        const string start = "private void EngineeringCanSplitter_DragCompleted";
        var handlerStart = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(handlerStart >= 0, "The live CAN splitter must have a completion handler.");
        var handlerEnd = source.IndexOf("private void EngineeringTreeSplitter_DragCompleted",
            handlerStart, StringComparison.Ordinal);
        Assert.True(handlerEnd > handlerStart,
            "The CAN splitter handler must remain an independent method.");
        var handler = source[handlerStart..handlerEnd];

        Assert.Contains("ApplyPanelLayout();", handler, StringComparison.Ordinal);
        Assert.Contains("SaveEngineeringLayout();", handler, StringComparison.Ordinal);
    }
}
