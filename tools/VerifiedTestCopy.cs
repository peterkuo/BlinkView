// Windows PowerShell 5.1 and PowerShell 7. Only for inputs in a fresh, private test run.
using System;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

public static class VerifiedTestCopy
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] uint[] info);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref uint value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstStreamW(string name, int level, IntPtr data, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool FindNextStreamW(IntPtr find, IntPtr data);
    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr find);

    static bool HasDownloadMark(string path)
    {
        IntPtr data = Marshal.AllocHGlobal(1024);
        try
        {
            IntPtr find = FindFirstStreamW(path, 0, data, 0);
            if (find == new IntPtr(-1)) throw new Win32Exception();
            try
            {
                if (Marshal.PtrToStringUni(IntPtr.Add(data, 8)) != "::$DATA")
                    throw new IOException("Unexpected primary stream.");
                bool marked = FindNextStreamW(find, data);
                if (marked && (Marshal.PtrToStringUni(IntPtr.Add(data, 8)) != ":Zone.Identifier:$DATA" ||
                               FindNextStreamW(find, data)))
                    throw new IOException("Unexpected extra stream.");
                if (Marshal.GetLastWin32Error() != 38) throw new IOException("Unknown stream state.");
                return marked;
            }
            finally { FindClose(find); }
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    static FileStream OpenDownloadMark(string path)
    {
        SafeFileHandle handle = CreateFile(path + ":Zone.Identifier", 0x80000000, 5,
                                           IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception();
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    static string Digest(Stream stream)
    {
        using (SHA256 hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }

    // File.Copy also copies the Windows zone marker from the original DLL.
    // Keep the original open, including that marker, through disposition.
    public static void RemoveLibraryCopy(string run, string name, string source)
    {
        if (!String.Equals(Path.GetExtension(name), ".dll", StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(Path.GetFileName(name), Path.GetFileName(source), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Expected matching test libraries.");
        using (FileStream original = File.OpenRead(source))
        using (FileStream mark = HasDownloadMark(source) ? OpenDownloadMark(source) : null)
            RemoveVerified(run, name, Digest(original), mark == null ? null : Digest(mark));
    }

    // The caller supplies the digest of the still-available source, never that of the copy.
    public static void Remove(string run, string name, string sha256)
    {
        RemoveVerified(run, name, sha256, null);
    }

    static void RemoveVerified(string run, string name, string sha256, string markDigest)
    {
        string root = Path.GetFullPath(run).TrimEnd('\\') + "\\";
        string path = Path.GetFullPath(name);
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            path.IndexOf(':', root.Length) >= 0 || String.IsNullOrEmpty(sha256) || sha256.Length != 64)
            throw new IOException("Invalid test path or digest.");
        for (string p = path; p != null; p = Path.GetDirectoryName(p))
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked path.");

        // GENERIC_READ | DELETE, no sharing, OPEN_EXISTING, OPEN_REPARSE_POINT.
        using (SafeFileHandle h = CreateFile(path, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
        {
            if (h.IsInvalid) throw new Win32Exception();
            uint[] info = new uint[13]; // BY_HANDLE_FILE_INFORMATION
            if (!GetFileInformationByHandle(h, info)) throw new Win32Exception();
            // Reject directories, read-only, hidden, system, sparse, linked,
            // compressed, offline, encrypted and recall-on-access files.
            const uint special = 0x17 | 0x200 | 0x400 | 0x800 | 0x1000 | 0x4000 | 0x40000 | 0x400000;
            if (info[10] != 1 || (info[0] & special) != 0)
                throw new IOException("Shared or special file.");
            if (HasDownloadMark(path) != (markDigest != null))
                throw new IOException("Different download marker.");
            using (FileStream stream = new FileStream(h, FileAccess.Read))
            using (FileStream mark = markDigest == null ? null : OpenDownloadMark(path))
            {
                if ((mark != null && Digest(mark) != markDigest) ||
                    !String.Equals(Digest(stream), sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Test input has changed.");
                // Delete exactly the file just verified, without reopening it by name.
                uint remove = 1;
                if (!SetFileInformationByHandle(h, 4, ref remove, 4)) throw new Win32Exception();
            }
        }
    }
}
