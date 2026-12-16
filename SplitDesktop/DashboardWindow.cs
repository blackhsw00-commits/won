using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SplitDesktop
{
    public class DashboardWindow : Window
    {
        const int HistLen = 60;

        PerformanceCounter _cpu;
        readonly DispatcherTimer _timer;
        int _tick;

        readonly TextBlock _clock, _cpuText, _ramText, _netText, _procText;
        readonly ProgressBar _cpuBar, _ramBar;
        readonly Canvas _cpuCv, _netCv;
        readonly Polyline _cpuLine, _netLine;
        readonly List<double> _cpuHist = new List<double>();
        readonly List<double> _netHist = new List<double>();
        readonly List<Tuple<DriveInfo, TextBlock, ProgressBar>> _disks = new List<Tuple<DriveInfo, TextBlock, ProgressBar>>();
        readonly StackPanel _diskPanel = new StackPanel();

        long _lastRx, _lastTx;

        static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x4C, 0x9B, 0xFF));
        static readonly Brush Accent2 = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97));
        static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0xA0, 0xAA, 0xB8));

        public DashboardWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Left = 0; Top = 0; Width = 600; Height = 900;

            StackPanel sp = new StackPanel();
            Border root = new Border
            {
                Margin = new Thickness(14),
                Padding = new Thickness(22),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(0xB4, 0x0E, 0x12, 0x18)),
                Child = sp
            };
            Content = root;

            sp.Children.Add(T(Environment.MachineName, 20, Brushes.White, true));
            _clock = T("", 14, Dim, false);
            sp.Children.Add(_clock);

            // CPU
            sp.Children.Add(Section("CPU"));
            _cpuText = T("0 %", 34, Brushes.White, true);
            sp.Children.Add(_cpuText);
            _cpuBar = Bar(Accent);
            sp.Children.Add(_cpuBar);
            _cpuCv = Graph(out _cpuLine, Accent);
            sp.Children.Add(_cpuCv);

            // RAM
            sp.Children.Add(Section("메모리"));
            _ramText = T("", 16, Brushes.White, false);
            sp.Children.Add(_ramText);
            _ramBar = Bar(Accent2);
            sp.Children.Add(_ramBar);

            // 디스크
            sp.Children.Add(Section("디스크"));
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed))
            {
                TextBlock tb = T("", 14, Brushes.White, false);
                ProgressBar pb = Bar(Accent);
                pb.Margin = new Thickness(0, 2, 0, 10);
                _diskPanel.Children.Add(tb);
                _diskPanel.Children.Add(pb);
                _disks.Add(Tuple.Create(d, tb, pb));
            }
            sp.Children.Add(_diskPanel);

            // 네트워크
            sp.Children.Add(Section("네트워크"));
            _netText = T("", 16, Brushes.White, false);
            sp.Children.Add(_netText);
            _netCv = Graph(out _netLine, Accent2);
            sp.Children.Add(_netCv);

            // 프로세스
            sp.Children.Add(Section("메모리 상위 프로세스"));
            _procText = T("", 14, Brushes.White, false);
            sp.Children.Add(_procText);

            try { _cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total"); _cpu.NextValue(); }
            catch { _cpu = null; }
            ReadNet(out _lastRx, out _lastTx);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Tick();
            Loaded += (s, e) => { Tick(); _timer.Start(); };
            Closed += (s, e) => { _timer.Stop(); if (_cpu != null) _cpu.Dispose(); };
        }

        // ---------------- UI 헬퍼 ----------------
        static TextBlock T(string s, double size, Brush fg, bool bold)
        {
            return new TextBlock
            {
                Text = s,
                FontSize = size,
                Foreground = fg,
                FontFamily = new FontFamily("Segoe UI, Malgun Gothic"),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(0, 2, 0, 2)
            };
        }

        static TextBlock Section(string s)
        {
            TextBlock t = T(s, 13, Dim, true);
            t.Margin = new Thickness(0, 22, 0, 4);
            return t;
        }

        static ProgressBar Bar(Brush fg)
        {
            return new ProgressBar
            {
                Height = 8,
                Minimum = 0,
                Maximum = 100,
                Foreground = fg,
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 4, 0, 6)
            };
        }

        static Canvas Graph(out Polyline line, Brush stroke)
        {
            line = new Polyline { Stroke = stroke, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            Canvas cv = new Canvas
            {
                Height = 70,
                ClipToBounds = true,
                Margin = new Thickness(0, 6, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF))
            };
            cv.Children.Add(line);
            return cv;
        }

        static void Draw(Polyline pl, Canvas cv, List<double> hist, double max)
        {
            double w = cv.ActualWidth > 0 ? cv.ActualWidth : 300, h = cv.Height;
            PointCollection pts = new PointCollection();
            int n = hist.Count;
            for (int i = 0; i < n; i++)
            {
                double x = w - (n - 1 - i) * w / (HistLen - 1);
                double y = h - Math.Min(1, hist[i] / max) * h * 0.95 - 1;
                pts.Add(new Point(x, y));
            }
            pl.Points = pts;
        }

        static void Push(List<double> l, double v)
        {
            l.Add(v);
            if (l.Count > HistLen) l.RemoveAt(0);
        }

        static string Rate(double bps)
        {
            if (bps >= 1024 * 1024) return (bps / 1024 / 1024).ToString("0.0") + " MB/s";
            if (bps >= 1024) return (bps / 1024).ToString("0") + " KB/s";
            return bps.ToString("0") + " B/s";
        }

        static void ReadNet(out long rx, out long tx)
        {
            rx = 0; tx = 0;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPv4InterfaceStatistics st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
            }
            catch { }
        }

        // ---------------- 갱신 ----------------
        void Tick()
        {
            _tick++;
            _clock.Text = DateTime.Now.ToString("yyyy-MM-dd  HH:mm:ss");

            // CPU
            double cpu = 0;
            try { if (_cpu != null) cpu = Math.Min(100, _cpu.NextValue()); } catch { }
            _cpuText.Text = cpu.ToString("0") + " %";
            _cpuBar.Value = cpu;
            Push(_cpuHist, cpu);
            Draw(_cpuLine, _cpuCv, _cpuHist, 100);

            // RAM
            ulong total, avail;
            Native.GetMemory(out total, out avail);
            if (total > 0)
            {
                double used = total - avail;
                double pct = used / total * 100;
                _ramText.Text = (used / 1073741824.0).ToString("0.0") + " / " + (total / 1073741824.0).ToString("0.0") + " GB   (" + pct.ToString("0") + " %)";
                _ramBar.Value = pct;
            }

            // 네트워크
            long rx, tx;
            ReadNet(out rx, out tx);
            double down = Math.Max(0, rx - _lastRx), up = Math.Max(0, tx - _lastTx);
            _lastRx = rx; _lastTx = tx;
            _netText.Text = "↓ " + Rate(down) + "     ↑ " + Rate(up);
            Push(_netHist, down + up);
            Draw(_netLine, _netCv, _netHist, Math.Max(100 * 1024, _netHist.Max()));

            // 디스크 / 프로세스 (5초 주기)
            if (_tick % 5 == 1) UpdateDisks();
            if (_tick % 5 == 1) UpdateProcesses();
        }

        void UpdateDisks()
        {
            foreach (Tuple<DriveInfo, TextBlock, ProgressBar> d in _disks)
            {
                try
                {
                    if (!d.Item1.IsReady) continue;
                    double totalGb = d.Item1.TotalSize / 1073741824.0;
                    double freeGb = d.Item1.AvailableFreeSpace / 1073741824.0;
                    double pct = (totalGb - freeGb) / totalGb * 100;
                    d.Item2.Text = d.Item1.Name.TrimEnd('\\') + "   " + (totalGb - freeGb).ToString("0") + " / " + totalGb.ToString("0") + " GB   (" + pct.ToString("0") + " %)";
                    d.Item3.Value = pct;
                }
                catch { }
            }
        }

        void UpdateProcesses()
        {
            try
            {
                Process[] all = Process.GetProcesses();
                var top = all
                    .Select(p =>
                    {
                        try { return new { p.ProcessName, Mem = p.WorkingSet64 }; }
                        catch { return new { ProcessName = "", Mem = 0L }; }
                    })
                    .Where(x => x.ProcessName.Length > 0)
                    .GroupBy(x => x.ProcessName)
                    .Select(g => new { Name = g.Key, Mem = g.Sum(x => x.Mem) })
                    .OrderByDescending(x => x.Mem)
                    .Take(5)
                    .ToList();
                foreach (Process p in all) p.Dispose();
                _procText.Text = string.Join("\n", top.Select(x => x.Name + "   " + (x.Mem / 1048576.0).ToString("#,0") + " MB"));
            }
            catch { }
        }
    }
}
