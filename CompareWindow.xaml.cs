using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using PowerPlanHub.Models;
using PowerPlanHub.Services;

namespace PowerPlanHub;

public partial class CompareWindow : Window
{
    private readonly List<SettingDiffRow> _allRows = new();
    private bool _ready;

    public CompareWindow(IReadOnlyList<PowerPlan> plans, PowerPlan? selectedPlan)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Native.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);

        PlanACombo.ItemsSource = plans;
        PlanBCombo.ItemsSource = plans;

        var a = selectedPlan ?? plans.FirstOrDefault();
        var b = plans.FirstOrDefault(p => p != a) ?? a;

        PlanACombo.SelectedItem = a;
        PlanBCombo.SelectedItem = b;
        _ready = true;

        _ = LoadComparisonAsync();
    }

    private async void PlanCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        await LoadComparisonAsync();
    }

    private async Task LoadComparisonAsync()
    {
        if (PlanACombo.SelectedItem is not PowerPlan planA ||
            PlanBCombo.SelectedItem is not PowerPlan planB)
            return;

        SummaryText.Text = "Comparing…";
        DiffList.ItemsSource = null;

        var (groupsA, groupsB) = await Task.Run(() =>
            (PlanLoader.Load(planA.Guid), PlanLoader.Load(planB.Guid)));

        var mapB = new Dictionary<string, PlanSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groupsB)
            foreach (var s in g.Settings)
                mapB[s.SubgroupId + "|" + s.SettingId] = s;

        _allRows.Clear();
        foreach (var g in groupsA)
        {
            foreach (var sA in g.Settings)
            {
                if (!mapB.TryGetValue(sA.SubgroupId + "|" + sA.SettingId, out var sB)) continue;

                _allRows.Add(new SettingDiffRow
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

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (!_ready) return;

        bool diffOnly = DiffOnlyCheck.IsChecked == true;
        bool includeHidden = ShowHiddenCheck.IsChecked == true;
        string q = SearchBox.Text.Trim();

        var filtered = _allRows.Where(r =>
        {
            if (!includeHidden && r.IsHidden) return false;
            if (diffOnly && !r.IsDifferent) return false;
            if (q.Length > 0 &&
                !r.SettingName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !r.SubgroupName.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).ToList();

        DiffList.ItemsSource = filtered;
        int totalDiffs = _allRows.Count(r => r.IsDifferent && (includeHidden || !r.IsHidden));
        SummaryText.Text = $"{filtered.Count} shown · {totalDiffs} differences found";
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
