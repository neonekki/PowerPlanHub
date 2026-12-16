using System.Text;
using Microsoft.Win32;

namespace PowerPlanHub.Services;

/// <summary>
/// Works on a .pow file as a private mounted registry hive (RegLoadAppKey), using backup/restore
/// semantics so keys whose ACLs deny access (even to administrators) can still be read and rewritten.
///
/// Two things break modern Windows imports of plans made on another machine:
///   1. Setting GUIDs that do not exist on this PC (powercfg refuses the whole import),
///   2. AC/DC indices stored as REG_BINARY / REG_QWORD / REG_SZ instead of REG_DWORD.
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

        var status = 0;
        var root = IntPtr.Zero;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            status = Native.RegLoadAppKey(hivePath, out root, Native.MaximumAllowed, Native.RegProcessAppKey, 0);
            if (status == 0) break;

            status = Native.RegLoadAppKey(hivePath, out root, Native.KeyRead, Native.RegProcessAppKey, 0);
            if (status == 0) break;

            if (status != 32) break;
            Thread.Sleep(150);
        }

        if (status != 0)
        {
            result.Error = status switch
            {
                5 => "access to the file was denied (error 5)",
                32 => "the file is open in another program (error 32)",
                _ => "the file could not be mounted as a registry hive (error " + status + ")"
            };
            return result;
        }

        try
        {
            Walk(root, "", 0, result);
            result.Ok = true;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
        }
        finally
        {
            Native.RegCloseKey(root);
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
                        DeleteTree(key);
                        if (Native.NtDeleteKey(key) == 0)
                            result.Removed.Add(string.IsNullOrEmpty(parentName) ? name : parentName + "\\" + name);
                        continue;
                    }

                    Fix(key, "ACSettingIndex", ac, acType, result);
                    Fix(key, "DCSettingIndex", dc, dcType, result);
                }

                Walk(key, name, depth + 1, result);

                if (SubKeyNames(key).Count == 0 && !HasValues(key))
                    Native.NtDeleteKey(key);
            }
            finally
            {
                Native.RegCloseKey(key);
            }
        }
    }

    private static void DeleteTree(IntPtr parent)
    {
        foreach (var child in SubKeyNames(parent))
        {
            if (Native.RegOpenKeyEx(parent, child, Native.BackupRestore, Native.KeyAllAccess, out var key) != 0)
                continue;
            try
            {
                DeleteTree(key);
                Native.NtDeleteKey(key);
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
            ? PowerApi.SettingsRoot + "\\" + name
            : PowerApi.SettingsRoot + "\\" + parent + "\\" + name;

    private static void Fix(IntPtr key, string name, byte[]? data, int type, Result result)
    {
        if (data == null || type == Native.RegDword) return;

        byte[]? dword = null;
        if (type == Native.RegBinary || type == Native.RegQword)
        {
            dword = new byte[4];
            Array.Copy(data, dword, Math.Min(4, data.Length));
        }
        else if (type == Native.RegSz && data.Length >= 2)
        {
            var text = Encoding.Unicode.GetString(data).TrimEnd('\0').Trim();
            if (uint.TryParse(text, out var parsed))
                dword = BitConverter.GetBytes(parsed);
        }

        if (dword != null && Native.RegSetValueEx(key, name, 0, Native.RegDword, dword, 4) == 0)
            result.Converted++;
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
}
