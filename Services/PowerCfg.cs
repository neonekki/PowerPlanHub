using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PowerPlanHub.Models;

namespace PowerPlanHub.Services;

public static class PowerCfg
{
    private static readonly Regex GuidPattern = new(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    private static readonly Regex HexPattern = new("0x[0-9a-fA-F]+", RegexOptions.Compiled);

    public static (int ExitCode, string Output) Run(params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("powercfg.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);

            using var process = Process.Start(start);
            if (process == null) return (-1, "Could not start powercfg.exe");

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            // powercfg can wedge on a broken scheme; never let the UI task hang forever.
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return (-1, "powercfg did not respond within 15 seconds.");
            }

            var output = stdout.GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(output)) output = stderr.GetAwaiter().GetResult();
            return (process.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    /// <summary>
    /// The GUIDs powercfg itself lists. Overlay schemes and other hidden schemes live in the
    /// registry but are deliberately left out, so this keeps the app in sync with Windows.
    /// </summary>
    public static HashSet<string>? ListSchemeGuids()
    {
        var result = Run("/list");
        if (result.ExitCode != 0) return null;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in GuidPattern.Matches(result.Output)) set.Add(match.Value);
        return set.Count > 0 ? set : null;
    }

    public static string? SetActive(string planGuid)
    {
        var result = Run("/setactive", planGuid);
        return result.ExitCode == 0 ? null : result.Output.Trim();
    }

    public static string? SetValue(string planGuid, string subgroupId, string settingId, bool ac, uint value)
    {
        var result = Run(ac ? "/setacvalueindex" : "/setdcvalueindex", planGuid, subgroupId, settingId,
            value.ToString(CultureInfo.InvariantCulture));
        return result.ExitCode == 0 ? null : result.Output.Trim();
    }

    public static string? Delete(string planGuid)
    {
        var result = Run("/delete", planGuid);
        return result.ExitCode == 0 ? null : result.Output.Trim();
    }

    public static string? Rename(string planGuid, string name, string description)
    {
        var result = Run("/changename", planGuid, name, description);
        if (result.ExitCode == 0) return null;

        // Some builds reject an empty description argument; retry without it.
        var retry = Run("/changename", planGuid, name);
        return retry.ExitCode == 0 ? null : retry.Output.Trim();
    }

    public static string? Export(string planGuid, string path)
    {
        var result = Run("/export", path, planGuid);
        return result.ExitCode == 0 ? null : result.Output.Trim();
    }

    public static (string? Guid, string? Error) Duplicate(string planGuid)
    {
        var result = Run("/duplicatescheme", planGuid);
        if (result.ExitCode != 0) return (null, result.Output.Trim());
        var match = GuidPattern.Match(result.Output);
        return match.Success
            ? (match.Value, null)
            : (null, "powercfg did not report the new plan's GUID.");
    }

    public static IReadOnlyList<PowerTemplate> GetTemplates() => new[]
    {
        new PowerTemplate
        {
            Guid = "e9a42b02-d5df-448d-aa00-03f14749eb61",
            Name = "Ultimate Performance",
            Subtitle = "Eliminates micro-latencies for workstations and high-end desktops.",
            Badge = "UNLOCKS HIDDEN"
        },
        new PowerTemplate
        {
            Guid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            Name = "High Performance",
            Subtitle = "Prioritizes responsiveness and clock speed over power savings.",
            Badge = "PERFORMANCE"
        },
        new PowerTemplate
        {
            Guid = "381b4222-f694-41f0-9685-ff5bb260df2e",
            Name = "Balanced",
            Subtitle = "Windows default — scales performance dynamically with workload.",
            Badge = "DEFAULT"
        },
        new PowerTemplate
        {
            Guid = "a1841308-3541-4fab-bc81-f71556f20b4a",
            Name = "Power Saver",
            Subtitle = "Maximizes battery life by throttling clocks and dimming display.",
            Badge = "EFFICIENCY"
        },
    };

    public static string? RestoreDefaultSchemes()
    {
        var result = Run("/restoredefaultschemes");
        return result.ExitCode == 0 ? null : result.Output.Trim();
    }

    public static (bool Ok, string Output) RunReport(string switchName, string outputPath)
    {
        var result = Run(switchName, "/output", outputPath);
        return (result.ExitCode == 0, result.Output.Trim());
    }

    public sealed class HarvestSetting
    {
        public string Name { get; set; } = "";
        public bool HasAc { get; set; }
        public bool HasDc { get; set; }
        public uint Ac { get; set; }
        public uint Dc { get; set; }
        public List<SettingOption> Options { get; } = new();
    }

    public sealed class PlanHarvest
    {
        public Dictionary<string, string> SubgroupNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, HarvestSetting> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly object HarvestGate = new();
    private static readonly Dictionary<string, PlanHarvest> HarvestCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Hidden settings have no friendly name or stored value in the registry - both only exist
    /// inside powercfg's resources. One /qh call fills those gaps and supplies option labels.
    /// The result is cached per plan because /qh is by far the most expensive read.
    /// </summary>
    public static PlanHarvest Harvest(string planGuid)
    {
        lock (HarvestGate)
        {
            if (HarvestCache.TryGetValue(planGuid, out var cached)) return cached;
        }

        var harvest = HarvestCore(planGuid);

        lock (HarvestGate) HarvestCache[planGuid] = harvest;
        return harvest;
    }

    /// <summary>Drops cached harvest data after a plan is written to or the plan list changes.</summary>
    public static void InvalidateHarvest(string? planGuid = null)
    {
        lock (HarvestGate)
        {
            if (string.IsNullOrEmpty(planGuid)) HarvestCache.Clear();
            else HarvestCache.Remove(planGuid);
        }
    }

    private static PlanHarvest HarvestCore(string planGuid)
    {
        var harvest = new PlanHarvest();

        var result = Run("/qh", planGuid);
        if (result.ExitCode != 0) result = Run("/query", planGuid);
        if (result.ExitCode != 0) return harvest;

        HarvestSetting? current = null;
        var hexValues = new List<uint>(6);
        uint? pendingIndex = null;

        void Flush()
        {
            if (current == null) return;
            if (hexValues.Count >= 2)
            {
                current.Ac = hexValues[hexValues.Count - 2];
                current.Dc = hexValues[hexValues.Count - 1];
                current.HasAc = true;
                current.HasDc = true;
            }
            hexValues.Clear();
            current = null;
            pendingIndex = null;
        }

        foreach (var raw in result.Output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0) continue;

            if (line.IndexOf("Subgroup GUID", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Flush();
                var guid = GuidPattern.Match(line);
                if (!guid.Success) continue;

                var id = guid.Value.ToLowerInvariant();
                var name = ExtractName(line);
                if (name.Length > 0) harvest.SubgroupNames[id] = name;
                continue;
            }

            if (line.IndexOf("Power Setting GUID", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Flush();
                var guid = GuidPattern.Match(line);
                if (!guid.Success) continue;

                var id = guid.Value.ToLowerInvariant();
                if (!harvest.Settings.TryGetValue(id, out var setting))
                {
                    setting = new HarvestSetting();
                    harvest.Settings[id] = setting;
                }

                var name = ExtractName(line);
                if (name.Length > 0) setting.Name = name;
                current = setting;
                continue;
            }

            if (current == null) continue;

            foreach (Match hex in HexPattern.Matches(line))
            {
                if (uint.TryParse(hex.Value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                        out var value))
                    hexValues.Add(value);
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("Possible Setting Index", StringComparison.OrdinalIgnoreCase))
            {
                pendingIndex = ParseIndex(trimmed[(trimmed.IndexOf(':') + 1)..].Trim());
            }
            else if (pendingIndex.HasValue &&
                     trimmed.StartsWith("Possible Setting Friendly Name", StringComparison.OrdinalIgnoreCase))
            {
                var optionName = trimmed[(trimmed.IndexOf(':') + 1)..].Trim();
                if (optionName.Length > 0 && current.Options.All(o => o.Value != pendingIndex.Value))
                    current.Options.Add(new SettingOption { Value = pendingIndex.Value, Name = optionName });
                pendingIndex = null;
            }
        }

        Flush();

        foreach (var setting in harvest.Settings.Values)
            setting.Options.Sort((a, b) => a.Value.CompareTo(b.Value));

        return harvest;
    }

    private static string ExtractName(string line)
    {
        var open = line.LastIndexOf('(');
        var close = line.LastIndexOf(')');
        return open >= 0 && close > open ? line[(open + 1)..close].Trim() : "";
    }

    private static uint? ParseIndex(string text)
    {
        if (text.Length == 0) return null;
        try
        {
            return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? uint.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : uint.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }
    }
}
