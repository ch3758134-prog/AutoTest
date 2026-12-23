using System.Text;
using System.Text.Json;
using AutoTest.Application.WebUi;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Specialists.Wave;
using AutoTest.Specialists.Uds.Workbench;
using AutoTest.Desktop.Shell;
using AutoTest.Records.Model;
using AutoTest.Records.Storage;
using System.Collections.Immutable;
using AutoTest.Testing.Authoring;

// Private test control is carried on the parent process pipe only. The page
// sees the same request handler as WebView2 and cannot issue control messages.
Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);
var buildId = args.Length is 1 or 2 ? args[0] : throw new ArgumentException("Build identity required");
var role = args.Length == 2 ? args[1] : "desktop";
if (role is not ("desktop" or "production")) throw new ArgumentException("Unknown role");
string? root = null, manifest = null;
string waveFile = "fixture.wave.json";
WebUiSession? session = null;
static WebUiSession CreateSession(string build, string path, string root, string role, Func<string> waveFile) =>
    new WebUiSession(new ProjectWorkspaceService(), role, build,
        ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(path); },
        chooseFolder: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(root); },
        chooseDbc: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(Path.Combine(root, "fixture.dbc")); },
        chooseWave: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(Path.Combine(root, waveFile())); },
        chooseFirmware: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(Path.Combine(root, "fixture.hex")); },
        chooseRecords: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(Path.Combine(root, "development.sqlite")); },
        chooseExport: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(root); },
        chooseUds: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(Path.Combine(root, "fixture.uds.json")); },
        saveUds: ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<string?>(Path.Combine(root, "new.uds.json")); },
        // A presentation-only offline fixture. No station owner or device is created.
        productionSnapshot: role == "production" ? () => new ProductionUiSnapshot(
            Headline: "离线工位审查", Guidance: "无设备连接，等待工程", Stage: "未启动",
            Barcode: "", Device: "离线", Scanner: "未绑定", Result: "未检测",
            Fixture: "未知", Flash: "未运行", Test: "未运行", Record: "无记录",
            CurrentCase: "未配置", CurrentStep: "", Actual: "", Expected: "",
            Failure: "", Running: false, Cases: [], Timeline: []) : null);

try
{
    while (await Console.In.ReadLineAsync() is { } line)
    {
        try
        {
            if (line.Length > 300000) throw new InvalidDataException("Message too large");
            using var json = JsonDocument.Parse(line);
            var input = json.RootElement;
            object result;
            if (input.TryGetProperty("control", out var control))
            {
                switch (control.GetString())
                {
                    case "init":
                        if (root is not null) throw new InvalidOperationException("Already initialized");
                        root = Directory.CreateTempSubdirectory("AutoTest-UiDriver-").FullName;
                        var workspace = new ProjectWorkspaceService();
                        var project = await workspace.CreateAsync("隔离工程", root);
                        manifest = project.ManifestPath;
                        await File.WriteAllTextAsync(Path.Combine(root, "fixture.dbc"),
                            "VERSION \"\"\nNS_ :\nBS_:\nBU_: ECU Tester\nBO_ 291 Status: 8 ECU\n" +
                            " SG_ Speed : 0|8@1+ (1,0) [0|255] \"km/h\" Tester\n");
                        await File.WriteAllTextAsync(Path.Combine(root, "fixture.hex"),
                            ":0400000001020304F2\n:00000001FF\n");
                        await UdsToolDocumentStore.SaveAsync(Path.Combine(root, "fixture.uds.json"),
                            new UdsToolDocument(1, new UdsToolProfile("离线诊断", "测试 ECU", 0x7E0, 0x7E8, 1000, 5000),
                                [new UdsServiceDefinition("读取 VIN", "22 F1 90", "62 F1 90")]), requireNew: true);
                        foreach (var name in new[] { "准备", "静态驻车", "静态释放", "熄火驻车" })
                            await workspace.CreateTestProgramAsync(name);
                        var first = workspace.Current!.Definition.Assets.First(a => a.Kind == ProjectWorkspaceService.TestProgramKind);
                        var opened = await workspace.OpenTestEditorAsync(first.Id);
                        var edit = new StepEditTransaction(opened.Document);
                        for (var i = 0; i < 9; i++)
                            edit.Insert(TestPhase.Test, null, null, i,
                                StepNode.Create("Wait", "等待 " + (i + 1)).WithProperty("milliseconds", (3000 + i).ToString()));
                        await workspace.SaveTestEditorAsync(opened, edit.Current);
                        session = CreateSession(buildId, manifest, root!, role, () => waveFile);
                        session.EventPublished += Console.WriteLine;
                        result = new { ok = true };
                        break;
                    case "seed-records":
                        if (root is null) throw new InvalidOperationException("Not initialized");
                        var recordDb = new RecordDatabase(Path.Combine(root, "development.sqlite"));
                        var recordProject = new ProjectSnapshot(ProjectId.New(), new ProjectRevision(1),
                            RevisionFingerprint.FromSha256(new string('a', 64)), ImmutableArray<AssetRef>.Empty, 1);
                        var station = new StationProfile(StationId.Create("TEST-ONLY"),
                            new BusRoleMap(RevisionFingerprint.FromSha256(new string('c', 64)), 1, 2),
                            "NO-PHYSICAL-OUTPUT", RevisionFingerprint.FromSha256(new string('d', 64)));
                        var snap = new RunSnapshot(RunId.New(), recordProject, station,
                            RevisionFingerprint.FromSha256(new string('b', 64)), ImmutableArray<AssetRef>.Empty);
                        var run = RunRecord.CreateFromSnapshot(snap, new SessionIdentity("离线开发记录",
                            new string('e', 64), "TestFixture"), RecordRunMode.Development, DateTimeOffset.UtcNow, "test-fixture");
                        await recordDb.BeginAsync(run);
                        var repository = new ArtifactRepository(Path.Combine(root, "artifacts"));
                        await using (var fixture = new MemoryStream(Encoding.UTF8.GetBytes("{\"fixture\":\"offline-history-vector\"}")))
                        {
                            var artifact = await repository.PutAsync(fixture, "TEST_VECTOR", "application/json", "Offline test vector");
                            await recordDb.AttachArtifactAsync(snap.Run, artifact);
                        }
                        result = new { ok = true, sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                            await File.ReadAllBytesAsync(recordDb.DatabasePath))) };
                        break;
                    case "seed-large-test":
                        if (manifest is null) throw new InvalidOperationException("Not initialized");
                        var largeWorkspace = new ProjectWorkspaceService();
                        var largeProject = await largeWorkspace.OpenAsync(manifest);
                        var largeAsset = largeProject.Definition.Assets.First(a => a.Kind == ProjectWorkspaceService.TestProgramKind);
                        var large = await largeWorkspace.OpenTestEditorAsync(largeAsset.Id);
                        var steps = Enumerable.Range(0, 1400).Select(i => StepNode.Create("Wait",
                            new string('测', 45) + i).WithProperty("milliseconds", "3000")).ToImmutableArray();
                        await largeWorkspace.SaveTestEditorAsync(large,
                            large.Document with { Phases = large.Document.Phases.SetItem(TestPhase.Test, steps) });
                        result = new { ok = true, count = steps.Length };
                        break;
                    case "record-hash":
                        if (root is null) throw new InvalidOperationException("Not initialized");
                        result = new { sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                            await File.ReadAllBytesAsync(Path.Combine(root, "development.sqlite")))) };
                        break;
                    case "inspect-uds":
                        if (root is null) throw new InvalidOperationException("Not initialized");
                        result = await UdsToolDocumentStore.LoadAsync(Path.Combine(root, "fixture.uds.json"));
                        break;
                    case "inspect-keys":
                        if (manifest is null) throw new InvalidOperationException("Not initialized");
                        var keysWorkspace = new ProjectWorkspaceService();
                        await keysWorkspace.OpenAsync(manifest);
                        result = (await keysWorkspace.OpenKeyActionsAsync()).Document;
                        break;
                    case "inspect-can":
                        if (manifest is null) throw new InvalidOperationException("Not initialized");
                        var canWorkspace = new ProjectWorkspaceService();
                        var canProject = await canWorkspace.OpenAsync(manifest);
                        result = await ManualBenchCanDraftStore.LoadAsync(canProject.RootDirectory)
                            ?? throw new InvalidOperationException("CAN draft missing");
                        break;
                    case "change-uds":
                        if (root is null) throw new InvalidOperationException("Not initialized");
                        var udsPath = Path.Combine(root, "fixture.uds.json");
                        var uds = await UdsToolDocumentStore.LoadSnapshotAsync(udsPath);
                        await UdsToolDocumentStore.SaveAsync(udsPath, uds.Document with
                        { Profile = uds.Document.Profile with { Name = "外部修改" } }, expectedSha256: uds.Sha256);
                        result = new { ok = true };
                        break;
                    case "seed-wave":
                        if (manifest is null || root is null) throw new InvalidOperationException("Not initialized");
                        var waveWorkspace = new ProjectWorkspaceService();
                        var waveProject = await waveWorkspace.OpenAsync(manifest);
                        var dbcAsset = waveProject.Definition.Assets.Single(a => a.Kind == ProjectWorkspaceService.DbcKind);
                        var signal = new SignalRef(new AssetRef(dbcAsset.Id, AssetRevision.Create(dbcAsset.Revision),
                            RevisionFingerprint.FromSha256(dbcAsset.Sha256)), BusRole.DutCan, 291, "Speed", "km/h");
                        var origin = new TimePoint(DateTimeOffset.UtcNow, 0, TimeSource.Replay, TimeQuality.ReplayDerived);
                        var buffer = new WaveSampleBuffer(signal, origin, 32);
                        for (var i = 1; i <= 8; i++)
                            buffer.Append(new SignalObservation(signal, i, "km/h",
                                new TimePoint(origin.Utc.AddMilliseconds(i * 100), i, TimeSource.Replay, TimeQuality.ReplayDerived),
                                EvidenceQuality.Derived, EvidenceRef.New(), false));
                        var capture = new WaveEvidenceDocument(EvidenceRef.New(), "Capture", buffer.Snapshot(),
                            null, null, null, null, null, null, null, null, DateTimeOffset.UtcNow);
                        await File.WriteAllBytesAsync(Path.Combine(root, "fixture.wave.json"), WaveEvidenceCodec.Write(capture));
                        result = new { ok = true };
                        break;
                    case "prepare-wave-group":
                        if (root is null) throw new InvalidOperationException("Not initialized");
                        await File.WriteAllTextAsync(Path.Combine(root, "fixture.dbc"),
                            "VERSION \"\"\nNS_ :\nBS_:\nBU_: ECU Tester\nBO_ 291 Status: 8 ECU\n" +
                            " SG_ Speed : 0|8@1+ (1,0) [0|255] \"km/h\" Tester\n" +
                            " SG_ Torque : 8|8@1+ (1,0) [0|255] \"Nm\" Tester\n");
                        result = new { ok = true };
                        break;
                    case "seed-wave-group":
                        if (manifest is null || root is null) throw new InvalidOperationException("Not initialized");
                        var groupWorkspace = new ProjectWorkspaceService();
                        var groupProject = await groupWorkspace.OpenAsync(manifest);
                        var groupDbc = groupProject.Definition.Assets.Single(a => a.Kind == ProjectWorkspaceService.DbcKind);
                        var groupRef = new AssetRef(groupDbc.Id, AssetRevision.Create(groupDbc.Revision),
                            RevisionFingerprint.FromSha256(groupDbc.Sha256));
                        var groupOrigin = new TimePoint(DateTimeOffset.UtcNow, 0, TimeSource.Replay, TimeQuality.ReplayDerived);
                        foreach (var (signalName, unit, filename, delay) in new[]
                            { ("Speed", "km/h", "fixture.wave.json", 0), ("Torque", "Nm", "fixture2.wave.json", 1),
                              ("Torque", "Nm", "fixture3.wave.json", 100) })
                        {
                            var groupSignal = new SignalRef(groupRef, BusRole.DutCan, 291, signalName, unit);
                            var groupBuffer = new WaveSampleBuffer(groupSignal, groupOrigin, 32);
                            for (var i = 1; i <= 8; i++)
                                groupBuffer.Append(new SignalObservation(groupSignal, i, unit,
                                    new TimePoint(groupOrigin.Utc.AddMilliseconds((i + delay) * 100), i + delay,
                                        TimeSource.Replay, TimeQuality.ReplayDerived),
                                    EvidenceQuality.Derived, EvidenceRef.New(), false));
                            var groupCapture = new WaveEvidenceDocument(EvidenceRef.New(), "Capture", groupBuffer.Snapshot(),
                                null, null, null, null, null, null, null, null, DateTimeOffset.UtcNow);
                            await File.WriteAllBytesAsync(Path.Combine(root, filename), WaveEvidenceCodec.Write(groupCapture));
                        }
                        result = new { ok = true };
                        break;
                    case "select-second-wave":
                        waveFile = "fixture2.wave.json";
                        result = new { ok = true };
                        break;
                    case "select-third-wave":
                        waveFile = "fixture3.wave.json";
                        result = new { ok = true };
                        break;
                    case "replace-page":
                        if (session is null) throw new InvalidOperationException("Not initialized");
                        await session.ReplacePageAsync();
                        result = new { ok = true };
                        break;
                    case "reopen":
                        if (manifest is null) throw new InvalidOperationException("Not initialized");
                        if (session is not null) await session.DisposeAsync();
                        session = CreateSession(buildId, manifest, root!, role, () => waveFile);
                        session.EventPublished += Console.WriteLine;
                        result = new { ok = true };
                        break;
                    case "inspect":
                        if (manifest is null) throw new InvalidOperationException("Not initialized");
                        var fresh = new ProjectWorkspaceService();
                        var disk = await fresh.OpenAsync(manifest);
                        var docs = new List<object>();
                        foreach (var asset in disk.Definition.Assets.Where(a => a.Kind == ProjectWorkspaceService.TestProgramKind))
                        {
                            var doc = await fresh.OpenTestEditorAsync(asset.Id);
                            static object Node(StepNode step) => new { id = step.Id.Value, type = step.Type,
                                properties = step.Properties, slots = step.Slots.ToDictionary(s => s.Key, s => s.Value.Select(Node).ToArray()) };
                            docs.Add(new { name = asset.Name, mappings = doc.Document.Mappings.Select(m => new
                            { name = m.Name, kind = m.Kind.ToString() }).ToArray(),
                                udsMappings = doc.Document.Mappings.Where(m => m.Kind == TestTargetKind.UdsPreset)
                                    .Select(m => new { m.OperationName, m.AssetRevision, m.AssetSha256 }).ToArray(),
                                documentId = doc.Document.Id.Value,
                                phases = doc.Document.Phases.ToDictionary(p => p.Key.ToString(), p => p.Value.Select(Node).ToArray()),
                                waits = doc.Document.Walk().Where(n => n.Type == "Wait")
                                    .Select(n => new { id = n.Id.Value, milliseconds = n.Properties.GetValueOrDefault("milliseconds") }).ToArray() });
                        }
                        var flows = new List<object>();
                        foreach (var asset in disk.Definition.Assets.Where(a => a.Kind == ProjectWorkspaceService.PublicFlowKind))
                        {
                            var flow = await fresh.OpenPublicFlowEditorAsync(asset.Id);
                            flows.Add(new { name = asset.Name, id = asset.Id.Value, revision = asset.Revision,
                                parameters = flow.Document.Parameters.Select(p => new { name = p.Name, type = p.Type, direction = (int)p.Direction }).ToArray(), body = flow.Document.Body.Select(n => new { type = n.Type, name = n.Name }).ToArray() });
                        }
                        var dbcs = new List<object>();
                        foreach (var asset in disk.Definition.Assets.Where(a => a.Kind == ProjectWorkspaceService.DbcKind))
                        {
                            var dbc = await fresh.OpenDbcEditorAsync(asset.Id);
                            dbcs.Add(new { name = asset.Name, revision = asset.Revision, sha = asset.Sha256,
                                messages = dbc.Document.Model.Messages.Select(m => new { id = m.Id, name = m.Name,
                                    signals = m.Signals.Select(s => new { name = s.Name, factor = s.Factor, offset = s.Offset,
                                        alias = dbc.Document.DisplayNames.SignalAlias(m.Id, s.Name) }).ToArray() }).ToArray() });
                        }
                        var standards = new WaveReferenceCatalog(ProjectWavePaths.References(disk.RootDirectory))
                            .ListStandards().Select(s => new { name = s.Name, channels = s.Channels.Count }).ToArray();
                        var flash = await AutoTest.Specialists.Flash.NativeFlashProfileStore.LoadAsync(disk.RootDirectory);
                        result = new { ok = true, docs, flows, dbcs, standards,
                            flash = flash is null ? null : new { model = flash.Profile.EcuModelCode,
                                revision = flash.Profile.Revision, firmwareSha = flash.Profile.FirmwareSha256 } };
                        break;
                    default: throw new InvalidOperationException("Unknown control");
                }
            }
            else
            {
                if (session is null) throw new InvalidOperationException("Not initialized");
                var message = input.GetProperty("message").GetRawText();
                using var response = JsonDocument.Parse(await session.HandleAsync(message));
                result = response.RootElement.Clone();
            }
            Console.WriteLine(JsonSerializer.Serialize(result));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { controlError = error.Message }));
        }
    }
}
finally
{
    if (session is not null) await session.DisposeAsync();
    if (root is not null && Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
