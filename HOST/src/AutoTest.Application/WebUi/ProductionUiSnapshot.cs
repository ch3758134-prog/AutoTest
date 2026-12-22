namespace AutoTest.Application.WebUi;

/// <summary>Display-only projection of the existing station owner. No command authority.</summary>
public sealed record ProductionUiSnapshot(string Headline, string Guidance, string Stage,
    string Barcode, string Device, string Scanner, string Result, string Fixture,
    string Flash, string Test, string Record, string CurrentCase, string CurrentStep,
    string Actual, string Expected, string Failure, bool Running,
    IReadOnlyList<ProductionUiCase> Cases, IReadOnlyList<ProductionUiStep> Timeline);
public sealed record ProductionUiCase(string Index, string Name, string State);
public sealed record ProductionUiStep(string CaseIndex, string Time, string Name, string State, bool IsCase);
