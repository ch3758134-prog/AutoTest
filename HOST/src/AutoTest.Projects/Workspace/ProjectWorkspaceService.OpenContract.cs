using System.IO;
using System.Text;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// Exact current ECU project admission contract. Applies before Current changes.
/// No conversion, resource re-identification, upgrade wizard or partial-open state.
/// </summary>
public sealed partial class ProjectWorkspaceService
{
    private static async Task ValidateEngineeringProjectAsync(
        ProjectDefinition definition, string root, CancellationToken ct)
    {
        var projects = definition.Assets.Where(a => a.Kind == TestProjectKind).ToArray();
        if (projects.Length != 1)
            throw new ProjectDataException("ECU_TEST_STRUCTURE",
                "当前工程必须包含一份完整的 TEST 顺序。工程未打开，原有文件保持不变。");

        TestProjectDocument? order = null;
        var cases = new HashSet<Guid>();
        foreach (var asset in definition.Assets)
        {
            ct.ThrowIfCancellationRequested();
            var path = ProjectPathPolicy.Normalize(root, asset.RelativePath);
            // TEST definition/sequence require real decoding here. Other
            // assets only require an exact manifest SHA at project admission;
            // do not allocate up to 64 MiB per WAVE/firmware resource just to
            // compute the same digest while opening a large ECU project.
            byte[]? bytes = null;
            string fingerprint;
            try
            {
                var limit = BoundedProjectFileReader.MaximumForKind(asset.Kind);
                if (asset.Kind is TestProjectKind or TestProgramKind)
                {
                    bytes = await BoundedProjectFileReader.ReadAsync(
                        path, limit, ct).ConfigureAwait(false);
                    fingerprint = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(bytes));
                }
                else
                    fingerprint = await BoundedProjectFileReader.HashAsync(
                        path, limit, ct).ConfigureAwait(false);
            }
            catch (IOException error)
            {
                throw new ProjectDataException("ECU_ASSET_MISSING",
                    "工程资源无法读取：" + asset.Name + "（" + error.Message + "）。");
            }
            catch (InvalidDataException error)
            {
                throw new ProjectDataException("ECU_ASSET_SIZE",
                    "工程资源大小无效：" + asset.Name + "（" + error.Message +
                    "）。已取消打开，原有文件保持不变。");
            }
            if (!string.Equals(asset.Sha256, fingerprint,
                    StringComparison.OrdinalIgnoreCase))
                throw new ProjectDataException("ECU_ASSET_CHANGED",
                    "工程资源与工程清单不一致：" + asset.Name +
                    "。已取消打开，不会重新标记或覆盖原文件。");

            if (asset.Kind == TestProjectKind)
            {
                try { order = TestProjectCodec.Decode(bytes!); }
                catch (Exception error) when (error is InvalidDataException or FormatException)
                {
                    throw new ProjectDataException("ECU_TEST_FORMAT",
                        "当前 TEST 顺序文件不符合本版本的结构：" + error.Message);
                }
            }
            else if (asset.Kind == TestProgramKind)
            {
                try
                {
                    var raw = new UTF8Encoding(false, true).GetString(bytes!);
                    _ = TestDocumentCodec.Deserialize(raw);
                    cases.Add(asset.Id.Value);
                }
                catch (Exception error) when (error is InvalidDataException or FormatException or
                                               NotSupportedException or ArgumentException or
                                               System.Text.Json.JsonException)
                {
                    throw new ProjectDataException("ECU_TEST_CASE_FORMAT",
                        "测试用例“" + asset.Name + "”不符合当前 TEST 结构：" +
                        error.Message);
                }
            }
        }

        if (order is null)
            throw new ProjectDataException("ECU_TEST_MISSING",
                "当前工程缺少 TEST 顺序文件。工程未打开。");
        foreach (var item in order.Packages)
            if (!cases.Contains(item.PackageAssetId))
                throw new ProjectDataException("ECU_TEST_BROKEN_REFERENCE",
                    "TEST 顺序中的用例“" + item.DisplayName +
                    "”没有对应的有效测试用例资源。工程未打开。");
    }
}
