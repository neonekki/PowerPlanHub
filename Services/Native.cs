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
    internal const int RegQword = 11;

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

    /// <summary>
    /// Loads a hive file without mounting it under HKLM. The hive is private to this process and
    /// is written back and unloaded by RegCloseKey, so nothing is left behind if the app exits.
    /// RegUnloadKey is not used: it is missing from advapi32.dll on recent Windows builds.
    /// </summary>
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegLoadAppKeyW", SetLastError = true)]
    internal static extern int RegLoadAppKey(string file, out IntPtr result, int access, int flags, int reserved);

    internal const int RegProcessAppKey = 1;
    internal const int MaximumAllowed = 0x02000000;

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

    [StructLayout(LayoutKind.Sequential)]
    internal struct Margins
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    internal static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    internal static void EnableDarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int dark = 1;
        // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Win11 / Win10 20H1+), 19 = older Win10
        if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
    }

    /// <summary>Dark title bar plus the rounded window corners Windows 11 uses.</summary>
    internal static void ApplyWindowChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        EnableDarkTitleBar(hwnd);

        // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2 (Windows 11+; ignored elsewhere).
        int round = 2;
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
    }

    /// <summary>
    /// Keeps a borderless (WindowChrome) window inside the monitor work area when maximized,
    /// so it does not slide underneath the taskbar.
    /// </summary>
    internal static void ClampMaximizedToWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        if (hwnd == IntPtr.Zero || lParam == IntPtr.Zero) return;

        var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.MaxPosition = new NativePoint { X = info.Work.Left, Y = info.Work.Top };
        mmi.MaxSize = new NativePoint
        {
            X = info.Work.Right - info.Work.Left,
            Y = info.Work.Bottom - info.Work.Top
        };
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    /// <summary>
    /// Paints the Windows 11 system backdrop (Mica by default) behind a transparent client area.
    /// Returns false on Windows 10 or when the compositor declines; callers keep an opaque fallback.
    /// </summary>
    internal static bool EnableBackdrop(IntPtr hwnd, int type = 2)
    {
        if (hwnd == IntPtr.Zero) return false;

        // Extend the DWM frame over the whole client area so the backdrop is not clipped.
        var margins = new Margins { Left = -1, Top = -1, Right = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);

        // DWMWA_SYSTEMBACKDROP_TYPE = 38: 2 = Mica, 3 = Acrylic, 4 = Mica Alt.
        int backdrop = type;
        return DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)) == 0;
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
