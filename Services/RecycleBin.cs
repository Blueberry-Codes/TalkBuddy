using System.Runtime.InteropServices;

namespace TalkBuddy.Services;

/// <summary>
/// Sends files to the Windows Recycle Bin via the shell (SHFileOperation with FOF_ALLOWUNDO).
/// Used instead of Microsoft.VisualBasic.FileIO because TalkBuddy targets plain net10.0
/// (no Windows Desktop runtime reference) — this is a self-contained P/Invoke.
/// </summary>
internal static class RecycleBin
{
    private const uint   FO_DELETE          = 0x0003;
    private const ushort FOF_ALLOWUNDO      = 0x0040; // send to Recycle Bin instead of permanent delete
    private const ushort FOF_NOCONFIRMATION = 0x0010; // TalkBuddy shows its own confirm dialog
    private const ushort FOF_WANTNUKEWARNING = 0x4000; // warn instead of silently deleting permanently when a file can't be recycled
    private const ushort FOF_SILENT         = 0x0004;
    private const ushort FOF_NOERRORUI      = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint   wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool   fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

    /// <summary>Sends a file to the Recycle Bin. Windows only. Returns false if the shell refused.</summary>
    public static bool TryDelete(string fullPath)
    {
        if (!OperatingSystem.IsWindows()) return false;

        var op = new SHFILEOPSTRUCT
        {
            wFunc  = FO_DELETE,
            // pFrom is a double-null-terminated list; the marshaler adds the second null
            pFrom  = fullPath + "\0",
            pTo    = "",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT | FOF_NOERRORUI,
            lpszProgressTitle = "",
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }
}
