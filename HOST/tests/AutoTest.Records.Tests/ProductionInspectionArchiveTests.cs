using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.IO.Compression;
using AutoTest.Records.Operator;
using Xunit;

namespace AutoTest.Records.Tests;

public sealed class ProductionInspectionArchiveTests
{
    private static Guid Save(string folder, DateTimeOffset startedAt,
        string outcome, DateTimeOffset? endedAt, string dut, bool commit)
    {
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, id.ToString("N") + ".json"),
            JsonSerializer.Serialize(new
            {
                Mode = "PRODUCTION", VerificationId = id,
                StartedUtc = startedAt, EndedUtc = endedAt,
                DutSerial = dut, Outcome = outcome,
                Cases = Enumerable.Range(1, 3).Select(index => new
                {
                    Name = "case" + index,
                    RunId = Guid.NewGuid(),
                    Verdict = index == 1 && outcome == "生产检测 FAIL"
                        ? "Failed" : "Passed",
                    ReportFile = "case" + index + ".html"
                }).ToArray(),
                PlannedCases = new[] { "case1", "case2", "case3" }
            }));
        if (endedAt.HasValue)
        {
            File.WriteAllText(Path.Combine(folder, id.ToString("N") + ".html"),
                "<html lang=\"zh-CN\"><body>Inspection " + outcome + "</body></html>");
            if (commit)
            {
                var complete = outcome is "生产检测 PASS" or "生产检测 FAIL";
                if (complete)
                {
                    var stem = id.ToString("N");
                    WritePackage(Path.Combine(folder, stem + ".zip"), id,
                        Path.Combine(folder, stem + ".json"),
                        Path.Combine(folder, stem + ".html"), "CAN_RX");
                }
                ProductionInspectionArchive.CommitTerminal(startedAt, id, outcome,
                    Path.GetDirectoryName(folder), requireArchive: complete);
            }
        }
        return id;
    }

    [Fact]
    public void OneDamagedParentReceiptDoesNotHideOtherFinishedStationHistory()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-history-corrupt-isolation-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var validId = Save(folder, started, "检测未完成",
                started.AddMinutes(1), "DUT-VALID", commit: true);
            var corrupt = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(folder, corrupt + ".json"),
                "{broken-json");
            var empty = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(folder, empty + ".json"), " ");

            var rows = ProductionInspectionArchive.ReadHistory(archiveRoot: root);
            var valid = Assert.Single(rows);
            Assert.Equal(validId, valid.InspectionId);
            Assert.Equal("DUT-VALID", valid.DutSerial);
            Assert.Equal("未完成", valid.Result);
            Assert.Null(valid.EvidenceArchivePath);
            Assert.Equal("{broken-json",
                File.ReadAllText(Path.Combine(folder, corrupt + ".json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(0L, 0L, true)]
    [InlineData(2L, 3L, true)]
    [InlineData(1L, 0L, false)]
    [InlineData(4L, 3L, false)]
    [InlineData(-1L, 3L, false)]
    public void ArchivedMalformedCanCountsMustAgreeWithRecordedLoss(
        long malformed, long dropped, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-can-loss-manifest-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            // These are internally consistent file-format fixtures, never
            // a claim that an ECU physically passed the production test.
            var id = Save(folder, started, "检测未完成",
                started.AddSeconds(2), "ECU-CAN-LOSS-RECORD", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                captureDropped: dropped, malformedCanIndications: malformed);
            if (valid)
            {
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "检测未完成", root, requireArchive: true);
                Assert.Equal("未完成", Assert.Single(
                    ProductionInspectionArchive.ReadHistory(
                        archiveRoot: root)).Result);
            }
            else
            {
                Assert.Throws<InvalidDataException>(() =>
                    ProductionInspectionArchive.CommitTerminal(started, id,
                        "检测未完成", root, requireArchive: true));
                Assert.False(File.Exists(Path.Combine(folder,
                    stem + ".committed.json")));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void InterruptedInspectionCanCommitAsIncompleteAfterRunTokenIsCanceled()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-canceled-attempt-evidence-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            const string interrupted = "STOP 已请求 · 检测未完成";
            var id = Save(folder, started, interrupted, started.AddSeconds(1),
                "DUT-STOP-001", commit: false);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();

            // Physical STOP still vetoes the canceled execution token;
            // that token cannot be used to publish any terminal marker.
            Assert.ThrowsAny<OperationCanceledException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    interrupted, root, requireArchive: false, ct: canceled.Token));
            Assert.False(File.Exists(Path.Combine(folder,
                id.ToString("N") + ".committed.json")));

            // Archiving a known-incomplete record is independent file IO,
            // explicitly not a CAN/FLASH/fixture continuation or PASS.
            ProductionInspectionArchive.CommitTerminal(started, id,
                interrupted, root, requireArchive: false,
                ct: CancellationToken.None);
            var history = Assert.Single(
                ProductionInspectionArchive.ReadHistory(archiveRoot: root));
            Assert.Equal("未完成", history.Result);
            Assert.Null(history.EvidenceArchivePath);
            Assert.True(File.Exists(Path.Combine(folder,
                id.ToString("N") + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    // File-level fixture follows the production ZIP schema; it is never
    // presented as evidence of physical ECU testing.
    private static void WritePackage(string path, Guid inspectionId,
        string receipt, string html, string canContents,
        bool mismatchedRawPass = false, bool mismatchedSessionRun = false,
        Guid? referencedWaveId = null, long captureDropped = 0,
        long timelineDropped = 0, bool invalidWaveRef = false,
        bool includeReferencedWave = false, bool waveOwnedByOtherCase = false,
        long? claimedCanReceived = null, bool emptyCanStream = false,
        bool emptyCaseFacts = false, bool falseAssertionInPass = false,
        bool missingStandardSnapshot = false,
        bool wrongFirmwareManifestHash = false, bool wrongProfileFirmwareHash = false,
        bool missingFrozenStandard = false,
        bool includeProjectClosure = false, bool omitProjectAsset = false,
        bool mismatchSessionAsset = false,
        bool modernAssessment = false, bool contradictAssessment = false,
        bool contradictContinuation = false,
        bool falseFunctionalFailure = false, bool mismatchRawFail = false,
        long caseDroppedEvents = 0,
        string? rawCanOverride = null,
        bool omitFinalCanNewline = false,
        byte[]? rawCanBytesOverride = null,
        long? malformedCanIndications = null)
    {
        var caseAssetId = Guid.NewGuid();
        const string caseRelativePath = "assets/current.test.json";
        var caseBytes = Encoding.UTF8.GetBytes("{\"Steps\":[]}");
        var caseSha = Convert.ToHexString(SHA256.HashData(caseBytes));
        var firmware = Encoding.UTF8.GetBytes(":00000001FF\n");
        var firmwareHash = Convert.ToHexString(SHA256.HashData(firmware));
        var evidence = new Dictionary<string, byte[]>
        {
            ["inspection.json"] = File.ReadAllBytes(receipt),
            ["report.html"] = File.ReadAllBytes(html),
            ["can/inspection.jsonl"] = emptyCanStream ? Array.Empty<byte>() :
                rawCanBytesOverride is not null ? rawCanBytesOverride :
                rawCanOverride is not null ?
                    Encoding.UTF8.GetBytes(rawCanOverride +
                        (omitFinalCanNewline ? "" : "\n")) :
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                {
                    TimeUtc = DateTimeOffset.UtcNow,
                    Kind = "CAN_RX_OBSERVED",
                    Bus = "DutCan",
                    Id = 0x123u,
                    ExtendedId = false,
                    Dlc = (byte)Math.Min(8, Encoding.UTF8.GetByteCount(canContents)),
                    // Oversized input is deliberately malformed for the
                    // bounded-line regression; ordinary fixtures use actual
                    // HEX data, not a synthetic claim of physical traffic.
                    Data = canContents.Length > 8192 ? canContents :
                        Convert.ToHexString(Encoding.UTF8.GetBytes(canContents)
                            .Take(8).ToArray()),
                    LostFrames = 0L
                }) + (omitFinalCanNewline ? "" : "\n")),
            ["snapshot/project.autotest"] = Encoding.UTF8.GetBytes("test-project"),
            ["snapshot/flash-profile.json"] = JsonSerializer.SerializeToUtf8Bytes(new
            {
                FirmwareRelativePath = "FLASH/固件/firmware.hex",
                FirmwareSha256 = wrongProfileFirmwareHash
                    ? new string('A', 64) : firmwareHash
            }),
            ["snapshot/firmware/firmware.hex"] = firmware
        };
        if (includeProjectClosure)
        {
            evidence["snapshot/project.autotest"] =
                JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Assets = new[]
                    {
                        new
                        {
                            Id = caseAssetId.ToString("D"),
                            Kind = "test-program",
                            RelativePath = caseRelativePath,
                            Sha256 = caseSha
                        }
                    }
                });
            if (!omitProjectAsset)
                evidence["snapshot/assets/" + caseRelativePath] = caseBytes;
        }
        using (var parent = JsonDocument.Parse(evidence["inspection.json"]))
        {
            var sequence = 0;
            foreach (var child in parent.RootElement.GetProperty("Cases").EnumerateArray())
            {
                var number = (++sequence).ToString("D2");
                var run = child.GetProperty("RunId").GetGuid();
                var verdict = child.GetProperty("Verdict").GetString();
                evidence["cases/" + number + "-report.html"] =
                    Encoding.UTF8.GetBytes("<html>synthetic case report</html>");
                object[] facts = emptyCaseFacts && sequence == 1 ? [] :
                    invalidWaveRef && sequence == 1
                    ? [new { Type = "WaveCheck", Evidence = "not-an-evidence-id", Status = 0 }]
                    : referencedWaveId is { } referenced && sequence == 1
                        ? [new { Type = "WaveCheck", Evidence = referenced.ToString("D"), Status = 0 }]
                        : falseAssertionInPass && sequence == 1
                            ? [new { Type = "AssertSignal", Evidence = "", Status = 2, Phase = 1 }]
                            : verdict == "Failed" && !falseFunctionalFailure
                                ? [new { Type = "AssertSignal", Evidence = "", Status = 2, Phase = 1 }]
                                : [new { Type = "CanWrite", Evidence = "", Status = 0, Phase = 1 }];
                evidence["cases/" + number + "-steps-and-can.json"] =
                    JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        RunId = run,
                        Verdict = mismatchedRawPass && sequence == 1 ? "Failed" :
                            mismatchRawFail && sequence == 1 ? "Passed" : verdict,
                        DroppedEvents = sequence == 1 ? caseDroppedEvents : 0,
                        Facts = facts
                    });
            }
        }
        if (includeReferencedWave && referencedWaveId is { } waveId)
        {
            using var parent = JsonDocument.Parse(evidence["inspection.json"]);
            var cases = parent.RootElement.GetProperty("Cases");
            var source = cases[waveOwnedByOtherCase ? 1 : 0]
                .GetProperty("RunId").GetGuid();
            var name = "waves/" + waveId.ToString("N") + ".wave.json";
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = waveId, run = source,
                referenceAssetId = missingStandardSnapshot
                    ? Guid.NewGuid() : (Guid?)null,
                referenceRevision = missingStandardSnapshot
                    ? 1 : (int?)null,
                referenceFingerprint = missingStandardSnapshot
                    ? new string('A', 64) : null
            });
            evidence[name] = payload;
            evidence[name + ".sha256"] = Encoding.UTF8.GetBytes(
                Convert.ToHexString(SHA256.HashData(payload)));
        }
        using (var parent = JsonDocument.Parse(evidence["inspection.json"]))
        {
            var inspectionReceipt = parent.RootElement;
            var count = inspectionReceipt.GetProperty("Cases").GetArrayLength();
            if (count > 0)
            {
                var sessionBytes = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        ProjectRunId = inspectionId, CompletedCases = count,
                        DutSerial = inspectionReceipt.GetProperty("DutSerial").GetString(),
                        ProjectCanTimelineDropped = timelineDropped,
                        WaveReferences = missingFrozenStandard ? new object[]
                        {
                            new
                            {
                                AssetId = Guid.NewGuid(), Revision = 1,
                                Sha256 = new string('A', 64)
                            }
                        } : Array.Empty<object>(),
                        ProjectResources = includeProjectClosure ? new object[]
                        {
                            new
                            {
                                AssetId = mismatchSessionAsset
                                    ? Guid.NewGuid() : caseAssetId,
                                Kind = "test-program",
                                RelativePath = caseRelativePath, Sha256 = caseSha
                            }
                        } : null,
                        Cases = inspectionReceipt.GetProperty("Cases").EnumerateArray()
                            .Select((child, index) => new
                            {
                                CaseRunId = mismatchedSessionRun && index == 0
                                    ? Guid.NewGuid()
                                    : child.GetProperty("RunId").GetGuid(),
                                Verdict = child.GetProperty("Verdict").GetString(),
                                AssessedState = child.GetProperty("Verdict").GetString() ==
                                    "Failed" ? "功能判定失败" : "实测通过",
                                Continuation = contradictContinuation && index == 0
                                    ? "Stop"
                                    : child.GetProperty("Verdict").GetString() ==
                                        "Failed" ? "ContinueAfterFunctionalFailure" : "Continue"
                            }).ToArray()
                    });
                if (modernAssessment)
                {
                    var summary = JsonSerializer.Deserialize<
                        Dictionary<string, object>>(sessionBytes)!;
                    summary["AssessedCases"] =
                        contradictAssessment ? count - 1 : count;
                    summary["VerifiedCompletedCases"] = count;
                    summary["AssessedSequenceStopped"] = false;
                    summary["FunctionalResult"] =
                        inspectionReceipt.GetProperty("Outcome").GetString() ==
                            "生产检测 FAIL" ? "Failed" : "Passed";
                    sessionBytes = JsonSerializer.SerializeToUtf8Bytes(summary);
                }
                evidence["project-run/summary.json"] = sessionBytes;
                evidence["project-run/can-timeline.json"] =
                    JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        ProjectRunId = inspectionId,
                        ContinuousAcrossCaseBoundaries = true,
                        ObservedFrames = 1L, DroppedEvents = timelineDropped,
                        Events = Array.Empty<object>()
                    });
            }
        }
        using var output = File.Create(path);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var item in evidence)
        {
            using var stream = zip.CreateEntry(item.Key).Open();
            stream.Write(item.Value);
        }
        using var manifest = zip.CreateEntry("archive-manifest.json").Open();
        var fields = new Dictionary<string, object>
        {
            ["Schema"] = "AutoTest.ProductionInspectionArchive/2",
            ["InspectionId"] = inspectionId,
            ["CanReceived"] = claimedCanReceived ?? 1L,
            ["CanTxUsbAcknowledged"] = 0L,
            ["DroppedEvents"] = captureDropped,
            ["FirmwareSha256"] = wrongFirmwareManifestHash
                ? new string('B', 64) : firmwareHash,
            ["Files"] = evidence.Select(item => new
            {
                Name = item.Key,
                Bytes = (long)item.Value.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(item.Value))
            }).ToArray()
        };
        if (malformedCanIndications.HasValue)
            fields["CanMalformedIndications"] = malformedCanIndications.Value;
        if (includeProjectClosure)
        {
            fields["ProjectManifestSha256"] =
                Convert.ToHexString(SHA256.HashData(
                    evidence["snapshot/project.autotest"]));
            fields["ProjectResources"] = new[]
            {
                new
                {
                    AssetId = caseAssetId, Kind = "test-program",
                    RelativePath = caseRelativePath, Sha256 = caseSha
                }
            };
        }
        JsonSerializer.Serialize(manifest, fields);
    }

    [Theory]
    [InlineData(0, 2, 8_000_000)]
    [InlineData(8_000_001, 2, 8_000_000)]
    [InlineData(8193, 1, 8192)]
    public void ParentReceiptAndCommitMarkerHaveRealFileReadLimits(
        int actualSize, int minimum, int maximum)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-production-record-bound-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var file = File.Create(path))
                file.SetLength(actualSize);
            var method = typeof(ProductionInspectionArchive).GetMethod(
                "ReadBoundedFile",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(
                () => method!.Invoke(null, [path, minimum, maximum]));
            Assert.IsType<InvalidDataException>(error.InnerException);
            Assert.Equal(actualSize, new FileInfo(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ValidParentBytesCanBeReadExactlyWithoutReplacingTheSource()
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-production-record-small-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = Encoding.UTF8.GetBytes("{\"Mode\":\"PRODUCTION\"}");
            File.WriteAllBytes(path, source);
            var method = typeof(ProductionInspectionArchive).GetMethod(
                "ReadBoundedFile",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            var actual = (byte[])method!.Invoke(null, [path, 2, 8_000_000])!;
            Assert.Equal(source, actual);
            Assert.Equal(source, File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CancelledInspectionCannotPublishATerminalMarker()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-cancel-marker-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "执行被取消，检测未完成",
                started.AddSeconds(1), "STOPPED-ECU", commit: false);
            using var stop = new CancellationTokenSource();
            stop.Cancel();

            Assert.Throws<OperationCanceledException>(() =>
                ProductionInspectionArchive.CommitTerminal(
                    started, id, "执行被取消，检测未完成",
                    root, requireArchive: false, ct: stop.Token));
            Assert.False(File.Exists(Path.Combine(folder,
                id.ToString("N") + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TerminalCommitCountsAttemptsNotCasesAndDistinctDutsSeparately()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspections-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            Save(folder, started, "生产检测 PASS", started.AddSeconds(12), "ECU-001", true);
            Save(folder, started, "生产检测 FAIL", started.AddSeconds(12), "ECU-001", true);
            Save(folder, started, "检测未完成", started.AddSeconds(12), "ECU-002", true);
            Save(folder, started, "执行中", null, "ECU-003", false);
            var summary = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(1, summary.Passed);
            Assert.Equal(1, summary.Failed);
            Assert.Equal(1, summary.Incomplete);
            Assert.Equal(1, summary.Active);
            Assert.Equal(3, summary.Finished);
            Assert.Equal(2, summary.DistinctDutCount);
            Assert.Contains("检测 3 次", summary.Display);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TerminalCannotCertifyAParentReceiptThatHistoryWouldReject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-oversized-parent-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "检测未完成",
                started.AddSeconds(1), "ECU-OVERSIZED", false);
            var receiptPath = Path.Combine(folder, id.ToString("N") + ".json");
            // Avoid allocating a huge buffer just to exercise the actual
            // production marker gate and the independent history size limit.
            using (var file = File.OpenWrite(receiptPath))
                file.SetLength(8_000_001);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "检测未完成", root, requireArchive: false));
            Assert.False(File.Exists(Path.Combine(folder,
                id.ToString("N") + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ZipEvidenceHashRequiresExactDecompressedLengthWithoutBufferingCan()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-zip-exact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "evidence.zip");
            var source = System.Text.Encoding.UTF8.GetBytes("real-CAN-test-evidence");
            using (var output = File.Create(path))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                using var entry = zip.CreateEntry("can/inspection.jsonl").Open();
                entry.Write(source);
            }
            using var input = File.OpenRead(path);
            using var check = new ZipArchive(input, ZipArchiveMode.Read);
            var item = check.GetEntry("can/inspection.jsonl")!;
            var method = typeof(ProductionInspectionArchive).GetMethod(
                "HashArchiveEntryExact",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var expected = Convert.ToHexString(SHA256.HashData(source));
            Assert.Equal(expected, method.Invoke(null, [item, (long)source.Length]));
            var bad = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                method.Invoke(null, [item, (long)source.Length - 1]));
            Assert.IsType<InvalidDataException>(bad.InnerException);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void OversizedCompressedZipManifestCannotCertifyProduction()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-zip-manifest-limit-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(4), "ECU-ZIP-LIMIT", false);
            var archive = Path.Combine(folder, id.ToString("N") + ".zip");
            using (var file = File.Create(archive))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            using (var entry = zip.CreateEntry("archive-manifest.json",
                       CompressionLevel.Fastest).Open())
            {
                // High compression ratio, no 64 MiB heap allocation:
                // exercise the actual decompressed ZIP metadata boundary.
                var chunk = new byte[65536];
                long remaining = 64L * 1024 * 1024 + 1;
                while (remaining > 0)
                {
                    var count = (int)Math.Min(remaining, chunk.Length);
                    entry.Write(chunk, 0, count);
                    remaining -= count;
                }
            }
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(folder,
                id.ToString("N") + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void InterruptedInspectionArchiveCannotClaimUnobservedCanFrames()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-incomplete-can-count-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "检测未完成",
                started.AddSeconds(2), "ECU-STOPPED", commit: false);
            var stem = id.ToString("N");
            // One real JSONL row in this file fixture, never two.
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                claimedCanReceived: 2, includeProjectClosure: true);
            var error = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "检测未完成", root, requireArchive: true));
            Assert.Contains("CAN 原始帧数", error.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RawCanLossCannotBeHiddenByZeroDroppedEventsInArchiveManifest()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-can-hidden-loss-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-LOSS", commit: false);
            var row = JsonSerializer.Serialize(new
            {
                TimeUtc = DateTimeOffset.UtcNow,
                Kind = "CAN_RX_OBSERVED",
                Bus = "DutCan",
                Id = 291u,
                ExtendedId = false,
                Dlc = (byte)1,
                Data = "00",
                LostFrames = 1L
            });
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                rawCanOverride: row, captureDropped: 0);
            var failure = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.Contains("丢帧", failure.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void KeypadOnlyCanReceptionCannotCertifyEcuProductionPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-keypad-not-ecu-can-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-NO-DUT-RX", commit: false);
            var row = JsonSerializer.Serialize(new
            {
                TimeUtc = DateTimeOffset.UtcNow,
                Kind = "CAN_RX_OBSERVED",
                Bus = "KeypadCan",
                Id = 0x123u,
                ExtendedId = false,
                Dlc = (byte)1,
                Data = "00",
                LostFrames = 0L
            });
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                rawCanOverride: row);
            var failure = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.Contains("ECU CAN", failure.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void DamagedUtf8CanRowCannotBecomeCommittedProductionEvidence()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-can-invalid-utf8-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-INVALID-UTF8", commit: false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "RX",
                // This is deliberately not UTF-8. The ZIP builder rehashes
                // these exact bytes: a matching archive-manifest hash is not
                // permission to reinterpret corrupted CAN evidence.
                rawCanBytesOverride: [(byte)0xFF, (byte)'\n']);
            var error = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.Contains("UTF-8", error.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ProductionArchiveCannotCertifyALastCanRowWithoutNewline()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-can-eof-boundary-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-TRUNCATED-CAN", commit: false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                omitFinalCanNewline: true);
            var failure = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.Contains("末行", failure.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("{broken JSON")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\"}")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\",\"TimeUtc\":\"2026-12-16T00:00:00Z\",\"Bus\":\"Unknown\",\"Id\":291,\"ExtendedId\":false,\"Dlc\":1,\"Data\":\"00\",\"LostFrames\":0}")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\",\"TimeUtc\":\"2026-12-16T00:00:00Z\",\"Bus\":\"DutCan\",\"Id\":2048,\"ExtendedId\":false,\"Dlc\":1,\"Data\":\"00\",\"LostFrames\":0}")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\",\"TimeUtc\":\"2026-12-16T00:00:00Z\",\"Bus\":\"DutCan\",\"Id\":291,\"ExtendedId\":false,\"Dlc\":2,\"Data\":\"00\",\"LostFrames\":0}")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\",\"TimeUtc\":\"2026-12-16T00:00:00Z\",\"Bus\":\"DutCan\",\"Id\":291,\"ExtendedId\":false,\"Dlc\":1,\"Data\":\"0000\",\"LostFrames\":0}")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\",\"TimeUtc\":\"2026-12-16T00:00:00Z\",\"Bus\":\"DutCan\",\"Id\":291,\"ExtendedId\":false,\"Dlc\":1,\"Data\":\"ZZ\",\"LostFrames\":0}")]
    [InlineData("{\"Kind\":\"CAN_RX_OBSERVED\",\"TimeUtc\":\"2026-12-16T00:00:00Z\",\"Bus\":\"DutCan\",\"Id\":291,\"ExtendedId\":false,\"Dlc\":1,\"Data\":\"00\"}")]
    public void ACanKindClaimWithoutARealFrameEnvelopeCannotCertifyAnInspection(
        string row)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-invalid-can-envelope-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-FAKE-RX", commit: false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "RX",
                rawCanOverride: row);
            var error = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.Contains("CAN", error.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void OversizedSingleCanJsonlRowCannotBeAllocatedBeforeLengthIsChecked()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-can-line-cap-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-INVALID-CAN", commit: false);
            var stem = id.ToString("N");
            // This is a disk fixture, not physical CAN traffic. An oversized
            // Data string must not reach an unbounded StreamReader.ReadLine.
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"),
                new string('A', 16384), includeProjectClosure: true);
            var error = Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.Contains("超限单行", error.Message);
            Assert.False(File.Exists(Path.Combine(folder,
                stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ExportedArchiveIsHashedBeforeReplacingAnExistingDestination()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-certified-export-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-EXPORT", true);
            var source = Path.Combine(folder, id.ToString("N") + ".zip");
            var destination = Path.Combine(root, "exported.zip");
            File.WriteAllText(destination, "old user export");
            ProductionInspectionArchive.CopyArchiveWithHashCheck(source, destination);
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(source)),
                SHA256.HashData(File.ReadAllBytes(destination)));
            Assert.Empty(Directory.GetFiles(root, "exported.zip.*.tmp"));
            var certified = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "ECU-EXPORT", 20, root));
            Assert.NotNull(certified.EvidenceArchiveSha256);
            var originalExport = File.ReadAllBytes(destination);
            File.AppendAllText(source, "changed after dialog opened");
            Assert.Throws<IOException>(() =>
                ProductionInspectionArchive.CopyArchiveWithHashCheck(
                    source, destination, certified.EvidenceArchiveSha256));
            Assert.Equal(originalExport, File.ReadAllBytes(destination));
            Assert.Empty(Directory.GetFiles(root, "exported.zip.*.tmp"));

            // A failed new export must keep the previous verified destination.
            File.Delete(source);
            Assert.Throws<FileNotFoundException>(() =>
                ProductionInspectionArchive.CopyArchiveWithHashCheck(source, destination));
            Assert.True(File.Exists(destination));
            Assert.Empty(Directory.GetFiles(root, "exported.zip.*.tmp"));
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CopyArchiveWithHashCheck(
                    destination, destination));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 1)]
    [InlineData(false, false, 0)]
    public void FormalFunctionalFailureRequiresMatchingActualAssertionAndCompleteCaseEvidence(
        bool falseFunctionalFailure, bool mismatchRawFail, long caseDroppedEvents)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-actual-functional-fail-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 FAIL", started.AddSeconds(3),
                "ECU-FAIL", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN1",
                falseFunctionalFailure: falseFunctionalFailure,
                mismatchRawFail: mismatchRawFail, caseDroppedEvents: caseDroppedEvents);
            if (falseFunctionalFailure || mismatchRawFail || caseDroppedEvents != 0)
            {
                Assert.Throws<InvalidDataException>(() =>
                    ProductionInspectionArchive.CommitTerminal(started, id,
                        "生产检测 FAIL", root, requireArchive: true));
                Assert.False(File.Exists(Path.Combine(folder, stem + ".committed.json")));
            }
            else
            {
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 FAIL", root, requireArchive: true);
                Assert.Equal(1, ProductionInspectionArchive.ReadDay(
                    started.LocalDateTime.Date, root).Failed);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void IncompleteReceiptDoesNotCertifyAnUncommittedZip()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-draft-export-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "检测未完成", started.AddSeconds(3),
                "ECU-DRAFT-ZIP", false);
            File.WriteAllText(Path.Combine(folder, id.ToString("N") + ".zip"),
                "uncommitted evidence");
            ProductionInspectionArchive.CommitTerminal(started, id,
                "检测未完成", root, requireArchive: false);
            var row = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "ECU-DRAFT-ZIP", 20, root));
            Assert.True(row.HasCertifiedReport);
            Assert.Null(row.EvidenceArchivePath);
            Assert.Null(row.EvidenceArchiveSha256);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void NewInspectionPassRequiresIntactEvidenceZip()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-archive-integrity-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(8), "ECU-ARCHIVE", false);
            Assert.Throws<IOException>(() => ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", root, requireArchive: true));

            var archive = Path.Combine(folder, id.ToString("N") + ".zip");
            WritePackage(archive, id,
                Path.Combine(folder, id.ToString("N") + ".json"),
                Path.Combine(folder, id.ToString("N") + ".html"),
                "{\"Kind\":\"CAN_RX_OBSERVED\"}");
            ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", root, requireArchive: true);
            Assert.Equal(1, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Passed);
            var saved = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "ECU-ARCHIVE", 20, root));
            Assert.Equal(archive, saved.EvidenceArchivePath);
            File.AppendAllText(archive, "tamper");
            Assert.Equal(1, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Corrupt);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void InterruptedHistoryShowsAllPlannedCasesAndUnreachedCasesAsNotRun()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-incomplete-cases-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Guid.NewGuid();
            var filename = Path.Combine(day, id.ToString("N") + ".json");
            var record = new
            {
                Mode = "PRODUCTION", VerificationId = id,
                StartedUtc = started, EndedUtc = started.AddSeconds(7),
                DutSerial = "EPB-015", Outcome = "检测未完成",
                Error = "第 2 项执行中断",
                InterruptionStage = "TEST · 第 2 项 电机检测",
                StationDisposition = "IGN OFF 已确认；夹具释放未确认",
                Cases = new[]
                {
                    new { Name = "夹具检测", Verdict = "Passed", RunId = "", ReportFile = "" }
                },
                PlannedCases = new[] { "夹具检测", "电机检测", "诊断检测" }
            };
            File.WriteAllText(filename, JsonSerializer.Serialize(record));
            File.WriteAllText(Path.Combine(day, id.ToString("N") + ".html"),
                "<html>incomplete</html>");
            ProductionInspectionArchive.CommitTerminal(
                started, id, "检测未完成", root, requireArchive: false);

            var entry = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "EPB-015", 10, root));
            Assert.Equal("1/3 项", entry.CaseCountLabel);
            Assert.Equal("TEST · 第 2 项 电机检测", entry.InterruptionStage);
            Assert.Contains("夹具释放未确认", entry.StationDisposition);
            Assert.Equal(3, entry.Cases.Count);
            Assert.Equal("通过", entry.Cases[0].VerdictLabel);
            Assert.Equal("未执行", entry.Cases[1].VerdictLabel);
            Assert.Equal("诊断检测", entry.Cases[2].Name);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CandidatePassWithoutMarkerMustNeverCountAsPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspections-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS", started.AddSeconds(6),
                "ECU-010", false);
            var before = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(0, before.Passed);
            Assert.Equal(1, before.Incomplete);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: false));
            Assert.Equal(0, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Passed);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX");
            ProductionInspectionArchive.CommitTerminal(started, id, "生产检测 PASS", root,
                requireArchive: true);
            Assert.Equal(1, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Passed);
            File.AppendAllText(Path.Combine(folder, id.ToString("N") + ".html"), "tamper");
            var corrupted = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(0, corrupted.Passed);
            Assert.Equal(1, corrupted.Corrupt);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void HistoryUsesOneParentAttemptAndNeverPromotesTamperedOrUncommittedPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspection-history-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var pass = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(12), "EPB-101", true);
            var uncommitted = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(14), "EPB-101", false);
            var fail = Save(folder, started, "生产检测 FAIL",
                started.AddSeconds(16), "EPB-102", true);
            var history = ProductionInspectionArchive.ReadHistory(
                "EPB-10", 100, root);
            Assert.Equal(3, history.Count);
            Assert.Equal("PASS", history.Single(x => x.InspectionId == pass).Result);
            Assert.Equal("FAIL", history.Single(x => x.InspectionId == fail).Result);
            var pending = history.Single(x => x.InspectionId == uncommitted);
            Assert.Equal("未结案", pending.Result);
            Assert.Null(pending.ReportPath);
            Assert.Equal(2, ProductionInspectionArchive
                .ReadHistory("EPB-101", 100, root).Count);

            File.AppendAllText(Path.Combine(folder, pass.ToString("N") + ".html"),
                "external modification");
            var tampered = ProductionInspectionArchive.ReadHistory(
                "EPB-101", 100, root).Single(x => x.InspectionId == pass);
            Assert.Equal("记录异常", tampered.Result);
            Assert.False(tampered.HasCertifiedReport);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TwoCertifiedCopiesWithDifferentCanArchivesAreAConflict()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-cross-root-archive-" + Guid.NewGuid().ToString("N"));
        var firstRoot = Path.Combine(root, "first");
        var secondRoot = Path.Combine(root, "second");
        var started = DateTimeOffset.Now;
        var firstDay = ProductionInspectionArchive.FolderFor(started, firstRoot);
        var secondDay = ProductionInspectionArchive.FolderFor(started, secondRoot);
        Directory.CreateDirectory(firstDay);
        Directory.CreateDirectory(secondDay);
        try
        {
            var id = Save(firstDay, started, "生产检测 PASS",
                started.AddSeconds(8), "ECU-CROSSROOT", false);
            var stem = id.ToString("N");
            File.Copy(Path.Combine(firstDay, stem + ".json"),
                Path.Combine(secondDay, stem + ".json"));
            File.Copy(Path.Combine(firstDay, stem + ".html"),
                Path.Combine(secondDay, stem + ".html"));

            WritePackage(Path.Combine(firstDay, stem + ".zip"), id,
                Path.Combine(firstDay, stem + ".json"),
                Path.Combine(firstDay, stem + ".html"), "CAN1-ORIGINAL");
            WritePackage(Path.Combine(secondDay, stem + ".zip"), id,
                Path.Combine(secondDay, stem + ".json"),
                Path.Combine(secondDay, stem + ".html"), "CAN1-DIFFERENT");
            ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", firstRoot, requireArchive: true);
            ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", secondRoot, requireArchive: true);

            var roots = new[] { firstRoot, secondRoot };
            var inconsistent = ProductionInspectionArchive.ReadDayFromRoots(
                started.LocalDateTime.Date, roots);
            Assert.Equal(0, inconsistent.Passed);
            Assert.Equal(1, inconsistent.Corrupt);
            var conflicting = Assert.Single(
                ProductionInspectionArchive.ReadHistoryFromRoots(
                    roots, "ECU-CROSSROOT"));
            Assert.Equal("记录异常", conflicting.Result);
            Assert.Null(conflicting.ReportPath);
            Assert.Null(conflicting.EvidenceArchivePath);

            // Literal backups of the same signed bytes are one attempt.
            File.Copy(Path.Combine(firstDay, stem + ".zip"),
                Path.Combine(secondDay, stem + ".zip"), overwrite: true);
            File.Copy(Path.Combine(firstDay, stem + ".committed.json"),
                Path.Combine(secondDay, stem + ".committed.json"), overwrite: true);
            var restored = ProductionInspectionArchive.ReadDayFromRoots(
                started.LocalDateTime.Date, roots);
            Assert.Equal(1, restored.Passed);
            Assert.Equal(0, restored.Corrupt);
            Assert.True(Assert.Single(
                ProductionInspectionArchive.ReadHistoryFromRoots(
                    roots, "ECU-CROSSROOT")).HasCertifiedReport);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public void ReadableZipWithoutManifestMustNotPublishProductionPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-missing-archive-manifest-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-NO-MANIFEST", false);
            var archive = Path.Combine(folder, id.ToString("N") + ".zip");
            using (var output = File.Create(archive))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            using (var entry = new StreamWriter(
                zip.CreateEntry("can/inspection.jsonl").Open()))
                entry.Write("CAN_RX_OBSERVED");
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(
                    started, id, "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(folder,
                id.ToString("N") + ".committed.json")));
            Assert.Equal(0, ProductionInspectionArchive.ReadDay(
                started.LocalDateTime.Date, root).Passed);
        }
        finally { Directory.Delete(root, recursive: true); }
    }


    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CertifiedProductionCannotContradictApplicationCaseAssessments(
        bool contradictAssessment, bool contradictContinuation)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-assessed-cases-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(7), "ECU-ASSESSED", commit: false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                modernAssessment: true,
                contradictAssessment: contradictAssessment,
                contradictContinuation: contradictContinuation);
            if (contradictAssessment || contradictContinuation)
                Assert.Throws<InvalidDataException>(() =>
                    ProductionInspectionArchive.CommitTerminal(
                        started, id, "生产检测 PASS", root, requireArchive: true));
            else
                ProductionInspectionArchive.CommitTerminal(
                    started, id, "生产检测 PASS", root, requireArchive: true);

            Assert.Equal(contradictAssessment || contradictContinuation ? 0 : 1,
                ProductionInspectionArchive.ReadDay(
                    started.LocalDateTime.Date, root).Passed);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void OfficialPassRequiresCompleteCaseEvidenceInArchive()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-case-archive-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(7), "ECU-MISSING-CASE", false);
            var stem = id.ToString("N");
            var zipPath = Path.Combine(day, stem + ".zip");
            WritePackage(zipPath, id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1");
            using (var output = new FileStream(zipPath, FileMode.Open,
                       FileAccess.ReadWrite))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Update))
            {
                zip.GetEntry("cases/02-steps-and-can.json")!.Delete();
            }
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(
                    started, id, "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }


    [Fact]
    public void MissingContinuousProjectRunEvidencePreventsFormalCommit()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-project-run-evidence-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(7), "ECU-NO-PROJECT-RUN", false);
            var stem = id.ToString("N");
            var zipPath = Path.Combine(day, stem + ".zip");
            WritePackage(zipPath, id, Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1");
            using (var stream = new FileStream(zipPath, FileMode.Open,
                       FileAccess.ReadWrite))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Update))
                zip.GetEntry("project-run/can-timeline.json")!.Delete();

            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(
                    started, id, "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }


    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ValidHashesCannotCertifyContradictoryTestRunEvidence(
        bool mismatchedRawPass, bool mismatchedSessionRun)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-case-identity-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(4), "ECU-CASE-IDENTITY", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                mismatchedRawPass, mismatchedSessionRun);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(
                    started, id, "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("生产检测 PASS")]
    [InlineData("生产检测 FAIL")]
    public void FinishedProductionResultCannotBypassArchiveCertification(string verdict)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-no-bypass-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, verdict, started.AddSeconds(1),
                "ECU-NO-ARCHIVE-BYPASS", false);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id, verdict,
                    root, requireArchive: false));
            Assert.False(File.Exists(Path.Combine(day, id.ToString("N") +
                ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void AWaveIdReferencedByActualTestFactsMustBeInCertifiedZip()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-closure-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(6), "ECU-WAVE-REF", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                referencedWaveId: Guid.NewGuid());
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void FormallyCertifiedRunCannotHideLostCanEvidence(
        long captureDropped, long timelineDropped)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-can-health-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 FAIL",
                started.AddSeconds(3), "ECU-LOST-CAN", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                captureDropped: captureDropped, timelineDropped: timelineDropped);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 FAIL", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void MalformedWaveReferenceCannotBeSilentlyOmittedFromCertifiedArchive()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-invalid-wave-id-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(2), "ECU-BAD-WAVE-ID", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                invalidWaveRef: true);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void AValidWaveHashFromAnotherCaseCannotCertifyTheClaimingCase()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-cross-case-wave-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-CROSS-CASE-WAVE", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                referencedWaveId: Guid.NewGuid(),
                includeReferencedWave: true, waveOwnedByOtherCase: true);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormalCanCountersMustMatchPhysicallyArchivedJsonLines(bool emptyLog)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-can-row-audit-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(3), "ECU-CAN-COUNT", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                claimedCanReceived: emptyLog ? 1 : 2,
                emptyCanStream: emptyLog);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void FormalArchiveMustContainTheFrozenFirmwareSourceFile()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-firmware-archive-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(6), "ECU-FIRMWARE-ZIP", false);
            var stem = id.ToString("N");
            var zipPath = Path.Combine(day, stem + ".zip");
            WritePackage(zipPath, id, Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1");
            using (var fs = new FileStream(zipPath, FileMode.Open,
                       FileAccess.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Update))
                zip.GetEntry("snapshot/firmware/firmware.hex")!.Delete();
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }


    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CompleteFormalResultRequiresRealFactsConsistentWithPassedCase(
        bool missingSteps, bool failedAssert)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-executed-facts-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-CASE-FACTS", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                emptyCaseFacts: missingSteps, falseAssertionInPass: failedAssert);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void AuthenticatedWaveComparisonCannotOmitItsReferencedStandard()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-standard-closure-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Save(day, started, "生产检测 PASS",
                started.AddSeconds(4), "ECU-STANDARD-REF", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(day, stem + ".zip"), id,
                Path.Combine(day, stem + ".json"),
                Path.Combine(day, stem + ".html"), "CAN1",
                referencedWaveId: Guid.NewGuid(),
                includeReferencedWave: true, missingStandardSnapshot: true);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(day, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void BrokenCertificationMarkerRemainsVisibleAsAbnormalHistory()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-corrupt-marker-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-BAD-MARKER", true);
            File.WriteAllText(Path.Combine(folder,
                id.ToString("N") + ".committed.json"), "{broken-json");
            var row = Assert.Single(ProductionInspectionArchive.ReadHistory(
                archiveRoot: root));
            Assert.Equal(id, row.InspectionId);
            Assert.Equal("记录异常", row.Result);
            Assert.False(row.HasCertifiedReport);
            Assert.Null(row.ReportPath);
            Assert.Contains("归档", row.Error);
            Assert.Equal(1, ProductionInspectionArchive.ReadDay(
                started.LocalDateTime.Date, root).Corrupt);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CertifiedFirmwareMustMatchBothFlashProfileAndJobHash(
        bool wrongManifest, bool wrongProfile)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-flash-identity-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(6), "ECU-FLASH-HASH", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN1",
                wrongFirmwareManifestHash: wrongManifest,
                wrongProfileFirmwareHash: wrongProfile);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(folder, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void OldReceiptOnlyMarkerCannotCertifyAProductionPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-legacy-pass-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-UNVERIFIED", false);
            var stem = id.ToString("N");
            var receipt = File.ReadAllBytes(Path.Combine(folder, stem + ".json"));
            var html = File.ReadAllBytes(Path.Combine(folder, stem + ".html"));
            File.WriteAllText(Path.Combine(folder, stem + ".committed.json"),
                JsonSerializer.Serialize(new
                {
                    SchemaVersion = 1, VerificationId = id, Outcome = "生产检测 PASS",
                    ReceiptSha256 = Convert.ToHexString(SHA256.HashData(receipt)),
                    HtmlSha256 = Convert.ToHexString(SHA256.HashData(html))
                }));

            var history = Assert.Single(ProductionInspectionArchive.ReadHistory(
                archiveRoot: root));
            Assert.Equal("记录异常", history.Result);
            Assert.False(history.HasCertifiedReport);
            var day = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(0, day.Passed);
            Assert.Equal(1, day.Corrupt);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void SessionPinnedWaveStandardMustBePresentEvenWhenNoComparisonSucceeded()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-pin-audit-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-WAVE-PIN", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                missingFrozenStandard: true);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(folder, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectResourceClosureCertifiesOnlyPresentHashPinnedAssets(bool omitAsset)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-snapshot-closure-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-CLOSURE", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                includeProjectClosure: true, omitProjectAsset: omitAsset);
            if (omitAsset)
            {
                Assert.Throws<InvalidDataException>(() =>
                    ProductionInspectionArchive.CommitTerminal(started, id,
                        "生产检测 PASS", root, requireArchive: true));
                Assert.False(File.Exists(Path.Combine(folder,
                    stem + ".committed.json")));
            }
            else
            {
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true);
                Assert.Equal(1, ProductionInspectionArchive.ReadDay(
                    started.LocalDateTime.Date, root).Passed);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ExecutorAndArchiveCannotClaimDifferentFrozenProjectResources()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-session-resource-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(5), "ECU-ASSET-DRIFT", false);
            var stem = id.ToString("N");
            WritePackage(Path.Combine(folder, stem + ".zip"), id,
                Path.Combine(folder, stem + ".json"),
                Path.Combine(folder, stem + ".html"), "CAN_RX",
                includeProjectClosure: true, mismatchSessionAsset: true);
            Assert.Throws<InvalidDataException>(() =>
                ProductionInspectionArchive.CommitTerminal(started, id,
                    "生产检测 PASS", root, requireArchive: true));
            Assert.False(File.Exists(Path.Combine(folder, stem + ".committed.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
