using System.IO;
using AutoTest.Desktop.Diagnostics;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// A dispatcher exception is not evidence that editing failed to save.
/// The original root exception must be visible and independently logged.
/// </summary>
public sealed class UiExceptionReporterTests
{
    [Fact]
    public void ShowsRealRootCauseInsteadOfInventingAnEditorSaveFailure()
    {
        var error = new InvalidOperationException(
            "WPF command failed",
            new InvalidDataException("扫码标记对应的 ECU 工程文件不存在"));
        var detail = UiExceptionReporter.Describe(error);
        Assert.Contains(nameof(InvalidDataException), detail);
        Assert.Contains("ECU 工程文件不存在", detail);
        Assert.DoesNotContain("请检查编辑内容是否已保存", detail);
    }

    [Fact]
    public void FormatsLongMultilineErrorForTheOperatorButKeepsTheType()
    {
        var error = new IOException("磁盘无权限\n" + new string('x', 1200));
        var detail = UiExceptionReporter.Describe(error);
        Assert.StartsWith("IOException：磁盘无权限", detail);
        Assert.DoesNotContain("\n", detail);
        Assert.True(detail.Length < 560);
    }
}
