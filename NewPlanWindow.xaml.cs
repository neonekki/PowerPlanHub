using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using PowerPlanHub.Models;
using PowerPlanHub.Services;

namespace PowerPlanHub;

public partial class NewPlanWindow : Window
{
    public string SelectedTemplateGuid { get; private set; } = "";
    public string PlanName { get; private set; } = "";
    public string PlanDescription { get; private set; } = "";
    public bool ActivateImmediately { get; private set; }

    public NewPlanWindow(IReadOnlyList<PowerPlan> existingPlans, PowerPlan? currentPlan)
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.ApplyWindowChrome(hwnd);
            if (Native.EnableBackdrop(hwnd, 3))
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
            }
        };

        var items = PowerCfg.GetTemplates().ToList();
        if (currentPlan != null)
        {
            items.Add(new PowerTemplate
            {
                Guid = currentPlan.Guid,
                Name = $"Clone: {currentPlan.Name}",
                Subtitle = "Duplicate all settings from the currently selected plan.",
                Badge = "CLONE"
            });
        }

        TemplateList.ItemsSource = items;
        TemplateList.SelectedIndex = 0;
    }

    private void TemplateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TemplateList.SelectedItem is not PowerTemplate t) return;
        NameBox.Text = t.Name.StartsWith("Clone: ") ? t.Name.Substring(7) + " (Custom)" : t.Name;
        DescBox.Text = t.Subtitle;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not PowerTemplate t) return;
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "Please enter a plan name.", "Power Plan Hub",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SelectedTemplateGuid = t.Guid;
        PlanName = name;
        PlanDescription = DescBox.Text.Trim();
        ActivateImmediately = ActivateCheck.IsChecked == true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
