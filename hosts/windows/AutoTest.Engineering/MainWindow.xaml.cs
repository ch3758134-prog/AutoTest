using AutoTest.UiHost.Core;

namespace AutoTest.Engineering;

public partial class MainWindow : AutoTestWebWindow
{
    public MainWindow() : base("engineering", "AutoTest · 工程调试") => InitializeComponent();
}
