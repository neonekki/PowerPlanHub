using PowerPlanHub.Models;

namespace PowerPlanHub.Services;

public static class PlanLoader
{
    public static List<PowerSubgroup> Load(string planGuid)
    {
        var groups = PowerRegistry.ReadSubgroups(planGuid);
        var harvest = PowerCfg.Harvest(planGuid);

        if (harvest.Settings.Count > 0 || harvest.SubgroupNames.Count > 0)
        {
            foreach (var group in groups)
            {
                if (IsPlaceholder(group.Name, group.Id) &&
                    harvest.SubgroupNames.TryGetValue(group.Id, out var groupName) && groupName.Length > 0)
                    group.Name = groupName;

                foreach (var setting in group.Settings)
                {
                    if (!harvest.Settings.TryGetValue(setting.SettingId, out var found)) continue;

                    if (IsPlaceholder(setting.Name, setting.SettingId) && found.Name.Length > 0)
                        setting.Name = found.Name;

                    if (setting.Options.Count == 0 && found.Options.Count > 0)
                        setting.Options.AddRange(found.Options);

                    if (!setting.HasAcValue && found.HasAc) setting.SetValue(true, found.Ac);
                    if (!setting.HasDcValue && found.HasDc) setting.SetValue(false, found.Dc);
                }
            }
        }

        foreach (var group in groups)
        {
            // A few internal groups have no friendly name anywhere on the system.
            if (IsPlaceholder(group.Name, group.Id))
                group.Name = "Other settings (" + group.Id[..8] + ")";
            else if (IsPlaceholder(group.Description, ""))
                group.Description = "";

            foreach (var setting in group.Settings)
            {
                if (IsPlaceholder(setting.Name, setting.SettingId))
                    setting.Name = "Setting " + setting.SettingId[..8];
                else if (IsPlaceholder(setting.Description, ""))
                    setting.Description = "";

                // Values filled in above are the plan's current state, not user edits.
                setting.ClearDirty();
            }

            group.Settings.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }

        groups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return groups;
    }

    /// <summary>
    /// True when the friendly name never resolved: empty, the raw GUID, or one of the
    /// placeholder strings Windows ships in its own resource references.
    /// </summary>
    private static bool IsPlaceholder(string name, string id)
    {
        if (name.Length == 0) return true;
        if (id.Length > 0 && name.Equals(id, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("SubGroupName", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("SubGroupDescription", StringComparison.OrdinalIgnoreCase)) return true;
        return Guid.TryParse(name, out _);
    }
}
