using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NovaDownloader.Core.Engine;

/// <summary>
/// NTFS sparse file helper and disk free-space guard to prevent zero-fill stalls
/// when pre-allocating large files for out-of-order multi-segment writes.
/// </summary>
public static partial class SparseFileHelper
{
    private const uint FSCTL_SET_SPARSE = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        nint lpInBuffer,
        int nInBufferSize,
        nint lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        nint lpOverlapped);

    /// <summary>
    /// Marks a Windows file handle as sparse so RandomAccess.SetLength does not zero-fill on NTFS.
    /// Safe no-op on non-Windows OS or filesystems that do not support sparse files.
    /// </summary>
    public static bool TryMarkSparse(SafeFileHandle fileHandle)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return false;

        try
        {
            return DeviceIoControl(
                fileHandle,
                FSCTL_SET_SPARSE,
                nint.Zero,
                0,
                nint.Zero,
                0,
                out _,
                nint.Zero);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies there is enough free disk space for the requested byte count (plus a small safety margin).
    /// Throws IOException if free space is demonstrably insufficient.
    /// </summary>
    public static void EnsureSufficientFreeSpace(string filePath, long requiredBytes)
    {
        if (requiredBytes <= 0 || string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            var fullPath = Path.GetFullPath(filePath);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return;

            var drive = new DriveInfo(root);
            if (!drive.IsReady) return;

            long alreadyOnDisk = 0;
            if (File.Exists(fullPath))
            {
                try { alreadyOnDisk = new FileInfo(fullPath).Length; } catch { }
            }

            long additionalNeeded = Math.Max(0, requiredBytes - alreadyOnDisk);
            const long safetyMargin = 16L * 1024 * 1024; // 16 MB
            if (drive.AvailableFreeSpace < additionalNeeded + safetyMargin && additionalNeeded > 0)
            {
                throw new IOException(
                    $"Insufficient disk space on {drive.Name}. Need {additionalNeeded / (1024.0 * 1024):F1} MB free, " +
                    $"available {drive.AvailableFreeSpace / (1024.0 * 1024):F1} MB.");
            }
        }
        catch (IOException)
        {
            throw;
        }
        catch
        {
            // Ignore errors on virtual/network drives where DriveInfo may be unsupported
        }
    }
}
