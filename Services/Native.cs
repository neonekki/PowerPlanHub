using System.Runtime.InteropServices;
using System.Text;

namespace PowerPlanHub.Services;

internal static class Native
{
    internal static readonly IntPtr HKLM = unchecked((int)0x80000002);

    internal const int KeyRead = 0x20019;
    internal const int KeyAllAccess = 0xF003F;
    internal const int BackupRestore = 4;

    internal const int RegSz = 1;
    internal const int RegBinary = 3;
    internal const int RegDword = 4;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TokenPrivileges
    {
        public int Count;
        public long Luid;
        public int Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state,
        int length, IntPtr previous, IntPtr returned);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int RegOpenKeyEx(IntPtr key, string subKey, int options, int access, out IntPtr result);

    [DllImport("advapi32.dll", SetLastError = true)]
    internal static extern int RegCloseKey(IntPtr key);

    [DllImport("ntdll.dll")]
    internal static extern int NtDeleteKey(IntPtr key);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int RegLoadKey(IntPtr key, string subKey, string file);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int RegUnloadKey(IntPtr key, string subKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegEnumKeyExW")]
    internal static extern int RegEnumKeyEx(IntPtr key, int index, StringBuilder name, ref int nameLength,
        IntPtr reserved, IntPtr className, IntPtr classNameLength, IntPtr lastWrite);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegEnumValueW")]
    internal static extern int RegEnumValueProbe(IntPtr key, int index, StringBuilder name, ref int nameLength,
        IntPtr reserved, IntPtr type, IntPtr data, IntPtr dataLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegQueryValueExW")]
    internal static extern int RegQueryValueEx(IntPtr key, string name, IntPtr reserved, out int type,
        byte[]? data, ref int dataLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegSetValueExW")]
    internal static extern int RegSetValueEx(IntPtr key, string name, int reserved, int type,
        byte[] data, int dataLength);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHLoadIndirectString(string source, StringBuilder outBuffer, int outBufferSize,
        IntPtr reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool AttachConsole(int processId);

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte ACLineStatus;        // 0 = Offline, 1 = Online, 255 = Unknown
        public byte BatteryFlag;         // 128 = No system battery, 255 = Unknown
        public byte BatteryLifePercent;  // 0-100, 255 = Unknown
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    internal static void EnableDarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int dark = 1;
        // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Win11 / Win10 20H1+), 19 = older Win10
        if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
    }

    /// <summary>Enables a process privilege such as SeBackupPrivilege / SeRestorePrivilege.</summary>
    internal static bool EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out var token)) return false;
        try
        {
            if (!LookupPrivilegeValue(null, name, out long luid)) return false;
            var state = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 0x2 };
            return AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }
}
