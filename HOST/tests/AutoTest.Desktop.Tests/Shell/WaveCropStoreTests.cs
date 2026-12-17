using AutoTest.Desktop.Shell;
using AutoTest.Specialists.Wave;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class WaveCropStoreTests
{
    [Fact]
    public void CropSidecarPersistsActionMarkersAndCursorEditsWithoutTouchingRawEvidence()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-crop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = Guid.NewGuid();
            var evidence = new[] { Guid.NewGuid(), Guid.NewGuid() };
            Directory.CreateDirectory(Path.Combine(root, "evidence"));
            var raw = Path.Combine(root, "evidence", evidence[0].ToString("N") + ".wave.json");
            File.WriteAllText(raw, "{\"physicalCapture\":true}");
            var original = File.ReadAllBytes(raw);
            var record = new WaveCropRecord(1, session, evidence, 1.2, 8.6,
                true, false, true, "自动识别建议",
                [new WaveActionMarker(2.1, 3.1, "保持 K7,K10"),
                 new WaveActionMarker(4.5, 5.5, "保持 K12,K13")],
                DateTimeOffset.UtcNow);
            WaveCropStore.Save(root, record);
            var loaded = WaveCropStore.Read(root, session, evidence);
            Assert.NotNull(loaded);
            Assert.True(loaded.HasSelection);
            Assert.True(loaded.AutomaticallyLocated);
            Assert.True(loaded.CaptureComplete);
            Assert.Equal(2, loaded.Actions.Length);

            WaveCropStore.Save(root, loaded with
            {
                StartSeconds = .8,
                EndSeconds = 9.2,
                AutomaticallyLocated = false,
                ManuallyAdjusted = true
            });
            var updated = WaveCropStore.Read(root, session, evidence);
            Assert.NotNull(updated);
            Assert.True(updated.ManuallyAdjusted);
            Assert.Equal(.8, updated.StartSeconds);
            Assert.Equal(9.2, updated.EndSeconds);
            Assert.Equal(original, File.ReadAllBytes(raw));
            Assert.Throws<InvalidDataException>(() =>
                WaveCropStore.Read(root, session, [Guid.NewGuid()]));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OneWaveCanBeTrimmedAndSavedWithoutChangingOriginalCapture()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-one-wave-crop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = Guid.NewGuid();
            var evidence = Guid.NewGuid();
            var evidenceFolder = Path.Combine(root, "evidence");
            Directory.CreateDirectory(evidenceFolder);
            var raw = Path.Combine(evidenceFolder, evidence.ToString("N") + ".wave.json");
            File.WriteAllText(raw, "real-captured-samples");
            var originalBytes = File.ReadAllBytes(raw);

            // Completion after the user's stop is independent of whether the
            // response-boundary detection happened to be confident.
            var suggested = new WaveCropRecord(1, session, [evidence],
                0.1, 5.8, false, false, true,
                "完整实测区间", [], DateTimeOffset.UtcNow);
            WaveCropStore.Save(root, suggested);
            var reviewed = suggested with
            {
                StartSeconds = 0.5,
                EndSeconds = 4.2,
                ManuallyAdjusted = true,
                Note = "人工微调 A/B"
            };
            WaveCropStore.Save(root, reviewed);

            var stored = WaveCropStore.Read(root, session, [evidence]);
            Assert.NotNull(stored);
            Assert.Single(stored.EvidenceIds);
            Assert.Equal(0.5, stored.StartSeconds);
            Assert.Equal(4.2, stored.EndSeconds);
            Assert.True(stored.HasSelection);
            Assert.True(stored.ManuallyAdjusted);
            Assert.True(stored.CaptureComplete);
            Assert.Equal(originalBytes, File.ReadAllBytes(raw));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ABLargeEscapedMarkerCannotOverwritePreviouslyReadableSelection()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-oversize-crop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = Guid.NewGuid();
            var evidence = Guid.NewGuid();
            var original = new WaveCropRecord(1, session, [evidence],
                -0.1, 4.2, false, true, true, "已确认的 A/B",
                [], DateTimeOffset.UtcNow);
            WaveCropStore.Save(root, original);
            var file = Path.Combine(root, "cuts", session.ToString("N") + ".json");
            var bytes = File.ReadAllBytes(file);

            // 100 valid 160-character markers containing escaped control
            // characters exceed the 64 KiB admission bound after JSON
            // serialization, even though their in-memory names are short.
            var expanded = original with
            {
                Actions = Enumerable.Range(0, 100)
                    .Select(i => new WaveActionMarker(i, i + 1,
                        new string('\u0001', 160))).ToArray()
            };
            Assert.Throws<InvalidDataException>(() =>
                WaveCropStore.Save(root, expanded));
            Assert.Equal(bytes, File.ReadAllBytes(file));
            var reopened = WaveCropStore.Read(root, session, [evidence]);
            Assert.NotNull(reopened);
            Assert.True(reopened.ManuallyAdjusted);
            Assert.Equal(-0.1, reopened.StartSeconds);
            Assert.Equal(4.2, reopened.EndSeconds);
            Assert.Empty(Directory.EnumerateFiles(
                Path.Combine(root, "cuts"), "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NegativePlotTimeCanBeSavedAsAnEditableCrop()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-negative-crop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = Guid.NewGuid();
            var evidence = Guid.NewGuid();
            var crop = new WaveCropRecord(1, session, [evidence],
                -.01, 4.38, true, false, true,
                "", [], DateTimeOffset.UtcNow);
            WaveCropStore.Save(root, crop);
            var loaded = WaveCropStore.Read(root, session, [evidence]);
            Assert.NotNull(loaded);
            Assert.True(loaded.HasSelection);
            Assert.Equal(-.01, loaded.StartSeconds);
            Assert.Equal(4.38, loaded.EndSeconds);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SelectionIsIndependentOfAutomaticConfidenceAndExecutionMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-crop-metadata-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = Guid.NewGuid();
            var evidence = Guid.NewGuid();
            var crop = new WaveCropRecord(1, session, [evidence],
                0.1, 2.4, false, false, false,
                "", [], DateTimeOffset.UtcNow);
            WaveCropStore.Save(root, crop);
            var loaded = WaveCropStore.Read(root, session, [evidence]);
            Assert.NotNull(loaded);
            Assert.True(loaded.HasSelection);
            Assert.False(loaded.AutomaticallyLocated);
            Assert.False(loaded.CaptureComplete);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
