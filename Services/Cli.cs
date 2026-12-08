using System.Globalization;
using System.IO;
using System.Text;
using PowerPlanHub.Models;

namespace PowerPlanHub.Services;

public static class Cli
{
    public static int Run(string[] args)
    {
        if (Native.AttachConsole(-1))
        {
            var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            Console.SetOut(writer);
            Console.SetError(writer);
        }

        try
        {
            return Dispatch(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }

    private static int Dispatch(string[] args)
    {
        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        switch (command)
        {
            case "--help":
            case "-h":
            case "-?":
            case "/?":
                PrintHelp();
                return 0;

            case "--list":
            case "-l":
                return ListPlans();

            case "--settings":
                return DumpSettings(rest);

            case "--import":
                return Import(rest);

            case "--repair":
                return Repair(rest);

            case "--activate":
                return Activate(rest);

            case "--export":
                return Export(rest);

            case "--delete":
                return Delete(rest);

            default:
                Console.WriteLine("Unknown argument: " + args[0]);
                Console.WriteLine();
                PrintHelp();
                return 2;
        }
    }

    private static int ListPlans()
    {
        var plans = PowerRegistry.ReadPlans();
        if (plans.Count == 0)
        {
            Console.WriteLine("No power plans found.");
            return 1;
        }

        foreach (var plan in plans)
        {
            Console.Write(plan.IsActive ? "* " : "  ");
            Console.Write(plan.Guid + "  ");
            Console.WriteLine(plan.Name);
        }
        return 0;
    }

    private static int DumpSettings(string[] args)
    {
        if (args.Length < 1) return Usage("--settings <plan-guid-or-name>");

        var plan = Resolve(args[0], out var error);
        if (plan == null)
        {
            Console.WriteLine(error);
            return 1;
        }

        Console.WriteLine(plan.Name + "  (" + plan.Guid + ")" + (plan.IsActive ? "  [active]" : ""));

        var groups = PlanLoader.Load(plan.Guid);
        var total = 0;
        foreach (var group in groups)
        {
            Console.WriteLine();
            Console.WriteLine("[" + group.Name + "]");
            foreach (var setting in group.Settings)
            {
                total++;
                var value = setting.Options.Count > 0
                    ? DescribeOption(setting, setting.Ac) + " | " + DescribeOption(setting, setting.Dc)
                    : setting.Ac + " | " + setting.Dc;

                Console.WriteLine("  " + setting.Name + (setting.IsHidden ? "  (hidden)" : ""));
                Console.WriteLine("    AC | DC = " + value + (setting.Units.Length > 0 ? "  [" + setting.Units + "]" : ""));
            }
        }

        Console.WriteLine();
        Console.WriteLine(total + " settings in " + groups.Count + " subgroups.");
        return 0;
    }

    private static string DescribeOption(PlanSetting setting, uint value)
    {
        var option = setting.Options.FirstOrDefault(o => o.Value == value);
        return option != null ? option.Name + " (" + value + ")" : value.ToString(CultureInfo.InvariantCulture);
    }

    private static int Import(string[] args)
    {
        if (args.Length < 1) return Usage("--import <file.pow> [--no-activate]");

        var path = Path.GetFullPath(args[0]);
        var activate = !args.Any(a => a.Equals("--no-activate", StringComparison.OrdinalIgnoreCase));

        var outcome = ImportService.Import(path, activate);
        Console.WriteLine(outcome.Report);
        return outcome.Ok ? 0 : 1;
    }

    private static int Repair(string[] args)
    {
        if (args.Length < 2) return Usage("--repair <in.pow> <out.pow>");

        var source = Path.GetFullPath(args[0]);
        var destination = Path.GetFullPath(args[1]);
        if (!File.Exists(source))
        {
            Console.WriteLine("File not found: " + source);
            return 1;
        }

        var temp = Path.Combine(Path.GetTempPath(), "pph_repair_" + Guid.NewGuid().ToString("N") + ".pow");
        try
        {
            File.Copy(source, temp, true);
            File.SetAttributes(temp, FileAttributes.Normal);

            var result = PowRepair.Repair(temp);
            if (!result.Ok)
            {
                Console.WriteLine("Repair failed: " + result.Error);
                return 1;
            }

            File.Copy(temp, destination, true);
            File.SetAttributes(destination, FileAttributes.Normal);

            Console.WriteLine("Repaired copy written to " + destination);
            Console.WriteLine("Settings removed (not defined on this PC): " + result.Removed.Count);
            Console.WriteLine("Values converted to REG_DWORD: " + result.Converted);
            foreach (var entry in result.Removed.Take(40)) Console.WriteLine("  " + entry);
            return 0;
        }
        finally
        {
            try { File.Delete(temp); } catch { /* disposable */ }
        }
    }

    private static int Activate(string[] args)
    {
        if (args.Length < 1) return Usage("--activate <plan-guid-or-name>");

        var plan = Resolve(args[0], out var error);
        if (plan == null)
        {
            Console.WriteLine(error);
            return 1;
        }

        var failure = PowerCfg.SetActive(plan.Guid);
        if (failure != null)
        {
            Console.WriteLine("Could not activate: " + failure);
            return 1;
        }

        Console.WriteLine("Activated: " + plan.Name);
        return 0;
    }

    private static int Export(string[] args)
    {
        if (args.Length < 2) return Usage("--export <plan-guid-or-name> <file.pow>");

        var plan = Resolve(args[0], out var error);
        if (plan == null)
        {
            Console.WriteLine(error);
            return 1;
        }

        var path = Path.GetFullPath(args[1]);
        var failure = PowerCfg.Export(plan.Guid, path);
        if (failure != null)
        {
            Console.WriteLine("Export failed: " + failure);
            return 1;
        }

        Console.WriteLine("Exported " + plan.Name + " to " + path);
        return 0;
    }

    private static int Delete(string[] args)
    {
        if (args.Length < 1) return Usage("--delete <plan-guid-or-name>");

        var plan = Resolve(args[0], out var error);
        if (plan == null)
        {
            Console.WriteLine(error);
            return 1;
        }

        if (plan.IsActive)
        {
            Console.WriteLine("That plan is active; activate another plan first.");
            return 1;
        }

        var failure = PowerCfg.Delete(plan.Guid);
        if (failure != null)
        {
            Console.WriteLine("Delete failed: " + failure);
            return 1;
        }

        Console.WriteLine("Deleted: " + plan.Name);
        return 0;
    }

    private static PowerPlan? Resolve(string query, out string error)
    {
        error = "";
        var plans = PowerRegistry.ReadPlans();

        var exact = plans.FirstOrDefault(p => p.Guid.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        var byName = plans.FirstOrDefault(p => p.Name.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (byName != null) return byName;

        var partial = plans.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (partial.Count == 1) return partial[0];
        if (partial.Count > 1)
        {
            error = "Ambiguous name '" + query + "': " + string.Join(", ", partial.Select(p => p.Name));
            return null;
        }

        error = "No power plan matches '" + query + "'.  Try --list.";
        return null;
    }

    private static int Usage(string usage)
    {
        Console.WriteLine("Usage: PowerPlanHub.exe " + usage);
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Power Plan Hub " + (typeof(Cli).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"));
        Console.WriteLine();
        Console.WriteLine("  PowerPlanHub.exe                            Open the app");
        Console.WriteLine("  PowerPlanHub.exe <file.pow>                 Open the app and import that plan");
        Console.WriteLine("  PowerPlanHub.exe --list                     List power plans");
        Console.WriteLine("  PowerPlanHub.exe --settings <plan>          Print every setting of a plan");
        Console.WriteLine("  PowerPlanHub.exe --import <file.pow> [--no-activate]");
        Console.WriteLine("  PowerPlanHub.exe --repair <in.pow> <out.pow>");
        Console.WriteLine("  PowerPlanHub.exe --activate <plan>");
        Console.WriteLine("  PowerPlanHub.exe --export <plan> <file.pow>");
        Console.WriteLine("  PowerPlanHub.exe --delete <plan>");
        Console.WriteLine();
        Console.WriteLine("<plan> is a GUID, an exact name, or part of a name.");
    }
}
