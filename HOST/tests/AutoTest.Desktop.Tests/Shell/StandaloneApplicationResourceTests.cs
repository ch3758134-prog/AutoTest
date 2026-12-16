using System.IO;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Production loads a minimal subset of shared operator theme resources.
/// Every loaded pack URI and nested dictionary must resolve to a real file.
/// </summary>
public sealed class StandaloneApplicationResourceTests
{
    private static readonly string Root = Path.Combine(
        AppContext.BaseDirectory, "AppResourceContracts");

    [Fact]
    public void ProductionLoadsOnlyRelevantSharedThemeResources()
    {
        var desktopApp = Path.Combine(Root, "Desktop", "App.xaml");
        var productionApp = Path.Combine(Root, "Production", "App.xaml");
        Assert.True(File.Exists(desktopApp), "Desktop App.xaml contract input missing.");
        Assert.True(File.Exists(productionApp), "Production App.xaml contract input missing.");

        var desktopSources = Sources(desktopApp)
            .Select(x => NormalizeAppSource(x, false)).ToArray();
        var productionSources = Sources(productionApp)
            .Select(x => NormalizeAppSource(x, true)).ToArray();
        Assert.NotEmpty(desktopSources);
        Assert.NotEmpty(productionSources);
        Assert.All(productionSources, source =>
            Assert.Contains(source, desktopSources));
        Assert.DoesNotContain(productionSources,
            source => source.EndsWith("/TestEditorStyles.xaml",
                StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(productionSources,
            source => source.EndsWith("/CanSignalEditor.xaml",
                StringComparison.OrdinalIgnoreCase));

        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in desktopSources.Union(productionSources,
                     StringComparer.OrdinalIgnoreCase))
        {
            var file = Path.Combine(Root, "Desktop",
                source.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(file),
                "Application resource does not exist in Desktop: " + source);
            ValidateNestedDictionaries(file, verified);
        }
    }

    [Fact]
    public void ProductionDoesNotTransitivelyCompileTheEngineeringDesktop()
    {
        var production = XDocument.Load(Path.Combine(
            Root, "Production", "AutoTest.Production.csproj")).ToString();
        var desktop = XDocument.Load(Path.Combine(
            Root, "Desktop", "AutoTest.Desktop.csproj")).ToString();
        var operatorUi = XDocument.Load(Path.Combine(
            Root, "OperatorUI", "AutoTest.OperatorUI.csproj")).ToString();

        Assert.Contains("../AutoTest.OperatorUI/AutoTest.OperatorUI.csproj", production);
        Assert.DoesNotContain("../AutoTest.Desktop/AutoTest.Desktop.csproj", production);
        Assert.Contains("../AutoTest.OperatorUI/AutoTest.OperatorUI.csproj", desktop);
        Assert.DoesNotContain("../AutoTest.Desktop/AutoTest.Desktop.csproj", operatorUi);
        Assert.DoesNotContain("Syncfusion", operatorUi);
        Assert.Contains("AutomaticTestHomeViewModel*.cs", desktop);
        Assert.Contains("Shell/AutomaticTestHomeView.xaml", operatorUi);
        Assert.Contains("Shell/AutomaticTestHomeView.xaml", desktop);
        Assert.Contains("ProductionStationExecutionService", File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "RecordLocationContracts",
                "ProductionStationExecutionService.cs")));
    }

    private static string NormalizeAppSource(string source, bool production)
    {
        const string packPrefix = "/AutoTest.OperatorUI;component/";
        if (production)
        {
            Assert.True(source.StartsWith(packPrefix, StringComparison.Ordinal),
                "Production must load OperatorUI themes using assembly pack URIs: " + source);
            return source[packPrefix.Length..];
        }
        Assert.False(source.StartsWith("/", StringComparison.Ordinal),
            "Desktop theme paths are relative to Desktop/App.xaml: " + source);
        return source;
    }

    private static IReadOnlyList<string> Sources(string path) =>
        XDocument.Load(path)
            .Descendants()
            .Where(x => x.Name.LocalName == "ResourceDictionary" &&
                x.Attribute("Source") is not null)
            .Select(x => x.Attribute("Source")!.Value)
            .ToArray();

    private static void ValidateNestedDictionaries(string file,
        HashSet<string> verified)
    {
        file = Path.GetFullPath(file);
        if (!verified.Add(file)) return;
        foreach (var source in Sources(file))
        {
            Assert.False(source.Contains(";component/", StringComparison.Ordinal),
                "Nested theme resource changed its assembly unexpectedly: " + source);
            var nested = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!,
                source.Replace('/', Path.DirectorySeparatorChar)));
            Assert.True(File.Exists(nested),
                "Missing nested ResourceDictionary: " + file + " -> " + source);
            ValidateNestedDictionaries(nested, verified);
        }
    }
}
