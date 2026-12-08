using System.Text;
using Microsoft.Win32;
using PowerPlanHub.Models;

namespace PowerPlanHub.Services;

public static class PowerRegistry
{
    private const string UserSchemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
    internal const string SettingsRoot = @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings";

    public static List<PowerPlan> ReadPlans()
    {
        var plans = new List<PowerPlan>();
        using var root = Registry.LocalMachine.OpenSubKey(UserSchemes);
        if (root == null) return plans;

        var active = (root.GetValue("ActivePowerScheme") as string ?? "").Trim();

        // Overlay and other hidden schemes also live here but Windows does not treat them as
        // user plans, so membership follows what powercfg lists.
        var visible = PowerCfg.ListSchemeGuids();

        foreach (var name in root.GetSubKeyNames())
        {
            if (!Guid.TryParse(name, out _)) continue;
            if (visible != null && !visible.Contains(name)) continue;
            using var key = root.OpenSubKey(name);
            if (key == null) continue;

            var friendly = OneLine(ResolveText(key.GetValue("FriendlyName") as string));
            var description = OneLine(ResolveText(key.GetValue("Description") as string));

            var plan = new PowerPlan(name.ToLowerInvariant(),
                friendly.Length > 0 ? friendly : name.ToLowerInvariant(),
                description)
            {
                IsActive = string.Equals(name, active, StringComparison.OrdinalIgnoreCase),
            };
            plans.Add(plan);
        }

        plans.Sort((a, b) =>
        {
            if (a.IsActive != b.IsActive) return a.IsActive ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return plans;
    }

    public static string ReadPlanName(string planGuid)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(UserSchemes + "\\" + planGuid);
            var name = OneLine(ResolveText(key?.GetValue("FriendlyName") as string));
            return name.Length > 0 ? name : planGuid;
        }
        catch
        {
            return planGuid;
        }
    }

    public static List<PowerSubgroup> ReadSubgroups(string planGuid)
    {
        var groups = new List<PowerSubgroup>();
        using var settingsRoot = Registry.LocalMachine.OpenSubKey(SettingsRoot);
        if (settingsRoot == null) return groups;

        using var planRoot = Registry.LocalMachine.OpenSubKey(UserSchemes + "\\" + planGuid);

        foreach (var subId in settingsRoot.GetSubKeyNames())
        {
            if (!Guid.TryParse(subId, out _)) continue;
            using var subKey = settingsRoot.OpenSubKey(subId);
            if (subKey == null) continue;

            var subName = OneLine(ResolveText(subKey.GetValue("FriendlyName") as string));
            var sub = new PowerSubgroup
            {
                Id = subId.ToLowerInvariant(),
                Name = subName.Length > 0 ? subName : subId.ToLowerInvariant(),
                Description = OneLine(ResolveText(subKey.GetValue("Description") as string)),
                IsHidden = IsHidden(subKey),
            };

            using var planSubKey = planRoot?.OpenSubKey(subId);

            foreach (var settingId in subKey.GetSubKeyNames())
            {
                if (!Guid.TryParse(settingId, out _)) continue;
                using var setKey = subKey.OpenSubKey(settingId);
                if (setKey == null) continue;

                var settingName = OneLine(ResolveText(setKey.GetValue("FriendlyName") as string));

                using var planSettingKey = planSubKey?.OpenSubKey(settingId);
                ReadValues(planSettingKey, planGuid, setKey,
                    out uint ac, out uint dc, out bool hasAc, out bool hasDc,
                    out uint defAc, out uint defDc, out bool hasDefaults);

                var setting = new PlanSetting
                {
                    SubgroupId = sub.Id,
                    SubgroupName = sub.Name,
                    SettingId = settingId.ToLowerInvariant(),
                    Name = settingName.Length > 0 ? settingName : settingId.ToLowerInvariant(),
                    Description = OneLine(ResolveText(setKey.GetValue("Description") as string)),
                    Units = OneLine(ResolveText(setKey.GetValue("ValueUnits") as string)),
                    Min = ReadUInt(setKey, "ValueMin"),
                    Max = ReadUInt(setKey, "ValueMax"),
                    Increment = Math.Max(1u, ReadUInt(setKey, "ValueIncrement")),
                    IsHidden = IsHidden(setKey),
                    HasDefaults = hasDefaults,
                    DefaultAc = defAc,
                    DefaultDc = defDc,
                };
                setting.HasAcValue = hasAc;
                setting.HasDcValue = hasDc;
                setting.SetValue(true, ac);
                setting.SetValue(false, dc);
                setting.RefreshModifiedState();
                setting.ClearDirty();
                sub.Settings.Add(setting);
            }

            if (sub.Settings.Count == 0) continue;
            sub.Settings.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            groups.Add(sub);
        }

        groups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return groups;
    }

    private static void ReadValues(RegistryKey? planSettingKey, string planGuid, RegistryKey settingKey,
        out uint ac, out uint dc, out bool hasAc, out bool hasDc,
        out uint defAc, out uint defDc, out bool hasDefaults)
    {
        ac = 0;
        dc = 0;
        defAc = 0;
        defDc = 0;
        hasDefaults = false;

        hasAc = planSettingKey != null && TryReadUInt(planSettingKey, "ACSettingIndex", out ac);
        hasDc = planSettingKey != null && TryReadUInt(planSettingKey, "DCSettingIndex", out dc);

        // Read Windows scheme defaults (per-plan if built-in, otherwise Balanced/Default).
        using var defaults = settingKey.OpenSubKey("DefaultPowerSchemeValues");
        if (defaults == null) return;

        using var perPlan = defaults.OpenSubKey(planGuid);
        using var fallback = perPlan ?? defaults.OpenSubKey("Default") ?? defaults.OpenSubKey("381b4222-f694-41f0-9685-ff5bb260df2e");
        if (fallback == null) return;

        var hasDefAc = TryReadUInt(fallback, "ACSettingIndex", out defAc);
        var hasDefDc = TryReadUInt(fallback, "DCSettingIndex", out defDc);
        hasDefaults = hasDefAc && hasDefDc;

        if (!hasAc && hasDefAc)
        {
            ac = defAc;
            hasAc = true;
        }

        if (!hasDc && hasDefDc)
        {
            dc = defDc;
            hasDc = true;
        }
    }

    private static bool IsHidden(RegistryKey key)
    {
        // Bit 0 is the "hide from the UI" flag. A value of 0 (or no value) is visible;
        // treating 0 as hidden wrongly hid settings such as "Hibernate after".
        if (!TryReadUInt(key, "Attributes", out uint attributes)) return false;
        return (attributes & 1) == 1;
    }

    private static bool TryReadUInt(RegistryKey key, string name, out uint value)
    {
        value = 0;
        var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        switch (raw)
        {
            case int i:
                value = unchecked((uint)i);
                return true;
            case uint u:
                value = u;
                return true;
            case long l:
                value = unchecked((uint)l);
                return true;
            case byte[] bytes when bytes.Length >= 4:
                value = BitConverter.ToUInt32(bytes, 0);
                return true;
            case byte[] bytes when bytes.Length > 0:
                var buffer = new byte[4];
                Array.Copy(bytes, buffer, Math.Min(4, bytes.Length));
                value = BitConverter.ToUInt32(buffer, 0);
                return true;
            case string s when uint.TryParse(s, out var parsed):
                value = parsed;
                return true;
            default:
                return false;
        }
    }

    private static uint ReadUInt(RegistryKey key, string name)
        => TryReadUInt(key, name, out var value) ? value : 0;

    /// <summary>Resolves "@%SystemRoot%\system32\powrprof.dll,-301,Hard disk" to its display text.</summary>
    public static string ResolveText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Trim();
        if (!text.StartsWith('@')) return text;

        var buffer = new StringBuilder(1024);
        if (Native.SHLoadIndirectString(text, buffer, buffer.Capacity, IntPtr.Zero) == 0)
        {
            var resolved = buffer.ToString();
            if (resolved.Length > 0) return resolved;
        }

        var comma = text.LastIndexOf(',');
        return comma > 0 && comma + 1 < text.Length ? text[(comma + 1)..] : text;
    }

    private static string OneLine(string text)
        => text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
}
