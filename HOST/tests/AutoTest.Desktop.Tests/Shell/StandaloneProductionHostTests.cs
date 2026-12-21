using System.Runtime.ExceptionServices;
using System.Reflection;
using System.Windows.Controls;
using System.Threading;
using AutoTest.Desktop.Shell;
using AutoTest.Production;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Projects;
using Xunit;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Application-boundary contract, without starting a real USB link, scanner,
/// or attempting a production scan in unit tests.
/// </summary>
public sealed class StandaloneProductionHostTests
{
    [Fact]
    public void ProductionHostConstructsWithoutEngineeringShellOrEditor()
    {
        // The production composition root is owned by the production EXE,
        // not buried in the engineering Desktop assembly.
        Assert.Equal("AutoTest.Production",
            typeof(ProductionStationHostViewModel).Assembly.GetName().Name);
        var constructor = Assert.Single(typeof(ProductionStationHostViewModel).GetConstructors());
        var parameters = constructor.GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.DoesNotContain(typeof(MainWindowViewModel), parameters);
        Assert.DoesNotContain(typeof(MainWindow), parameters);
        Assert.Contains(typeof(HardwareConnectionService), parameters);
        Assert.Contains(typeof(RealTestWorkbenchService), parameters);
        Assert.Contains(typeof(ProjectWorkspaceService), parameters);
    }

    [Fact]
    public void BuiltProductionAssemblyMustNotLinkAgainstDesktopExecutable()
    {
        var references = typeof(ProductionStationHostViewModel).Assembly
            .GetReferencedAssemblies().Select(x => x.Name).ToArray();
        Assert.Contains("AutoTest.OperatorUI", references);
        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.Equal("AutoTest.OperatorUI",
            typeof(AutomaticTestHomeViewModel).Assembly.GetName().Name);
        Assert.Equal("AutoTest.OperatorUI",
            typeof(SerialScannerWorkbenchViewModel).Assembly.GetName().Name);
    }

    [Fact]
    public void ProductionHostMayAccessItsOperatorCoordinationMethodsAcrossAssemblies()
    {
        var operatorType = typeof(AutomaticTestHomeViewModel);
        foreach (var name in new[]
        {
            nameof(AutomaticTestHomeViewModel.SetProductionImportInProgress),
            nameof(AutomaticTestHomeViewModel.SelectProductionProjectAfterImport),
            nameof(AutomaticTestHomeViewModel.ReportProductionImportError),
            nameof(AutomaticTestHomeViewModel.OnPublishedConfigurationChanged)
        })
        {
            var method = operatorType.GetMethod(name,
                BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(method);
            Assert.True(method!.IsPublic);
        }
    }

    [Fact]
    public void InstalledEcuProjectWindowCanLoadItsCompiledWpfMarkup()
    {
        // Reproduces the real production "工程" button's window creation.
        // Window controls are now constructed in C# without BAML or pack URI.
        // This test creates the exact window opened by the production UI.
        Exception? failure = null;
        var initialized = false;
        var thread = new Thread(() =>
        {
            try
            {
                var registry = new StationEcuProjectRegistry(
                    Path.Combine(Path.GetTempPath(),
                        "autotest-window-smoke-" + Guid.NewGuid().ToString("N") + ".json"));
                var window = new StationEcuProjectsWindow(registry, () => true, () => { });
                var visualTree = Assert.IsType<Grid>(window.Content);
                var middle = Assert.Single(visualTree.Children.OfType<Grid>());
                var projects = Assert.Single(middle.Children.OfType<DataGrid>());
                Assert.Equal(3, projects.Columns.Count);
                Assert.True(projects.IsReadOnly); // inline editor is in the details panel
                Assert.All(projects.Columns, column => Assert.IsType<DataGridTextColumn>(column));
                Assert.Null(typeof(StationEcuProjectsWindow).GetMethod(
                    "InitializeComponent",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
                // The station may begin physical work while an engineer is
                // choosing a file. Even if a modal dialog was opened while
                // idle, the actual registry mutation must recheck ownership.
                var lockedWindow = new StationEcuProjectsWindow(
                    registry, () => false, () => { });
                var modify = typeof(StationEcuProjectsWindow).GetMethod(
                    "ModifyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var executed = false;
                var rejected = (Task)modify.Invoke(lockedWindow,
                    [(Func<Task>)(() =>
                    {
                        executed = true;
                        return Task.CompletedTask;
                    })])!;
                rejected.GetAwaiter().GetResult();
                Assert.False(executed);
                var status = (TextBlock)typeof(StationEcuProjectsWindow)
                    .GetField("_status", BindingFlags.Instance |
                        BindingFlags.NonPublic)!.GetValue(lockedWindow)!;
                Assert.Contains("工位正在执行检测", status.Text);
                lockedWindow.Close();
                initialized = true;
                window.Close();
            }
            catch (Exception error)
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "ECU 工程窗口初始化超时。");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.True(initialized, "ECU 工程窗口未创建完整的 WPF 内容。");
    }

    [Fact]
    public void EngineeringDoesNotBuildAnInvisibleSecondProductionScreen()
    {
        Assert.Null(typeof(MainWindowViewModel).GetProperty("AutomaticTestView"));
        Assert.Null(typeof(MainWindowViewModel).GetProperty("ShowProductionWorkspaceCommand"));
        Assert.Null(typeof(MainWindowViewModel).GetProperty("IsProductionWorkspace"));
        Assert.Equal(typeof(string),
            typeof(MainWindowViewModel).GetProperty("WindowTitle")?.PropertyType);
    }

    [Fact]
    public void EngineeringWindowHasAOneClickEntryToSeparateProduction()
    {
        var xamlPath = Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "MainWindow.xaml");
        var document = System.Xml.Linq.XDocument.Load(xamlPath);
        var productionEntry = document.Descendants()
            .Single(x => x.Name.LocalName == "Button" &&
                (string?)x.Attribute("Content") == "生产检测");
        Assert.Equal("OpenProduction_Click", (string?)productionEntry.Attribute("Click"));
        Assert.NotNull(typeof(MainWindow).GetMethod("OpenProduction_Click",
            BindingFlags.Instance | BindingFlags.NonPublic));
    }

    [Fact]
    public void SeparateStationRetainsOneRealOperatorExecutionType()
    {
        var property = typeof(ProductionStationHostViewModel)
            .GetProperty(nameof(ProductionStationHostViewModel.Operator));
        Assert.NotNull(property);
        Assert.Equal(typeof(AutomaticTestHomeViewModel), property!.PropertyType);
        // Existing physical execution and production Inspection logic remains
        // one path; no alternative simulator or separate production recipe.
        Assert.NotNull(typeof(AutomaticTestHomeViewModel)
            .GetMethod(nameof(AutomaticTestHomeViewModel.StopOperatorForShutdownAsync)));
    }

    [Fact]
    public void ProductionTerminalStartsMaximizedWithoutOversizedDpiMinimum()
    {
        // At 150% DPI a 1366x768 monitor offers about 910x512 WPF units.
        // The old 920x580 minimum exceeded that work area and clipped the
        // operator result and station controls despite WindowState=Maximized.
        var path = Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts",
            "ProductionStationWindow.xaml");
        var root = System.Xml.Linq.XDocument.Load(path).Root!;
        Assert.Equal("Maximized", (string?)root.Attribute("WindowState"));
        Assert.True(double.Parse((string?)root.Attribute("MinWidth") ?? "0",
            System.Globalization.CultureInfo.InvariantCulture) <= 760);
        Assert.True(double.Parse((string?)root.Attribute("MinHeight") ?? "0",
            System.Globalization.CultureInfo.InvariantCulture) <= 460);
        Assert.Contains(root.Descendants(), element =>
            element.Name.LocalName == "AutomaticTestHomeView");
    }

    [Fact]
    public void ProductionPhysicalScanPolicyRejectsUnboundOrChangedInputSource()
    {
        // The separate application resource test checks real HWND/Raw Input
        // composition. Here test the actual source admission policy only:
        // a complete barcode does not authorize a different USB device,
        // unverified HID, or typed keyboard as production identity.
        const string hid = @"\\?\HID#VID_1234&PID_5678#A";
        var acceptedHid = new PhysicalBarcodeObservation("HYDEPB-LvTong-00001",
            "HID:" + hid, DateTimeOffset.UtcNow);
        Assert.True(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            acceptedHid, null, false, hid, hidVerified: true));
        Assert.False(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            acceptedHid, null, false, hid, hidVerified: false));
        Assert.False(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            new PhysicalBarcodeObservation(acceptedHid.RawBarcode,
                "KEYBOARD", acceptedHid.CapturedAtUtc),
            null, false, hid, hidVerified: true));
        Assert.False(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            acceptedHid, null, false,
            @"\\?\HID#VID_1234&PID_5678#B", hidVerified: true));
        Assert.True(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            new PhysicalBarcodeObservation(acceptedHid.RawBarcode,
                "COM5", acceptedHid.CapturedAtUtc),
            "COM5", true, null, false));
    }

    [Fact]
    public void StationScannerSettingsExposeRealComConnectionAsPrimaryControl()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts",
            "SerialScannerSetupView.xaml");
        var xaml = System.Xml.Linq.XDocument.Load(path);
        var document = xaml.ToString();
        Assert.Contains("工位扫码枪 · COM 连接", document);
        Assert.Contains("SelectedPort", document);
        Assert.Contains("BaudRate", document);
        Assert.Contains("ConnectCommand", document);
        Assert.Contains("DisconnectCommand", document);
        Assert.Contains("LastRaw", document);
        Assert.DoesNotContain("HidDeviceStatus", document);
        Assert.DoesNotContain("HidInputDiagnostic", document);
        Assert.DoesNotContain("串口模式（高级）", document);
    }

    [Fact]
    public void ScannerObservationIsAtomicAcrossDelayedStationRouting()
    {
        var type = typeof(SerialScannerWorkbenchViewModel);
        var barcodeEvent = type.GetEvent("BarcodeReceived");
        Assert.Equal(typeof(Action<PhysicalBarcodeObservation>),
            barcodeEvent?.EventHandlerType);
        Assert.Equal(typeof(string),
            typeof(PhysicalBarcodeObservation)
                .GetProperty(nameof(PhysicalBarcodeObservation.SourcePort))?.PropertyType);
        Assert.Equal(typeof(DateTimeOffset),
            typeof(PhysicalBarcodeObservation)
                .GetProperty(nameof(PhysicalBarcodeObservation.CapturedAtUtc))?.PropertyType);
    }

    [Fact]
    public void ScannerOldComReaderCannotOverwriteNewConnectionOrSubmitOldBarcode()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts",
            "SerialScannerWorkbenchViewModel.cs");
        var source = File.ReadAllText(file).Replace("\r\n", "\n",
            StringComparison.Ordinal);
        Assert.Contains("Interlocked.Increment(ref _connectionGeneration)", source);
        Assert.Contains("ReadLoopAsync(\n                openedSource, settings.PortName, generation", source);
        Assert.Contains("if (!IsCurrentComSession(source, generation)) return;", source);
        Assert.Contains("var receivedAtUtc = DateTimeOffset.UtcNow;", source);
        Assert.Contains("DeliverBarcode(complete, hex, port, receivedAtUtc);", source);
        Assert.Contains("IsConnected = false;", source);
        Assert.Contains("_source.IncompleteFrameObserved -= _sourcePartialHandler;", source);
        Assert.DoesNotContain("await _source!.ReadLineAsync(ct)", source);
        Assert.DoesNotContain("OnUi(() => IsConnected = false)", source);
    }

}
