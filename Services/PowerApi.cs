using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PowerPlanHub.Models;

namespace PowerPlanHub.Services;

/// <summary>
/// Direct native interface to Windows powrprof.dll.
/// Replaces slow, locale-dependent `powercfg /qh` text scraping with fast,
/// exact, language-independent Win32 API calls.
/// </summary>
public static class PowerApi
{
    public static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid UltimatePerformanceGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    internal const string SettingsRoot = @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings";
    private const uint AccessScheme = 16;
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private const uint ErrorNoMoreItems = 259;

    #region P/Invoke

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerDuplicateScheme(IntPtr rootPowerKey, ref Guid sourceSchemeGuid, ref IntPtr destinationSchemeGuid);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerDeleteScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerEnumerate(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        IntPtr subGroupGuid,
        uint accessFlags,
        uint index,
        byte[]? buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        IntPtr subGroupGuid,
        IntPtr powerSettingGuid,
        byte[]? buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadDescription(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        IntPtr subGroupGuid,
        IntPtr powerSettingGuid,
        byte[]? buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerWriteFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupGuid,
        IntPtr powerSettingGuid,
        byte[] buffer,
        uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerWriteDescription(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupGuid,
        IntPtr powerSettingGuid,
        byte[] buffer,
        uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadDCValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint dcValueIndex);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerWriteDCValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        uint dcValueIndex);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadACDefaultIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint acDefaultIndex);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadDCDefaultIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint dcDefaultIndex);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadValueMin(
        IntPtr rootPowerKey,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint valueMinimum);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadValueMax(
        IntPtr rootPowerKey,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint valueMaximum);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadValueIncrement(
        IntPtr rootPowerKey,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        out uint valueIncrement);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadValueUnitsSpecifier(
        IntPtr rootPowerKey,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        byte[]? buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadPossibleFriendlyName(
        IntPtr rootPowerKey,
        ref Guid subGroupGuid,
        ref Guid powerSettingGuid,
        uint possibleSettingIndex,
        byte[]? buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint PowerReadSettingAttributes(IntPtr subGroupGuid, IntPtr powerSettingGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    #endregion

    public static Guid? GetActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != ErrorSuccess || ptr == IntPtr.Zero)
            return null;
        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public static List<PowerPlan> ReadPlans()
    {
        var plans = new List<PowerPlan>();
        var active = GetActiveScheme();
        var buffer = new byte[16];

        for (uint index = 0; ; index++)
        {
            uint size = (uint)buffer.Length;
            uint err = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size);
            if (err == ErrorNoMoreItems) break;
            if (err != ErrorSuccess || size < 16) break;

            var guid = new Guid(buffer);
            var id = guid.ToString("D").ToLowerInvariant();
            var name = ReadSchemeString(guid, friendly: true);
            var desc = ReadSchemeString(guid, friendly: false);

            plans.Add(new PowerPlan(id, name.Length > 0 ? name : id, desc)
            {
                IsActive = active.HasValue && active.Value == guid
            });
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
        if (!Guid.TryParse(planGuid, out var guid)) return planGuid;
        var name = ReadSchemeString(guid, friendly: true);
        return name.Length > 0 ? name : planGuid;
    }

    public static string? SetActive(string planGuid)
    {
        if (!Guid.TryParse(planGuid, out var guid)) return "Invalid plan GUID.";
        var err = PowerSetActiveScheme(IntPtr.Zero, ref guid);
        return err == ErrorSuccess ? null : FormatWin32(err);
    }

    public static string? SetValue(string planGuid, string subgroupId, string settingId, bool ac, uint value)
    {
        if (!Guid.TryParse(planGuid, out var scheme) ||
            !Guid.TryParse(subgroupId, out var sub) ||
            !Guid.TryParse(settingId, out var set))
            return "Invalid GUID.";

        uint err = ac
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, value)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, value);

        return err == ErrorSuccess ? null : FormatWin32(err);
    }

    public static string? Delete(string planGuid)
    {
        if (!Guid.TryParse(planGuid, out var guid)) return "Invalid plan GUID.";
        var err = PowerDeleteScheme(IntPtr.Zero, ref guid);
        return err == ErrorSuccess ? null : FormatWin32(err);
    }

    public static (string? Guid, string? Error) Duplicate(string sourcePlanGuid)
    {
        if (!Guid.TryParse(sourcePlanGuid, out var source)) return (null, "Invalid source plan GUID.");

        var destPtr = IntPtr.Zero;
        var err = PowerDuplicateScheme(IntPtr.Zero, ref source, ref destPtr);
        if (err != ErrorSuccess || destPtr == IntPtr.Zero)
            return (null, FormatWin32(err));

        try
        {
            var newGuid = Marshal.PtrToStructure<Guid>(destPtr);
            return (newGuid.ToString("D").ToLowerInvariant(), null);
        }
        finally
        {
            LocalFree(destPtr);
        }
    }

    public static string? Rename(string planGuid, string name, string description)
    {
        if (!Guid.TryParse(planGuid, out var guid)) return "Invalid plan GUID.";

        var nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        var err = PowerWriteFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, nameBytes, (uint)nameBytes.Length);
        if (err != ErrorSuccess) return FormatWin32(err);

        var descBytes = Encoding.Unicode.GetBytes((description ?? "") + "\0");
        err = PowerWriteDescription(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, descBytes, (uint)descBytes.Length);
        return err == ErrorSuccess ? null : FormatWin32(err);
    }

    /// <summary>
    /// Loads every subgroup and setting for a power plan using powrprof.dll + registry metadata.
    /// Fast (~15ms), locale-independent, and accurate for both visible and hidden settings.
    /// </summary>
    public static List<PowerSubgroup> LoadSubgroups(string planGuid)
    {
        var groups = new List<PowerSubgroup>();
        if (!Guid.TryParse(planGuid, out var schemeGuid)) return groups;

        using var settingsRoot = Registry.LocalMachine.OpenSubKey(SettingsRoot);
        if (settingsRoot == null) return groups;

        var balancedGuid = BalancedGuid;

        foreach (var subName in settingsRoot.GetSubKeyNames())
        {
            if (!Guid.TryParse(subName, out var subGuid)) continue;
            using var subKey = settingsRoot.OpenSubKey(subName);
            if (subKey == null) continue;

            var subId = subGuid.ToString("D").ToLowerInvariant();
            var friendlySub = ReadSubgroupString(subGuid, friendly: true);
            if (IsPlaceholder(friendlySub, subId))
                friendlySub = "Other settings (" + subId[..8] + ")";

            var descSub = ReadSubgroupString(subGuid, friendly: false);
            if (IsPlaceholder(descSub, "")) descSub = "";

            var sub = new PowerSubgroup
            {
                Id = subId,
                Name = friendlySub,
                Description = descSub,
                IsHidden = IsSettingHidden(subGuid, null, subKey),
            };

            foreach (var setName in subKey.GetSubKeyNames())
            {
                if (!Guid.TryParse(setName, out var setGuid)) continue;
                using var setKey = subKey.OpenSubKey(setName);
                if (setKey == null) continue;

                // Read effective AC & DC values via powrprof.dll (handles inheritance automatically).
                bool hasAc = PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint ac) == ErrorSuccess;
                bool hasDc = PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint dc) == ErrorSuccess;
                if (!hasAc && !hasDc) continue;

                // Read Windows default values (plan-specific if built-in, otherwise Balanced).
                bool hasDefAc = PowerReadACDefaultIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint defAc) == ErrorSuccess
                                || PowerReadACDefaultIndex(IntPtr.Zero, ref balancedGuid, ref subGuid, ref setGuid, out defAc) == ErrorSuccess;
                bool hasDefDc = PowerReadDCDefaultIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint defDc) == ErrorSuccess
                                || PowerReadDCDefaultIndex(IntPtr.Zero, ref balancedGuid, ref subGuid, ref setGuid, out defDc) == ErrorSuccess;

                var setId = setGuid.ToString("D").ToLowerInvariant();
                var friendlySet = ReadSettingString(subGuid, setGuid, friendly: true);
                if (IsPlaceholder(friendlySet, setId))
                    friendlySet = "Setting " + setId[..8];

                var descSet = ReadSettingString(subGuid, setGuid, friendly: false);
                if (IsPlaceholder(descSet, "")) descSet = "";

                // Options (enumerated) vs numeric range
                var options = ReadPossibleOptions(subGuid, setGuid, setKey);
                uint min = 0, max = 0, inc = 1;
                string units = "";

                if (options.Count == 0)
                {
                    PowerReadValueMin(IntPtr.Zero, ref subGuid, ref setGuid, out min);
                    PowerReadValueMax(IntPtr.Zero, ref subGuid, ref setGuid, out max);
                    if (PowerReadValueIncrement(IntPtr.Zero, ref subGuid, ref setGuid, out uint rawInc) == ErrorSuccess && rawInc > 0)
                        inc = rawInc;
                    units = ReadUnits(subGuid, setGuid);
                }

                var setting = new PlanSetting
                {
                    SubgroupId = subId,
                    SubgroupName = sub.Name,
                    SettingId = setId,
                    Name = friendlySet,
                    Description = descSet,
                    Units = units,
                    Min = min,
                    Max = max,
                    Increment = inc,
                    IsHidden = sub.IsHidden || IsSettingHidden(subGuid, setGuid, setKey),
                    HasAcValue = hasAc,
                    HasDcValue = hasDc,
                    HasDefaults = hasDefAc && hasDefDc,
                    DefaultAc = defAc,
                    DefaultDc = defDc,
                };

                if (options.Count > 0) setting.Options.AddRange(options);
                setting.InitializeValues(ac, dc);
                sub.Settings.Add(setting);
            }

            if (sub.Settings.Count == 0) continue;
            sub.Settings.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            groups.Add(sub);
        }

        groups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return groups;
    }

    private static List<SettingOption> ReadPossibleOptions(Guid subGuid, Guid setGuid, RegistryKey setKey)
    {
        var options = new List<SettingOption>();
        var indices = new SortedSet<uint>();

        // Enumerated settings define numbered subkeys ("0", "1", "2", ...) under their PowerSettings key.
        // Range settings (ValueMin/ValueMax) do not have numbered subkeys; probing PowerReadPossibleFriendlyName
        // on a range setting returns the setting's own FriendlyName, so we only query indices that exist.
        foreach (var child in setKey.GetSubKeyNames())
        {
            if (uint.TryParse(child, out uint idx)) indices.Add(idx);
        }

        foreach (var idx in indices)
        {
            var label = ReadPossibleName(subGuid, setGuid, idx);
            if (label.Length > 0)
                options.Add(new SettingOption { Value = idx, Name = label });
        }

        return options;
    }

    private static bool IsSettingHidden(Guid subGuid, Guid? setGuid, RegistryKey key)
    {
        // Prefer PowerReadSettingAttributes when available; bit 0 (POWER_ATTRIBUTE_HIDE) = hidden.
        var subPtr = Marshal.AllocHGlobal(16);
        var setPtr = setGuid.HasValue ? Marshal.AllocHGlobal(16) : IntPtr.Zero;
        try
        {
            Marshal.StructureToPtr(subGuid, subPtr, false);
            if (setGuid.HasValue) Marshal.StructureToPtr(setGuid.Value, setPtr, false);
            uint attr = PowerReadSettingAttributes(subPtr, setPtr);
            return (attr & 1) == 1;
        }
        catch
        {
            var raw = key.GetValue("Attributes");
            if (raw is int i) return (i & 1) == 1;
            if (raw is uint u) return (u & 1) == 1;
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(subPtr);
            if (setPtr != IntPtr.Zero) Marshal.FreeHGlobal(setPtr);
        }
    }

    private static string ReadSchemeString(Guid schemeGuid, bool friendly)
    {
        var ptr = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(schemeGuid, ptr, false);
            return ReadPowerString(ptr, IntPtr.Zero, IntPtr.Zero, friendly);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static string ReadSubgroupString(Guid subGuid, bool friendly)
    {
        var ptr = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(subGuid, ptr, false);
            return ReadPowerString(IntPtr.Zero, ptr, IntPtr.Zero, friendly);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static string ReadSettingString(Guid subGuid, Guid setGuid, bool friendly)
    {
        var subPtr = Marshal.AllocHGlobal(16);
        var setPtr = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(subGuid, subPtr, false);
            Marshal.StructureToPtr(setGuid, setPtr, false);
            return ReadPowerString(IntPtr.Zero, subPtr, setPtr, friendly);
        }
        finally
        {
            Marshal.FreeHGlobal(subPtr);
            Marshal.FreeHGlobal(setPtr);
        }
    }

    private static string ReadPowerString(IntPtr scheme, IntPtr sub, IntPtr setting, bool friendly)
    {
        uint size = 0;
        uint err = friendly
            ? PowerReadFriendlyName(IntPtr.Zero, scheme, sub, setting, null, ref size)
            : PowerReadDescription(IntPtr.Zero, scheme, sub, setting, null, ref size);

        if ((err != ErrorSuccess && err != ErrorMoreData) || size == 0) return "";

        var buffer = new byte[size];
        err = friendly
            ? PowerReadFriendlyName(IntPtr.Zero, scheme, sub, setting, buffer, ref size)
            : PowerReadDescription(IntPtr.Zero, scheme, sub, setting, buffer, ref size);

        return err == ErrorSuccess ? DecodeUnicode(buffer, (int)size) : "";
    }

    private static string ReadUnits(Guid subGuid, Guid setGuid)
    {
        uint size = 0;
        uint err = PowerReadValueUnitsSpecifier(IntPtr.Zero, ref subGuid, ref setGuid, null, ref size);
        if ((err != ErrorSuccess && err != ErrorMoreData) || size == 0) return "";

        var buffer = new byte[size];
        err = PowerReadValueUnitsSpecifier(IntPtr.Zero, ref subGuid, ref setGuid, buffer, ref size);
        return err == ErrorSuccess ? DecodeUnicode(buffer, (int)size) : "";
    }

    private static string ReadPossibleName(Guid subGuid, Guid setGuid, uint index)
    {
        uint size = 0;
        uint err = PowerReadPossibleFriendlyName(IntPtr.Zero, ref subGuid, ref setGuid, index, null, ref size);
        if ((err != ErrorSuccess && err != ErrorMoreData) || size == 0) return "";

        var buffer = new byte[size];
        err = PowerReadPossibleFriendlyName(IntPtr.Zero, ref subGuid, ref setGuid, index, buffer, ref size);
        return err == ErrorSuccess ? DecodeUnicode(buffer, (int)size) : "";
    }

    private static string DecodeUnicode(byte[] buffer, int length)
    {
        int len = Math.Min(length, buffer.Length);
        if (len < 2) return "";
        var text = Encoding.Unicode.GetString(buffer, 0, len);
        var nul = text.IndexOf('\0');
        if (nul >= 0) text = text[..nul];
        return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static bool IsPlaceholder(string name, string id)
    {
        if (name.Length == 0) return true;
        if (id.Length > 0 && name.Equals(id, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("SubGroupName", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("SubGroupDescription", StringComparison.OrdinalIgnoreCase)) return true;
        return Guid.TryParse(name, out _);
    }

    private static string FormatWin32(uint code) => new Win32Exception((int)code).Message;
}
