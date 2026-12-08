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
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtApmPowerStatusChange = 0x000A;
    private const int WmGetMinMaxInfo = 0x0024;

    private readonly MainViewModel _vm = new();
    private readonly string? _initialImport;
    private readonly AppSettings _settings;
    private bool _allCollapsed;
    private HwndSource? _hwndSource;

    public MainWindow(string? initialImport)
    {
        _initialImport = initialImport;
        _settings = AppSettings.Load();

        InitializeComponent();
        DataContext = _vm;

        ApplySavedWindowState();
        _vm.FilterMode = (SettingFilterMode)_settings.FilterMode;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.ApplyWindowChrome(hwnd);

            // Win11 Mica behind a transparent client area; the root border keeps an
            // opaque-ish fallback so Windows 10 and older builds stay readable.
            Native.EnableBackdrop(hwnd, 2);
            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource?.CompositionTarget != null)
                _hwndSource.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;

            // Power status is pushed by Windows; no polling timer.
            _hwndSource?.AddHook(WndProc);
        };
        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += OnClosed;

        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;
    }

    private void ApplySavedWindowState()
    {
        if (_settings.HasPosition)
        {
            var workArea = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Max(workArea.Left, Math.Min(_settings.Left!.Value, workArea.Right - 200));
            Top = Math.Max(workArea.Top, Math.Min(_settings.Top!.Value, workArea.Bottom - 100));
        }

        Width = Math.Max(MinWidth, _settings.Width);
        Height = Math.Max(MinHeight, _settings.Height);

        if (_settings.Maximized) WindowState = WindowState.Maximized;

        // The StateChanged handler may not have fired yet when restoring a maximized window.
        RootBorder.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        SaveSettings();
    }

    private void SaveSettings()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        _settings.Width = bounds.Width;
        _settings.Height = bounds.Height;
        _settings.Left = bounds.Left;
        _settings.Top = bounds.Top;
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.LastPlanGuid = _vm.SelectedPlan?.Guid;
        _settings.FilterMode = (int)_vm.FilterMode;
        _settings.Save();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            Native.ClampMaximizedToWorkArea(hwnd, lParam);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WmPowerBroadcast && wParam.ToInt32() == PbtApmPowerStatusChange)
            _vm.RefreshPowerStatus();
        return IntPtr.Zero;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootBorder.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _vm.InitializeAsync(_settings.LastPlanGuid);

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
