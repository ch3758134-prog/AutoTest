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
    public void IncompleteRecordingCannotPretendToBeAutomaticallyLocated()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-incomplete-crop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var evidence = new[] { Guid.NewGuid() };
            Assert.Throws<InvalidDataException>(() =>
                WaveCropStore.Save(root, new WaveCropRecord(1, Guid.NewGuid(),
                    evidence, 0.2, 1.2, true, false, false,
                    "错误的完成状态", [], DateTimeOffset.UtcNow)));
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
