using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Orbit.Services;

/// <summary>Shows Windows' own right-click menu (Open with, Send to, 7-Zip, Git, New, ...) for files or a folder background.</summary>
public static class ShellContextMenu
{
    private const uint CMF_NORMAL = 0x0, CMF_EXPLORE = 0x4, CMF_EXTENDEDVERBS = 0x100;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    private const int FirstCmd = 1, LastCmd = 0x7FFF;

    private static IContextMenu2? _cm2;
    private static IContextMenu3? _cm3;

    /// <summary>Menu for items. All items must be in the same folder.</summary>
    public static void ShowForItems(Window owner, IReadOnlyList<string> paths, Point screenPt, bool extended = false)
    {
        if (paths.Count == 0) return;
        var parent = Path.GetDirectoryName(paths[0].TrimEnd('\\'));
        var pidls = new List<IntPtr>();
        IntPtr parentFolderPtr = IntPtr.Zero;
        try
        {
            var children = new IntPtr[paths.Count];
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], IntPtr.Zero, out var pidl, 0, out _) != 0) return;
                pidls.Add(pidl);
                var iid = typeof(IShellFolder).GUID;
                if (SHBindToParent(pidl, ref iid, out var folderPtr, out var child) != 0) return;
                if (i == 0) parentFolderPtr = folderPtr;
                else Marshal.Release(folderPtr);
                children[i] = child;
            }
            if (parent != null && paths.Any(p => !string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')), parent, StringComparison.OrdinalIgnoreCase)))
                return;

            var folder = (IShellFolder)Marshal.GetObjectForIUnknown(parentFolderPtr);
            var cmIid = typeof(IContextMenu).GUID;
            var hwnd = new WindowInteropHelper(owner).Handle;
            if (folder.GetUIObjectOf(hwnd, (uint)children.Length, children, ref cmIid, IntPtr.Zero, out var cmPtr) != 0) return;
            Track(owner, cmPtr, screenPt, CMF_NORMAL | CMF_EXPLORE | (extended ? CMF_EXTENDEDVERBS : 0), Path.GetDirectoryName(paths[0]));
        }
        finally
        {
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
            if (parentFolderPtr != IntPtr.Zero) Marshal.Release(parentFolderPtr);
        }
    }

    /// <summary>Menu for the empty area of a folder (View, New &gt; ..., Paste, Properties).</summary>
    public static void ShowForFolderBackground(Window owner, string folder, Point screenPt)
    {
        if (SHParseDisplayName(folder, IntPtr.Zero, out var pidl, 0, out _) != 0) return;
        try
        {
            var iid = typeof(IShellFolder).GUID;
            if (SHBindToObject(IntPtr.Zero, pidl, IntPtr.Zero, ref iid, out var sfPtr) != 0) return;
            try
            {
                var sf = (IShellFolder)Marshal.GetObjectForIUnknown(sfPtr);
                var cmIid = typeof(IContextMenu).GUID;
                if (sf.CreateViewObject(new WindowInteropHelper(owner).Handle, ref cmIid, out var cmPtr) != 0) return;
                Track(owner, cmPtr, screenPt, CMF_NORMAL | CMF_EXPLORE, folder);
            }
            finally { Marshal.Release(sfPtr); }
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static void Track(Window owner, IntPtr cmPtr, Point pt, uint flags, string? workDir)
    {
        var cm = (IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
        Marshal.Release(cmPtr);
        var menu = CreatePopupMenu();
        var source = HwndSource.FromHwnd(new WindowInteropHelper(owner).Handle);
        try
        {
            if (cm.QueryContextMenu(menu, 0, FirstCmd, LastCmd, flags) < 0) return;
            _cm2 = cm as IContextMenu2;
            _cm3 = cm as IContextMenu3;
            source?.AddHook(Hook);
            var cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, (int)pt.X, (int)pt.Y, source?.Handle ?? IntPtr.Zero, IntPtr.Zero);
            source?.RemoveHook(Hook);
            if (cmd >= FirstCmd)
            {
                var info = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                    fMask = 0x4000 | 0x20000000, // CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE
                    hwnd = source?.Handle ?? IntPtr.Zero,
                    lpVerb = (IntPtr)(cmd - FirstCmd),
                    lpVerbW = (IntPtr)(cmd - FirstCmd),
                    lpDirectoryW = workDir,
                    nShow = 1,
                    ptInvoke = new POINT { x = (int)pt.X, y = (int)pt.Y },
                };
                cm.InvokeCommand(ref info);
            }
        }
        finally
        {
            _cm2 = null; _cm3 = null;
            DestroyMenu(menu);
            Marshal.FinalReleaseComObject(cm);
        }
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Owner-drawn and lazily-filled submenus (Send to, Open with, New) need these messages.
        if (msg is 0x117 /*INITMENUPOPUP*/ or 0x2B /*DRAWITEM*/ or 0x2C /*MEASUREITEM*/ or 0x120 /*MENUCHAR*/)
        {
            if (_cm3 != null && _cm3.HandleMenuMsg2((uint)msg, wParam, lParam, out var result) == 0)
            {
                handled = true;
                return result;
            }
            if (_cm2 != null && _cm2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
            {
                handled = true;
                return IntPtr.Zero;
            }
        }
        return IntPtr.Zero;
    }

    // ---------- interop ----------

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attrs);
        [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributesOf(uint cidl, IntPtr apidl, ref uint rgfInOut);
        [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr reserved, IntPtr pszName, uint cchMax);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr reserved, IntPtr pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr reserved, IntPtr pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
        public IntPtr lpVerbW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpTitleW;
        public POINT ptInvoke;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr pidlLast);

    [DllImport("shell32.dll")]
    private static extern int SHBindToObject(IntPtr psf, IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr hmenu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
}
