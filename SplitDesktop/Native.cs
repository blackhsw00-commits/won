using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SplitDesktop
{
    internal static class Native
    {
        // ---------------- user32 ----------------
        delegate bool EnumWindowsProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc p, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr c, IntPtr p);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr h);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr hmenu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string dev, uint idx, ref DISPLAY_DEVICE dd, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

        // ---------------- 구조체 / COM ----------------
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
            public IntPtr lpTitle;
            public IntPtr lpVerbW;
            public IntPtr lpParametersW;
            public IntPtr lpDirectoryW;
            public IntPtr lpTitleW;
            public POINT ptInvoke;
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        }

        [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        }

        static readonly Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        // ---------------- DPI ----------------
        public static void SetPerMonitorV2()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
        }

        // ---------------- 바탕화면 호스트(WorkerW) ----------------
        static IntPtr FindDefView()
        {
            IntPtr prog = FindWindow("Progman", null);
            IntPtr dv = FindWindowEx(prog, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero) return dv;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                IntPtr d = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (d != IntPtr.Zero) { found = d; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static bool DesktopIconsVisible()
        {
            IntPtr dv = FindDefView();
            if (dv == IntPtr.Zero) return false;
            IntPtr lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", "FolderView");
            return lv != IntPtr.Zero && IsWindowVisible(lv);
        }

        public static void ToggleDesktopIcons()
        {
            IntPtr dv = FindDefView();
            if (dv != IntPtr.Zero) SendMessage(dv, 0x0111, new IntPtr(0x7402), IntPtr.Zero);
        }

        static IntPtr GetDesktopHost()
        {
            IntPtr prog = FindWindow("Progman", null);
            IntPtr res;
            SendMessageTimeout(prog, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out res);
            IntPtr worker = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    worker = FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                return true;
            }, IntPtr.Zero);
            if (worker == IntPtr.Zero) worker = FindWindowEx(prog, IntPtr.Zero, "WorkerW", null);
            if (worker == IntPtr.Zero) worker = prog;
            return worker;
        }

        public static void Attach(System.Windows.Window w, System.Drawing.Rectangle b)
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            IntPtr host = GetDesktopHost();
            int style = GetWindowLong(h, -16);
            style = (style & ~unchecked((int)0x80000000)) | 0x40000000;
            SetWindowLong(h, -16, style);
            SetParent(h, host);
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77);
            SetWindowPos(h, IntPtr.Zero, b.X - vx, b.Y - vy, b.Width, b.Height, 0x0004 | 0x0010 | 0x0020 | 0x0040);
        }

        // ---------------- 모니터 ----------------
        public static string GetMonitorHardwareId(string deviceName)
        {
            try
            {
                DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                if (EnumDisplayDevices(deviceName, 0, ref dd, 0) && dd.DeviceID != null)
                {
                    string[] p = dd.DeviceID.Split('\\');
                    if (p.Length > 1) return p[1];
                }
            }
            catch { }
            return null;
        }

        public static void GetMemory(out ulong total, out ulong avail)
        {
            total = 0; avail = 0;
            MEMORYSTATUSEX m = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(m)) { total = m.ullTotalPhys; avail = m.ullAvailPhys; }
        }

        // ---------------- 아이콘 / 썸네일 ----------------
        public static BitmapSource GetImage(string path, int px)
        {
            try
            {
                Guid iid = IID_IShellItem;
                object o;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o) != 0 || o == null) return null;
                IShellItemImageFactory f = (IShellItemImageFactory)o;
                SIZE sz = new SIZE { cx = px, cy = px };
                IntPtr hbm;
                if (f.GetImage(sz, 0, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                try
                {
                    BitmapSource bs = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    return bs;
                }
                finally { DeleteObject(hbm); }
            }
            catch { return null; }
        }

        // ---------------- 탐색기 컨텍스트 메뉴 ----------------
        public static void ShowContextMenu(IntPtr owner, string path, int x, int y)
        {
            IntPtr menu = IntPtr.Zero;
            IContextMenu cm = null;
            try
            {
                Guid iid = IID_IShellItem;
                object o;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o) != 0 || o == null) return;
                IShellItem si = (IShellItem)o;
                Guid bhid = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
                Guid icm = new Guid("000214e4-0000-0000-c000-000000000046");
                IntPtr ppv;
                if (si.BindToHandler(IntPtr.Zero, ref bhid, ref icm, out ppv) != 0 || ppv == IntPtr.Zero) return;
                cm = (IContextMenu)Marshal.GetObjectForIUnknown(ppv);
                Marshal.Release(ppv);

                menu = CreatePopupMenu();
                cm.QueryContextMenu(menu, 0, 1, 0x7FFF, 0x4);
                SetForegroundWindow(owner);
                int cmd = TrackPopupMenuEx(menu, 0x0102, x, y, owner, IntPtr.Zero);
                if (cmd > 0)
                {
                    CMINVOKECOMMANDINFOEX info = new CMINVOKECOMMANDINFOEX();
                    info.cbSize = Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX));
                    info.fMask = 0x4000 | 0x20000000;
                    info.hwnd = owner;
                    info.lpVerb = (IntPtr)(cmd - 1);
                    info.lpVerbW = (IntPtr)(cmd - 1);
                    info.nShow = 1;
                    info.ptInvoke = new POINT { x = x, y = y };
                    cm.InvokeCommand(ref info);
                }
            }
            catch { }
            finally
            {
                if (menu != IntPtr.Zero) DestroyMenu(menu);
                if (cm != null) Marshal.ReleaseComObject(cm);
            }
        }
    }
}
