using System.Diagnostics;
using System.IO;
using System.Text;

namespace AutoTest.Desktop.Diagnostics;

/// <summary>Best-effort crash evidence outside the user project; never blocks error reporting.</summary>
public static class UiExceptionReporter
{
    /// <summary>
    /// Show the actual failure rather than the misleading global
    /// "check whether editing was saved" message. Preserve full stacks in the
    /// separate diagnostic file; the operator only sees the root cause.
    /// </summary>
    public static string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var root = error.GetBaseException();
        var message = (root.Message ?? "").Trim();
        if (message.Length == 0) message = "未提供具体错误描述，请查看错误日志。";
        message = message.Replace("\r", " ").Replace("\n", " ");
        if (message.Length > 460) message = message[..460] + "…";
        return root.GetType().Name + "：" + message;
    }

    public static string? Record(string context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
            var folder = Path.Combine(root, "AutoTest", "logs");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "ui-errors.log");
            var body = Environment.NewLine + "=== " +
                DateTimeOffset.Now.ToString("O") + " | PID=" +
                Environment.ProcessId + " | " + context + " ===" +
                Environment.NewLine + RuntimeBuildIdentity.DiagnosticText +
                Environment.NewLine + exception + Environment.NewLine;
            File.AppendAllText(file, body, new UTF8Encoding(false));
            Trace.TraceError(body);
            return file;
        }
        catch (Exception logError)
        {
            try { Trace.TraceError("Unable to write AutoTest UI error: " + logError); }
            catch { /* Never replace the original UI exception. */ }
            return null;
        }
    }
}
