using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Shows Windows' own right-click menu (Open with, Send to, 7-Zip, Git, New, ...) for files or a folder background, owned
/// by an Orbit window. Points are screen pixels, as <see cref="Visual.PointToScreen"/> gives them.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShellContextMenu
{
    private const uint CMF_NORMAL = 0x0, CMF_EXPLORE = 0x4, CMF_EXTENDEDVERBS = 0x100;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    private const int FirstCmd = 1, LastCmd = 0x7FFF;

    private static IContextMenu2? _cm2;
    private static IContextMenu3? _cm3;

    /// <summary>
    /// Menu for items, which must all be in the same folder. <paramref name="extended"/> adds the verbs Explorer shows on
    /// Shift+right-click. False if the menu couldn't be made.
    /// </summary>
    public static bool ShowForItems(TopLevel owner, IReadOnlyList<string> paths, PixelPoint screen, bool extended = false)
    {
        var hwnd = Hwnd(owner);
        if (paths.Count == 0 || hwnd == 0) return false;
        var parent = Path.GetDirectoryName(paths[0].TrimEnd('\\'));
        if (parent != null && paths.Any(p => !string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')), parent, StringComparison.OrdinalIgnoreCase)))
            return false;
        var pidls = new List<nint>();
        nint parentFolderPtr = 0;
        try
        {
            var children = new nint[paths.Count];
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], 0, out var pidl, 0, out _) != 0) return false;
                pidls.Add(pidl);
                var iid = typeof(IShellFolder).GUID;
                if (SHBindToParent(pidl, ref iid, out var folderPtr, out var child) != 0) return false;
                if (i == 0) parentFolderPtr = folderPtr;
                else Marshal.Release(folderPtr);
                children[i] = child; // points into pidl: freed with it
            }

            var folder = (IShellFolder)Marshal.GetObjectForIUnknown(parentFolderPtr);
            var cmIid = typeof(IContextMenu).GUID;
            if (folder.GetUIObjectOf(hwnd, (uint)children.Length, children, ref cmIid, 0, out var cmPtr) != 0) return false;
            Track(owner, hwnd, cmPtr, screen, CMF_NORMAL | CMF_EXPLORE | (extended ? CMF_EXTENDEDVERBS : 0), parent);
            return true;
        }
        finally
        {
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
            if (parentFolderPtr != 0) Marshal.Release(parentFolderPtr);
        }
    }

    /// <summary>Menu for the empty area of a folder (View, New &gt; ..., Paste, Properties).</summary>
    public static bool ShowForFolderBackground(TopLevel owner, string folder, PixelPoint screen)
    {
        var hwnd = Hwnd(owner);
        if (hwnd == 0) return false;
        if (SHParseDisplayName(folder, 0, out var pidl, 0, out _) != 0) return false;
        try
        {
            var iid = typeof(IShellFolder).GUID;
            if (SHBindToObject(0, pidl, 0, ref iid, out var sfPtr) != 0) return false;
            try
            {
                var sf = (IShellFolder)Marshal.GetObjectForIUnknown(sfPtr);
                var cmIid = typeof(IContextMenu).GUID;
                if (sf.CreateViewObject(hwnd, ref cmIid, out var cmPtr) != 0) return false;
                Track(owner, hwnd, cmPtr, screen, CMF_NORMAL | CMF_EXPLORE, folder);
                return true;
            }
            finally { Marshal.Release(sfPtr); }
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static nint Hwnd(TopLevel owner) => owner.TryGetPlatformHandle()?.Handle ?? 0;

    private static void Track(TopLevel owner, nint hwnd, nint cmPtr, PixelPoint pt, uint flags, string? workDir)
    {
        var cm = (IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
        Marshal.Release(cmPtr);
        var menu = CreatePopupMenu();
        Win32Properties.CustomWndProcHookCallback hook = Hook;
        try
        {
            if (cm.QueryContextMenu(menu, 0, FirstCmd, LastCmd, flags) < 0) return;
            _cm2 = cm as IContextMenu2;
            _cm3 = cm as IContextMenu3;
            Win32Properties.AddWndProcHookCallback(owner, hook);
            int cmd;
            try { cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, hwnd, 0); }
            finally { Win32Properties.RemoveWndProcHookCallback(owner, hook); }
            if (cmd >= FirstCmd)
            {
                var info = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                    fMask = 0x4000 | 0x20000000, // CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE
                    hwnd = hwnd,
                    lpVerb = cmd - FirstCmd,
                    lpVerbW = cmd - FirstCmd,
                    lpDirectoryW = workDir,
                    nShow = 1,
                    ptInvoke = new POINT { x = pt.X, y = pt.Y },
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

    private static nint Hook(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        // Owner-drawn and lazily filled submenus (Send to, Open with, New) need these messages.
        if (msg is 0x117 /*INITMENUPOPUP*/ or 0x2B /*DRAWITEM*/ or 0x2C /*MEASUREITEM*/ or 0x120 /*MENUCHAR*/)
        {
            if (_cm3 != null && _cm3.HandleMenuMsg2(msg, wParam, lParam, out var result) == 0)
            {
                handled = true;
                return result;
            }
            if (_cm2 != null && _cm2.HandleMenuMsg(msg, wParam, lParam) == 0)
            {
                handled = true;
                return 0;
            }
        }
        return 0;
    }

    // ---------- interop ----------

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(nint hwnd, nint pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, nint eaten, out nint pidl, nint attrs);
        [PreserveSig] int EnumObjects(nint hwnd, int flags, out nint enumIdList);
        [PreserveSig] int BindToObject(nint pidl, nint pbc, ref Guid riid, out nint ppv);
        [PreserveSig] int BindToStorage(nint pidl, nint pbc, ref Guid riid, out nint ppv);
        [PreserveSig] int CompareIDs(nint lParam, nint pidl1, nint pidl2);
        [PreserveSig] int CreateViewObject(nint hwndOwner, ref Guid riid, out nint ppv);
        [PreserveSig] int GetAttributesOf(uint cidl, nint apidl, ref uint rgfInOut);
        [PreserveSig] int GetUIObjectOf(nint hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] nint[] apidl, ref Guid riid, nint rgfReserved, out nint ppv);
        [PreserveSig] int GetDisplayNameOf(nint pidl, uint flags, nint name);
        [PreserveSig] int SetNameOf(nint hwnd, nint pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out nint pidlOut);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(nuint idCmd, uint uType, nint reserved, nint pszName, uint cchMax);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(nint hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(nuint idCmd, uint uType, nint reserved, nint pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, nint wParam, nint lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(nint hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(nuint idCmd, uint uType, nint reserved, nint pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, nint wParam, nint lParam);
        [PreserveSig] int HandleMenuMsg2(uint uMsg, nint wParam, nint lParam, out nint result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        public nint lpVerb;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public nint hIcon;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
        public nint lpVerbW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpTitleW;
        public POINT ptInvoke;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint pbc, out nint pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(nint pidl, ref Guid riid, out nint ppv, out nint pidlLast);

    [DllImport("shell32.dll")]
    private static extern int SHBindToObject(nint psf, nint pidl, nint pbc, ref Guid riid, out nint ppv);

    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint h);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint hmenu, uint flags, int x, int y, nint hwnd, nint tpm);
}
