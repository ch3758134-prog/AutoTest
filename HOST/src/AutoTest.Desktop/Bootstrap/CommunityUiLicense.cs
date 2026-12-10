using System.Diagnostics;
using System.IO;
using Syncfusion.Licensing;

namespace AutoTest.Desktop.Bootstrap;

/// <summary>
/// Registers the user's personal Syncfusion Community License before either
/// WPF shell constructs a licensed control. The credential is never stored
/// in Git, a TEST project or a production record.
/// </summary>
public static class CommunityUiLicense
{
    public static string LocalLicensePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "syncfusion-license.txt");

    public static bool Register()
    {
        var key = Environment.GetEnvironmentVariable("SYNCFUSION_LICENSE_KEY");
        if (string.IsNullOrWhiteSpace(key) && File.Exists(LocalLicensePath))
        {
            try
            {
                key = File.ReadAllText(LocalLicensePath).Trim();
            }
            catch (IOException error)
            {
                Trace.TraceWarning("Syncfusion personal license file inaccessible: " +
                    error.GetType().Name);
            }
            catch (UnauthorizedAccessException error)
            {
                Trace.TraceWarning("Syncfusion personal license file inaccessible: " +
                    error.GetType().Name);
            }
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            Trace.TraceWarning("Syncfusion Community License is not configured. " +
                "Register your personal free license without committing its key.");
            return false;
        }

        SyncfusionLicenseProvider.RegisterLicense(key.Trim());
        return true;
    }
}
