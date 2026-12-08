using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using PowerPlanHub.Services;
using PowerPlanHub.ViewModels;

namespace PowerPlanHub;

public partial class ToolsWindow : Window
{
    private readonly MainViewModel _vm;

    public ToolsWindow(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        SourceInitialized += (_, _) => Native.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    private async Task RunQueryAsync(string title, params string[] args)
    {
        OutputBox.Text = $"Running powercfg {string.Join(' ', args)}…";
        var (code, output) = await Task.Run(() => PowerCfg.Run(args));
        OutputBox.Text = $"=== {title} (exit {code}) ===\r\n\r\n" +
                         (string.IsNullOrWhiteSpace(output) ? "(no output)" : output.Trim());
    }

    private async Task RunHtmlReportAsync(string title, string switchName, string fileName)
    {
        var path = Path.Combine(Path.GetTempPath(), fileName);
        OutputBox.Text = $"Generating {title}…";

        var (ok, output) = await Task.Run(() => PowerCfg.RunReport(switchName, path));
        if (!ok || !File.Exists(path))
        {
            OutputBox.Text = $"Could not generate {title}.\r\n\r\n{output}";
            return;
        }

        OutputBox.Text = $"{title} saved to:\r\n{path}\r\n\r\nOpening in default browser…\r\n\r\n{output}";
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            OutputBox.Text += $"\r\n\r\nCould not open browser: {ex.Message}";
        }
    }

    private async void LastWake_Click(object sender, RoutedEventArgs e)
        => await RunQueryAsync("Last Wake Source", "/lastwake");

    private async void WakeTimers_Click(object sender, RoutedEventArgs e)
        => await RunQueryAsync("Active Wake Timers", "/waketimers");

    private async void WakeDevices_Click(object sender, RoutedEventArgs e)
        => await RunQueryAsync("Wake-Armed Devices", "/devicequery", "wake_armed");

    private async void SleepStates_Click(object sender, RoutedEventArgs e)
        => await RunQueryAsync("Available Sleep States", "/availablesleepstates");

    private async void BatteryReport_Click(object sender, RoutedEventArgs e)
        => await RunHtmlReportAsync("Battery Report", "/batteryreport", "pph_battery_report.html");

    private async void SleepStudy_Click(object sender, RoutedEventArgs e)
        => await RunHtmlReportAsync("Sleep Study", "/sleepstudy", "pph_sleep_study.html");

    private async void BackupAll_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder to back up all power plans (.pow)"
        };
        if (dialog.ShowDialog(this) != true) return;

        OutputBox.Text = $"Exporting all {_vm.Plans.Count} plans to {dialog.FolderName}…";
        await _vm.ExportAllAsync(dialog.FolderName);
        OutputBox.Text = _vm.Status;
    }

    private async void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Restore all Windows default power schemes?\r\n\r\nThis will reset built-in schemes (Balanced, High Performance, Power Saver) to factory defaults.",
            "Power Plan Hub", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        OutputBox.Text = "Restoring default schemes…";
        await _vm.RestoreDefaultSchemesAsync();
        OutputBox.Text = _vm.Status;
    }

    private void CopyOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(OutputBox.Text);
        }
        catch { /* ignore clipboard lock */ }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
