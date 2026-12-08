using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using PowerPlanHub.Models;
using PowerPlanHub.Services;
using PowerPlanHub.ViewModels;

namespace PowerPlanHub;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly string? _initialImport;
    private bool _allCollapsed;

    public MainWindow(string? initialImport)
    {
        _initialImport = initialImport;

        InitializeComponent();
        DataContext = _vm;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.EnableDarkTitleBar(hwnd);
        };
        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;

        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootBorder.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _vm.InitializeAsync();

        if (_initialImport != null && File.Exists(_initialImport))
            await _vm.ImportAsync(_initialImport);
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            await _vm.RefreshPlansAsync(null);
            _vm.Status = "Plan list refreshed.";
            e.Handled = true;
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        var path = files.FirstOrDefault(f => f.EndsWith(".pow", StringComparison.OrdinalIgnoreCase)) ?? files[0];
        await _vm.ImportAsync(path);
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a power plan to import",
            Filter = "Power plan (*.pow)|*.pow|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        if (Directory.Exists(downloads)) dialog.InitialDirectory = downloads;

        if (dialog.ShowDialog(this) == true) await _vm.ImportAsync(dialog.FileName);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await _vm.RefreshPlansAsync(null);
        _vm.RefreshPowerStatus();
        _vm.Status = "Plan list refreshed.";
    }

    private async void NewPlan_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new NewPlanWindow(_vm.Plans.ToList(), _vm.SelectedPlan) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        await _vm.CreateFromTemplateAsync(dlg.SelectedTemplateGuid, dlg.PlanName, dlg.PlanDescription, dlg.ActivateImmediately);
    }

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Plans.Count < 2)
        {
            _vm.Status = "At least two power plans are needed to compare.";
            return;
        }
        var dlg = new CompareWindow(_vm.Plans.ToList(), _vm.SelectedPlan) { Owner = this };
        dlg.ShowDialog();
    }

    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ToolsWindow(_vm) { Owner = this };
        dlg.ShowDialog();
    }

    private async void Activate_Click(object sender, RoutedEventArgs e) => await _vm.ActivateAsync();

    private void EditIdentity_Click(object sender, RoutedEventArgs e) => _vm.BeginEditIdentity();

    private void CancelEditIdentity_Click(object sender, RoutedEventArgs e) => _vm.CancelEditIdentity();

    private async void SaveName_Click(object sender, RoutedEventArgs e) => await _vm.SavePlanNameAsync();

    private async void Duplicate_Click(object sender, RoutedEventArgs e) => await _vm.DuplicateAsync();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var plan = _vm.SelectedPlan;
        if (plan == null) return;

        var answer = MessageBox.Show(this,
            $"Delete the power plan \"{plan.Name}\"?\r\n\r\nThis cannot be undone.",
            "Power Plan Hub", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;
        await _vm.DeleteAsync();
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var plan = _vm.SelectedPlan;
        if (plan == null) return;

        var dialog = new SaveFileDialog
        {
            Title = "Export power plan",
            Filter = "Power plan (*.pow)|*.pow",
            DefaultExt = ".pow",
            FileName = SafeFileName(plan.Name) + ".pow",
        };

        if (dialog.ShowDialog(this) != true) return;
        await _vm.ExportAsync(dialog.FileName);
    }

    private void CopyGuid_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_vm.PlanGuidLabel)) return;
        try
        {
            Clipboard.SetText(_vm.PlanGuidLabel);
            _vm.Status = "Copied GUID: " + _vm.PlanGuidLabel;
        }
        catch (Exception ex)
        {
            _vm.Status = "Could not copy GUID: " + ex.Message;
        }
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_vm.Report);
            _vm.Status = "Import report copied to the clipboard.";
        }
        catch (Exception ex)
        {
            _vm.Status = "Could not copy the report: " + ex.Message;
        }
    }

    private void DismissReport_Click(object sender, RoutedEventArgs e) => _vm.DismissReport();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        _vm.Search = "";
        SearchBox.Focus();
    }

    private void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: GroupHeader header })
            _vm.ToggleGroup(header);
    }

    private void ToggleAllGroups_Click(object sender, RoutedEventArgs e)
    {
        if (_allCollapsed) _vm.ExpandAllGroups();
        else _vm.CollapseAllGroups();
        _allCollapsed = !_allCollapsed;
    }

    private void SyncAcToDc_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PlanSetting setting })
        {
            setting.SyncAcToDc();
            _vm.Status = $"Synced AC → DC for \"{setting.Name}\".";
        }
    }

    private void ResetSetting_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PlanSetting setting })
        {
            setting.ResetToDefault();
            _vm.Status = $"Reset \"{setting.Name}\" to Windows default.";
        }
    }

    private void CopyAllAcToDc_Click(object sender, RoutedEventArgs e) => _vm.CopyAllAcToDc();

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Reset all modified settings in this plan back to their Windows default values?",
            "Power Plan Hub", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes) _vm.ResetAllToDefault();
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return cleaned.Length > 0 ? cleaned : "powerplan";
    }
}
