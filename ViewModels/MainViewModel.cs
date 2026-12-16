using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using PowerPlanHub.Models;
using PowerPlanHub.Services;

namespace PowerPlanHub.ViewModels;

public enum AppSection
{
    Plans,
    Compare,
    Diagnostics
}

public sealed class MainViewModel : Observable
{
    private readonly DispatcherTimer _applyTimer;
    private readonly DispatcherTimer _searchTimer;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly HashSet<PlanSetting> _dirty = new();
    private readonly List<PowerSubgroup> _groups = new();
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);

    private AppSection _activeSection = AppSection.Plans;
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
    private bool _hasBattery;

    // Compare view state
    private readonly List<SettingDiffRow> _allDiffRows = new();
    private PowerPlan? _comparePlanA;
    private PowerPlan? _comparePlanB;
    private bool _compareDiffOnly = true;
    private bool _compareIncludeHidden;
    private string _compareSearch = "";
    private string _compareSummary = "Select two plans to compare.";
    private bool _compareSyncing;

    // Diagnostics view state
    private string _diagnosticOutput = "Select a diagnostic tool above to run powercfg and view the output here.";
    private bool _isDiagnosticBusy;

    public MainViewModel()
    {
        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _applyTimer.Tick += async (_, _) =>
        {
            _applyTimer.Stop();
            await FlushPendingWritesAsync();
        };

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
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
    public ObservableCollection<SettingDiffRow> CompareRows { get; } = new();

    public string VersionLabel => "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "2.0.0");
    public string MachineLabel => Environment.MachineName + " · Admin";
    public string AppVersion => "Power Plan Hub " + VersionLabel + " · x64";

    #region Navigation

    public AppSection ActiveSection
    {
        get => _activeSection;
        set
        {
            if (!Set(ref _activeSection, value)) return;
            Raise(nameof(IsPlansTab));
            Raise(nameof(IsCompareTab));
            Raise(nameof(IsDiagnosticsTab));
            Raise(nameof(PlansVisibility));
            Raise(nameof(CompareVisibility));
            Raise(nameof(DiagnosticsVisibility));

            if (value == AppSection.Compare)
                EnsureCompareSelection();
        }
    }

    public bool IsPlansTab
    {
        get => _activeSection == AppSection.Plans;
        set { if (value) ActiveSection = AppSection.Plans; }
    }

    public bool IsCompareTab
    {
        get => _activeSection == AppSection.Compare;
        set { if (value) ActiveSection = AppSection.Compare; }
    }

    public bool IsDiagnosticsTab
    {
        get => _activeSection == AppSection.Diagnostics;
        set { if (value) ActiveSection = AppSection.Diagnostics; }
    }

    public Visibility PlansVisibility => _activeSection == AppSection.Plans ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CompareVisibility => _activeSection == AppSection.Compare ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DiagnosticsVisibility => _activeSection == AppSection.Diagnostics ? Visibility.Visible : Visibility.Collapsed;

    #endregion

    #region Power Status & Plan Selection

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

    public bool HasBattery
    {
        get => _hasBattery;
        private set => Set(ref _hasBattery, value);
    }

    public PowerPlan? SelectedPlan
    {
        get => _selectedPlan;
        set
        {
            var previous = _selectedPlan;
            if (!Set(ref _selectedPlan, value)) return;
            IsEditingIdentity = false;
            Raise(nameof(CanActivate));
            Raise(nameof(CanDelete));
            Raise(nameof(HasSelectedPlan));
            Raise(nameof(NoPlanVisibility));
            if (_loading) return;

            _ = SwitchPlanAsync(previous, value);
        }
    }

    private async Task SwitchPlanAsync(PowerPlan? previous, PowerPlan? next)
    {
        // Never lose edits made right before switching plans.
        if (previous != null && _dirty.Count > 0)
            await FlushPendingWritesAsync(previous);

        if (next == null)
        {
            ClearPlan();
            return;
        }

        await LoadPlanAsync(next);
    }

    public bool HasSelectedPlan => SelectedPlan != null;
    public bool HasPendingWrites => _dirty.Count > 0;
    public Visibility NoPlanVisibility => SelectedPlan == null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyFilterVisibility =>
        SelectedPlan != null && !IsBusy && Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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

    #endregion

    #region Search, Filters, and Inspector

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
            Raise(nameof(HasInspectedSetting));
            Raise(nameof(InspectorPlaceholderVisibility));
            Raise(nameof(InspectorContentVisibility));
        }
    }

    public PlanSetting? InspectedSetting => _selectedRow as PlanSetting;
    public bool HasInspectedSetting => InspectedSetting != null;
    public Visibility InspectorContentVisibility => HasInspectedSetting ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InspectorPlaceholderVisibility => HasInspectedSetting ? Visibility.Collapsed : Visibility.Visible;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            Raise(nameof(BusyVisibility));
            Raise(nameof(EmptyFilterVisibility));
        }
    }

    public Visibility BusyVisibility => _isBusy ? Visibility.Visible : Visibility.Collapsed;

    public string SettingsCountLabel =>
        _totalSettings == 0 ? "No settings" : $"{_shownSettings} of {_totalSettings}";

    public string ModifiedBadgeLabel =>
        _modifiedSettings > 0 ? $"{_modifiedSettings} modified" : "All default";

    public string CollapseToggleLabel => AreAllGroupsCollapsed ? "Expand all" : "Collapse all";
    public bool AreAllGroupsCollapsed => _groups.Count > 0 && _groups.All(g => _collapsedGroups.Contains(g.Id));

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

    #endregion

    #region Initialization & Plan Loading

    public void RefreshPowerStatus()
    {
        if (!Native.GetSystemPowerStatus(out var status))
        {
            PowerSourceLabel = "AC Power";
            IsOnBattery = false;
            HasBattery = false;
            return;
        }

        bool hasBattery = (status.BatteryFlag & 128) == 0 && status.BatteryFlag != 255;
        bool onAc = status.ACLineStatus == 1;
        HasBattery = hasBattery;
        IsOnBattery = !onAc && hasBattery;

        if (!hasBattery)
            PowerSourceLabel = "Desktop AC";
        else if (onAc)
            PowerSourceLabel = status.BatteryLifePercent <= 100
                ? $"Plugged In · {status.BatteryLifePercent}%"
                : "Plugged In";
        else
            PowerSourceLabel = status.BatteryLifePercent <= 100
                ? $"On Battery · {status.BatteryLifePercent}%"
                : "On Battery";
    }

    public async Task InitializeAsync(string? selectGuid = null)
    {
        Status = "Reading power plans…";
        await RefreshPlansAsync(selectGuid);
        if (Plans.Count == 0) Status = "No power plans found on this PC.";
    }

    public async Task RefreshPlansAsync(string? selectGuid)
    {
        await FlushPendingWritesAsync();

        var target = selectGuid ?? SelectedPlan?.Guid;
        var plans = await Task.Run(PowerApi.ReadPlans);

        var prevLoading = _loading;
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
            _loading = prevLoading;
        }

        Raise(nameof(CanActivate));
        Raise(nameof(CanDelete));
        Raise(nameof(HasSelectedPlan));

        if (SelectedPlan != null)
            await LoadPlanAsync(SelectedPlan);
        else
            ClearPlan();

        if (ActiveSection == AppSection.Compare)
            EnsureCompareSelection();
    }

    private void ClearPlan()
    {
        DetachSettings();
        _groups.Clear();
        _dirty.Clear();
        _applyTimer.Stop();
        _searchTimer.Stop();
        Rows.Clear();
        UpdateSubgroupFilters();
        SelectedRow = null;
        PlanName = "";
        PlanDescription = "";
        PlanGuidLabel = "";
        _shownSettings = 0;
        _totalSettings = 0;
        _modifiedSettings = 0;
        Raise(nameof(SettingsCountLabel));
        Raise(nameof(ModifiedBadgeLabel));
        Raise(nameof(CollapseToggleLabel));
    }

    private void DetachSettings()
    {
        foreach (var group in _groups)
            foreach (var setting in group.Settings)
                setting.Changed -= OnSettingChanged;
    }

    private async Task LoadPlanAsync(PowerPlan plan)
    {
        PlanName = plan.Name;
        PlanDescription = plan.Description;
        PlanGuidLabel = plan.Guid.ToUpperInvariant();

        var guid = plan.Guid;
        IsBusy = true;
        Status = $"Loading {plan.Name}…";

        List<PowerSubgroup> groups;
        try
        {
            groups = await Task.Run(() => PowerApi.LoadSubgroups(guid));
        }
        catch (Exception ex)
        {
            IsBusy = false;
            Status = "Could not read settings: " + ex.Message;
            return;
        }

        if (SelectedPlan == null || !SelectedPlan.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase))
        {
            IsBusy = false;
            return;
        }

        DetachSettings();
        _groups.Clear();
        _groups.AddRange(groups);
        foreach (var group in _groups)
            foreach (var setting in group.Settings)
                setting.Changed += OnSettingChanged;

        UpdateSubgroupFilters();
        RebuildRows();

        IsBusy = false;
        Status = groups.Count == 0
            ? "No settings were found for this plan."
            : $"Loaded {_totalSettings} settings across {groups.Count} subgroups.";
    }

    private void UpdateSubgroupFilters()
    {
        var desired = _selectedSubgroup;
        var nextNames = new List<string>(_groups.Count + 1) { "All Subgroups" };
        foreach (var g in _groups) nextNames.Add(g.Name);

        // Only mutate when the list actually changed, so the ComboBox keeps its selection cleanly.
        if (!SubgroupFilters.SequenceEqual(nextNames))
        {
            SubgroupFilters.Clear();
            foreach (var name in nextNames) SubgroupFilters.Add(name);
        }

        var pick = nextNames.Contains(desired) ? desired : "All Subgroups";
        if (_selectedSubgroup != pick) _selectedSubgroup = pick;
        Raise(nameof(SelectedSubgroup));
    }

    #endregion

    #region Rows & Grouping

    public void ToggleGroup(GroupHeader header)
    {
        if (!_collapsedGroups.Add(header.Id))
            _collapsedGroups.Remove(header.Id);
        RebuildRows();
    }

    public void ToggleAllGroups()
    {
        if (AreAllGroupsCollapsed)
            _collapsedGroups.Clear();
        else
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

            bool collapsed = search.Length == 0 && !filterBySubgroup && _collapsedGroups.Contains(group.Id);

            Rows.Add(new GroupHeader
            {
                Id = group.Id,
                Name = group.Name.ToUpperInvariant(),
                Summary = matches.Count == 1 ? "1 setting" : $"{matches.Count} settings",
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
        Raise(nameof(CollapseToggleLabel));
        Raise(nameof(EmptyFilterVisibility));
    }

    public void ClearFilters()
    {
        _search = "";
        Raise(nameof(Search));
        Raise(nameof(SearchEmpty));
        Raise(nameof(HasSearch));
        _selectedSubgroup = "All Subgroups";
        Raise(nameof(SelectedSubgroup));
        FilterMode = SettingFilterMode.VisibleOnly;
    }

    #endregion

    #region Serialized Setting Writes

    private void OnSettingChanged(PlanSetting setting)
    {
        _dirty.Add(setting);
        RecountModified();
        if (InspectedSetting == setting) Raise(nameof(InspectedSetting));
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void RecountModified()
    {
        var modified = 0;
        foreach (var group in _groups)
            foreach (var candidate in group.Settings)
                if (candidate.IsModified) modified++;

        if (_modifiedSettings != modified)
        {
            _modifiedSettings = modified;
            Raise(nameof(ModifiedBadgeLabel));
        }
    }

    public async Task FlushPendingWritesAsync(PowerPlan? targetPlan = null)
    {
        _applyTimer.Stop();
        var plan = targetPlan ?? SelectedPlan;
        if (plan == null || _dirty.Count == 0) return;

        await _writeGate.WaitAsync();
        try
        {
            if (_dirty.Count == 0) return;

            // Snapshot exact values & revisions so edits made during the async write are never lost.
            var writes = _dirty
                .Where(s => s.AcDirty || s.DcDirty)
                .Select(s => (
                    Setting: s,
                    WriteAc: s.AcDirty,
                    AcVal: s.Ac,
                    AcRev: s.AcRevision,
                    WriteDc: s.DcDirty,
                    DcVal: s.Dc,
                    DcRev: s.DcRevision))
                .ToList();

            _dirty.Clear();
            if (writes.Count == 0) return;

            var guid = plan.Guid;
            var isActive = plan.IsActive;
            Status = $"Applying {writes.Count} {(writes.Count == 1 ? "change" : "changes")}…";

            string? failure;
            try
            {
                failure = await Task.Run(() =>
                {
                    string? error = null;
                    foreach (var w in writes)
                    {
                        if (w.WriteAc)
                            error ??= PowerApi.SetValue(guid, w.Setting.SubgroupId, w.Setting.SettingId, true, w.AcVal);
                        if (w.WriteDc)
                            error ??= PowerApi.SetValue(guid, w.Setting.SubgroupId, w.Setting.SettingId, false, w.DcVal);
                        if (error != null) break;
                    }
                    if (error == null && isActive)
                        error = PowerApi.SetActive(guid);
                    return error;
                });
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }

            if (failure == null)
            {
                foreach (var w in writes)
                {
                    w.Setting.MarkApplied(w.WriteAc ? w.AcRev : w.Setting.AcAppliedRevision,
                                          w.WriteDc ? w.DcRev : w.Setting.DcAppliedRevision);
                    if (w.Setting.AcDirty || w.Setting.DcDirty) _dirty.Add(w.Setting);
                }

                Status = $"Applied {writes.Count} {(writes.Count == 1 ? "change" : "changes")}.";

                if (_dirty.Count > 0)
                {
                    _applyTimer.Stop();
                    _applyTimer.Start();
                }
            }
            else
            {
                foreach (var w in writes) _dirty.Add(w.Setting);
                Status = "Could not apply: " + failure;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    #endregion

    #region Plan CRUD & Bulk Actions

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
        var failure = await Task.Run(() => PowerApi.Rename(plan.Guid, name, description));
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

    public Task ActivateAsync() => SelectedPlan != null ? ActivatePlanAsync(SelectedPlan) : Task.CompletedTask;

    public async Task ActivatePlanAsync(PowerPlan plan)
    {
        if (plan.IsActive) return;

        await FlushPendingWritesAsync();
        Status = $"Activating {plan.Name}…";
        var failure = await Task.Run(() => PowerApi.SetActive(plan.Guid));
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

        await FlushPendingWritesAsync();
        Status = $"Duplicating {plan.Name}…";
        var (guid, error) = await Task.Run(() => PowerApi.Duplicate(plan.Guid));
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

        var (guid, error) = await Task.Run<(string?, string?)>(() =>
        {
            var (newGuid, dupErr) = PowerApi.Duplicate(templateGuid);
            if (newGuid == null) return (null, dupErr);

            if (!string.IsNullOrWhiteSpace(name))
            {
                var renameErr = PowerApi.Rename(newGuid, name.Trim(), description.Trim());
                if (renameErr != null) return (newGuid, renameErr);
            }

            if (activate)
            {
                var actErr = PowerApi.SetActive(newGuid);
                if (actErr != null) return (newGuid, actErr);
            }

            return (newGuid, null);
        });

        IsBusy = false;
        if (guid == null)
        {
            Status = "Could not create plan: " + (error ?? "unknown error");
            return;
        }

        await RefreshPlansAsync(guid);
        Status = error == null ? $"Created plan: {name}" : $"Created plan, with warning: {error}";
    }

    public async Task DeleteAsync()
    {
        var plan = SelectedPlan;
        if (plan == null) return;

        if (plan.IsActive)
        {
            Status = "Activate another plan before deleting this one.";
            return;
        }

        Status = $"Deleting {plan.Name}…";
        var error = await Task.Run(() => PowerApi.Delete(plan.Guid));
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

        await FlushPendingWritesAsync();
        Status = $"Exporting {plan.Name}…";
        var error = await Task.Run(() => PowerCfg.Export(plan.Guid, path));
        Status = error == null ? "Exported to " + path : "Export failed: " + error;
    }

    public async Task ExportAllAsync(string folderPath)
    {
        if (Plans.Count == 0) return;

        await FlushPendingWritesAsync();
        IsBusy = true;
        Status = $"Backing up {Plans.Count} plans…";

        var snapshot = Plans.ToList();
        int ok = 0;
        var errors = new List<string>();

        await Task.Run(() =>
        {
            var invalid = Path.GetInvalidFileNameChars();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in snapshot)
            {
                var clean = new string(p.Name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
                if (clean.Length == 0) clean = p.ShortGuid;
                var fileName = clean;
                if (!usedNames.Add(fileName))
                    fileName = $"{clean} ({p.ShortGuid})";

                var file = Path.Combine(folderPath, fileName + ".pow");
                var err = PowerCfg.Export(p.Guid, file);
                if (err == null) ok++;
                else errors.Add($"{p.Name}: {err}");
            }
        });

        IsBusy = false;
        Status = errors.Count == 0
            ? $"Backed up {ok} plans to {folderPath}"
            : $"Backed up {ok}/{snapshot.Count} plans ({errors.Count} failed).";
        DiagnosticOutput = errors.Count == 0
            ? $"Backed up {ok} power plans to:\r\n{folderPath}"
            : $"Backed up {ok}/{snapshot.Count} plans to {folderPath}\r\n\r\nErrors:\r\n" + string.Join("\r\n", errors);
    }

    public async Task ImportManyAsync(IEnumerable<string> paths)
    {
        var files = paths.Where(File.Exists).ToList();
        if (files.Count == 0) return;

        Report = "";
        ReportVisibility = Visibility.Collapsed;
        IsBusy = true;

        var reports = new List<string>(files.Count);
        string? lastOkGuid = null;
        int okCount = 0;

        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            // Activate only the last plan in a batch (or the single plan).
            bool activate = i == files.Count - 1;
            Status = $"Importing {Path.GetFileName(file)} ({i + 1}/{files.Count})…";

            var outcome = await Task.Run(() => ImportService.Import(file, activate));
            reports.Add(files.Count > 1
                ? $"[{Path.GetFileName(file)}]\r\n{outcome.Report}"
                : outcome.Report);

            if (outcome.Ok)
            {
                okCount++;
                lastOkGuid = outcome.PlanGuid;
            }
        }

        IsBusy = false;
        Report = string.Join("\r\n\r\n────────────────────\r\n\r\n", reports);
        ReportVisibility = Visibility.Visible;
        ActiveSection = AppSection.Plans;

        if (lastOkGuid != null)
            await RefreshPlansAsync(lastOkGuid);

        Status = files.Count == 1
            ? (okCount == 1 ? "Imported: " + PlanName : "Import failed.")
            : $"Imported {okCount}/{files.Count} power plans.";
    }

    public void DismissReport() => ReportVisibility = Visibility.Collapsed;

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
            : "All shown settings already match between AC and DC.";
    }

    public void ResetAllToDefault()
    {
        int count = 0;
        foreach (var g in _groups)
            foreach (var s in g.Settings)
                if (s.IsModified)
                {
                    s.ResetToDefault();
                    count++;
                }

        Status = count > 0
            ? $"Reset {count} modified {(count == 1 ? "setting" : "settings")} to Windows defaults."
            : "All settings are already at their Windows defaults.";
    }

    public async Task RestoreDefaultSchemesAsync()
    {
        IsBusy = true;
        IsDiagnosticBusy = true;
        Status = "Restoring Windows default power schemes…";
        DiagnosticOutput = "Restoring Windows default power schemes…";

        var err = await Task.Run(PowerCfg.RestoreDefaultSchemes);
        IsBusy = false;
        IsDiagnosticBusy = false;

        if (err != null)
        {
            Status = "Restore failed: " + err;
            DiagnosticOutput = "Restore failed:\r\n" + err;
            return;
        }

        await RefreshPlansAsync(null);
        Status = "Windows default power schemes restored.";
        DiagnosticOutput = "Windows default power schemes restored successfully.";
    }

    #endregion

    #region Compare View

    public PowerPlan? ComparePlanA
    {
        get => _comparePlanA;
        set
        {
            if (!Set(ref _comparePlanA, value) || _compareSyncing) return;
            _ = LoadComparisonAsync();
        }
    }

    public PowerPlan? ComparePlanB
    {
        get => _comparePlanB;
        set
        {
            if (!Set(ref _comparePlanB, value) || _compareSyncing) return;
            _ = LoadComparisonAsync();
        }
    }

    public bool CompareDiffOnly
    {
        get => _compareDiffOnly;
        set { if (Set(ref _compareDiffOnly, value)) ApplyCompareFilter(); }
    }

    public bool CompareIncludeHidden
    {
        get => _compareIncludeHidden;
        set { if (Set(ref _compareIncludeHidden, value)) ApplyCompareFilter(); }
    }

    public string CompareSearch
    {
        get => _compareSearch;
        set { if (Set(ref _compareSearch, value)) ApplyCompareFilter(); }
    }

    public string CompareSummary
    {
        get => _compareSummary;
        private set => Set(ref _compareSummary, value);
    }

    public bool HasCompareDiffs => CompareRows.Any(r => r.IsDifferent);

    public void SwapComparePlans()
    {
        if (ComparePlanA == null || ComparePlanB == null || ComparePlanA == ComparePlanB) return;
        _compareSyncing = true;
        try
        {
            var a = _comparePlanA;
            ComparePlanA = _comparePlanB;
            ComparePlanB = a;
        }
        finally
        {
            _compareSyncing = false;
        }
        _ = LoadComparisonAsync();
    }

    private void EnsureCompareSelection()
    {
        if (Plans.Count < 2)
        {
            CompareRows.Clear();
            CompareSummary = "At least two power plans are needed to compare.";
            return;
        }

        _compareSyncing = true;
        try
        {
            if (_comparePlanA == null || !Plans.Contains(_comparePlanA))
                ComparePlanA = SelectedPlan ?? Plans[0];

            if (_comparePlanB == null || !Plans.Contains(_comparePlanB) || _comparePlanB == _comparePlanA)
                ComparePlanB = Plans.FirstOrDefault(p => p != _comparePlanA) ?? Plans[0];
        }
        finally
        {
            _compareSyncing = false;
        }

        _ = LoadComparisonAsync();
    }

    public async Task LoadComparisonAsync()
    {
        if (ComparePlanA == null || ComparePlanB == null) return;

        var planA = ComparePlanA;
        var planB = ComparePlanB;
        if (planA.Guid.Equals(planB.Guid, StringComparison.OrdinalIgnoreCase))
        {
            _allDiffRows.Clear();
            CompareRows.Clear();
            CompareSummary = "Select two different plans to compare.";
            Raise(nameof(HasCompareDiffs));
            return;
        }

        CompareSummary = "Comparing…";
        CompareRows.Clear();
        Raise(nameof(HasCompareDiffs));

        var (groupsA, groupsB) = await Task.Run(() =>
            (PowerApi.LoadSubgroups(planA.Guid), PowerApi.LoadSubgroups(planB.Guid)));

        if (ComparePlanA != planA || ComparePlanB != planB) return;

        var mapB = new Dictionary<string, PlanSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groupsB)
            foreach (var s in g.Settings)
                mapB[s.SubgroupId + "|" + s.SettingId] = s;

        _allDiffRows.Clear();
        foreach (var g in groupsA)
        {
            foreach (var sA in g.Settings)
            {
                if (!mapB.TryGetValue(sA.SubgroupId + "|" + sA.SettingId, out var sB)) continue;

                _allDiffRows.Add(new SettingDiffRow
                {
                    SubgroupName = g.Name,
                    SubgroupId = g.Id,
                    SettingName = sA.Name,
                    SettingId = sA.SettingId,
                    PlanAAc = sA.FormatValue(sA.Ac),
                    PlanADc = sA.FormatValue(sA.Dc),
                    PlanBAc = sB.FormatValue(sB.Ac),
                    PlanBDc = sB.FormatValue(sB.Dc),
                    AcDiffers = sA.Ac != sB.Ac,
                    DcDiffers = sA.Dc != sB.Dc,
                    IsHidden = sA.IsHidden,
                    RawBAc = sB.Ac,
                    RawBDc = sB.Dc,
                });
            }
        }

        ApplyCompareFilter();
    }

    private void ApplyCompareFilter()
    {
        var q = _compareSearch.Trim();
        CompareRows.Clear();

        foreach (var r in _allDiffRows)
        {
            if (!_compareIncludeHidden && r.IsHidden) continue;
            if (_compareDiffOnly && !r.IsDifferent) continue;
            if (q.Length > 0 &&
                !r.SettingName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !r.SubgroupName.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            CompareRows.Add(r);
        }

        int totalDiffs = _allDiffRows.Count(r => r.IsDifferent && (_compareIncludeHidden || !r.IsHidden));
        CompareSummary = $"{CompareRows.Count} shown · {totalDiffs} differences";
        Raise(nameof(HasCompareDiffs));
    }

    public async Task CopyAllDiffsToPlanAAsync()
    {
        var planA = ComparePlanA;
        var targets = CompareRows.Where(r => r.IsDifferent).ToList();
        if (planA == null || targets.Count == 0) return;

        IsBusy = true;
        Status = $"Copying {targets.Count} settings to {planA.Name}…";

        var err = await Task.Run(() =>
        {
            string? e = null;
            foreach (var row in targets)
            {
                if (row.AcDiffers) e ??= PowerApi.SetValue(planA.Guid, row.SubgroupId, row.SettingId, true, row.RawBAc);
                if (row.DcDiffers) e ??= PowerApi.SetValue(planA.Guid, row.SubgroupId, row.SettingId, false, row.RawBDc);
                if (e != null) break;
            }
            if (e == null && planA.IsActive) e = PowerApi.SetActive(planA.Guid);
            return e;
        });

        IsBusy = false;
        if (err != null)
        {
            Status = "Could not copy settings: " + err;
            return;
        }

        foreach (var row in targets)
        {
            row.PlanAAc = row.PlanBAc;
            row.PlanADc = row.PlanBDc;
            row.AcDiffers = false;
            row.DcDiffers = false;
        }
        ApplyCompareFilter();

        if (SelectedPlan?.Guid.Equals(planA.Guid, StringComparison.OrdinalIgnoreCase) == true)
            await LoadPlanAsync(planA);

        Status = $"Copied {targets.Count} settings into {planA.Name}.";
    }

    public async Task CopyDiffRowToPlanAAsync(SettingDiffRow row)
    {
        var planA = ComparePlanA;
        if (planA == null || !row.IsDifferent) return;

        var err = await Task.Run(() =>
        {
            string? e = null;
            if (row.AcDiffers) e ??= PowerApi.SetValue(planA.Guid, row.SubgroupId, row.SettingId, true, row.RawBAc);
            if (row.DcDiffers) e ??= PowerApi.SetValue(planA.Guid, row.SubgroupId, row.SettingId, false, row.RawBDc);
            if (e == null && planA.IsActive) e = PowerApi.SetActive(planA.Guid);
            return e;
        });

        if (err != null)
        {
            Status = "Could not copy setting: " + err;
            return;
        }

        row.PlanAAc = row.PlanBAc;
        row.PlanADc = row.PlanBDc;
        row.AcDiffers = false;
        row.DcDiffers = false;
        ApplyCompareFilter();

        if (SelectedPlan?.Guid.Equals(planA.Guid, StringComparison.OrdinalIgnoreCase) == true)
            await LoadPlanAsync(planA);

        Status = $"Copied \"{row.SettingName}\" to {planA.Name}.";
    }

    #endregion

    #region Diagnostics View

    public string DiagnosticOutput
    {
        get => _diagnosticOutput;
        set => Set(ref _diagnosticOutput, value);
    }

    public bool IsDiagnosticBusy
    {
        get => _isDiagnosticBusy;
        private set => Set(ref _isDiagnosticBusy, value);
    }

    public async Task RunDiagnosticQueryAsync(string title, params string[] args)
    {
        if (IsDiagnosticBusy) return;
        IsDiagnosticBusy = true;
        DiagnosticOutput = $"Running powercfg {string.Join(' ', args)}…";

        try
        {
            var (code, output) = await Task.Run(() => PowerCfg.Run(args));
            DiagnosticOutput = $"=== {title} (exit {code}) ===\r\n\r\n" +
                               (string.IsNullOrWhiteSpace(output) ? "(no output)" : output.Trim());
        }
        finally
        {
            IsDiagnosticBusy = false;
        }
    }

    public async Task RunHtmlReportAsync(string title, string switchName, string fileName)
    {
        if (IsDiagnosticBusy) return;
        IsDiagnosticBusy = true;
        var path = Path.Combine(Path.GetTempPath(), fileName);
        DiagnosticOutput = $"Generating {title}…";

        try
        {
            var (ok, output) = await Task.Run(() => PowerCfg.RunReport(switchName, path));
            if (!ok || !File.Exists(path))
            {
                DiagnosticOutput = $"Could not generate {title}.\r\n\r\n{output}";
                return;
            }

            DiagnosticOutput = $"{title} saved to:\r\n{path}\r\n\r\nOpening in default browser…\r\n\r\n{output}";
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                DiagnosticOutput += $"\r\n\r\nCould not open browser: {ex.Message}";
            }
        }
        finally
        {
            IsDiagnosticBusy = false;
        }
    }

    public async Task RepairPowFileAsync(string sourcePath, string destPath)
    {
        if (IsDiagnosticBusy) return;
        IsDiagnosticBusy = true;
        DiagnosticOutput = $"Repairing {Path.GetFileName(sourcePath)}…";

        try
        {
            var result = await Task.Run(() => ImportService.RepairFile(sourcePath, destPath));
            if (!result.Ok)
            {
                DiagnosticOutput = $"Repair failed: {result.Error}";
                Status = "Repair failed.";
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("Repaired .pow written to:");
            sb.AppendLine("  " + destPath);
            sb.AppendLine();
            sb.AppendLine($"Settings removed (not defined on this PC): {result.Removed.Count}");
            sb.AppendLine($"Values converted to REG_DWORD:             {result.Converted}");
            if (result.Removed.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Removed settings:");
                foreach (var entry in result.Removed.Take(40)) sb.AppendLine("  " + entry);
                if (result.Removed.Count > 40) sb.AppendLine($"  … {result.Removed.Count - 40} more");
            }

            DiagnosticOutput = sb.ToString().TrimEnd();
            Status = "Repaired .pow saved to " + Path.GetFileName(destPath);
        }
        finally
        {
            IsDiagnosticBusy = false;
        }
    }

    #endregion
}
