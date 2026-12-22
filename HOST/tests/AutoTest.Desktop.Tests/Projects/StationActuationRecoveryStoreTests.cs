using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class StationActuationRecoveryStoreTests
{
    [Fact]
    public void InterruptedClampPersistsAcrossAttemptsUntilRealRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = Guid.NewGuid();
            StationActuationRecoveryStore.Begin(first, "ECU-001", "SLOT-01",
                "Before physical output", root);
            Assert.Equal(first, StationActuationRecoveryStore.ReadPending(root)!.AttemptId);
            Assert.Throws<InvalidOperationException>(() =>
                StationActuationRecoveryStore.Begin(Guid.NewGuid(), "ECU-002",
                    "SLOT-01", "next run", root));
            Assert.Throws<InvalidOperationException>(() =>
                StationActuationRecoveryStore.ConfirmManuallyRecovered(
                    first, 0x01, true, root));
            Assert.Throws<InvalidOperationException>(() =>
                StationActuationRecoveryStore.ConfirmManuallyRecovered(
                    first, 0x00, false, root));
            Assert.Throws<IOException>(() =>
                StationActuationRecoveryStore.ConfirmManuallyRecovered(
                    Guid.NewGuid(), 0x00, true, root));
            // Clamp 2 is unused; its unconnected output does not prevent
            // confirming the sole real clamp 1 is released.
            StationActuationRecoveryStore.ConfirmManuallyRecovered(
                first, 0x02, true, root);
            Assert.Null(StationActuationRecoveryStore.ReadPending(root));
            Assert.Single(Directory.GetFiles(root, "fixture-clear-*.json"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void NormalReleaseClearsOnlyItsOwnPhysicalAttempt()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = Guid.NewGuid();
            StationActuationRecoveryStore.Begin(first, "ECU-005", "SLOT-01",
                "Station actuation begins", root);
            Assert.Throws<IOException>(() =>
                StationActuationRecoveryStore.CompleteNormalRelease(Guid.NewGuid(), root));
            Assert.NotNull(StationActuationRecoveryStore.ReadPending(root));
            StationActuationRecoveryStore.CompleteNormalRelease(first, root);
            Assert.Null(StationActuationRecoveryStore.ReadPending(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void InvalidStationDirectoryCannotBeTreatedAsAnEmptyRecoveryJournal()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-invalid-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(root, "existing file");
            Assert.Throws<IOException>(() => StationActuationRecoveryStore.ReadPending(root));
            Assert.Throws<IOException>(() => StationActuationRecoveryStore.Begin(
                Guid.NewGuid(), "ECU-006", "SLOT-01", "before output", root));
            Assert.Equal("existing file", File.ReadAllText(root));
            Assert.Null(StationActuationRecoveryStore.ReadPending(root + "-missing"));
        }
        finally { if (File.Exists(root)) File.Delete(root); }
    }
}
