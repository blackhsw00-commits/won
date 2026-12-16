using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace SplitDesktop
{
    // ======================= 분할 바탕화면 창 =======================
    public class DesktopWindow : Window
    {
        readonly FolderPane _left;
        readonly FolderPane _right;

        static readonly Dictionary<string, BitmapSource> Cache = new Dictionary<string, BitmapSource>();

        public DesktopWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Left = 0; Top = 0; Width = 800; Height = 600;

            App app = (App)Application.Current;

            Grid grid = new Grid { Margin = new Thickness(10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border rail = BuildRail();
            Grid.SetColumn(rail, 0);
            grid.Children.Add(rail);

            _left = new FolderPane("L", app.Settings.LeftFolder, app);
            Grid.SetColumn(_left, 1);
            grid.Children.Add(_left);

            _right = new FolderPane("R", app.Settings.RightFolder, app);
            Grid.SetColumn(_right, 2);
            grid.Children.Add(_right);

            Content = grid;
            Closed += (s, e) => { _left.Dispose(); _right.Dispose(); };
        }

        // ---------------- 좌측 런처 ----------------
        Border BuildRail()
        {
            StackPanel sp = new StackPanel { Margin = new Thickness(4) };
            List<Tuple<string, string, string>> items = new List<Tuple<string, string, string>>();
            items.Add(Tuple.Create("내 PC", "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "shell:MyComputerFolder"));
            items.Add(Tuple.Create("휴지통", "::{645FF040-5081-101B-9F08-00AA002F954E}", "shell:RecycleBinFolder"));
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed || x.DriveType == DriveType.Removable))
                items.Add(Tuple.Create(d.Name.TrimEnd('\\'), d.Name, d.Name));

            foreach (Tuple<string, string, string> it in items)
            {
                Image img;
                Border cell = MakeCell(it.Item1, it.Item2, 40, 96, 76, out img);
                string parse = it.Item2, launch = it.Item3;
                HoverEffect(cell);
                cell.MouseLeftButtonUp += (s, e) => Launch("explorer.exe", launch);
                cell.MouseRightButtonUp += (s, e) =>
                {
                    Point p = cell.PointToScreen(e.GetPosition(cell));
                    Native.ShowContextMenu(new WindowInteropHelper(this).Handle, parse, (int)p.X, (int)p.Y);
                    e.Handled = true;
                };
                sp.Children.Add(cell);
            }

            // 설정 버튼
            Border set = new Border { Width = 96, Height = 76, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent };
            StackPanel ssp = new StackPanel();
            ssp.Children.Add(new TextBlock
            {
                Text = "\uE713",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 30,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 6)
            });
            ssp.Children.Add(new TextBlock { Text = "설정", Foreground = Brushes.White, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            set.Child = ssp;
            HoverEffect(set);
            set.MouseLeftButtonUp += (s, e) => ((App)Application.Current).ShowSettings();
            sp.Children.Add(set);

            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = sp };
            return new Border
            {
                Margin = new Thickness(6),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(0x70, 0x10, 0x14, 0x1C)),
                Child = sv
            };
        }

        static void HoverEffect(Border b)
        {
            b.MouseEnter += (s, e) => b.Background = new SolidColorBrush(Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF));
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
        }

        static void Launch(string file, string args)
        {
            try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
            catch { }
        }

        // ---------------- 공용: 아이콘 셀 ----------------
        internal static Border MakeCell(string label, string iconPath, int iconPx, double w, double h, out Image img)
        {
            img = new Image
            {
                Width = iconPx,
                Height = iconPx,
                Margin = new Thickness(0, 4, 0, 2),
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            TextBlock tb = new TextBlock
            {
                Text = label,
                Foreground = Brushes.White,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 34,
                Margin = new Thickness(2, 0, 2, 0),
                Effect = new DropShadowEffect { ShadowDepth = 1, BlurRadius = 3, Color = Colors.Black, Opacity = 1 }
            };

            StackPanel sp = new StackPanel();
            sp.Children.Add(img);
            sp.Children.Add(tb);

            Border b = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = sp };
            LoadIcon(iconPath, iconPx, img);
            return b;
        }

        internal static void LoadIcon(string path, int px, Image img)
        {
            int req = (int)(px * 1.5);
            string key = path + "|" + req;
            BitmapSource cached;
            if (Cache.TryGetValue(key, out cached)) { img.Source = cached; return; }

            Task.Run(() => Native.GetImage(path, req)).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result != null)
                {
                    if (Cache.Count > 300) Cache.Clear();
                    Cache[key] = t.Result;
                    img.Source = t.Result;
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    // ======================= 폴더 영역 =======================
    public class FolderPane : Border, IDisposable
    {
        const double CW = 96, CH = 104;

        readonly string _id;
        readonly App _app;
        readonly string _folder;
        readonly Canvas _canvas;
        readonly ScrollViewer _sv;
        readonly Dictionary<string, Border> _items = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        readonly DispatcherTimer _debounce;
        List<string> _order = new List<string>();
        FileSystemWatcher _fsw;
        Border _selected;
        Point _dragStart;
        bool _dragging;
        bool _started;

        public FolderPane(string id, string folder, App app)
        {
            _id = id;
            _folder = folder;
            _app = app;

            Margin = new Thickness(6);
            CornerRadius = new CornerRadius(10);
            Background = new SolidColorBrush(Color.FromArgb(0x70, 0x10, 0x14, 0x1C));
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            BorderThickness = new Thickness(1);

            string root = System.IO.Path.GetPathRoot(folder) ?? "";
            string title = root.Length > 0 ? root.Substring(0, 1).ToUpper() + " 드라이브   ·   " + folder : folder;
            TextBlock header = new TextBlock
            {
                Text = title,
                Foreground = Brushes.White,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(14, 10, 14, 6),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            DockPanel.SetDock(header, Dock.Top);

            _canvas = new Canvas { AllowDrop = true, Background = Brushes.Transparent };
            _sv = new ScrollViewer
            {
                Content = _canvas,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            DockPanel dock = new DockPanel();
            dock.Children.Add(header);
            dock.Children.Add(_sv);
            Child = dock;

            ContextMenu menu = new ContextMenu();
            MenuItem miRefresh = new MenuItem { Header = "새로 고침" };
            miRefresh.Click += (s, e) => Refresh();
            MenuItem miOpen = new MenuItem { Header = "폴더 열기" };
            miOpen.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + _folder + "\""); } catch { } };
            MenuItem miSet = new MenuItem { Header = "설정" };
            miSet.Click += (s, e) => _app.ShowSettings();
            menu.Items.Add(miRefresh);
            menu.Items.Add(miOpen);
            menu.Items.Add(miSet);
            _canvas.ContextMenu = menu;

            _canvas.DragOver += (s, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
            _canvas.Drop += Canvas_Drop;
            _canvas.MouseLeftButtonDown += (s, e) => Select(null);
            _sv.SizeChanged += (s, e) => Relayout();

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Refresh(); };

            Loaded += (s, e) =>
            {
                if (_started) return;
                _started = true;
                Refresh();
                StartWatch();
            };
        }

        // ---------------- 감시 ----------------
        void StartWatch()
        {
            try
            {
                _fsw = new FileSystemWatcher(_folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler h = (s, e) => Dispatcher.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); }));
                _fsw.Created += h;
                _fsw.Deleted += h;
                _fsw.Renamed += (s, e) => Dispatcher.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); }));
            }
            catch { }
        }

        public void Dispose()
        {
            _debounce.Stop();
            if (_fsw != null) { _fsw.EnableRaisingEvents = false; _fsw.Dispose(); _fsw = null; }
            _items.Clear();
            _canvas.Children.Clear();
        }

        // ---------------- 목록 갱신 ----------------
        static bool IsVisibleEntry(string p)
        {
            try
            {
                FileAttributes a = File.GetAttributes(p);
                if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false;
                return !string.Equals(System.IO.Path.GetFileName(p), "desktop.ini", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static string DisplayName(string p)
        {
            string ext = System.IO.Path.GetExtension(p).ToLowerInvariant();
            if (!Directory.Exists(p) && (ext == ".lnk" || ext == ".url" || ext == ".appref-ms"))
                return System.IO.Path.GetFileNameWithoutExtension(p);
            return System.IO.Path.GetFileName(p);
        }

        public void Refresh()
        {
            List<string> entries;
            try
            {
                Directory.CreateDirectory(_folder);
                entries = Directory.EnumerateFileSystemEntries(_folder)
                    .Where(IsVisibleEntry)
                    .OrderBy(p => Directory.Exists(p) ? 0 : 1)
                    .ThenBy(p => p, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
            catch { entries = new List<string>(); }

            HashSet<string> set = new HashSet<string>(entries, StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            foreach (string k in _items.Keys.Where(k => !set.Contains(k)).ToList())
            {
                _canvas.Children.Remove(_items[k]);
                if (_items[k] == _selected) _selected = null;
                _items.Remove(k);
                if (_app.Settings.Remove(_id, k)) changed = true;
            }
            if (changed) _app.Settings.Save();

            foreach (string p in entries)
                if (!_items.ContainsKey(p)) AddItem(p);

            _order = entries;
            Relayout();
        }

        void AddItem(string path)
        {
            Image img;
            Border cell = DesktopWindow.MakeCell(DisplayName(path), path, 56, CW - 8, CH - 8, out img);
            cell.Tag = path;
            cell.MouseLeftButtonDown += Cell_Down;
            cell.MouseMove += Cell_Move;
            cell.MouseRightButtonUp += Cell_RightUp;
            _items[path] = cell;
            _canvas.Children.Add(cell);
        }

        // ---------------- 배치 ----------------
        static long Key(int c, int r) { return ((long)c << 32) | (uint)r; }

        static long CellOf(double x, double y)
        {
            return Key(Math.Max(0, (int)Math.Round(x / CW)), Math.Max(0, (int)Math.Round(y / CH)));
        }

        int Rows()
        {
            return _sv.ViewportHeight > 0 ? Math.Max(1, (int)(_sv.ViewportHeight / CH)) : 6;
        }

        void Relayout()
        {
            HashSet<long> occupied = new HashSet<long>();
            List<string> autos = new List<string>();

            foreach (string path in _order)
            {
                Border el;
                if (!_items.TryGetValue(path, out el)) continue;
                IconPos p = _app.Settings.Get(_id, path);
                if (p != null)
                {
                    Canvas.SetLeft(el, p.X + 4);
                    Canvas.SetTop(el, p.Y + 4);
                    occupied.Add(CellOf(p.X, p.Y));
                }
                else autos.Add(path);
            }

            int rows = Rows(), c = 0, r = 0;
            foreach (string path in autos)
            {
                while (occupied.Contains(Key(c, r)))
                {
                    r++;
                    if (r >= rows) { r = 0; c++; }
                }
                Border el = _items[path];
                Canvas.SetLeft(el, c * CW + 4);
                Canvas.SetTop(el, r * CH + 4);
                occupied.Add(Key(c, r));
            }

            double maxBottom = 0;
            foreach (Border el in _items.Values)
            {
                double t = Canvas.GetTop(el);
                if (!double.IsNaN(t)) maxBottom = Math.Max(maxBottom, t + CH);
            }
            _canvas.Width = Math.Max(0, _sv.ViewportWidth);
            _canvas.Height = Math.Max(_sv.ViewportHeight, maxBottom);
        }

        Point FindFree(Point want, string exclude)
        {
            HashSet<long> occ = new HashSet<long>();
            foreach (KeyValuePair<string, Border> kv in _items)
            {
                if (string.Equals(kv.Key, exclude, StringComparison.OrdinalIgnoreCase)) continue;
                double x = Canvas.GetLeft(kv.Value) - 4, y = Canvas.GetTop(kv.Value) - 4;
                if (double.IsNaN(x) || double.IsNaN(y)) continue;
                occ.Add(CellOf(x, y));
            }
            foreach (IconPos p in _app.Settings.Positions)
            {
                if (p.Pane != _id || string.Equals(p.Path, exclude, StringComparison.OrdinalIgnoreCase)) continue;
                occ.Add(CellOf(p.X, p.Y));
            }

            int c = Math.Max(0, (int)Math.Floor(want.X / CW));
            int r = Math.Max(0, (int)Math.Floor(want.Y / CH));
            if (!occ.Contains(Key(c, r))) return new Point(c * CW, r * CH);

            int rows = Rows();
            for (int cc = 0; cc < 200; cc++)
                for (int rr = 0; rr < rows; rr++)
                    if (!occ.Contains(Key(cc, rr))) return new Point(cc * CW, rr * CH);
            return new Point(c * CW, r * CH);
        }

        // ---------------- 선택 / 마우스 ----------------
        void Select(Border cell)
        {
            if (_selected != null) _selected.Background = Brushes.Transparent;
            _selected = cell;
            if (_selected != null) _selected.Background = new SolidColorBrush(Color.FromArgb(0x50, 0x4C, 0x9B, 0xFF));
        }

        void Cell_Down(object sender, MouseButtonEventArgs e)
        {
            Border cell = (Border)sender;
            Select(cell);
            _dragStart = e.GetPosition(null);
            if (e.ClickCount == 2)
            {
                try { Process.Start(new ProcessStartInfo((string)cell.Tag) { UseShellExecute = true }); }
                catch { }
            }
            e.Handled = true;
        }

        void Cell_Move(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragging) return;
            Point p = e.GetPosition(null);
            if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            Border cell = (Border)sender;
            _dragging = true;
            try
            {
                DataObject data = new DataObject(DataFormats.FileDrop, new[] { (string)cell.Tag });
                data.SetData("SplitSrcPane", _id);
                DragDrop.DoDragDrop(cell, data, DragDropEffects.Move);
            }
            catch { }
            _dragging = false;
        }

        void Cell_RightUp(object sender, MouseButtonEventArgs e)
        {
            Border cell = (Border)sender;
            Select(cell);
            Point p = cell.PointToScreen(e.GetPosition(cell));
            IntPtr hwnd = new WindowInteropHelper(Window.GetWindow(this)).Handle;
            Native.ShowContextMenu(hwnd, (string)cell.Tag, (int)p.X, (int)p.Y);
            e.Handled = true;
        }

        // ---------------- 드롭 / 이동 ----------------
        void Canvas_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            Point pos = e.GetPosition(_canvas);

            foreach (string f in files)
            {
                string src = f.TrimEnd('\\');
                string dest = src;
                bool inside = string.Equals(System.IO.Path.GetDirectoryName(src), _folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                if (!inside)
                {
                    dest = MoveInto(src);
                    if (dest == null) continue;
                }
                Point free = FindFree(pos, dest);
                _app.Settings.Set(_id, dest, free.X, free.Y);
            }
            Refresh();
            e.Handled = true;
        }

        string MoveInto(string src)
        {
            try
            {
                string name = System.IO.Path.GetFileName(src);
                string dest = Unique(System.IO.Path.Combine(_folder, name));
                if (Directory.Exists(src)) FileSystem.MoveDirectory(src, dest, UIOption.AllDialogs, UICancelOption.DoNothing);
                else FileSystem.MoveFile(src, dest, UIOption.AllDialogs, UICancelOption.DoNothing);
                return dest;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "이동 실패");
                return null;
            }
        }

        static string Unique(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string dir = System.IO.Path.GetDirectoryName(path);
            string name = System.IO.Path.GetFileNameWithoutExtension(path);
            string ext = System.IO.Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string c = System.IO.Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(c) && !Directory.Exists(c)) return c;
            }
            return path;
        }
    }
}
