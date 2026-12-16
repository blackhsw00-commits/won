using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Serialization;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace SplitDesktop
{
    // ======================= 설정 =======================
    public class IconPos
    {
        public string Pane;
        public string Path;
        public double X;
        public double Y;
    }

    public class AppSettings
    {
        public string LeftFolder = "";
        public string RightFolder = "";
        public string MainMonitor = "";
        public List<IconPos> Positions = new List<IconPos>();

        static string FilePath
        {
            get
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SplitDesktop");
                Directory.CreateDirectory(dir);
                return System.IO.Path.Combine(dir, "settings.xml");
            }
        }

        public static AppSettings Load()
        {
            AppSettings s = null;
            try
            {
                if (File.Exists(FilePath))
                    using (FileStream fs = File.OpenRead(FilePath))
                        s = (AppSettings)new XmlSerializer(typeof(AppSettings)).Deserialize(fs);
            }
            catch { }
            if (s == null) s = new AppSettings();

            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(s.LeftFolder))
                s.LeftFolder = System.IO.Path.Combine(user, "SplitDesktop", "C");
            if (string.IsNullOrWhiteSpace(s.RightFolder))
                s.RightFolder = Directory.Exists("D:\\") ? "D:\\SplitDesktop" : System.IO.Path.Combine(user, "SplitDesktop", "D");
            s.EnsureFolders();
            s.Save();
            return s;
        }

        public void EnsureFolders()
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            try { Directory.CreateDirectory(LeftFolder); }
            catch { LeftFolder = System.IO.Path.Combine(user, "SplitDesktop", "C"); Directory.CreateDirectory(LeftFolder); }
            try { Directory.CreateDirectory(RightFolder); }
            catch { RightFolder = System.IO.Path.Combine(user, "SplitDesktop", "D"); Directory.CreateDirectory(RightFolder); }
        }

        public void Save()
        {
            try
            {
                using (FileStream fs = File.Create(FilePath))
                    new XmlSerializer(typeof(AppSettings)).Serialize(fs, this);
            }
            catch { }
        }

        public IconPos Get(string pane, string path)
        {
            return Positions.FirstOrDefault(p => p.Pane == pane && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        public void Set(string pane, string path, double x, double y)
        {
            IconPos p = Get(pane, path);
            if (p == null) { p = new IconPos { Pane = pane, Path = path }; Positions.Add(p); }
            p.X = x; p.Y = y;
            Save();
        }

        public bool Remove(string pane, string path)
        {
            IconPos p = Get(pane, path);
            if (p == null) return false;
            Positions.Remove(p);
            return true;
        }
    }

    // ======================= 앱 =======================
    public partial class App : Application
    {
        public AppSettings Settings;

        readonly List<Window> _windows = new List<Window>();
        Mutex _mutex;
        WF.NotifyIcon _tray;
        DispatcherTimer _debounce;
        SettingsWindow _settingsWin;
        bool _hidIcons;

        public App()
        {
            Native.SetPerMonitorV2();
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool created;
            _mutex = new Mutex(true, "SplitDesktop_SingleInstance", out created);
            if (!created) { Shutdown(); return; }

            DispatcherUnhandledException += (s, a) => { a.Handled = true; };
            AppDomain.CurrentDomain.ProcessExit += (s, a) => RestoreIcons();

            Settings = AppSettings.Load();

            if (Native.DesktopIconsVisible())
            {
                Native.ToggleDesktopIcons();
                _hidIcons = true;
            }

            BuildTray();

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _debounce.Tick += (s, a) => { _debounce.Stop(); Rebuild(); };
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

            Rebuild();
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); }));
        }

        void RestoreIcons()
        {
            if (_hidIcons)
            {
                _hidIcons = false;
                if (!Native.DesktopIconsVisible()) Native.ToggleDesktopIcons();
            }
        }

        public void ExitApp()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            foreach (Window w in _windows.ToList()) w.Close();
            _windows.Clear();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            RestoreIcons();
            Shutdown();
        }

        void BuildTray()
        {
            WF.ContextMenuStrip menu = new WF.ContextMenuStrip();
            menu.Items.Add("설정", null, (s, a) => ShowSettings());
            menu.Items.Add("레이아웃 새로고침", null, (s, a) => Rebuild());
            menu.Items.Add("종료 (바탕화면 아이콘 복원)", null, (s, a) => ExitApp());
            _tray = new WF.NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Application,
                Text = "SplitDesktop",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.DoubleClick += (s, a) => ShowSettings();
        }

        public void ShowSettings()
        {
            if (_settingsWin != null) { _settingsWin.Activate(); return; }
            _settingsWin = new SettingsWindow();
            _settingsWin.Closed += (s, a) => _settingsWin = null;
            _settingsWin.Show();
        }

        // ---------------- 모니터 구성 ----------------
        static HashSet<string> GetInternalMonitorIds()
        {
            HashSet<string> r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams"))
                {
                    foreach (ManagementObject m in s.Get())
                    {
                        long t = Convert.ToInt64(m["VideoOutputTechnology"]);
                        string inst = m["InstanceName"] as string;
                        if (inst == null) continue;
                        string[] p = inst.Split('\\');
                        if (p.Length > 1 && (t == 6 || t == 11 || t == 13 || t == 2147483648L || t == -2147483648L))
                            r.Add(p[1]);
                    }
                }
            }
            catch { }
            return r;
        }

        static bool IsPortrait(WF.Screen s) { return s.Bounds.Width < s.Bounds.Height; }

        public void Rebuild()
        {
            foreach (Window w in _windows.ToList()) w.Close();
            _windows.Clear();

            WF.Screen[] screens = WF.Screen.AllScreens;
            HashSet<string> internalIds = GetInternalMonitorIds();
            List<WF.Screen> landscape = screens.Where(s => !IsPortrait(s)).ToList();
            Func<WF.Screen, long> area = s => (long)s.Bounds.Width * s.Bounds.Height;

            WF.Screen main = null;
            if (!string.IsNullOrEmpty(Settings.MainMonitor))
                main = screens.FirstOrDefault(s => s.DeviceName == Settings.MainMonitor);
            if (main == null)
            {
                main = landscape
                    .Where(s => !internalIds.Contains(Native.GetMonitorHardwareId(s.DeviceName) ?? ""))
                    .OrderByDescending(area).FirstOrDefault();
                if (main == null) main = landscape.OrderByDescending(area).FirstOrDefault();
                if (main == null) main = WF.Screen.PrimaryScreen;
            }

            foreach (WF.Screen s in screens)
            {
                Window w = null;
                if (s.DeviceName == main.DeviceName) w = new DesktopWindow();
                else if (IsPortrait(s)) w = new DashboardWindow();
                if (w == null) continue;

                w.Show();
                Native.Attach(w, s.Bounds);
                _windows.Add(w);
            }
        }
    }

    // ======================= 설정 창 =======================
    public class SettingsWindow : Window
    {
        readonly TextBox _left = new TextBox();
        readonly TextBox _right = new TextBox();
        readonly ComboBox _monitor = new ComboBox();

        public SettingsWindow()
        {
            App app = (App)Application.Current;
            AppSettings s = app.Settings;

            Title = "SplitDesktop 설정";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;

            StackPanel root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Row("좌측(C) 폴더", _left, s.LeftFolder));
            root.Children.Add(Row("우측(D) 폴더", _right, s.RightFolder));

            _monitor.Margin = new Thickness(0, 4, 0, 12);
            _monitor.Items.Add(new ComboBoxItem { Content = "자동 (외부 가로 모니터 우선)", Tag = "" });
            foreach (WF.Screen sc in WF.Screen.AllScreens)
            {
                string text = sc.DeviceName + "  (" + sc.Bounds.Width + "x" + sc.Bounds.Height + (sc.Bounds.Width < sc.Bounds.Height ? ", 세로)" : ")");
                _monitor.Items.Add(new ComboBoxItem { Content = text, Tag = sc.DeviceName });
            }
            _monitor.SelectedIndex = 0;
            foreach (ComboBoxItem it in _monitor.Items)
                if ((string)it.Tag == s.MainMonitor) _monitor.SelectedItem = it;

            root.Children.Add(new TextBlock { Text = "주 바탕화면 모니터", Margin = new Thickness(0, 8, 0, 0) });
            root.Children.Add(_monitor);

            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button ok = new Button { Content = "저장", Width = 80, Margin = new Thickness(0, 0, 8, 0) };
            Button cancel = new Button { Content = "취소", Width = 80 };
            ok.Click += (a, b) =>
            {
                s.LeftFolder = _left.Text.Trim();
                s.RightFolder = _right.Text.Trim();
                ComboBoxItem sel = _monitor.SelectedItem as ComboBoxItem;
                s.MainMonitor = sel == null ? "" : (string)sel.Tag;
                try { s.EnsureFolders(); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "폴더 오류"); return; }
                s.Save();
                Close();
                app.Rebuild();
            };
            cancel.Click += (a, b) => Close();
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            root.Children.Add(btns);

            Content = root;
        }

        UIElement Row(string label, TextBox tb, string value)
        {
            DockPanel row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            TextBlock lb = new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center };
            Button browse = new Button { Content = "찾아보기", Width = 80, Margin = new Thickness(8, 0, 0, 0) };
            tb.Text = value;
            browse.Click += (a, b) =>
            {
                using (WF.FolderBrowserDialog d = new WF.FolderBrowserDialog { SelectedPath = tb.Text })
                    if (d.ShowDialog() == WF.DialogResult.OK) tb.Text = d.SelectedPath;
            };
            DockPanel.SetDock(lb, Dock.Left);
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(lb);
            row.Children.Add(browse);
            row.Children.Add(tb);
            return row;
        }
    }
}
