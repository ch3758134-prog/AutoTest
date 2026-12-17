using System.Security.Cryptography;
using AutoTest.Specialists.Uds.Workbench;
using Xunit;

namespace AutoTest.Specialists.Tests.Uds;

public sealed class UdsWorkbenchTests
{
    private static UdsToolProfile Profile(int p2 = 1000) =>
        new("ECU", "ECU_A", 0x7E0, 0x7E8, p2, Math.Max(p2, 1000));

    [Theory]
    [InlineData("22 F1 90")]
    [InlineData("0x22,0xF1,0x90")]
    [InlineData("22-F1-90")]
    public void HexEditorParsesCommonRepresentations(string source) =>
        Assert.Equal(new byte[] { 0x22,0xF1,0x90 }, UdsHex.Parse(source));

    [Theory]
    [InlineData("22F19")]
    [InlineData("22 GG 90")]
    [InlineData("")]
    public void MalformedHexIsRejected(string text) =>
        Assert.Throws<FormatException>(() => UdsHex.Parse(text));

    [Theory]
    [InlineData(1024 * 1024 + 1, true)]
    [InlineData(8 * 1024 * 1024 + 1, false)]
    public async Task UdsScriptAndReplayRejectOversizedRealDiskInput(
        int fileBytes, bool isScript)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-uds-limit-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var file = File.Create(path))
                file.SetLength(fileBytes);
            if (isScript)
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    UdsToolDocumentStore.LoadSnapshotAsync(path));
            else
            {
                var replay = new UdsReplayWorkspace();
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    replay.LoadAsync(path));
            }
            Assert.Equal(fileBytes, new FileInfo(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ServiceFileReopensAndRejectsInvalidEndpoint()
    {
        string path=Path.Combine(Path.GetTempPath(),"uds_service_"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            var original = new UdsToolDocument(1,Profile(),[
                new UdsServiceDefinition("Read VIN","22 F1 90","")]);
            await UdsToolDocumentStore.SaveAsync(path,original);
            var loaded=await UdsToolDocumentStore.LoadAsync(path);
            Assert.Equal("Read VIN",Assert.Single(loaded.Services).Name);
            Assert.Equal(original.Profile,loaded.Profile);
            var snapshot = await UdsToolDocumentStore.LoadSnapshotAsync(path);
            Assert.Equal(original.Profile, snapshot.Document.Profile);
            Assert.Equal("Read VIN", Assert.Single(snapshot.Document.Services).Name);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(
                await File.ReadAllBytesAsync(path))), snapshot.Sha256);
            Assert.Throws<ArgumentException>(() => UdsToolDocumentStore.Validate(
                original with { Profile=original.Profile with { TxId=original.Profile.RxId } }));
        }
        finally { if(File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task EditedUdsSequenceCannotOverwriteExternalChangeOrNewFilename()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-uds-save-conflict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "sequence.uds.json");
        try
        {
            var document = new UdsToolDocument(1, Profile(),
                [new UdsServiceDefinition("VIN", "22 F1 90", "")]);
            await UdsToolDocumentStore.SaveAsync(path, document,
                requireNew: true);
            var saved = await UdsToolDocumentStore.LoadSnapshotAsync(path);
            await Assert.ThrowsAsync<IOException>(() =>
                UdsToolDocumentStore.SaveAsync(path, document,
                    requireNew: true));
            var changed = document with
            {
                Services = [new UdsServiceDefinition("Version", "22 F1 87", "")]
            };
            await UdsToolDocumentStore.SaveAsync(path, changed,
                expectedSha256: saved.Sha256);
            var newSnapshot = await UdsToolDocumentStore.LoadSnapshotAsync(path);
            await Assert.ThrowsAsync<IOException>(() =>
                UdsToolDocumentStore.SaveAsync(path, document,
                    expectedSha256: saved.Sha256));
            Assert.Equal(newSnapshot.Sha256,
                (await UdsToolDocumentStore.LoadSnapshotAsync(path)).Sha256);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task UdsSaveRequiresOpenedFingerprintToReplaceExistingSequence()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "at-uds-no-clobber-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "sequence.uds.json");
        try
        {
            var original = new UdsToolDocument(1, Profile(),
                [new UdsServiceDefinition("VIN", "22 F1 90", "")]);
            await UdsToolDocumentStore.SaveAsync(path, original);
            var first = await UdsToolDocumentStore.LoadSnapshotAsync(path);
            var updated = original with
            {
                Services = [new UdsServiceDefinition("Software", "22 F1 88", "")]
            };
            // An unspecified fingerprint is an import/new-file intent, never
            // authorization to destroy an existing UDS diagnostic script.
            await Assert.ThrowsAsync<IOException>(() =>
                UdsToolDocumentStore.SaveAsync(path, updated));
            Assert.Equal(first.Sha256,
                (await UdsToolDocumentStore.LoadSnapshotAsync(path)).Sha256);
            await UdsToolDocumentStore.SaveAsync(path, updated,
                expectedSha256: first.Sha256);
            var reloaded = await UdsToolDocumentStore.LoadSnapshotAsync(path);
            Assert.NotEqual(first.Sha256, reloaded.Sha256);
            Assert.Equal("Software", Assert.Single(reloaded.Document.Services).Name);
            Assert.Empty(Directory.EnumerateFiles(folder, "*.bak"));
            Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task UdsFileLeaseRejectsReplacementWithoutDamagingSource()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "at-uds-lease-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "sequence.uds.json");
        try
        {
            var document = new UdsToolDocument(1, Profile(),
                [new UdsServiceDefinition("VIN", "22 F1 90", "")]);
            await UdsToolDocumentStore.SaveAsync(path, document);
            var first = await UdsToolDocumentStore.LoadSnapshotAsync(path);
            var bytes = await File.ReadAllBytesAsync(path);
            var modified = document with
            {
                Services = [new UdsServiceDefinition("Version", "22 F1 87", "")]
            };
            using (var lease = new FileStream(path, FileMode.Open,
                       FileAccess.Read, FileShare.Read))
                await Assert.ThrowsAnyAsync<IOException>(() =>
                    UdsToolDocumentStore.SaveAsync(path, modified,
                        expectedSha256: first.Sha256));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Empty(Directory.EnumerateFiles(folder, "*.bak"));
            Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ReplayRejectsMismatchedRequestWithoutAdvancing()
    {
        var replay = new UdsReplayWorkspace();
        replay.Load(new UdsReplayDocument(1,[new UdsReplayRecord(
            "22 F1 90", ["7F 22 78","62 F1 90 4D 4F 43 4B"],
            [new UdsCanTraceRow("RX", "03 7F 22 78")])]));
        Assert.Throws<InvalidOperationException>(()=>replay.Consume("22 AA BB"));
        Assert.Equal(0,replay.Position);
        var result=replay.Consume("22 F1 90");
        Assert.Equal("Replay",result.Source);
        Assert.Equal(Guid.Empty, result.CorrelationId); // no invented physical-event identity
        Assert.Equal("Accepted",result.Outcome);
        Assert.Equal(1,replay.Position);
        Assert.Single(result.Frames);
    }

    [Fact]
    public void OnlyPendingResponsesCannotCreateAReplayPositive()
    {
        var replay = new UdsReplayWorkspace();
        replay.Load(new UdsReplayDocument(1,[new UdsReplayRecord("22 F1 90",
            ["7F 22 78"],[])]));
        var result=replay.Consume("22 F1 90");
        Assert.Equal("Uncertain",result.Outcome);
        Assert.Equal("REPLAY_NO_FINAL_RESPONSE",result.ErrorCode);
    }
}
