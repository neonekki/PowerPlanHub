using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
    private HwndSource? _hwndSource;
    private bool _flushedOnClose;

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

            // Request Windows 11 Acrylic blur (3), falling back to Mica (2); RootBorder keeps a dark translucent tint.
            if (!Native.EnableBackdrop(hwnd, 3))
                Native.EnableBackdrop(hwnd, 2);

            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource?.CompositionTarget != null)
                _hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;

            _hwndSource?.AddHook(WndProc);
        };

        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;
        Closed += OnClosed;

        AllowDrop = true;
        DragEnter += OnDragEnter;
        DragOver += OnDragOver;
        DragLeave += OnDragLeave;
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
        UpdateWindowChromeState();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_flushedOnClose || !_vm.HasPendingWrites) return;
        _flushedOnClose = true;

        e.Cancel = true;
        await _vm.FlushPendingWritesAsync();
        Close();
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

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateWindowChromeState();

    private void UpdateWindowChromeState()
    {
        bool maxed = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = maxed ? new Thickness(0) : new Thickness(1);
        var key = maxed ? "IconRestore" : "IconMaximize";
        if (TryFindResource(key) is Geometry geo) MaximizeGlyph.Data = geo;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _vm.InitializeAsync(_settings.LastPlanGuid);

        if (_initialImport != null && File.Exists(_initialImport))
            await _vm.ImportManyAsync(new[] { _initialImport });
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _vm.ActiveSection = AppSection.Plans;
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            await _vm.RefreshPlansAsync(null);
            _vm.RefreshPowerStatus();
            _vm.Status = "Plan list refreshed.";
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_vm.IsEditingIdentity)
            {
                _vm.CancelEditIdentity();
                e.Handled = true;
            }
            else if (SearchBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(_vm.Search))
            {
                _vm.Search = "";
                e.Handled = true;
            }
        }
    }

    private void NumericBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb) return;

        if (e.Key == Key.Enter)
        {
            BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateSource();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if ((e.Key == Key.Up || e.Key == Key.Down) && tb.DataContext is ValueEditor editor)
        {
            int dir = e.Key == Key.Up ? 1 : -1;
            int mult = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? 10 : 1;
            editor.Step(dir, mult);
            tb.CaretIndex = tb.Text.Length;
            e.Handled = true;
        }
    }

    private async void IdentityBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await _vm.SavePlanNameAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _vm.CancelEditIdentity();
        }
    }

    #region Caption & Drag-Drop

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            DropOverlay.Visibility = Visibility.Visible;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        var pows = files.Where(f => f.EndsWith(".pow", StringComparison.OrdinalIgnoreCase)).ToArray();
        await _vm.ImportManyAsync(pows.Length > 0 ? pows : new[] { files[0] });
    }

    #endregion

    #region Plans & Settings Actions

    private async void PlansList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedPlan != null && !_vm.SelectedPlan.IsActive)
            await _vm.ActivatePlanAsync(_vm.SelectedPlan);
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select power plan(s) to import",
            Filter = "Power plan (*.pow)|*.pow|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
        };

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads)) dialog.InitialDirectory = downloads;

        if (dialog.ShowDialog(this) == true)
            await _vm.ImportManyAsync(dialog.FileNames);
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
        _vm.ActiveSection = AppSection.Plans;
    }

    private async void Activate_Click(object sender, RoutedEventArgs e) => await _vm.ActivateAsync();

    private void EditIdentity_Click(object sender, RoutedEventArgs e)
    {
        _vm.BeginEditIdentity();
        EditNameBox.Focus();
        EditNameBox.SelectAll();
    }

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
        TryCopy(_vm.PlanGuidLabel, "Copied GUID: " + _vm.PlanGuidLabel);
    }

    private void CopySettingGuid_Click(object sender, RoutedEventArgs e)
    {
        var id = _vm.InspectedSetting?.SettingId;
        if (string.IsNullOrEmpty(id)) return;
        TryCopy(id, "Copied Setting GUID: " + id);
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
        => TryCopy(_vm.Report, "Import report copied to clipboard.");

    private void DismissReport_Click(object sender, RoutedEventArgs e) => _vm.DismissReport();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        _vm.Search = "";
        SearchBox.Focus();
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e) => _vm.ClearFilters();

    private void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: GroupHeader header })
            _vm.ToggleGroup(header);
    }

    private void ToggleAllGroups_Click(object sender, RoutedEventArgs e) => _vm.ToggleAllGroups();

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

    #endregion

    #region Compare & Diagnostics Actions

    private void SwapCompare_Click(object sender, RoutedEventArgs e) => _vm.SwapComparePlans();

    private async void CopyDiffToPlanA_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SettingDiffRow row })
            await _vm.CopyDiffRowToPlanAAsync(row);
    }

    private async void CopyAllDiffsToPlanA_Click(object sender, RoutedEventArgs e)
        => await _vm.CopyAllDiffsToPlanAAsync();

    private async void LastWake_Click(object sender, RoutedEventArgs e)
        => await _vm.RunDiagnosticQueryAsync("Last Wake Source", "/lastwake");

    private async void WakeTimers_Click(object sender, RoutedEventArgs e)
        => await _vm.RunDiagnosticQueryAsync("Active Wake Timers", "/waketimers");

    private async void WakeDevices_Click(object sender, RoutedEventArgs e)
        => await _vm.RunDiagnosticQueryAsync("Wake-Armed Devices", "/devicequery", "wake_armed");

    private async void SleepStates_Click(object sender, RoutedEventArgs e)
        => await _vm.RunDiagnosticQueryAsync("Available Sleep States", "/availablesleepstates");

    private async void BatteryReport_Click(object sender, RoutedEventArgs e)
        => await _vm.RunHtmlReportAsync("Battery Report", "/batteryreport", "pph_battery_report.html");

    private async void SleepStudy_Click(object sender, RoutedEventArgs e)
        => await _vm.RunHtmlReportAsync("Sleep Study", "/sleepstudy", "pph_sleep_study.html");

    private async void RepairPow_Click(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Select a .pow file to repair",
            Filter = "Power plan (*.pow)|*.pow|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (open.ShowDialog(this) != true) return;

        var save = new SaveFileDialog
        {
            Title = "Save repaired .pow file",
            Filter = "Power plan (*.pow)|*.pow",
            DefaultExt = ".pow",
            FileName = Path.GetFileNameWithoutExtension(open.FileName) + "_repaired.pow",
            InitialDirectory = Path.GetDirectoryName(open.FileName) ?? ""
        };
        if (save.ShowDialog(this) != true) return;

        await _vm.RepairPowFileAsync(open.FileName, save.FileName);
    }

    private async void BackupAll_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder to back up all power plans (.pow)"
        };
        if (dialog.ShowDialog(this) != true) return;
        await _vm.ExportAllAsync(dialog.FolderName);
    }

    private async void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Restore Windows default power schemes?\r\n\r\n" +
            "WARNING: Windows 'powercfg /restoredefaultschemes' DELETES ALL CUSTOM POWER PLANS and resets built-in schemes to factory defaults.\r\n\r\n" +
            "Back up your plans first if you want to keep them. Continue?",
            "Power Plan Hub", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;
        await _vm.RestoreDefaultSchemesAsync();
    }

    private void CopyDiagnosticOutput_Click(object sender, RoutedEventArgs e)
        => TryCopy(_vm.DiagnosticOutput, "Diagnostic output copied to clipboard.");

    #endregion

    private void TryCopy(string text, string successMessage)
    {
        try
        {
            Clipboard.SetText(text);
            _vm.Status = successMessage;
        }
        catch (Exception ex)
        {
            _vm.Status = "Could not copy: " + ex.Message;
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return cleaned.Length > 0 ? cleaned : "powerplan";
    }
}
