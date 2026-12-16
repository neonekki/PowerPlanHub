using System.IO;
using System.Text;

namespace PowerPlanHub.Services;

public static class ImportService
{
    public sealed class Outcome
    {
        public bool Ok { get; set; } = true;
        public string Error { get; set; } = "";
        public string PlanGuid { get; set; } = "";
        public string PlanName { get; set; } = "";
        public bool Activated { get; set; }
        public List<string> Removed { get; set; } = new();
        public int Converted { get; set; }
        public List<string> Notes { get; } = new();

        public string Report
        {
            get
            {
                if (!Ok) return "Import failed.\r\n\r\n" + Error;

                var sb = new StringBuilder();
                sb.AppendLine("Imported: " + PlanName);
                sb.AppendLine("GUID:     " + PlanGuid);
                sb.AppendLine("Active:   " + (Activated ? "yes" : "no"));
                sb.AppendLine();
                sb.AppendLine("Settings removed (not defined on this PC): " + Removed.Count);
                sb.AppendLine("Values converted to REG_DWORD: " + Converted);

                if (Removed.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Removed settings:");
                    foreach (var entry in Removed.Take(40)) sb.AppendLine("  " + entry);
                    if (Removed.Count > 40) sb.AppendLine("  … " + (Removed.Count - 40) + " more");
                }

                if (Notes.Count > 0)
                {
                    sb.AppendLine();
                    foreach (var note in Notes) sb.AppendLine("Note: " + note);
                }

                return sb.ToString().TrimEnd();
            }
        }
    }

    public static Outcome Import(string sourcePath, bool activate)
    {
        var outcome = new Outcome();
        string? temp = null;

        try
        {
            if (!File.Exists(sourcePath))
            {
                outcome.Ok = false;
                outcome.Error = "File not found: " + sourcePath;
                return outcome;
            }

            temp = Path.Combine(Path.GetTempPath(), "pph_" + Guid.NewGuid().ToString("N") + ".pow");
            Copy(sourcePath, temp);

            if (IsHiveFile(temp))
            {
                var repair = PowRepair.Repair(temp);
                if (repair.Ok)
                {
                    outcome.Removed = repair.Removed;
                    outcome.Converted = repair.Converted;
                }
                else
                {
                    outcome.Notes.Add("Repair pass failed (" + repair.Error + "); the original file was imported instead.");
                    Copy(sourcePath, temp);
                }
            }
            else
            {
                outcome.Notes.Add("This file is not a registry hive, so it was imported without a repair pass.");
            }

            var guid = Guid.NewGuid().ToString("D");
            var imported = PowerCfg.Run("/import", temp, guid);
            if (imported.ExitCode != 0)
            {
                outcome.Ok = false;
                outcome.Error = "powercfg /import failed:\r\n" + imported.Output.Trim();
                return outcome;
            }

            outcome.PlanGuid = guid;

            if (activate)
            {
                var activationError = PowerApi.SetActive(guid);
                outcome.Activated = activationError == null;
                if (activationError != null)
                    outcome.Notes.Add("The plan could not be activated automatically (" + activationError + ").");
            }

            outcome.PlanName = PowerApi.ReadPlanName(guid);
            return outcome;
        }
        catch (Exception ex)
        {
            outcome.Ok = false;
            outcome.Error = ex.Message;
            return outcome;
        }
        finally
        {
            if (temp != null)
            {
                try { File.Delete(temp); } catch { /* temp file is disposable */ }
            }
        }
    }

    /// <summary>Repairs a .pow file in-place into a new destination file without importing it.</summary>
    public static PowRepair.Result RepairFile(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath))
            return new PowRepair.Result { Ok = false, Error = "File not found: " + sourcePath };

        var temp = Path.Combine(Path.GetTempPath(), "pph_repair_" + Guid.NewGuid().ToString("N") + ".pow");
        try
        {
            Copy(sourcePath, temp);
            if (!IsHiveFile(temp))
                return new PowRepair.Result { Ok = false, Error = "File is not a valid Windows registry hive (.pow)." };

            var result = PowRepair.Repair(temp);
            if (!result.Ok) return result;

            Copy(temp, destinationPath);
            return result;
        }
        catch (Exception ex)
        {
            return new PowRepair.Result { Ok = false, Error = ex.Message };
        }
        finally
        {
            try { File.Delete(temp); } catch { /* disposable */ }
        }
    }

    private static void Copy(string from, string to)
    {
        File.Copy(from, to, true);
        File.SetAttributes(to, FileAttributes.Normal);
    }

    /// <summary>A registry hive always begins with the "regf" signature.</summary>
    private static bool IsHiveFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var signature = new byte[4];
            if (stream.Read(signature, 0, 4) != 4) return false;
            return signature[0] == 'r' && signature[1] == 'e' && signature[2] == 'g' && signature[3] == 'f';
        }
        catch
        {
            return false;
        }
    }
}
