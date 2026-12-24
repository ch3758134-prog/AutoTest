using AutoTest.UiHost.Core;

namespace AutoTest.Production;

public partial class MainWindow : AutoTestWebWindow
{
    public MainWindow() : base("production", "AutoTest · 生产检测") => InitializeComponent();
}
