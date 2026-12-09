using System.Diagnostics;
using System.IO;
using System.Windows;
using AutoTest.Records.Operator;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>One shared output location for the production and engineering EXEs.</summary>
public partial class InspectionStorageSettingsWindow : Window
{
    private string _selected;

    public InspectionStorageSettingsWindow()
    {
        InitializeComponent();
        _selected = InspectionOutputStorage.GetRoot();
        FolderPath.Text = _selected;
        FolderPath.ToolTip = _selected;
    }

    private void SelectFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog
        {
            Title = "选择检测数据保存文件夹",
            InitialDirectory = Directory.Exists(_selected) ? _selected :
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (picker.ShowDialog(this) != true) return;
        _selected = picker.FolderName;
        FolderPath.Text = _selected;
        FolderPath.ToolTip = _selected;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // The default location may not exist until the first inspection.
            Directory.CreateDirectory(_selected);
            Process.Start(new ProcessStartInfo(_selected) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, error.Message, "无法打开文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            InspectionOutputStorage.SaveRoot(_selected);
            DialogResult = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or InvalidDataException)
        {
            MessageBox.Show(this, "无法使用此保存位置：" + error.Message,
                "保存位置不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
