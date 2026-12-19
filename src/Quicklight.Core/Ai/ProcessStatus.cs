using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Quicklight.Core.Ai;

/// <summary>What is using the PC right now, for "컴퓨터가 왜 느려?". Program names only: no window titles, paths or command lines.</summary>
internal static class ProcessStatus
{
    const int Top = 8;

    public static async Task<string> ReadAsync(CancellationToken ct)
    {
        var before = CpuTimes();
        var clock = Stopwatch.StartNew();
        await Task.Delay(1000, ct);
        var after = CpuTimes();
        double span = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

        var cpu = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, now) in after)
            if (before.TryGetValue(id, out var then) && then.Name == now.Name)
                cpu[now.Name] = cpu.GetValueOrDefault(now.Name) + (now.Time - then.Time).TotalMilliseconds / span * 100;

        var memory = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
            using (p) memory[p.ProcessName] = memory.GetValueOrDefault(p.ProcessName) + p.WorkingSet64;

        var sb = new StringBuilder();
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref status))
            sb.AppendLine($"메모리: {GB(status.TotalPhys - status.AvailPhys)} / {GB(status.TotalPhys)} GB 사용 ({status.MemoryLoad}%)");
        sb.AppendLine($"CPU: 전체 약 {Math.Min(100, cpu.Values.Sum()):0}% (관리자 권한 프로그램은 빠짐)");
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        sb.AppendLine($"켜 둔 시간: {(int)up.TotalDays}일 {up.Hours}시간");
        sb.AppendLine("메모리를 많이 쓰는 프로그램:");
        foreach (var (name, bytes) in memory.OrderByDescending(x => x.Value).Take(Top)) sb.AppendLine($"- {name}: {bytes / (1024.0 * 1024):N0} MB");
        sb.AppendLine("CPU를 많이 쓰는 프로그램:");
        foreach (var (name, percent) in cpu.Where(x => x.Value >= 1).OrderByDescending(x => x.Value).Take(Top)) sb.AppendLine($"- {name}: {percent:0}%");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Physical memory free right now; "plenty" if Windows won't say, so a failed reading blocks nothing.</summary>
    public static long FreeMemoryBytes()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.AvailPhys : long.MaxValue;
    }

    static string GB(ulong bytes) => (bytes / (double)(1UL << 30)).ToString("0.0");

    static Dictionary<int, (string Name, TimeSpan Time)> CpuTimes()
    {
        var times = new Dictionary<int, (string, TimeSpan)>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (p.Id == 0) continue; // idle
                try { times[p.Id] = (p.ProcessName, p.TotalProcessorTime); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { } // elevated, or gone
            }
        return times;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
