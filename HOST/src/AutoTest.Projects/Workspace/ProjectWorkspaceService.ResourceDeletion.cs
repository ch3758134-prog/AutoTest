using System.IO;
using System.Text;
using AutoTest.Core;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// Real authored references live in TEST, flow, WAVE and FLASH resources,
/// not merely in ProjectDefinition.Dependencies. Removing a resource from the
/// manifest must not orphan an executable production operation. This executes
/// under the same workspace write lock and manifest transaction as removal.
/// </summary>
public sealed partial class ProjectWorkspaceService
{
    private static async Task EnsureAssetNotReferencedAsync(
        OpenProjectContext current, AssetId remove, CancellationToken ct)
    {
        var definition = current.Definition;
        var target = definition.Assets.FirstOrDefault(x => x.Id == remove)
            ?? throw new ProjectDataException("ASSET_NOT_FOUND",
                "所选工程资源已经不存在。");
        if (target.Kind == TestProjectKind)
            throw new ProjectDataException("ECU_TEST_REQUIRED",
                "一个 ECU 工程必须保留唯一 TEST 顺序，不能移除工程根测试结构。");

        foreach (var asset in definition.Assets)
        {
            ct.ThrowIfCancellationRequested();
            if (asset.Id == remove || asset.Kind is not (
                TestProjectKind or TestProgramKind or PublicFlowKind or
                WaveSettingsKind or FlashSettingsKind))
                continue;
            var bytes = await AutomaticTestResourceContract.ReadPinnedAsync(
                current, asset, ct).ConfigureAwait(false);
            bool referenced = asset.Kind switch
            {
                TestProjectKind => TestProjectCodec.Decode(bytes).Packages
                    .Any(x => x.PackageAssetId == remove.Value),
                TestProgramKind => TestReferencesResource(
                    TestDocumentCodec.Deserialize(
                        new UTF8Encoding(false, true).GetString(bytes)), remove),
                PublicFlowKind => FlowReferencesResource(
                    PublicFlowCodec.Deserialize(
                        new UTF8Encoding(false, true).GetString(bytes)), remove),
                WaveSettingsKind => WaveReferencesResource(
                    (WaveSettingsDocument)ProjectConfigurationCodec.Decode(
                        asset.Kind, bytes), remove),
                FlashSettingsKind => ((FlashSettingsDocument)
                    ProjectConfigurationCodec.Decode(asset.Kind, bytes))
                    .FirmwareAssetId == remove.Value,
                _ => false
            };
            if (referenced)
                throw new ProjectDataException("ASSET_REFERENCED",
                    "资源“" + target.Name + "”仍被“" + asset.Name +
                    "”正式引用；请先从实际调用或绑定位置解除关系，不能产生悬空工程资源。");
        }
    }

    private static bool TestReferencesResource(TestDocument test, AssetId target) =>
        test.Mappings.Any(x => x.Asset == target) ||
        test.Walk().Any(x => x.Type == "CallPublicFlow" &&
            Guid.TryParse(x.Properties.GetValueOrDefault("flowAssetId"), out var id) &&
            id == target.Value);

    private static bool FlowReferencesResource(PublicFlowDocument flow, AssetId target) =>
        flow.Mappings.Any(x => x.Asset == target) ||
        flow.References.Any(x => x.AssetId == target.Value) ||
        flow.Walk().Any(x => x.Type == "CallPublicFlow" &&
            Guid.TryParse(x.Properties.GetValueOrDefault("flowAssetId"), out var id) &&
            id == target.Value);

    private static bool WaveReferencesResource(WaveSettingsDocument wave, AssetId target) =>
        wave.DbcAssetId == target.Value ||
        wave.EvidenceAssetId == target.Value ||
        wave.ApprovedReferenceAssetId == target.Value;
}
