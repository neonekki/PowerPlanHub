using System.Text;
using Microsoft.Win32;

namespace PowerPlanHub.Services;

/// <summary>
/// Works on a .pow file as a mounted registry hive, using backup/restore semantics so keys
/// whose ACLs deny access (even to administrators) can still be read and rewritten.
///
/// Two things break modern Windows imports of plans made on another machine:
///   1. settings GUIDs that do not exist on this PC (powercfg refuses the whole import),
///   2. AC/DC indices stored as REG_BINARY instead of REG_DWORD.
/// Both are fixed here before powercfg ever sees the file.
/// </summary>
public static class PowRepair
{
    public sealed class Result
    {
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public List<string> Removed { get; } = new();
        public int Converted { get; set; }
    }

    public static Result Repair(string hivePath)
    {
        var result = new Result();
        Native.EnablePrivilege("SeBackupPrivilege");
        Native.EnablePrivilege("SeRestorePrivilege");

        var hiveName = "PPH_REPAIR_" + Guid.NewGuid().ToString("N")[..10];
        var status = Native.RegLoadKey(Native.HKLM, hiveName, hivePath);
        if (status != 0)
        {
            result.Error = "the file could not be mounted as a registry hive (error " + status + ")";
            return result;
        }

        var root = IntPtr.Zero;
        try
        {
            status = Native.RegOpenKeyEx(Native.HKLM, hiveName, Native.BackupRestore, Native.KeyAllAccess, out root);
            if (status != 0)
                status = Native.RegOpenKeyEx(Native.HKLM, hiveName, 0, Native.KeyRead, out root);

            if (status != 0)
            {
                result.Error = "the mounted hive could not be opened (error " + status + ")";
                return result;
            }

            Walk(root, hiveName, 0, result);
            result.Ok = true;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
        }
        finally
        {
            if (root != IntPtr.Zero) Native.RegCloseKey(root);
            Unload(hiveName);
        }

        return result;
    }

    private static void Walk(IntPtr parent, string parentName, int depth, Result result)
    {
        if (depth > 8) return;

        foreach (var name in SubKeyNames(parent))
        {
            var status = Native.RegOpenKeyEx(parent, name, Native.BackupRestore, Native.KeyAllAccess, out var key);
            if (status != 0) status = Native.RegOpenKeyEx(parent, name, 0, Native.KeyRead, out key);
            if (status != 0) continue;

            try
            {
                var ac = QueryValue(key, "ACSettingIndex", out var acType);
                var dc = QueryValue(key, "DCSettingIndex", out var dcType);

                if (ac != null || dc != null)
                {
                    if (!DefinedOnThisPc(parentName, name))
                    {
                        Native.NtDeleteKey(key);
                        result.Removed.Add(parentName + "\\" + name);
                        continue;
                    }

                    Fix(key, "ACSettingIndex", ac, acType, result);
                    Fix(key, "DCSettingIndex", dc, dcType, result);
                }

                Walk(key, name, depth + 1, result);

                if (SubKeyNames(key).Count == 0 && !HasValues(key)) Native.NtDeleteKey(key);
            }
            finally
            {
                Native.RegCloseKey(key);
            }
        }
    }

    private static bool DefinedOnThisPc(string parent, string name)
    {
        using (var direct = Registry.LocalMachine.OpenSubKey(SettingsPath(parent, name)))
            if (direct != null) return true;

        using (var nested = Registry.LocalMachine.OpenSubKey(SettingsPath(null, name)))
            return nested != null;
    }

    private static string SettingsPath(string? parent, string name)
        => string.IsNullOrEmpty(parent)
            ? PowerRegistry.SettingsRoot + "\\" + name
            : PowerRegistry.SettingsRoot + "\\" + parent + "\\" + name;

    private static void Fix(IntPtr key, string name, byte[]? data, int type, Result result)
    {
        if (data == null || type != Native.RegBinary) return;

        var dword = new byte[4];
        Array.Copy(data, dword, Math.Min(4, data.Length));
        if (Native.RegSetValueEx(key, name, 0, Native.RegDword, dword, 4) == 0) result.Converted++;
    }

    private static List<string> SubKeyNames(IntPtr key)
    {
        var names = new List<string>();
        for (var index = 0; ; index++)
        {
            var buffer = new StringBuilder(256);
            var length = buffer.Capacity;
            if (Native.RegEnumKeyEx(key, index, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero) != 0) break;
            names.Add(buffer.ToString());
        }
        return names;
    }

    private static bool HasValues(IntPtr key)
    {
        var buffer = new StringBuilder(16384);
        var length = buffer.Capacity;
        return Native.RegEnumValueProbe(key, 0, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            IntPtr.Zero) == 0;
    }

    private static byte[]? QueryValue(IntPtr key, string name, out int type)
    {
        type = 0;
        var length = 0;
        if (Native.RegQueryValueEx(key, name, IntPtr.Zero, out type, null, ref length) != 0) return null;
        if (length <= 0) return Array.Empty<byte>();

        var data = new byte[length];
        return Native.RegQueryValueEx(key, name, IntPtr.Zero, out type, data, ref length) == 0 ? data : null;
    }

    private static bool Unload(string hiveName)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (Native.RegUnloadKey(Native.HKLM, hiveName) == 0) return true;
            Thread.Sleep(250);
        }
        return false;
    }
}
