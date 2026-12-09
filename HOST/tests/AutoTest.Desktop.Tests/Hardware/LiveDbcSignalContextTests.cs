using System.Reflection;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Desktop.Tests.Hardware;

public sealed class LiveDbcSignalContextTests
{
    [Fact]
    public async Task IndependentObserversNeverShareMutableSignalBindings()
    {
        // The real hardware service is intentionally NOT connected. A read-only
        // observer must be constructible without claiming any USB transport.
        await using var hardware = new HardwareConnectionService();
        var workspace = new ProjectWorkspaceService();
        using var test = new LiveDbcSignalService(hardware, workspace);
        using var can = test.Fork();
        using var wave = test.Fork();

        Assert.NotSame(test, can);
        Assert.NotSame(test, wave);
        Assert.NotSame(can, wave);

        var field = typeof(LiveDbcSignalService).GetField(
            "_bindings", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.NotSame(field!.GetValue(test), field.GetValue(can));
        Assert.NotSame(field.GetValue(can), field.GetValue(wave));
        Assert.NotSame(field.GetValue(test), field.GetValue(wave));

        Assert.IsAssignableFrom<ITestCausalSignalPort>(test);
        var history = typeof(LiveDbcSignalService).GetField(
            "_recent", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(history);
        Assert.NotSame(history!.GetValue(test), history.GetValue(can));
        Assert.NotSame(history.GetValue(test), history.GetValue(wave));

        can.Dispose();
        // Closing CAN monitoring must not dispose the TEST decoder or
        // prevent opening another independent observer.
        using var another = test.Fork();
        Assert.NotSame(field.GetValue(test), field.GetValue(another));
    }

    [Fact]
    public async Task DisposedDecoderRejectsNewObserverContexts()
    {
        await using var hardware = new HardwareConnectionService();
        using var test = new LiveDbcSignalService(hardware, new ProjectWorkspaceService());
        test.Dispose();
        Assert.Throws<ObjectDisposedException>(() => test.Fork());
    }
}
