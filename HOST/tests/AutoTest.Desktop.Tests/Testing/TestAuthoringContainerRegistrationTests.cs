using AutoTest.Application.TestAuthoring;
using AutoTest.Testing.Authoring;
using AutoTest.Contracts;
using DryIoc;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

/// <summary>
/// The actual desktop DI container used to select the longest resolvable
/// TestAuthoringUseCases constructor and silently injected an empty catalog.
/// New TestAuthoringUseCases() unit tests could never see that defect.
/// Exercise reflective container activation instead of only direct new().
/// </summary>
public sealed class TestAuthoringContainerRegistrationTests
{
    [Fact]
    public void DryIocResolvesAnInitializedAuthoringCatalogForSavedCanAndKeySteps()
    {
        using var container = new Container();
        container.Register<TestAuthoringUseCases>(Reuse.Singleton);
        var service = container.Resolve<TestAuthoringUseCases>();

        Assert.NotEmpty(service.AvailableActions);
        Assert.Contains(service.AvailableActions, x =>
            x.Key == "can" && x.StepType == "Write");
        Assert.Contains(service.AvailableActions, x =>
            x.Key == "key" && x.StepType == "Write");
        Assert.Contains(service.AvailableActions, x =>
            x.Key == "ign" && x.StepType == "Write");

        var can = service.CreateStepDraft("can")
            .WithProperty("target", "RAW-ECU-CAN-0x18FF5027-EXT");
        var key = service.CreateStepDraft("key")
            .WithProperty("target", "20 Key");
        var targets = new[]
        {
            new TestTargetMapping("RAW-ECU-CAN-0x18FF5027-EXT",
                TestTargetKind.RawCan, default, 0, "",
                BusRole.DutCan, 0x18FF5027, true),
            new TestTargetMapping("20 Key", TestTargetKind.RawKey,
                default, 0, "", BusRole.KeypadCan)
        };
        Assert.Equal("can", service.ResolveEditingAction(can, targets)?.Key);
        Assert.Equal("key", service.ResolveEditingAction(key, targets)?.Key);
        Assert.True(service.SupportsEditing("Write"));
    }

    [Fact]
    public void NoInjectableConstructorCanAcceptAnEmptyCatalog()
    {
        var constructor = Assert.Single(typeof(TestAuthoringUseCases).GetConstructors());
        Assert.Empty(constructor.GetParameters());
    }
}
