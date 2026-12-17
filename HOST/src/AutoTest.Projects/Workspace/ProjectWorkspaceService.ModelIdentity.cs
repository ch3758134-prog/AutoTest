using AutoTest.Projects.Project;

namespace AutoTest.Desktop.Projects;

public sealed partial class ProjectWorkspaceService
{
    // The project identity and its barcode match fields are ONE authored
    // contract. Never publish a new model/customer with the old scanner
    // expectation, and never silently shift a fixed-position label layout.
    private static ProjectBarcodeExpectation? RebindBarcodeIdentity(
        ProjectBarcodeExpectation? existing, string? model, string? customer)
    {
        if (existing is null) return null;
        if (existing.Fields.IsDefaultOrEmpty ||
            existing.Fields.Any(field => field is null))
            throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                "本工程的扫码字段规则不完整，请先在工程中重新设置扫码结构。");
        var updated = existing with
        {
            Fields = [.. existing.Fields.Select(field =>
                field.Name == ProjectBarcodeExpectation.Model &&
                    field.Purpose == ProjectBarcodeExpectation.Match
                    ? field with { Expected = model ?? "" }
                    : field.Name == ProjectBarcodeExpectation.Customer &&
                        field.Purpose == ProjectBarcodeExpectation.Match
                        ? field with { Expected = customer ?? "" }
                        : field)]
        };
        // Fixed-position field lengths must still match the new identity.
        // Refuse the edit before the manifest write rather than registering
        // a project whose saved barcode rules can never match a DUT.
        updated.Validate(model, customer);
        return updated;
    }

    /// <summary>One atomic project revision for model identity and barcode expectation.
    /// The expectation is portable with the project and never depends on COM settings.</summary>
    public async Task SaveBarcodeExpectationAsync(Guid projectId, string manifestPath,
        string? expectedRuleJson, ProjectBarcodeExpectation expectation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(expectation);
        await _writeLock.WaitAsync(ct);
        try
        {
            var current = Current ?? throw new InvalidOperationException("请先打开 ECU 工程。");
            if (current.Definition.Id.Value != projectId ||
                !string.Equals(current.ManifestPath, manifestPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("工程已切换，禁止将扫码配置保存到另一工程。");
            var currentRule = current.Definition.BarcodeExpectation is { } rule
                ? System.Text.Json.JsonSerializer.Serialize(rule) : null;
            if (currentRule != expectedRuleJson)
                throw new InvalidOperationException("工程扫码期望已被其他编辑器修改，请重新打开后编辑。");
            var model = expectation.Fields.FirstOrDefault(x =>
                x.Name == ProjectBarcodeExpectation.Model)?.Expected;
            // Fail at the owning edit boundary, not at global project OPEN.
            // A saved rule may never authorize START with missing expected
            // values or overlapping fixed-position fields.
            expectation.Validate(model, current.Definition.CustomerCode);
            var candidate = (current.Definition with
            {
                EcuModelCode = model,
                BarcodeExpectation = expectation
            }).WithRevision().Validate();
            await EnsureManifestUnchangedAsync(current, ct);
            await ProjectRepository.SaveDefinitionAsync(candidate, current.ManifestPath,
                    ct, expectedManifestSha256: current.ManifestSha256);
            var verified = await ProjectRepository.OpenDefinitionAsync(current.ManifestPath,
                CancellationToken.None);
            var hash = await HashFileAsync(current.ManifestPath, CancellationToken.None);
            Current = new OpenProjectContext(verified, current.ManifestPath, hash);
            NotifyCurrentChanged();
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>
    /// Updates the declared ECU model without conflating it with the display name.
    /// No silent migration: old projects remain unbound until explicitly configured.
    /// Uses the same revision/manifest compare-and-swap gate as other project edits.
    /// </summary>
    public async Task SetEcuModelCodeAsync(string modelCode, CancellationToken ct = default)
    {
        modelCode = modelCode?.Trim() ?? "";
        await _writeLock.WaitAsync(ct);
        try
        {
            var current = Current ?? throw new InvalidOperationException("请先打开 ECU 工程。");
            if (string.Equals(modelCode, current.Definition.EcuModelCode,
                    StringComparison.Ordinal))
                return;
            var candidate = (current.Definition with
            {
                EcuModelCode = modelCode,
                BarcodeExpectation = RebindBarcodeIdentity(
                    current.Definition.BarcodeExpectation, modelCode,
                    current.Definition.CustomerCode)
            }).WithRevision().Validate();
            await EnsureManifestUnchangedAsync(current, ct);
            await ProjectRepository.SaveDefinitionAsync(candidate, current.ManifestPath,
                    ct, expectedManifestSha256: current.ManifestSha256)
                ;
            var verified = await ProjectRepository.OpenDefinitionAsync(current.ManifestPath,
                CancellationToken.None)
                ;
            var hash = await HashFileAsync(current.ManifestPath, CancellationToken.None);
            Current = new OpenProjectContext(verified, current.ManifestPath, hash);
            NotifyCurrentChanged();
        }
        finally { _writeLock.Release(); }
    }
}
