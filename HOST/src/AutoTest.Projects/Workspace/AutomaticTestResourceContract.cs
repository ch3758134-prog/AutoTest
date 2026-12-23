using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Specialists.Wave;
using AutoTest.Specialists.Uds.Workbench;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;

namespace AutoTest.Desktop.Projects;

/// <summary>A project entry is an invocation, not a second copy of its TEST program.</summary>
public sealed record AutomaticTestCaseBinding(TestProjectEntry Entry, AssetEntry Asset,
    TestDocument Program, string ContentSha256);

/// <summary>
/// The same resolved, ordered scope is used by the automatic-test screen and
/// real production preparation. Issues block physical execution, but opening
/// an incomplete project for inspection remains possible.
/// </summary>
public sealed record AutomaticTestResourceSnapshot(
    AssetEntry TestProjectAsset, IReadOnlyList<AutomaticTestCaseBinding> Cases,
    IReadOnlyList<string> Issues)
{
    public IReadOnlyList<ResourceDependencyGroup> DependencyGroups { get; init; } =
        Array.Empty<ResourceDependencyGroup>();
    // Verified, executable TEST closure: these (and ONLY these) project
    // assets are required for this run's independent evidence ZIP.
    public IReadOnlyList<Guid> RequiredAssetIds { get; init; } = Array.Empty<Guid>();
    // Standards live in the authored wave catalog, outside .autotest assets.
    // The selected reference identities must be frozen as well as the TEST
    // and DBC assets; changing a group under the same name/id is not a no-op.
    public IReadOnlyList<ReferenceRef> RequiredWaveReferences { get; init; } =
        Array.Empty<ReferenceRef>();

    public IReadOnlyList<AutomaticTestCaseBinding> OrderedExecutions() => Cases;

    public bool CanExecute => Cases.Count > 0 && Issues.Count == 0;
    public void RequireExecutable()
    {
        if (!CanExecute)
            throw new InvalidDataException("自动测试资源未准备完成：" +
                string.Join("；", Issues.Take(12)));
    }
}

/// <summary>
/// Read-only, deterministic resource-closure validation. Does not connect USB,
/// change project files, publish FLASH, select the operator's recipe or grant
/// permission to send CAN. Only entries participating in automatic testing
/// authorize resource dependencies; unused draft resources are not execution
/// blockers. Draft/production differ in authorization, never in asset identity.
/// </summary>
public static class AutomaticTestResourceContract
{
    public static async Task<AutomaticTestResourceSnapshot> ResolveAsync(
        OpenProjectContext project, CancellationToken ct = default,
        bool requireProductionJudgement = false)
    {
        var assets = project.Definition.Assets;
        // No second "active DBC" switch exists in AutoTest. Detect legacy
        // manifests with multiple databases before interpreting TEST mappings.
        if (assets.Count(a => a.Kind == ProjectWorkspaceService.DbcKind) > 1)
            throw new InvalidDataException(
                "工程含多份 DBC。一个 ECU 工程只允许一份生效 DBC，请先整理后再执行。");
        var testProjects = assets.Where(a =>
            a.Kind == ProjectWorkspaceService.TestProjectKind).ToArray();
        if (testProjects.Length != 1)
            throw new InvalidDataException(testProjects.Length == 0
                ? "工程缺少自动测试项目。"
                : "工程有多个测试项目，尚未确定唯一的自动测试执行树。");
        var projectAsset = testProjects[0];
        var bytes = await ReadPinnedAsync(project, projectAsset, ct);
        var tree = TestProjectCodec.Decode(bytes);
        var included = tree.AutomaticRunEntries();
        var issues = new List<string>();
        var details = new List<ResourceDependencyIssue>();
        void Flag(string original, string key, string category, string title,
            string affected, string reason, Guid? resource = null, Guid? occurrence = null)
        {
            issues.Add(original);
            details.Add(new(key, category, title, affected, reason, resource, occurrence));
        }
        var cases = new List<AutomaticTestCaseBinding>();
        // An ordered TEST plan may invoke the same definition many times.
        // Reuse the already SHA-verified, immutable authored document within
        // this one preflight, but compile each invocation separately because
        // the guaranteed variable flow can differ between occurrences.
        var authoredCases = new Dictionary<AssetId, TestDocument>();
        var evidenceAssetIds = new HashSet<Guid> { projectAsset.Id.Value };
        var activeDbc = assets.SingleOrDefault(a =>
            a.Kind == ProjectWorkspaceService.DbcKind);
        // All mappings in one preflight must inspect one SHA-checked DBC
        // snapshot. The old per-mapping read + parse multiplied work by
        // every signal in every case, even though one ECU has one active DBC.
        // This cache is local to ResolveAsync; the next scan/start rereads
        // the real bytes and checks the manifest again.
        var mappingValidation = new MappingValidationScope(project);
        var requiredWaveReferences = new Dictionary<Guid, ReferenceRef>();
        var checkedStandards = new Dictionary<Guid, WaveStandardGroup>();
        WaveReferenceCatalog? waveCatalog = null;
        void PinReference(ReferenceRef reference)
        {
            var id = reference.Asset.Id.Value;
            if (requiredWaveReferences.TryGetValue(id, out var existing))
            {
                if (existing != reference)
                    throw new InvalidDataException(
                        "本次 TEST 对同一参考波形资产声明了不同的修订或 SHA。");
                return;
            }
            requiredWaveReferences.Add(id, reference);
        }
        // TEST runs continuously across ordered cases; the static authoring
        // analysis must see the same guaranteed upstream variable names as
        // ProjectExecutionSession, or the UI will reject a valid project that
        // the real shared executor is designed to run.
        var inheritedVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasFunctionalJudgement = false;
        static bool HasEnabledTestAction(IEnumerable<StepNode> nodes,
            bool judgementOnly = false)
        {
            foreach (var node in nodes)
            {
                if (!StepExecutionPolicy.IsEnabled(node)) continue;
                // A zero-iteration loop can contain valid steps on disk
                // while executing none of them. Do not classify it as a
                // physical TEST action for production admission.
                if (node.Type == "Loop" &&
                    int.TryParse(node.Properties.GetValueOrDefault("count"),
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var iterations) && iterations == 0)
                    continue;
                // Sequence, If, Loop and Switch are containers, not
                // physical evidence. A container whose entire subtree is
                // disabled or empty cannot authorize a production cycle.
                if (node.Slots.Count == 0 &&
                    (!judgementOnly || node.Type is
                        ("Expect" or "AssertSignal" or "WaitUntil" or
                         "WaveCheck" or "WaveCompare")) ||
                    node.Slots.Values.Any(children =>
                        HasEnabledTestAction(children, judgementOnly)))
                    return true;
            }
            return false;
        }
        if (included.Count == 0)
            Flag("自动测试项目没有参与本次执行的用例。", "PROJECT:EMPTY",
                "项目结构", "缺少有序测试用例", tree.Name,
                "在 TEST 项目中添加正式用例实例。", projectAsset.Id.Value);

        foreach (var entry in included)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var target = assets.SingleOrDefault(a => a.Id.Value == entry.PackageAssetId &&
                    a.Kind == ProjectWorkspaceService.TestProgramKind)
                    ?? throw new InvalidDataException("用例源资源不存在。");
                // The current definition is the project source of truth.
                // A run will freeze these concrete bytes before physical activity.
                if (!authoredCases.TryGetValue(target.Id, out var authored))
                {
                    var source = await ReadPinnedAsync(project, target, ct);
                    authored = TestDocumentCodec.Deserialize(
                        new UTF8Encoding(false, true).GetString(source));
                    authoredCases.Add(target.Id, authored);
                }
                evidenceAssetIds.Add(target.Id.Value);
                // TEST program bytes were SHA-verified once per asset in this
                // resolution. DBC signal definitions are always the current
                // ECU project's version, never TEST-owned revisions.
                // A Write containing complete literal HEX bytes must run as
                // raw ECU CAN, even if its authoring target once came from a
                // DBC picker. Convert only unambiguous literal sends in memory;
                // keep the original saved TEST bytes and SHA unchanged.
                // Signal reads and assertions use current project DBC definitions.
                var (program, _) = DirectCanSendMigration.Convert(authored);
                // Compile first, but DO NOT replace a case's authoring tree or
                // infer a successful test from absence of execution errors.
                var effective = PublicFlowRuntimeExpander.Expand(project, program,
                    asset => evidenceAssetIds.Add(asset.Id.Value));
                // An empty initial case is a valid engineering draft, but
                // must not become a physical production recipe that clamps
                // and flashes an ECU without running a TEST operation.
                // Only the TEST phase counts; IGN setup/cleanup alone is not
                // evidence that this case has inspected the DUT.
                if (!HasEnabledTestAction(effective.Get(TestPhase.Test)))
                    Flag("用例「" + entry.DisplayName + "」尚未编写启用的 TEST 步骤。",
                        "PLAN:EMPTY:" + entry.ItemId.ToString("N"),
                        "TEST 步骤", "缺少正式检测步骤", entry.DisplayName,
                        "请在用例的 TEST 阶段添加实际检测步骤。",
                        entry.PackageAssetId, entry.ItemId);
                // An action-only plan may legitimately run in engineering,
                // but a formal production cycle must not erase firmware and
                // finish as NotJudged after hundreds of successful Write/Wait
                // operations. At least ONE reachable judgement must exist
                // across the entire ordered TEST (not necessarily each case).
                hasFunctionalJudgement |= HasEnabledTestAction(
                    effective.Get(TestPhase.Test), judgementOnly: true);
                var prepared = new PlanCompiler().Prepare(effective,
                    allowRealOperations: true, inheritedVariables: inheritedVariables);
                foreach (var error in prepared.Diagnostics)
                    Flag("用例「" + entry.DisplayName + "」：" + error,
                        "PLAN:" + entry.PackageAssetId.ToString("N"),
                        "TEST 步骤", "TEST 定义预检失败", entry.DisplayName,
                        error, entry.PackageAssetId, entry.ItemId);
                // WaveCheck binds a standard GROUP directly by ID, not a
                // WaveProfile mapping. Validate every physical channel here
                // so that preparation pins the exact immutable references.
                foreach (var check in WaveCheckScope.Bindings(effective))
                {
                    var standardId = check.StandardId;
                    try
                    {
                        if (!checkedStandards.TryGetValue(standardId, out var group))
                        {
                            waveCatalog ??= new WaveReferenceCatalog(
                                ProjectWavePaths.References(project.RootDirectory));
                            group = waveCatalog.ListStandards().SingleOrDefault(g =>
                                WaveReferenceCatalog.Identity(g) == standardId);
                            if (group is null || group.Channels.Count is < 1 or > 12)
                                throw new InvalidDataException(
                                    "本次 TEST 引用的标准波形不存在或通道数量无效。");
                            foreach (var channel in group.Channels)
                            {
                                var reference = waveCatalog.Load(channel.Reference);
                                if (reference.Series.Signal != channel.Signal ||
                                    !WaveTimeQuality.Describe(reference.Series).CanJudge)
                                    throw new InvalidDataException(
                                        "波形标准的信号身份或真实采集证据不一致。");
                                _ = await ProjectDbcSignalCompatibility.VerifyAsync(
                                    project, channel.Signal, ct);
                                PinReference(channel.Reference);
                            }
                            checkedStandards.Add(standardId, group);
                            if (activeDbc is not null)
                                evidenceAssetIds.Add(activeDbc.Id.Value);
                        }
                        // A WaveCheck judgement that references channels
                        // from a replaced standard would fail only AFTER
                        // capture. Enforce its exact channel/tolerance closure
                        // before the first physical clamp or firmware erase.
                        if (string.IsNullOrWhiteSpace(check.FeatureRulesJson))
                        {
                            var channelIds = group.Channels.Select(x =>
                                x.Reference.Asset.Id.Value).ToHashSet();
                            if (check.Tolerances.Count != channelIds.Count ||
                                !channelIds.SetEquals(check.Tolerances.Keys))
                                throw new InvalidDataException(
                                    "当前波形标准的通道与 TEST 已保存的判定容差不一致。");
                        }
                    }
                    catch (Exception error) when (error is InvalidDataException or
                        IOException or UnauthorizedAccessException or
                        ArgumentException or ProjectDataException)
                    {
                        Flag("用例「" + entry.DisplayName + "」波形标准：" +
                                error.Message,
                            "WAVE:" + standardId.ToString("N"),
                            "工程资源", "波形标准需核对", entry.DisplayName,
                            error.Message, null, entry.ItemId);
                    }
                }
                foreach (var mapping in TestRunStepScope.RequiredMappings(effective))
                {
                    if (mapping.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage or
                        TestTargetKind.WaveProfile)
                    {
                        if (activeDbc is not null)
                            evidenceAssetIds.Add(activeDbc.Id.Value);
                    }
                    if (mapping.Kind is not (TestTargetKind.Signal or
                        TestTargetKind.CanMessage or TestTargetKind.RawCan or
                        TestTargetKind.RawKey or TestTargetKind.Ignition) &&
                        mapping.Asset.Value != Guid.Empty)
                        evidenceAssetIds.Add(mapping.Asset.Value);
                    try
                    {
                        await mappingValidation.ValidateAsync(mapping, ct,
                            PinReference);
                    }
                    catch (Exception error) when (error is InvalidDataException or
                        IOException or ArgumentException or ProjectDataException or
                        FormatException or NotSupportedException)
                    {
                        Flag("用例「" + entry.DisplayName + "」资源「" +
                            mapping.Name + "」：" + error.Message,
                            MappingCauseKey(mapping), "工程资源", MappingRootTitle(project, mapping),
                            entry.DisplayName + " · " + mapping.Name,
                            error.Message, mapping.Asset.Value == Guid.Empty ? null :
                            mapping.Asset.Value, entry.ItemId);
                    }
                }
                // Update only the definitely available names, not the entire
                // set of variables that might be assigned on a branch.
                // Invalid case diagnostics keep the project non-executable.
                inheritedVariables.UnionWith(
                    TestVariableFlowValidator.GuaranteedAfter(effective,
                        inheritedVariables));
                cases.Add(new(entry, target, program, target.Sha256));
            }
            catch (Exception error) when (error is InvalidDataException or IOException or
                UnauthorizedAccessException or ArgumentException or ProjectDataException or
                FormatException or NotSupportedException)
            {
                Flag("用例「" + entry.DisplayName + "」：" + error.Message,
                    "CASE:" + entry.PackageAssetId.ToString("N"),
                    "TEST 引用", "TEST 定义修订不一致或资源缺失",
                    entry.DisplayName, error.Message, entry.PackageAssetId,
                    entry.ItemId);
            }
        }
        if (requireProductionJudgement && included.Count > 0 &&
            !hasFunctionalJudgement)
            Flag("整组 TEST 没有启用的功能判定步骤，无法生成正式生产 PASS/FAIL。",
                "PROJECT:NO_JUDGEMENT", "TEST 步骤", "缺少功能判定", tree.Name,
                "至少添加一个实际启用的期望判定、信号判定、条件等待或波形比较。",
                projectAsset.Id.Value);
        return new(projectAsset, cases.AsReadOnly(), issues.AsReadOnly())
        {
            DependencyGroups = ResourceDependencyGroup.Group(details),
            RequiredAssetIds = evidenceAssetIds.OrderBy(id => id).ToArray(),
            RequiredWaveReferences = requiredWaveReferences.Values
                .OrderBy(x => x.Asset.Id.Value).ToArray()
        };
    }


    /// <summary>
    /// One SHA-checked DBC parse for a single immutable validation boundary,
    /// reused by all step mappings. Never retain this across distinct ECU
    /// authorizations: subsequent scans and cases must reread disk content.
    /// </summary>
    public sealed class MappingValidationScope(OpenProjectContext project)
    {
        private DbcDatabase? _verifiedDbc;
        public async Task ValidateAsync(TestTargetMapping mapping,
            CancellationToken ct = default,
            Action<ReferenceRef>? onReferencedStandard = null)
        {
            if ((mapping.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage) &&
                _verifiedDbc is null)
            {
                var asset = ProjectDbcDefinition.CurrentAsset(project);
                var bytes = await ReadPinnedAsync(project, asset, ct)
                    .ConfigureAwait(false);
                _verifiedDbc = DbcParserAdapter.Parse(
                    DbcSource.Load(bytes).Text, asset.Name);
            }
            await ValidateMappingAsync(project, mapping, ct, _verifiedDbc,
                onReferencedStandard).ConfigureAwait(false);
        }
    }


    /// <summary>
    /// Convert an already checked TEST dependency closure into one immutable
    /// asset list. Never widen it to every unrelated authored project draft.
    /// </summary>
    public static IReadOnlyList<AssetEntry> ResolveFrozenAssets(
        OpenProjectContext project, IReadOnlyList<Guid> assetIds)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(assetIds);
        var missing = assetIds.ToHashSet();
        if (missing.Count == 0 || missing.Count != assetIds.Count)
            throw new InvalidDataException("冻结的工程资源集合为空或包含重复 ID。");
        var selected = project.Definition.Assets
            .Where(asset => missing.Remove(asset.Id.Value))
            .OrderBy(asset => asset.Id.Value).ToArray();
        if (missing.Count != 0 || selected.Length != assetIds.Count)
            throw new InvalidDataException("冻结的工程 TEST 资源不属于当前 ECU 项目。");
        return selected;
    }

    /// <summary>
    /// Cheap per-case on-disk integrity check for the authoritative resource
    /// closure. This deliberately does NOT recompile every other TEST case.
    /// A physical operation cannot proceed if any pinned file was changed.
    /// </summary>
    public static async Task VerifyFrozenAssetsAsync(OpenProjectContext project,
        IReadOnlyList<AssetEntry> assets, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assets);
        foreach (var asset in assets)
        {
            ct.ThrowIfCancellationRequested();
            _ = await ReadPinnedAsync(project, asset, ct).ConfigureAwait(false);
        }
    }

    public static async Task<byte[]> ReadPinnedAsync(OpenProjectContext project,
        AssetEntry asset, CancellationToken ct = default)
    {
        var full = ProjectPathPolicy.Normalize(project.RootDirectory, asset.RelativePath);
        // This path freezes the actual TEST/DBC bytes before the physical
        // station run. A corrupted or replaced project file must not allocate
        // arbitrary memory before its pinned SHA can be checked.
        var content = await BoundedProjectFileReader.ReadAsync(
            full, BoundedProjectFileReader.MaximumForKind(asset.Kind), ct);
        if (!asset.VerifyHash(content))
            throw new InvalidDataException("资源文件内容与工程索引 SHA256 不一致：" + asset.Name);
        return content;
    }

    private static string MappingRootTitle(OpenProjectContext project,
        TestTargetMapping mapping)
    {
        var asset = project.Definition.Assets.FirstOrDefault(x =>
            x.Id == mapping.Asset);
        if (mapping.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage)
            return "当前工程 DBC · " + mapping.Name;
        if (asset is null)
            return mapping.Kind + " · " + mapping.Name + "（资源已丢失）";
        return asset.Kind + " · " + asset.Name + "（映射需核对）";
    }

    private static string MappingCauseKey(TestTargetMapping mapping) =>
        mapping.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage
            ? "PROJECT:DBC:" + mapping.Role + ":" + mapping.CanId.ToString("X")
            : mapping.Asset.Value == Guid.Empty
            ? "RAW:" + mapping.Kind + ":" + mapping.Role + ":" +
              mapping.CanId.ToString("X")
            : "RESOURCE:" + mapping.Asset.Value.ToString("N");

    public static async Task ValidateMappingAsync(OpenProjectContext project,
        TestTargetMapping mapping, CancellationToken ct,
        DbcDatabase? verifiedDbc = null,
        Action<ReferenceRef>? onReferencedStandard = null)
    {
        mapping.Validate();
        if (mapping.Kind is TestTargetKind.Ignition or
            TestTargetKind.RawCan or TestTargetKind.RawKey) return;
        var kind = mapping.Kind;
        if (kind is TestTargetKind.Signal or TestTargetKind.CanMessage)
        {
            var activeDbc = ProjectDbcDefinition.CurrentAsset(project);
            // Verify the actual current project file; the saved TEST mapping
            // hash is deliberately irrelevant to DBC signal lookup.
            var dbc = verifiedDbc;
            if (dbc is null)
            {
                var source = DbcSource.Load(await ReadPinnedAsync(project, activeDbc, ct));
                dbc = DbcParserAdapter.Parse(source.Text, activeDbc.Name);
            }
            var message = ProjectDbcDefinition.Message(dbc, mapping);
            if (kind == TestTargetKind.Signal)
                _ = ProjectDbcDefinition.Signal(message, mapping);
            return;
        }

        var resource = project.Definition.Assets.SingleOrDefault(a => a.Id == mapping.Asset)
            ?? throw new InvalidDataException("步骤使用的工程资源不存在。");
        if (resource.Revision != mapping.AssetRevision ||
            !string.Equals(resource.Sha256, mapping.AssetSha256,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("步骤使用的工程资源内容已改变。");
        if (kind == TestTargetKind.UdsPreset)
        {
            if (resource.Kind != ProjectWorkspaceService.UdsKind)
                throw new InvalidDataException("诊断预设引用的资源类型不正确。");
            var document = UdsToolDocumentStore.Decode(await ReadPinnedAsync(project, resource, ct));
            var service = document.Services.SingleOrDefault(s => s.Name == mapping.OperationName)
                ?? throw new InvalidDataException("诊断预设已不存在，请重新选择。");
            var request = UdsHex.Parse(service.RequestHex);
            if (request[0] is 0x27 or 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D)
                throw new InvalidDataException("安全访问和编程服务须使用专用工具。");
            return;
        }
        if (kind == TestTargetKind.WaveProfile)
        {
            if (resource.Kind != ProjectWorkspaceService.WaveSettingsKind)
                throw new InvalidDataException("波形分析引用的不是波形配置。");
            var data = await ReadPinnedAsync(project, resource, ct);
            var cfg = (WaveSettingsDocument)ProjectConfigurationCodec.Decode(
                resource.Kind, data);
            if (!cfg.IsComparisonReviewCurrent)
                throw new InvalidDataException(
                    "波形分析判据未完成当前版本复核，请在 WAVE 配置中保存批准的判据。");
            if (!cfg.DbcAssetId.HasValue ||
                string.IsNullOrWhiteSpace(cfg.SignalName) ||
                string.IsNullOrWhiteSpace(cfg.ReferenceName))
                throw new InvalidDataException("未配置 DBC 信号或明确的标准波形。");
            var signalAsset = project.Definition.Assets.SingleOrDefault(
                a => a.Id.Value == cfg.DbcAssetId.Value &&
                    a.Kind == ProjectWorkspaceService.DbcKind)
                ?? throw new InvalidDataException("波形绑定的 DBC 资源不存在。");
            // A reviewed reference remains immutable. A changed project DBC
            // is allowed only if the verified historical source describes the
            // identical physical signal and decoding rules.
            if (cfg.DbcAssetRevision is not { } dbcRevision ||
                dbcRevision < 1 ||
                cfg.DbcAssetFingerprint is not { Length: 64 } dbcFingerprint ||
                !dbcFingerprint.All(Uri.IsHexDigit))
                throw new InvalidDataException(
                    "波形配置缺少有效的 DBC 修订号或内容指纹。");
            var sourceSignal = new SignalRef(new AssetRef(
                signalAsset.Id, AssetRevision.Create(dbcRevision),
                RevisionFingerprint.FromSha256(dbcFingerprint)),
                cfg.Bus, cfg.CanId, cfg.SignalName, cfg.Unit);
            _ = await ProjectDbcSignalCompatibility.VerifyAsync(
                project, sourceSignal, ct);
            var catalog = new WaveReferenceCatalog(
                ProjectWavePaths.References(project.RootDirectory));
            var refs = catalog.List().Where(x =>
                x.Name == cfg.ReferenceName &&
                x.Signal.DbcAsset.Id.Value == cfg.DbcAssetId.Value &&
                x.Signal.DbcAsset.Revision.Value == cfg.DbcAssetRevision &&
                string.Equals(x.Signal.DbcAsset.Fingerprint.Sha256,
                    cfg.DbcAssetFingerprint, StringComparison.OrdinalIgnoreCase) &&
                x.Signal.Role == cfg.Bus &&
                x.Signal.FrameId == cfg.CanId &&
                x.Signal.SignalName == cfg.SignalName &&
                x.Signal.Unit == cfg.Unit).ToArray();
            if (refs.Length != 1)
                throw new InvalidDataException("标准波形未找到唯一匹配的真实参考版本。");
            var approved = refs[0].Reference.Asset;
            if (approved.Id.Value != cfg.ApprovedReferenceAssetId ||
                approved.Revision.Value != cfg.ApprovedReferenceAssetRevision ||
                !string.Equals(approved.Fingerprint.Sha256,
                    cfg.ApprovedReferenceAssetSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "波形配置批准的标准版本已经改变，不能复用原测试许可。");
            _ = catalog.Load(refs[0].Reference); // verify immutable reference bytes
            onReferencedStandard?.Invoke(refs[0].Reference);
        }
        else if (kind == TestTargetKind.Button)
        {
            if (resource.Kind != ProjectWorkspaceService.ControllerKind)
                throw new InvalidDataException("按键映射资源种类不一致。");
            _ = await ReadPinnedAsync(project, resource, ct);
        }
        else
        {
            throw new InvalidDataException("当前 TEST 不支持的映射类型：" + kind);
        }
    }
}
