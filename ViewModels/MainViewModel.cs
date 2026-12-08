using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PowerPlanHub.Models;
using PowerPlanHub.Services;

namespace PowerPlanHub.ViewModels;

public sealed class MainViewModel : Observable
{
    private readonly DispatcherTimer _applyTimer;
    private readonly DispatcherTimer _searchTimer;
    private readonly HashSet<PlanSetting> _dirty = new();
    private readonly List<PowerSubgroup> _groups = new();
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);

    private PowerPlan? _selectedPlan;
    private string _planName = "";
    private string _planDescription = "";
    private string _planGuidLabel = "";
    private bool _isEditingIdentity;
    private string _search = "";
    private string _selectedSubgroup = "All Subgroups";
    private SettingFilterMode _filterMode = SettingFilterMode.VisibleOnly;
    private object? _selectedRow;
    private bool _loading;
    private bool _isBusy;
    private string _status = "Ready.";
    private string _report = "";
    private Visibility _reportVisibility = Visibility.Collapsed;
    private int _shownSettings;
    private int _totalSettings;
    private int _modifiedSettings;
    private string _powerSourceLabel = "AC Power";
    private bool _isOnBattery;

    public MainViewModel()
    {
        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _applyTimer.Tick += ApplyTick;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RebuildRows();
        };

        RefreshPowerStatus();
    }

    public ObservableCollection<PowerPlan> Plans { get; } = new();
    public ObservableCollection<object> Rows { get; } = new();
    public ObservableCollection<string> SubgroupFilters { get; } = new() { "All Subgroups" };

    public string VersionLabel => "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
    public string MachineLabel => Environment.MachineName + " · Admin";
    public string AppVersion => "Power Plan Hub " + VersionLabel + " · x64";

    public string PowerSourceLabel
    {
        get => _powerSourceLabel;
        private set => Set(ref _powerSourceLabel, value);
    }

    public bool IsOnBattery
    {
        get => _isOnBattery;
        private set => Set(ref _isOnBattery, value);
    }

    public PowerPlan? SelectedPlan
    {
        get => _selectedPlan;
        set
        {
            if (!Set(ref _selectedPlan, value)) return;
            IsEditingIdentity = false;
            Raise(nameof(CanActivate));
            Raise(nameof(CanDelete));
            Raise(nameof(HasSelectedPlan));
            Raise(nameof(NoPlanVisibility));
            if (_loading) return;

            if (value == null)
            {
                ClearPlan();
                return;
            }

            _ = LoadPlanAsync(value);
        }
    }

    public bool HasSelectedPlan => SelectedPlan != null;
    public Visibility NoPlanVisibility => SelectedPlan == null ? Visibility.Visible : Visibility.Collapsed;
    public bool CanActivate => SelectedPlan != null && !SelectedPlan.IsActive;
    public bool CanDelete => SelectedPlan != null && !SelectedPlan.IsActive;

    public string PlanName
    {
        get => _planName;
        set => Set(ref _planName, value);
    }

    public string PlanDescription
    {
        get => _planDescription;
        set => Set(ref _planDescription, value);
    }

    public string PlanGuidLabel
    {
        get => _planGuidLabel;
        private set => Set(ref _planGuidLabel, value);
    }

    public bool IsEditingIdentity
    {
        get => _isEditingIdentity;
        set
        {
            if (!Set(ref _isEditingIdentity, value)) return;
            Raise(nameof(IdentityEditVisibility));
            Raise(nameof(IdentityViewVisibility));
        }
    }

    public Visibility IdentityEditVisibility => _isEditingIdentity ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IdentityViewVisibility => _isEditingIdentity ? Visibility.Collapsed : Visibility.Visible;

    public string Search
    {
        get => _search;
        set
        {
            if (!Set(ref _search, value)) return;
            Raise(nameof(SearchEmpty));
            Raise(nameof(HasSearch));
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    public Visibility SearchEmpty => string.IsNullOrEmpty(_search) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasSearch => string.IsNullOrEmpty(_search) ? Visibility.Collapsed : Visibility.Visible;

    public string SelectedSubgroup
    {
        get => _selectedSubgroup;
        set
        {
            var next = string.IsNullOrEmpty(value) ? "All Subgroups" : value;
            if (!Set(ref _selectedSubgroup, next)) return;
            RebuildRows();
        }
    }

    public SettingFilterMode FilterMode
    {
        get => _filterMode;
        set
        {
            if (!Set(ref _filterMode, value)) return;
            Raise(nameof(IsFilterAll));
            Raise(nameof(IsFilterVisible));
            Raise(nameof(IsFilterHidden));
            Raise(nameof(IsFilterModified));
            RebuildRows();
        }
    }

    public bool IsFilterAll
    {
        get => _filterMode == SettingFilterMode.All;
        set { if (value) FilterMode = SettingFilterMode.All; }
    }

    public bool IsFilterVisible
    {
        get => _filterMode == SettingFilterMode.VisibleOnly;
        set { if (value) FilterMode = SettingFilterMode.VisibleOnly; }
    }

    public bool IsFilterHidden
    {
        get => _filterMode == SettingFilterMode.HiddenOnly;
        set { if (value) FilterMode = SettingFilterMode.HiddenOnly; }
    }

    public bool IsFilterModified
    {
        get => _filterMode == SettingFilterMode.ModifiedOnly;
        set { if (value) FilterMode = SettingFilterMode.ModifiedOnly; }
    }

    public object? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!Set(ref _selectedRow, value)) return;
            Raise(nameof(InspectedSetting));
            Raise(nameof(InspectorVisibility));
        }
    }

    public PlanSetting? InspectedSetting => _selectedRow as PlanSetting;
    public Visibility InspectorVisibility => InspectedSetting != null ? Visibility.Visible : Visibility.Collapsed;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            Raise(nameof(BusyVisibility));
        }
    }

    public Visibility BusyVisibility => _isBusy ? Visibility.Visible : Visibility.Collapsed;

    public string SettingsCountLabel =>
        _totalSettings == 0 ? "No settings" : $"{_shownSettings} of {_totalSettings} settings";

    public string ModifiedBadgeLabel =>
        _modifiedSettings > 0 ? $"{_modifiedSettings} modified" : "All default";

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public string Report
    {
        get => _report;
        private set => Set(ref _report, value);
    }

    public Visibility ReportVisibility
    {
        get => _reportVisibility;
        private set => Set(ref _reportVisibility, value);
    }

    public void RefreshPowerStatus()
    {
        if (!Native.GetSystemPowerStatus(out var status))
        {
            PowerSourceLabel = "AC Power";
            IsOnBattery = false;
            return;
        }

        bool hasBattery = (status.BatteryFlag & 128) == 0 && status.BatteryFlag != 255;
        bool onAc = status.ACLineStatus == 1;
        IsOnBattery = !onAc && hasBattery;

        if (!hasBattery)
        {
            PowerSourceLabel = "Plugged In (Desktop AC)";
        }
        else if (onAc)
        {
            PowerSourceLabel = status.BatteryLifePercent <= 100
                ? $"Plugged In · {status.BatteryLifePercent}%"
                : "Plugged In (AC)";
        }
        else
        {
            PowerSourceLabel = status.BatteryLifePercent <= 100
                ? $"On Battery · {status.BatteryLifePercent}%"
                : "On Battery (DC)";
        }
    }

    public async Task InitializeAsync(string? selectGuid = null)
    {
        Status = "Reading power plans…";
        await RefreshPlansAsync(selectGuid);
        if (Plans.Count == 0) Status = "No power plans found on this PC.";
    }

    public async Task RefreshPlansAsync(string? selectGuid)
    {
        PowerCfg.InvalidateHarvest();

        var target = selectGuid ?? SelectedPlan?.Guid;
        var plans = await Task.Run(PowerRegistry.ReadPlans);

        var previous = _loading;
        _loading = true;
        try
        {
            Plans.Clear();
            foreach (var plan in plans) Plans.Add(plan);

            var pick = Plans.FirstOrDefault(p => p.Guid.Equals(target, StringComparison.OrdinalIgnoreCase))
                       ?? Plans.FirstOrDefault();
            SelectedPlan = pick;
        }
        finally
        {
            _loading = previous;
        }

        Raise(nameof(CanActivate));
        Raise(nameof(CanDelete));
        Raise(nameof(HasSelectedPlan));

        if (SelectedPlan != null)
            await LoadPlanAsync(SelectedPlan);
        else
            ClearPlan();
    }

    private void ClearPlan()
    {
        _groups.Clear();
        _dirty.Clear();
        _applyTimer.Stop();
        _searchTimer.Stop();
        Rows.Clear();
        SubgroupFilters.Clear();
        SubgroupFilters.Add("All Subgroups");
        _selectedSubgroup = "All Subgroups";
        Raise(nameof(SelectedSubgroup));
        SelectedRow = null;
        PlanName = "";
        PlanDescription = "";
        PlanGuidLabel = "";
        _shownSettings = 0;
        _totalSettings = 0;
        _modifiedSettings = 0;
        Raise(nameof(SettingsCountLabel));
        Raise(nameof(ModifiedBadgeLabel));
    }

    private async Task LoadPlanAsync(PowerPlan plan)
    {
        PlanName = plan.Name;
        PlanDescription = plan.Description;
        PlanGuidLabel = plan.Guid.ToUpperInvariant();

        var guid = plan.Guid;
        _dirty.Clear();
        _applyTimer.Stop();
        IsBusy = true;
        Status = $"Reading settings for {plan.Name}…";
        Rows.Clear();
        SelectedRow = null;
        _shownSettings = 0;
        _totalSettings = 0;
        _modifiedSettings = 0;
        Raise(nameof(SettingsCountLabel));
        Raise(nameof(ModifiedBadgeLabel));

        List<PowerSubgroup> groups;
        try
        {
            groups = await Task.Run(() => PlanLoader.Load(guid));
        }
        catch (Exception ex)
        {
            IsBusy = false;
            Status = "Could not read settings: " + ex.Message;
            return;
        }

        if (SelectedPlan == null || SelectedPlan.Guid != guid)
        {
            IsBusy = false;
            return;
        }

        foreach (var group in _groups)
            foreach (var setting in group.Settings)
                setting.Changed -= OnSettingChanged;

        _groups.Clear();
        _groups.AddRange(groups);
        foreach (var group in _groups)
            foreach (var setting in group.Settings)
            {
                setting.Changed += OnSettingChanged;
                setting.ClearDirty();
            }

        var prevSubgroup = _selectedSubgroup;
        SubgroupFilters.Clear();
        SubgroupFilters.Add("All Subgroups");
        foreach (var group in _groups)
            SubgroupFilters.Add(group.Name);

        _selectedSubgroup = SubgroupFilters.Contains(prevSubgroup) ? prevSubgroup : "All Subgroups";
        Raise(nameof(SelectedSubgroup));

        RebuildRows();

        // Rebuilding SubgroupFilters makes the ComboBox drop its selection; re-apply it
        // after the dispatcher has processed the collection changes.
        var selectedSubgroup = _selectedSubgroup;
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!SubgroupFilters.Contains(selectedSubgroup)) return;
            _selectedSubgroup = "";
            Raise(nameof(SelectedSubgroup));
            _selectedSubgroup = selectedSubgroup;
            Raise(nameof(SelectedSubgroup));
        }));

        IsBusy = false;
        Status = groups.Count == 0
            ? "No settings were found for this plan."
            : $"Loaded {_totalSettings} settings across {groups.Count} subgroups.";
    }

    public void ToggleGroup(GroupHeader header)
    {
        if (_collapsedGroups.Contains(header.Id))
            _collapsedGroups.Remove(header.Id);
        else
            _collapsedGroups.Add(header.Id);
        RebuildRows();
    }

    public void ExpandAllGroups()
    {
        _collapsedGroups.Clear();
        RebuildRows();
    }

    public void CollapseAllGroups()
    {
        foreach (var g in _groups) _collapsedGroups.Add(g.Id);
        RebuildRows();
    }

    private void RebuildRows()
    {
        Rows.Clear();

        var search = _search.Trim();
        var subgroupFilter = _selectedSubgroup;
        var filterBySubgroup = !string.IsNullOrEmpty(subgroupFilter) &&
                               !subgroupFilter.Equals("All Subgroups", StringComparison.OrdinalIgnoreCase);

        var shown = 0;
        var total = 0;
        var modified = 0;

        foreach (var group in _groups)
        {
            var matchesSubgroup = !filterBySubgroup ||
                                  group.Name.Equals(subgroupFilter, StringComparison.OrdinalIgnoreCase);

            var groupMatchesSearch = search.Length == 0 ||
                                     group.Name.Contains(search, StringComparison.OrdinalIgnoreCase);

            var matches = new List<PlanSetting>();

            foreach (var setting in group.Settings)
            {
                total++;
                if (setting.IsModified) modified++;

                if (!matchesSubgroup) continue;

                switch (_filterMode)
                {
                    case SettingFilterMode.VisibleOnly when setting.IsHidden:
                    case SettingFilterMode.HiddenOnly when !setting.IsHidden:
                    case SettingFilterMode.ModifiedOnly when !setting.IsModified:
                        continue;
                }

                if (groupMatchesSearch ||
                    setting.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    setting.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(setting);
                }
            }

            if (matches.Count == 0) continue;

            // Auto-expand when user is actively searching.
            bool collapsed = search.Length == 0 && !filterBySubgroup && _collapsedGroups.Contains(group.Id);

            Rows.Add(new GroupHeader
            {
                Id = group.Id,
                Name = group.Name.ToUpperInvariant(),
                Summary = matches.Count + (matches.Count == 1 ? " setting" : " settings"),
                Description = group.Description,
                IsCollapsed = collapsed,
            });

            if (!collapsed)
            {
                foreach (var setting in matches) Rows.Add(setting);
            }
            shown += matches.Count;
        }

        _shownSettings = shown;
        _totalSettings = total;
        _modifiedSettings = modified;
        Raise(nameof(SettingsCountLabel));
        Raise(nameof(ModifiedBadgeLabel));
    }

    private void OnSettingChanged(PlanSetting setting)
    {
        _dirty.Add(setting);
        var modified = 0;
        foreach (var group in _groups)
            foreach (var candidate in group.Settings)
                if (candidate.IsModified) modified++;
        _modifiedSettings = modified;
        Raise(nameof(ModifiedBadgeLabel));
        if (InspectedSetting == setting) Raise(nameof(InspectedSetting));
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private async void ApplyTick(object? sender, EventArgs e)
    {
        _applyTimer.Stop();

        var plan = SelectedPlan;
        if (plan == null || _dirty.Count == 0) return;

        var batch = _dirty.ToList();
        _dirty.Clear();

        var guid = plan.Guid;
        var isActive = plan.IsActive;

        // Only write the side(s) the user actually changed.
        var writes = batch
            .Select(s => (Setting: s, Ac: s.AcDirty, Dc: s.DcDirty))
            .Where(w => w.Ac || w.Dc)
            .ToList();

        if (writes.Count == 0)
        {
            Status = "Nothing to apply.";
            return;
        }

        Status = $"Applying {writes.Count} {(writes.Count == 1 ? "change" : "changes")}…";

        string? failure;
        try
        {
            failure = await Task.Run(() =>
            {
                string? error = null;
                foreach (var write in writes)
                {
                    if (write.Ac)
                        error ??= PowerCfg.SetValue(guid, write.Setting.SubgroupId, write.Setting.SettingId,
                            true, write.Setting.Ac);
                    if (write.Dc)
                        error ??= PowerCfg.SetValue(guid, write.Setting.SubgroupId, write.Setting.SettingId,
                            false, write.Setting.Dc);
                    if (error != null) break;
                }
                if (error == null && isActive) error = PowerCfg.SetActive(guid);
                return error;
            });
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        if (failure == null)
        {
            foreach (var write in writes) write.Setting.ClearDirty();
            PowerCfg.InvalidateHarvest(guid);
            Status = $"Applied {writes.Count} {(writes.Count == 1 ? "change" : "changes")}.";
        }
        else
        {
            // Keep the edits pending so the next change retries them.
            foreach (var write in writes) _dirty.Add(write.Setting);
            Status = "Could not apply: " + failure;
        }
    }

    public void BeginEditIdentity()
    {
        if (SelectedPlan == null) return;
        PlanName = SelectedPlan.Name;
        PlanDescription = SelectedPlan.Description;
        IsEditingIdentity = true;
    }

    public void CancelEditIdentity()
    {
        if (SelectedPlan != null)
        {
            PlanName = SelectedPlan.Name;
            PlanDescription = SelectedPlan.Description;
        }
        IsEditingIdentity = false;
    }

    public async Task SavePlanNameAsync()
    {
        var plan = SelectedPlan;
        if (plan == null) return;

        var name = PlanName.Trim();
        var description = PlanDescription.Trim();
        if (name.Length == 0)
        {
            Status = "The plan name cannot be empty.";
            return;
        }

        Status = "Saving plan info…";
        string? failure;
        try
        {
            failure = await Task.Run(() => PowerCfg.Rename(plan.Guid, name, description));
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        if (failure != null)
        {
            Status = "Could not rename: " + failure;
            return;
        }

        plan.Name = name;
        plan.Description = description;
        IsEditingIdentity = false;
        Status = "Name and description saved.";
    }

    public async Task ActivateAsync()
    {
        var plan = SelectedPlan;
        if (plan == null || plan.IsActive) return;

        Status = $"Activating {plan.Name}…";
        string? failure;
        try
        {
            failure = await Task.Run(() => PowerCfg.SetActive(plan.Guid));
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        if (failure != null)
        {
            Status = "Could not activate: " + failure;
            return;
        }

        foreach (var candidate in Plans) candidate.IsActive = candidate.Guid == plan.Guid;

        var ordered = Plans.OrderBy(p => p.IsActive ? 0 : 1)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

        _loading = true;
        try
        {
            Plans.Clear();
            foreach (var candidate in ordered) Plans.Add(candidate);
            SelectedPlan = plan;
        }
        finally
        {
            _loading = false;
        }

        Raise(nameof(CanActivate));
        Raise(nameof(CanDelete));
        Status = "Activated: " + plan.Name;
    }

    public async Task DuplicateAsync()
    {
        var plan = SelectedPlan;
        if (plan == null) return;

        Status = $"Duplicating {plan.Name}…";
        string? guid;
        string? error;
        try
        {
            (guid, error) = await Task.Run(() => PowerCfg.Duplicate(plan.Guid));
        }
        catch (Exception ex)
        {
            guid = null;
            error = ex.Message;
        }

        if (guid == null)
        {
            Status = "Could not duplicate: " + (error ?? "unknown error");
            return;
        }

        await RefreshPlansAsync(guid);
        Status = "Duplicated: " + PlanName;
    }

    public async Task CreateFromTemplateAsync(string templateGuid, string name, string description, bool activate)
    {
        IsBusy = true;
        Status = $"Creating plan \"{name}\"…";

        string? guid;
        string? error;
        try
        {
            (guid, error) = await Task.Run<(string?, string?)>(() =>
            {
                var (newGuid, dupErr) = PowerCfg.Duplicate(templateGuid);
                if (newGuid == null) return (null, dupErr);

                if (!string.IsNullOrWhiteSpace(name))
                {
                    var renameErr = PowerCfg.Rename(newGuid, name.Trim(), description.Trim());
                    if (renameErr != null) return (newGuid, renameErr);
                }

                if (activate)
                {
                    var actErr = PowerCfg.SetActive(newGuid);
                    if (actErr != null) return (newGuid, actErr);
                }

                return (newGuid, null);
            });
        }
        catch (Exception ex)
        {
            guid = null;
            error = ex.Message;
        }

        IsBusy = false;

        if (guid == null)
        {
            Status = "Could not create plan: " + (error ?? "unknown error");
            return;
        }

        await RefreshPlansAsync(guid);
        Status = error == null
            ? $"Created plan: {name}"
            : $"Created plan, with warning: {error}";
    }

    public async Task DeleteAsync()
    {
        var plan = SelectedPlan;
        if (plan == null) return;

        if (plan.IsActive)
        {
            Status = "That plan is active — activate another plan before deleting it.";
            return;
        }

        Status = $"Deleting {plan.Name}…";
        string? error;
        try
        {
            error = await Task.Run(() => PowerCfg.Delete(plan.Guid));
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (error != null)
        {
            Status = "Could not delete: " + error;
            return;
        }

        await RefreshPlansAsync(null);
        Status = "Deleted: " + plan.Name;
    }

    public async Task ExportAsync(string path)
    {
        var plan = SelectedPlan;
        if (plan == null) return;

        Status = $"Exporting {plan.Name}…";
        string? error;
        try
        {
            error = await Task.Run(() => PowerCfg.Export(plan.Guid, path));
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        Status = error == null ? "Exported to " + path : "Export failed: " + error;
    }

    public async Task ExportAllAsync(string folderPath)
    {
        if (Plans.Count == 0) return;

        IsBusy = true;
        Status = $"Backing up {Plans.Count} plans…";

        var snapshot = Plans.ToList();
        int ok = 0;
        var errors = new List<string>();

        await Task.Run(() =>
        {
            var invalid = Path.GetInvalidFileNameChars();
            foreach (var p in snapshot)
            {
                var clean = new string(p.Name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
                if (clean.Length == 0) clean = p.Guid;
                var file = Path.Combine(folderPath, clean + ".pow");
                var err = PowerCfg.Export(p.Guid, file);
                if (err == null) ok++;
                else errors.Add($"{p.Name}: {err}");
            }
        });

        IsBusy = false;
        Status = errors.Count == 0
            ? $"Backed up {ok} plans to {folderPath}"
            : $"Backed up {ok}/{snapshot.Count} plans ({errors.Count} failed).";
    }

    public async Task ImportAsync(string path)
    {
        Report = "";
        ReportVisibility = Visibility.Collapsed;
        IsBusy = true;
        Status = "Importing " + Path.GetFileName(path) + "…";

        ImportService.Outcome outcome;
        try
        {
            outcome = await Task.Run(() => ImportService.Import(path, true));
        }
        catch (Exception ex)
        {
            IsBusy = false;
            Status = "Import failed: " + ex.Message;
            return;
        }

        IsBusy = false;
        Report = outcome.Report;
        ReportVisibility = Visibility.Visible;
        Status = outcome.Ok ? "Imported: " + outcome.PlanName : "Import failed.";

        if (outcome.Ok) await RefreshPlansAsync(outcome.PlanGuid);
    }

    public void DismissReport()
    {
        ReportVisibility = Visibility.Collapsed;
    }

    public void CopyAllAcToDc()
    {
        int count = 0;
        foreach (var row in Rows)
        {
            if (row is PlanSetting s && s.Ac != s.Dc)
            {
                s.SyncAcToDc();
                count++;
            }
        }
        Status = count > 0
            ? $"Synced AC → DC for {count} {(count == 1 ? "setting" : "settings")}."
            : "All visible settings already have matching AC and DC values.";
    }

    public void CopyAllDcToAc()
    {
        int count = 0;
        foreach (var row in Rows)
        {
            if (row is PlanSetting s && s.Dc != s.Ac)
            {
                s.SyncDcToAc();
                count++;
            }
        }
        Status = count > 0
            ? $"Synced DC → AC for {count} {(count == 1 ? "setting" : "settings")}."
            : "All visible settings already have matching AC and DC values.";
    }

    public void ResetAllToDefault()
    {
        int count = 0;
        foreach (var g in _groups)
        {
            foreach (var s in g.Settings)
            {
                if (s.IsModified)
                {
                    s.ResetToDefault();
                    count++;
                }
            }
        }
        Status = count > 0
            ? $"Reset {count} modified {(count == 1 ? "setting" : "settings")} to Windows defaults."
            : "All settings are already at their Windows defaults.";
    }

    public async Task RestoreDefaultSchemesAsync()
    {
        IsBusy = true;
        Status = "Restoring Windows default power schemes…";
        string? err;
        try
        {
            err = await Task.Run(PowerCfg.RestoreDefaultSchemes);
        }
        catch (Exception ex)
        {
            err = ex.Message;
        }
        IsBusy = false;

        if (err != null)
        {
            Status = "Restore failed: " + err;
            return;
        }

        await RefreshPlansAsync(null);
        Status = "Windows default power schemes restored.";
    }
}
