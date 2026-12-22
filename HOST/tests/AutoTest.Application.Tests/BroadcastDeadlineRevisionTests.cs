using System.Reflection;
using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class BroadcastDeadlineRevisionTests
{
    [Fact]
    public async Task ReplacingIdenticalTargetInvalidatesItsEarlierDeadlineOnly()
    {
        // Exercise ownership bookkeeping only. No USB connection or command.
        await using var hardware = new HardwareConnectionService();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var replace = typeof(HardwareConnectionService).GetMethod("ReplaceBroadcastRevision", flags)!;
        var current = typeof(HardwareConnectionService).GetMethod("IsCurrentBroadcastRevision", flags)!;
        var cancel = typeof(HardwareConnectionService).GetMethod("CancelTimedMcuStop", flags)!;
        long Replace(bool extended, uint id) => (long)replace.Invoke(hardware, [extended, id])!;
        bool Current(bool extended, uint id, long revision) =>
            (bool)current.Invoke(hardware, [extended, id, revision])!;

        var first = Replace(false, 0x123);
        var otherFormat = Replace(true, 0x123);
        var replacement = Replace(false, 0x123);
        Assert.NotEqual(first, replacement);
        Assert.False(Current(false, 0x123, first));
        Assert.True(Current(false, 0x123, replacement));
        Assert.True(Current(true, 0x123, otherFormat));
        cancel.Invoke(hardware, [false, 0x123u]);
        Assert.False(Current(false, 0x123, replacement));
        Assert.True(Current(true, 0x123, otherFormat));
    }
}
