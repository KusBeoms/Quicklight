using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Quicklight.Core.Shell;

/// <summary>Screen brightness: external monitors over DDC/CI, else a laptop's own panel.</summary>
internal static class Brightness
{
    /// <param name="value">"40" sets a percentage, "+10"/"-10" changes it.</param>
    public static void Apply(string value)
    {
        int n = int.Parse(value);
        bool relative = value[0] is '+' or '-';
        int Target(int current) => Math.Clamp(relative ? current + n : n, 0, 100);
        if (!External(Target) && !Panel(Target))
            throw new InvalidOperationException("이 화면은 밝기 조절을 지원하지 않습니다 (모니터의 DDC/CI 설정을 확인하세요).");
    }

    static bool External(Func<int, int> target)
    {
        var monitors = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) => { monitors.Add(m); return true; }, IntPtr.Zero);
        bool changed = false;
        foreach (var m in monitors)
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(m, out uint count) || count == 0) continue;
            var physical = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(m, count, physical)) continue;
            foreach (var p in physical)
                if (GetMonitorBrightness(p.Handle, out uint min, out uint current, out uint max) && max > min)
                {
                    int percent = (int)Math.Round((current - min) * 100.0 / (max - min));
                    changed |= SetMonitorBrightness(p.Handle, min + (uint)Math.Round(target(percent) * (max - min) / 100.0));
                }
            DestroyPhysicalMonitors(count, physical);
        }
        return changed;
    }

    // ponytail: the \\.\LCD ioctls instead of WMI (which needs a package); a panel that ignores them reports unsupported.
    static bool Panel(Func<int, int> target)
    {
        using var lcd = CreateFile(@"\\.\LCD", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (lcd.IsInvalid) return false;
        var state = new byte[3]; // policy, AC percent, DC percent
        if (!DeviceIoControl(lcd, 0x230498, null, 0, state, 3, out _, IntPtr.Zero)) return false;
        byte level = (byte)target(state[1]);
        return DeviceIoControl(lcd, 0x23049C, [3 /* both */, level, level], 3, null, 0, out _, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] physical);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] physical);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int inputSize, byte[]? output, int outputSize, out int returned, IntPtr overlapped);
}
