using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Quicklight.Core.Native;

/// <summary>
/// Directory junctions (mount-point reparse points), made the way <c>mklink /J</c> makes them but without a shell: no command
/// line is built from a path, and no administrator right is needed. Removing one removes the link, never what it points at.
/// </summary>
public static class Junction
{
    const uint GenericWrite = 0x40000000, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    const uint FsctlSetReparsePoint = 0x000900A4, MountPointTag = 0xA0000003;

    /// <summary>Makes <paramref name="link"/> (must not exist) a junction to the existing folder <paramref name="target"/> (a full local path).</summary>
    public static void Create(string link, string target)
    {
        if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("junction 대상은 로컬 절대 경로여야 합니다: " + target);
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        Directory.CreateDirectory(link);
        try
        {
            using var h = CreateFileW(link, GenericWrite, 0, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var buffer = MountPointBuffer(@"\??\" + target, target);
            if (!DeviceIoControl(h, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            try { Directory.Delete(link); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>REPARSE_DATA_BUFFER for a mount point: tag, length, reserved, then the substitute and print names (each NUL-ended).</summary>
    static byte[] MountPointBuffer(string substitute, string print)
    {
        var sub = Encoding.Unicode.GetBytes(substitute);
        var prn = Encoding.Unicode.GetBytes(print);
        int pathBytes = sub.Length + 2 + prn.Length + 2;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(MountPointTag);
        w.Write((ushort)(8 + pathBytes)); // ReparseDataLength: the four offsets/lengths and the names
        w.Write((ushort)0);
        w.Write((ushort)0);                   // SubstituteNameOffset
        w.Write((ushort)sub.Length);          // SubstituteNameLength
        w.Write((ushort)(sub.Length + 2));    // PrintNameOffset
        w.Write((ushort)prn.Length);          // PrintNameLength
        w.Write(sub); w.Write((ushort)0);
        w.Write(prn); w.Write((ushort)0);
        return ms.ToArray();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuffer, int inSize, IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);
}
