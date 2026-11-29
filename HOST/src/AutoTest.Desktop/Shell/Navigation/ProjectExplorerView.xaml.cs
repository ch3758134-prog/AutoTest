using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoTest.Desktop.Diagnostics;
using AutoTest.Desktop.Projects;

namespace AutoTest.Desktop.Shell.Navigation;

/// <summary>
/// The single ordered TEST hierarchy, not a second project plan.
/// Project resources remain reachable through specialist engineering tools.
/// </summary>
public partial class ProjectExplorerView : UserControl
{
    public ProjectExplorerView() => InitializeComponent();

    private async void CaseTree_SelectedItemChanged(
        object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is not MainWindowViewModel vm ||
            e.NewValue is not ResourceTreeNode node) return;
        vm.SelectResource(node);
        if (node.Asset is null) return; // A folder is not a TEST executable.
        try { await vm.OpenSelectedResourceAsync(); }
        catch (Exception error)
        {
            UiExceptionReporter.Record("TEST case navigation", error);
            MessageBox.Show("测试用例打开失败：" + error.Message,
                "AutoTest", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CaseSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Search highlights the canonical tree in place. Filtering/rebuilding
        // a ListBox used to discard folders and break the selected case.
        if (DataContext is MainWindowViewModel vm)
            vm.HighlightResourceSearch(CaseSearch.Text);
    }

    private async void PublicFlow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ResourceTreeNode { Asset: not null } node } ||
            DataContext is not MainWindowViewModel vm) return;
        vm.SelectResource(node);
        try { await vm.OpenSelectedResourceAsync(); }
        catch (Exception error)
        {
            UiExceptionReporter.Record("Public flow navigation", error);
            MessageBox.Show("公共流程打开失败：" + error.Message,
                "AutoTest", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CaseTree_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F2 || CaseTree.SelectedItem is not ResourceTreeNode
            { Asset: not null } node || DataContext is not MainWindowViewModel vm) return;
        e.Handled = true;
        vm.SelectResource(node);
        if (vm.RenameResourceCommand.CanExecute())
            vm.RenameResourceCommand.Execute();
    }
}