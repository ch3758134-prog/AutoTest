using System.IO;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// The ONE canonical physical location for project-owned CAN/DBC waveform
/// evidence, references and groups. Never substitute TEST step names,
/// a separate "wave-records" directory or an external analysis folder.
/// </summary>
public static class ProjectWavePaths
{
    public static string Root(string projectRoot) =>
        Path.Combine(projectRoot, "WAVE", "标准波形");

    public static string Evidence(string projectRoot) =>
        Path.Combine(Root(projectRoot), "evidence");

    public static string References(string projectRoot) =>
        Path.Combine(Root(projectRoot), "references");

    public static string Sessions(string projectRoot) =>
        Path.Combine(Root(projectRoot), "sessions");
}
