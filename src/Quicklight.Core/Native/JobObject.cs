using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Quicklight.Core.Native;

/// <summary>
/// A Windows job object that kills its processes when it closes (KILL_ON_JOB_CLOSE): on <see cref="Dispose"/>, or when
/// Quicklight ends however it ends, since the handle closes with the process. Children a process starts join its job.
/// </summary>
public sealed class JobObject : IDisposable
{
    IntPtr _handle;

    /// <summary>Lives as long as Quicklight: what is added dies with it (a crash or an update restart would otherwise leave a 6 GB llama-server behind).</summary>
    public static JobObject App { get; } = new();

    public JobObject()
    {
        _handle = CreateJobObject(IntPtr.Zero, null);
        var info = new ExtendedLimitInformation { LimitFlags = 0x2000 }; // KILL_ON_JOB_CLOSE
        if (_handle == IntPtr.Zero || !SetInformationJobObject(_handle, 9, ref info, Marshal.SizeOf<ExtendedLimitInformation>())) Log.Error("job object failed");
    }

    public void Add(Process p)
    {
        if (_handle != IntPtr.Zero) AssignProcessToJobObject(_handle, p.Handle);
    }

    /// <summary>Kills every process still in the job.</summary>
    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (h != IntPtr.Zero) CloseHandle(h);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimitInformation info, int size);

    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
