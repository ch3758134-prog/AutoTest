using System.IO;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Core;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

public sealed partial class ProjectWorkspaceService
{
    /// <summary>
    /// One user operation creates a blank TEST definition AND appends its
    /// invocation to the unique formal TEST project. A failed write never
    /// commits a detached case to the project manifest.
    /// </summary>
    public Task<AssetEntry> CreateAndAppendTestProgramAsync(
        AssetId planId, int observedPlanRevision, string name,
        CancellationToken ct = default) =>
        AppendTestDocumentAsync(planId, observedPlanRevision, name,
            TestDocument.Create(name), ct);

    /// <summary>
    /// Import a reusable TEST definition into the current ECU project.
    /// Copy all step IDs, validate live DBC signal references, and commit its
    /// execution-tree invocation together with the physical test file.
    /// Private wave/controller/flow bindings cannot silently cross projects.
    /// </summary>
    public async Task<AssetEntry> ImportAndAppendTestProgramAsync(
        string sourceFile, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(sourceFile);
        var bytes = await BoundedProjectFileReader.ReadAsync(
            full, BoundedProjectFileReader.MaximumForKind(TestProgramKind), ct);
        var source = TestDocumentCodec.Deserialize(new UTF8Encoding(false, true).GetString(bytes));
        var current = Current ?? throw new InvalidOperationException("请先打开 ECU 工程。");
        if (source.Walk().Any(step => step.Type == "CallPublicFlow"))
            throw new InvalidDataException("该用例调用了其他工程的公共流程，请先在原工程解除或重建对应引用。");
        if (source.Walk().Any(step => step.Type == "WaveCheck"))
            throw new InvalidDataException("该用例绑定了其他工程的标准波形，请先在目标工程重新选择标准波形。");
        foreach (var mapping in source.Mappings)
        {
            if (mapping.Kind is TestTargetKind.Button or TestTargetKind.WaveProfile)
                throw new InvalidDataException("该用例含工程专属按键或波形绑定，不能未经核对直接导入其他工程。");
            await AutomaticTestResourceContract.ValidateMappingAsync(
                current, mapping.ForCurrentProjectDbc(), ct);
        }
        var name = source.Name;
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(full).Replace(".test.json", "", StringComparison.OrdinalIgnoreCase);
        ValidateResourceName(name);
        var used = current.Definition.Assets.Where(x => x.Kind == TestProgramKind)
            .Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var original = name;
        for (var suffix = 2; used.Contains(name); suffix++)
        {
            name = original + " (" + suffix + ")";
            ValidateResourceName(name);
        }
        var newIds = source.Walk().ToDictionary(node => node.Id,
            _ => StepId.New());
        StepNode CopyStep(StepNode node)
        {
            // Preserve explicit internal step references if a future reusable
            // step has them. Never leave an anchor pointing into the original
            // external TEST definition.
            var properties = node.Properties;
            foreach (var key in new[] { "startStepId", "endStepId", "targetStepId" })
            {
                if (!properties.TryGetValue(key, out var oldText) ||
                    !StepId.TryParse(oldText, out var oldId)) continue;
                if (!newIds.TryGetValue(oldId, out var replacement))
                    throw new InvalidDataException("用例步骤引用了自身范围之外的步骤：" + key);
                properties = properties.SetItem(key, replacement.ToString());
            }
            return node with
            {
                Id = newIds[node.Id],
                Properties = properties,
                Slots = node.Slots.ToImmutableDictionary(x => x.Key,
                    x => x.Value.Select(CopyStep).ToImmutableArray())
            };
        }
        var copy = source with
        {
            Id = TestDocumentId.New(),
            Name = name,
            Phases = source.Phases.ToImmutableDictionary(x => x.Key,
                x => x.Value.Select(CopyStep).ToImmutableArray()),
            Mappings = source.Mappings.Select(x => x.ForCurrentProjectDbc()).ToImmutableArray()
        };
        var plan = current.Definition.Assets.Single(x => x.Kind == TestProjectKind);
        return await AppendTestDocumentAsync(plan.Id, plan.Revision, name, copy, ct);
    }

    private async Task<AssetEntry> AppendTestDocumentAsync(
        AssetId planId, int observedPlanRevision, string name,
        TestDocument caseDocument, CancellationToken ct)
    {
        ValidateResourceName(name);
        await _writeLock.WaitAsync(ct);
        try
        {
            var current = Current ?? throw new InvalidOperationException("请先打开 ECU 工程。");
            await EnsureManifestUnchangedAsync(current, ct);
            var planAsset = current.Definition.Assets.SingleOrDefault(a =>
                a.Id == planId && a.Kind == TestProjectKind)
                ?? throw new InvalidDataException("当前工程没有指定的 TEST 顺序。");
            if (planAsset.Revision != observedPlanRevision)
                throw new InvalidDataException("TEST 顺序刚刚发生修改，请重新载入后再新建用例。");
            if (current.Definition.Assets.Any(a => a.Kind == TestProgramKind &&
                a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("已有同名测试用例，请使用其它名称。");

            var planPath = ProjectPathPolicy.Normalize(current.RootDirectory,
                planAsset.RelativePath);
            var planHash = await HashFileAsync(planPath, ct);
            if (!planHash.Equals(planAsset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("TEST 顺序已由外部修改，不能覆盖。");
            var oldPlan = TestProjectCodec.Decode(await BoundedProjectFileReader.ReadAsync(
                planPath, BoundedProjectFileReader.MaximumForKind(TestProjectKind), ct));
            var caseData = new UTF8Encoding(false).GetBytes(
                TestDocumentCodec.Serialize(caseDocument));
            BoundedProjectFileReader.RequireStorable(TestProgramKind, caseData.LongLength);
            var caseRelative = ProjectStorageLayout.TestCasePath(name);
            if (File.Exists(ProjectPathPolicy.Normalize(current.RootDirectory, caseRelative)))
                throw new IOException("用例文件已存在：" + caseRelative +
                    "。请先重命名或选择其他名称，不自动覆盖。");
            var caseAsset = AssetEntry.Create(TestProgramKind, name, caseRelative, caseData);
            var nextRootPosition = Math.Max(
                oldPlan.Folders.Where(f => f.ParentFolderId is null)
                    .Select(f => f.Position).DefaultIfEmpty(-1).Max(),
                oldPlan.Packages.Where(p => p.FolderId is null)
                    .Select(p => p.Position).DefaultIfEmpty(-1).Max()) + 1;
            var newPlan = oldPlan with
            {
                Packages = [.. oldPlan.Packages,
                    new TestProjectEntry(Guid.NewGuid(), caseAsset.Id.Value, name,
                        FolderId: null, Position: nextRootPosition)]
            };
            var nextPlanBytes = TestProjectCodec.Encode(newPlan);
            BoundedProjectFileReader.RequireStorable(TestProjectKind, nextPlanBytes.LongLength);
            var planSha = Convert.ToHexString(SHA256.HashData(nextPlanBytes)).ToLowerInvariant();
            var nextPlanAsset = planAsset with
            {
                Sha256 = planSha,
                Revision = checked(planAsset.Revision + 1)
            };
            var newDefinition = (current.Definition with
            {
                Assets = current.Definition.Assets
                    .Select(a => a.Id == planId ? nextPlanAsset : a)
                    .Append(caseAsset).ToImmutableArray()
            }).WithRevision().Validate();
            var casePath = ProjectPathPolicy.Normalize(current.RootDirectory, caseRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(casePath)!);
            var tempPlan = planPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var planBackup = planPath + "." + Guid.NewGuid().ToString("N") + ".bak";
            var replaced = false;
            var manifestCommitted = false;
            try
            {
                await File.WriteAllBytesAsync(tempPlan, nextPlanBytes, ct);
                await using (var stream = new FileStream(casePath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    await stream.WriteAsync(caseData, ct);
                    await stream.FlushAsync(ct);
                }
                await EnsureManifestUnchangedAsync(current, ct);
                if (!(await HashFileAsync(planPath, ct)).Equals(planHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new IOException("TEST 顺序被其它操作修改，无法加入新用例。");

                // No permanent TEST revision archive on each edit. The
                // temporary backup is enough to roll back this transaction.
                ct.ThrowIfCancellationRequested();
                File.Replace(tempPlan, planPath, planBackup);
                replaced = true;
                await ProjectRepository.SaveDefinitionAsync(
                    newDefinition, current.ManifestPath,
                    ct, expectedManifestSha256: current.ManifestSha256);
                manifestCommitted = true;
                var manifestHash = await HashFileAsync(
                    current.ManifestPath, CancellationToken.None);
                Current = new OpenProjectContext(
                    newDefinition, current.ManifestPath, manifestHash);
                NotifyCurrentChanged();
                return caseAsset;
            }
            catch
            {
                if (!manifestCommitted)
                {
                    // A concurrent manifest replacement may already have
                    // adopted the new order/case while this transaction was
                    // awaiting its own compare-and-swap. Never roll back or
                    // delete files now owned by that external manifest.
                    try
                    {
                        var latest = await ProjectRepository.OpenDefinitionAsync(
                            current.ManifestPath, CancellationToken.None);
                        var pinned = latest.Assets.SingleOrDefault(a => a.Id == planId);
                        var stillOriginal = pinned is not null &&
                            pinned.Revision == planAsset.Revision &&
                            string.Equals(pinned.Sha256, planAsset.Sha256,
                                StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(pinned.RelativePath, planAsset.RelativePath,
                                StringComparison.OrdinalIgnoreCase) &&
                            !latest.Assets.Any(a => a.Id == caseAsset.Id);
                        if (stillOriginal)
                        {
                            if (replaced && File.Exists(planBackup) &&
                                File.Exists(planPath) &&
                                string.Equals(await HashFileAsync(
                                    planPath, CancellationToken.None), planSha,
                                    StringComparison.OrdinalIgnoreCase))
                                File.Replace(planBackup, planPath, null);

                            // Delete only the bytes this transaction created.
                            // An external change must survive a failed append.
                            if (File.Exists(planPath) && File.Exists(casePath) &&
                                string.Equals(await HashFileAsync(
                                    planPath, CancellationToken.None),
                                    planAsset.Sha256, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(await HashFileAsync(
                                    casePath, CancellationToken.None),
                                    caseAsset.Sha256, StringComparison.OrdinalIgnoreCase))
                                File.Delete(casePath);
                        }
                    }
                    catch (Exception recoveryError) when (
                        recoveryError is IOException or UnauthorizedAccessException or
                        InvalidDataException or ProjectDataException)
                    {
                        // Preserve transactional backups if the current
                        // manifest cannot be proved safe for rollback.
                    }
                }
                throw;
            }
            finally
            {
                if (File.Exists(tempPlan)) File.Delete(tempPlan);
                if (manifestCommitted && File.Exists(planBackup))
                {
                    try { File.Delete(planBackup); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        finally { _writeLock.Release(); }
    }
}
