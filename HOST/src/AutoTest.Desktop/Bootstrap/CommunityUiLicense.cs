using System.Diagnostics;
using System.IO;
using AutoTest.Projects.Project;
using Syncfusion.Licensing;

namespace AutoTest.Desktop.Bootstrap;

/// <summary>
/// Registers the engineer's personal Syncfusion Community License before the
/// engineering shell constructs licensed controls. The credential is never stored
/// in Git, a TEST project or a production record.
/// </summary>
public static class CommunityUiLicense
{
    public static string LocalLicensePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "syncfusion-license.txt");

    /// <summary>Explain the one-time free-license setup before any vendor UI is built.</summary>
    public static void ShowSetupRequirement()
    {
        System.Windows.MessageBox.Show(
            "专业界面组件需要完成一次免费的社区许可证注册。\n" +
            "符合 Syncfusion Community License 条件的个人开发者可免费申请。\n\n" +
            "申请：https://www.syncfusion.com/products/communitylicense\n" +
            "取得许可证后，将密钥保存在本机：\n" + LocalLicensePath +
            "\n\n密钥只留在本机，不写入 GitHub 或 ECU 工程。",
            "AutoTest · 首次配置",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Information);
    }

    public static bool Register()
    {
        var key = Environment.GetEnvironmentVariable("SYNCFUSION_LICENSE_KEY");
        if (string.IsNullOrWhiteSpace(key) && File.Exists(LocalLicensePath))
        {
            try
            {
                key = ProjectPathPolicy.ReadBoundedText(LocalLicensePath, 8192).Trim();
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
            catch (InvalidDataException error)
            {
                Trace.TraceWarning("Syncfusion personal license file invalid: " +
                    error.GetType().Name);
            }
            catch (System.Text.DecoderFallbackException error)
            {
                Trace.TraceWarning("Syncfusion personal license file invalid: " +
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
