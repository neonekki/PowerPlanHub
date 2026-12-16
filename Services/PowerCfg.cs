using System.Diagnostics;
using System.Globalization;
using System.Text;
using PowerPlanHub.Models;

namespace PowerPlanHub.Services;

/// <summary>
/// Thin wrapper around powercfg.exe for operations not exposed cleanly by powrprof.dll:
/// .pow import/export, restoring factory defaults, and diagnostic reports.
/// </summary>
public static class PowerCfg
{
    private static readonly Encoding OemEncoding;

    static PowerCfg()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            OemEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            OemEncoding = Encoding.Default;
        }
    }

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
                StandardOutputEncoding = OemEncoding,
                StandardErrorEncoding = OemEncoding,
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);

            using var process = Process.Start(start);
            if (process == null) return (-1, "Could not start powercfg.exe");

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(20000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return (-1, "powercfg did not respond within 20 seconds.");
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

    public static string? Export(string planGuid, string path)
    {
        var result = Run("/export", path, planGuid);
        return result.ExitCode == 0 ? null : result.Output.Trim();
    }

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

    public static IReadOnlyList<PowerTemplate> GetTemplates() => new[]
    {
        new PowerTemplate
        {
            Guid = PowerApi.UltimatePerformanceGuid.ToString("D"),
            Name = "Ultimate Performance",
            Subtitle = "Eliminates micro-latencies for workstations and high-end desktops.",
            Badge = "UNLOCKS HIDDEN"
        },
        new PowerTemplate
        {
            Guid = PowerApi.HighPerformanceGuid.ToString("D"),
            Name = "High Performance",
            Subtitle = "Prioritizes responsiveness and clock speed over power savings.",
            Badge = "PERFORMANCE"
        },
        new PowerTemplate
        {
            Guid = PowerApi.BalancedGuid.ToString("D"),
            Name = "Balanced",
            Subtitle = "Windows default — scales performance dynamically with workload.",
            Badge = "DEFAULT"
        },
        new PowerTemplate
        {
            Guid = PowerApi.PowerSaverGuid.ToString("D"),
            Name = "Power Saver",
            Subtitle = "Maximizes battery life by throttling clocks and dimming display.",
            Badge = "EFFICIENCY"
        },
    };
}
