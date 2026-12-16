using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using GomokuCore;
using Wpf = System.Windows.Controls;

namespace RevitGomokuAddin
{
    // ======================================================================
    // 설정
    // ======================================================================
    public enum RuleMode
    {
        Renju = 0,
        Taraguchi10 = 1
    }

    public sealed class GameSettings
    {
        public RuleMode Mode = RuleMode.Renju;
        public int Level = 3;                       // 1~5
        public int HumanColorChoice = 0;            // 렌주: 0=흑, 1=백, 2=랜덤
        public bool HumanIsOpener = true;           // 타라구치: true=3수를 제시하는 쪽(처음 흑), false=교환을 선택하는 쪽
        public string RapfiFolder = @"C:\RevitGomoku\Rapfi";
    }

    // ======================================================================
    // Win32: 커서 위치, 마우스 왼쪽 버튼, 창 영역
    // ======================================================================
    internal static class NativeInput
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        public static bool TryGetCursor(out int x, out int y)
        {
            POINT p;
            bool ok = GetCursorPos(out p);
            x = p.X;
            y = p.Y;
            return ok;
        }

        public static bool IsLeftButtonDown()
        {
            return (GetAsyncKeyState(0x01) & 0x8000) != 0;
        }

        /// <summary>왼쪽 버튼 상태. pressedSinceLastCall: 직전 호출 이후 한 번이라도 눌렸는지 (짧은 클릭 누락 방지).</summary>
        public static void ReadLeftButton(out bool down, out bool pressedSinceLastCall)
        {
            short s = GetAsyncKeyState(0x01);
            down = (s & 0x8000) != 0;
            pressedSinceLastCall = (s & 0x0001) != 0;
        }

        public static bool IsPointInWindow(IntPtr hwnd, int x, int y)
        {
            RECT r;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out r)) return false;
            return x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
        }
    }

    // ======================================================================
    // 화면 좌표 -> 판 격자 좌표 (평면도, 정사영 3D, 투시 3D 지원)
    // ======================================================================
    public static class ViewPicker
    {
        /// <summary>마지막 계산에서 사용한 뷰 영역 정보 (HUD 진단 줄용).</summary>
        public static string LastInfo = "";

        /// <summary>커서(화면 픽셀)에서 모델 공간으로 쏘는 광선. 커서가 활성 뷰 영역 밖이면 false.</summary>
        public static bool TryGetRay(UIDocument uidoc, int sx, int sy, out XYZ rayOrigin, out XYZ rayDir)
        {
            rayOrigin = null;
            rayDir = null;

            View view = uidoc.ActiveView;
            UIView uiv = uidoc.GetOpenUIViews().FirstOrDefault(uv => uv.ViewId == view.Id);
            if (uiv == null) { LastInfo = "UIView 없음"; return false; }

            var rect = uiv.GetWindowRectangle();
            LastInfo = "L" + rect.Left + " T" + rect.Top + " R" + rect.Right + " B" + rect.Bottom;
            if (sx < rect.Left || sx > rect.Right || sy < rect.Top || sy > rect.Bottom) return false;
            double rw = rect.Right - rect.Left;
            double rh = rect.Bottom - rect.Top;
            if (rw <= 0 || rh <= 0) return false;

            IList<XYZ> corners = uiv.GetZoomCorners();
            XYZ c0 = corners[0];
            XYZ c1 = corners[1];

            double fx = (sx - rect.Left) / rw;
            double fy = (sy - rect.Top) / rh;

            XYZ right = view.RightDirection;
            XYZ up = view.UpDirection;
            XYZ d = c1 - c0;
            XYZ p = c0 + right.Multiply(fx * d.DotProduct(right)) + up.Multiply((1.0 - fy) * d.DotProduct(up));

            var v3 = view as View3D;
            if (v3 != null && v3.IsPerspective)
            {
                XYZ eye = v3.GetOrientation().EyePosition;
                rayOrigin = eye;
                rayDir = (p - eye).Normalize();
            }
            else
            {
                rayOrigin = p;
                rayDir = view.ViewDirection.Negate();
            }
            return true;
        }

        public static bool IntersectZ(XYZ origin, XYZ dir, double z, out XYZ hit)
        {
            hit = null;
            if (Math.Abs(dir.Z) < 1e-9) return false;
            double t = (z - origin.Z) / dir.Z;
            hit = origin + dir.Multiply(t);
            return true;
        }
    }

    // ======================================================================
    // 애니메이션: 착수(낙하), 승리(상승+점멸), 패배(회색 반투명), 색 교환
    // ======================================================================
    public static class AnimationManager
    {
        /// <summary>돌을 위에서 약 0.15초 동안 떨어뜨린다. 애니메이션이 실패하면 단순 배치로 대체한다.</summary>
        public static ElementId DropStone(UIDocument uidoc, FamilySet fs, Level level, XYZ origin,
                                          int gx, int gy, int color, int variant)
        {
            try
            {
                return DropStoneAnimated(uidoc, fs, level, origin, gx, gy, color, variant);
            }
            catch (Exception ex)
            {
                GomokuLog.Write("DropStone 애니메이션 실패, 단순 배치로 대체: " + ex);
                Document d = uidoc.Document;
                using (var t = new Transaction(d, "Place stone"))
                {
                    t.Start();
                    ElementId pid = BoardPlacer.PlaceStone(d, fs, level, origin, gx, gy, color, variant);
                    t.Commit();
                    return pid;
                }
            }
        }

        private static bool _stoneBoxLogged;

        private static void LogStoneBox(Document doc, ElementId id)
        {
            if (_stoneBoxLogged) return;
            _stoneBoxLogged = true;
            try
            {
                Element e = doc.GetElement(id);
                BoundingBoxXYZ bb = e == null ? null : e.get_BoundingBox(null);
                GomokuLog.Write("첫 돌 BoundingBox: " + (bb == null ? "null (형상 없음 또는 비가시)" : bb.Min + " ~ " + bb.Max));
            }
            catch (Exception ex)
            {
                GomokuLog.Write("BoundingBox 확인 실패: " + ex.Message);
            }
        }

        private static ElementId DropStoneAnimated(UIDocument uidoc, FamilySet fs, Level level, XYZ origin,
                                                   int gx, int gy, int color, int variant)
        {
            Document doc = uidoc.Document;
            double lift = GomokuConstants.Ft(GomokuConstants.GridMm) * 0.8;
            ElementId id;

            using (var tg = new TransactionGroup(doc, "Place stone"))
            {
                tg.Start();

                using (var t = new Transaction(doc, "Spawn stone"))
                {
                    t.Start();
                    id = BoardPlacer.PlaceStone(doc, fs, level, origin, gx, gy, color, variant);
                    ElementTransformUtils.MoveElement(doc, id, new XYZ(0, 0, lift));
                    t.Commit();
                }

                var sw = Stopwatch.StartNew();
                const double duration = 0.15;
                double prevZ = lift;
                while (true)
                {
                    double s = Math.Min(1.0, sw.Elapsed.TotalSeconds / duration);
                    double z = lift * (1.0 - s * s);
                    using (var t = new Transaction(doc, "Drop"))
                    {
                        t.Start();
                        ElementTransformUtils.MoveElement(doc, id, new XYZ(0, 0, z - prevZ));
                        t.Commit();
                    }
                    prevZ = z;
                    uidoc.RefreshActiveView();
                    if (s >= 1.0) break;
                }

                tg.Assimilate();
            }
            LogStoneBox(doc, id);
            return id;
        }

        private static void MoveVertical(UIDocument uidoc, IList<ElementId> ids, double dz, double seconds)
        {
            Document doc = uidoc.Document;
            var sw = Stopwatch.StartNew();
            double prev = 0;
            while (true)
            {
                double s = Math.Min(1.0, sw.Elapsed.TotalSeconds / seconds);
                double z = dz * (1.0 - (1.0 - s) * (1.0 - s));
                using (var t = new Transaction(doc, "Move stones"))
                {
                    t.Start();
                    ElementTransformUtils.MoveElements(doc, ids, new XYZ(0, 0, z - prev));
                    t.Commit();
                }
                prev = z;
                uidoc.RefreshActiveView();
                if (s >= 1.0) break;
            }
        }

        /// <summary>돌을 위로 띄운 채로 둔다 (승리 연출).</summary>
        public static void RaiseStones(UIDocument uidoc, IList<ElementId> ids, double heightFt, double seconds)
        {
            if (ids == null || ids.Count == 0) return;
            using (var tg = new TransactionGroup(uidoc.Document, "Raise stones"))
            {
                tg.Start();
                MoveVertical(uidoc, ids, heightFt, seconds);
                tg.Assimilate();
            }
        }

        /// <summary>돌을 띄우고 재질(흑/백)을 바꾼 뒤 내려놓는다 (타라구치 색 교환 연출).</summary>
        public static void ColorSwap(UIDocument uidoc, IList<ElementId> ids, ElementId blackMat, ElementId whiteMat)
        {
            if (ids == null || ids.Count == 0) return;
            Document doc = uidoc.Document;
            double lift = GomokuConstants.Ft(GomokuConstants.GridMm) * 0.8;

            using (var tg = new TransactionGroup(doc, "Swap stone colors"))
            {
                tg.Start();
                MoveVertical(uidoc, ids, lift, 0.25);

                using (var t = new Transaction(doc, "Swap material"))
                {
                    t.Start();
                    foreach (ElementId id in ids)
                    {
                        Element e = doc.GetElement(id);
                        Parameter p = e == null ? null : e.LookupParameter(GomokuConstants.StoneMaterialParam);
                        if (p == null || p.IsReadOnly) continue;
                        p.Set(p.AsElementId() == blackMat ? whiteMat : blackMat);
                    }
                    t.Commit();
                }

                MoveVertical(uidoc, ids, -lift, 0.25);
                tg.Assimilate();
            }
        }

        /// <summary>그래픽 재정의. color==null 이면 재정의 해제.</summary>
        public static void SetOverride(Document doc, View view, IEnumerable<ElementId> ids, Color color, int transparency)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                if (color != null)
                {
                    ElementId solid = SolidFillId(doc);
                    if (solid != ElementId.InvalidElementId)
                    {
                        ogs.SetSurfaceForegroundPatternId(solid);
                        ogs.SetSurfaceForegroundPatternColor(color);
                    }
                    ogs.SetProjectionLineColor(color);
                    if (transparency > 0) ogs.SetSurfaceTransparency(transparency);
                }

                using (var t = new Transaction(doc, "Gomoku overrides"))
                {
                    t.Start();
                    foreach (ElementId id in ids) view.SetElementOverrides(id, ogs);
                    t.Commit();
                }
            }
            catch (Exception)
            {
                // 뷰 템플릿이 재정의를 막는 경우 등은 무시
            }
        }

        /// <summary>유령 돌 기본 표시: 면은 완전 투명, 윤곽선은 판 색에 묻히게 한다.</summary>
        public static OverrideGraphicSettings GhostBase()
        {
            var ogs = new OverrideGraphicSettings();
            Color edge = new Color(214, 170, 100);
            ogs.SetSurfaceTransparency(100);
            ogs.SetProjectionLineColor(edge);
            ogs.SetProjectionLineWeight(1);
            ogs.SetCutLineColor(edge);
            return ogs;
        }

        /// <summary>유령 돌 상태 표시(금수=빨강, 후보=파랑 등): 단색 반투명.</summary>
        public static OverrideGraphicSettings GhostState(Document doc, Color color, int transparency)
        {
            var ogs = new OverrideGraphicSettings();
            ElementId solid = SolidFillId(doc);
            if (solid != ElementId.InvalidElementId)
            {
                ogs.SetSurfaceForegroundPatternId(solid);
                ogs.SetSurfaceForegroundPatternColor(color);
            }
            ogs.SetProjectionLineColor(color);
            ogs.SetSurfaceTransparency(transparency);
            return ogs;
        }

        /// <summary>3D/평면 뷰(템플릿 제외) 전체에 유령 돌 기본 표시를 적용 (트랜잭션 안에서 호출).</summary>
        public static void ApplyGhostBase(Document doc, IEnumerable<ElementId> ids)
        {
            List<ElementId> list = ids.ToList();
            OverrideGraphicSettings ogs = GhostBase();
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (v.IsTemplate) continue;
                if (!(v is View3D) && !(v is ViewPlan)) continue;
                try
                {
                    foreach (ElementId id in list) v.SetElementOverrides(id, ogs);
                }
                catch (Exception)
                {
                    // 뷰 템플릿이 재정의를 막는 뷰는 건너뜀
                }
            }
        }

        private static ElementId SolidFillId(Document doc)
        {
            foreach (FillPatternElement fpe in new FilteredElementCollector(doc)
                         .OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>())
            {
                FillPattern fp = fpe.GetFillPattern();
                if (fp != null && fp.IsSolidFill && fp.Target == FillPatternTarget.Drafting) return fpe.Id;
            }
            return ElementId.InvalidElementId;
        }
    }

    // ======================================================================
    // 항복 연출 (판 뒤집기): DirectContext3D 메시만 사용, 트랜잭션 없음
    // ======================================================================
    public sealed class FlipAnimation
    {
        public const double DurationSec = 1.2;
        private const double HoldSec = 0.4;
        private const double Gravity = 28.0;   // ft/s^2

        private sealed class StoneState
        {
            public DrawItem Item;
            public XYZ P0;
            public XYZ V;
            public XYZ Axis;
            public double Omega;
        }

        private static MeshData _boardMesh;
        private static MeshData _stoneMesh;

        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly XYZ _origin;
        private readonly double _halfBoard;
        private readonly double _groundZ;
        private readonly DrawItem _board;
        private readonly List<StoneState> _stones = new List<StoneState>();

        public List<DrawItem> Items { get; private set; }
        public bool Finished { get; private set; }

        public FlipAnimation(IList<KeyValuePair<GridPoint, int>> stones, XYZ origin, Random rng)
        {
            double g = GomokuConstants.Ft(GomokuConstants.GridMm);
            double thick = GomokuConstants.Ft(GomokuConstants.BoardThicknessMm);
            _origin = origin;
            _halfBoard = 7 * g + GomokuConstants.Ft(GomokuConstants.MarginMm);
            _groundZ = -thick;

            if (_boardMesh == null)
                _boardMesh = MeshFactory.Box(0, 0, _halfBoard, _halfBoard, 0, -thick, 0);
            if (_stoneMesh == null)
                _stoneMesh = MeshFactory.StoneCap(
                    GomokuConstants.Ft(GomokuConstants.StoneDiameterMm) / 2.0,
                    GomokuConstants.Ft(GomokuConstants.StoneThicknessMm), 20, 4);

            Items = new List<DrawItem>();
            _board = new DrawItem
            {
                Mesh = _boardMesh,
                Color = new Color(214, 170, 100),
                Transform = Transform.CreateTranslation(origin)
            };
            Items.Add(_board);

            foreach (KeyValuePair<GridPoint, int> kv in stones)
            {
                XYZ p0 = new XYZ((kv.Key.X - 7) * g, -(kv.Key.Y - 7) * g, 0);
                XYZ v = new XYZ(
                    (rng.NextDouble() - 0.5) * 4.0 + p0.X * 0.8,
                    (rng.NextDouble() - 0.2) * 4.0 + p0.Y * 0.8 + 2.0,
                    7.0 + rng.NextDouble() * 6.0);
                XYZ axis = new XYZ(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
                if (axis.GetLength() < 1e-3) axis = XYZ.BasisX;
                axis = axis.Normalize();

                var item = new DrawItem
                {
                    Mesh = _stoneMesh,
                    Color = kv.Value == Stone.Black ? new Color(28, 28, 30) : new Color(240, 238, 230),
                    Transform = Transform.CreateTranslation(origin + p0)
                };
                Items.Add(item);
                _stones.Add(new StoneState
                {
                    Item = item,
                    P0 = p0,
                    V = v,
                    Axis = axis,
                    Omega = 4.0 + rng.NextDouble() * 8.0
                });
            }
        }

        /// <summary>경과 시간에 맞춰 모든 Transform 갱신 (렌더 스레드와는 참조 교체로만 공유).</summary>
        public void Update()
        {
            double t = _sw.Elapsed.TotalSeconds;
            double s = Math.Min(1.0, t / DurationSec);
            double ease = s * s * (3.0 - 2.0 * s);

            // 플레이어 쪽 가장자리(-Y)를 축으로 180도 회전
            Transform rot = Transform.CreateRotationAtPoint(XYZ.BasisX, Math.PI * ease, new XYZ(0, -_halfBoard, 0));
            _board.Transform = Transform.CreateTranslation(_origin).Multiply(rot);

            double tt = Math.Min(t, DurationSec + HoldSec);
            foreach (StoneState st in _stones)
            {
                double x = st.P0.X + st.V.X * tt;
                double y = st.P0.Y + st.V.Y * tt;
                double z = st.P0.Z + st.V.Z * tt - 0.5 * Gravity * tt * tt;
                if (z < _groundZ) z = _groundZ;

                Transform spin = Transform.CreateRotationAtPoint(st.Axis, st.Omega * tt, XYZ.Zero);
                st.Item.Transform = Transform.CreateTranslation(_origin + new XYZ(x, y, z)).Multiply(spin);
            }

            if (t >= DurationSec + HoldSec) Finished = true;
        }
    }

    // ======================================================================
    // HUD: 모달리스 WPF 창 (XAML 없이 코드로 구성)
    // ======================================================================
    public sealed class HudWindow : Window
    {
        private readonly Wpf.ComboBox _modeBox = new Wpf.ComboBox();
        private readonly Wpf.Slider _levelSlider = new Wpf.Slider();
        private readonly Wpf.TextBlock _levelLabel = new Wpf.TextBlock();
        private readonly Wpf.ComboBox _colorBox = new Wpf.ComboBox();
        private readonly Wpf.ComboBox _roleBox = new Wpf.ComboBox();
        private readonly Wpf.Button _startBtn = new Wpf.Button();
        private readonly Wpf.Button _resetBtn = new Wpf.Button();
        private readonly Wpf.Button _surrenderBtn = new Wpf.Button();
        private readonly System.Windows.Shapes.Ellipse _dot = new System.Windows.Shapes.Ellipse();
        private readonly Wpf.TextBlock _status = new Wpf.TextBlock();
        private readonly Wpf.TextBlock _info = new Wpf.TextBlock();
        private readonly Wpf.TextBlock _debug = new Wpf.TextBlock();
        private readonly Wpf.StackPanel _promptPanel = new Wpf.StackPanel();

        public event Action StartRequested;
        public event Action ResetRequested;
        public event Action SurrenderRequested;
        public event Action<string> PromptChosen;

        private static System.Windows.Media.Brush Br(byte a, byte r, byte g, byte b)
        {
            var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        private static Wpf.TextBlock Label(string text)
        {
            return new Wpf.TextBlock
            {
                Text = text,
                Foreground = Br(255, 190, 196, 206),
                FontSize = 11,
                Margin = new Thickness(0, 8, 0, 2)
            };
        }

        public HudWindow()
        {
            Title = "Gomoku";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 80;
            Top = 160;

            var panel = new Wpf.StackPanel { Width = 270 };

            var header = new Wpf.TextBlock
            {
                Text = "GOMOKU  (헤더를 끌어 이동 / X: 닫기)",
                Foreground = Br(255, 235, 235, 240),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            header.MouseLeftButtonDown += (s, e) =>
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            };
            var closeBtn = new Wpf.Button { Content = "X", Width = 22, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right };
            closeBtn.Click += (s, e) => Close();
            var headRow = new Wpf.DockPanel();
            Wpf.DockPanel.SetDock(closeBtn, Wpf.Dock.Right);
            headRow.Children.Add(closeBtn);
            headRow.Children.Add(header);
            panel.Children.Add(headRow);

            panel.Children.Add(Label("규칙"));
            _modeBox.Items.Add("렌주");
            _modeBox.Items.Add("타라구치-10");
            _modeBox.SelectedIndex = 0;
            _modeBox.SelectionChanged += (s, e) => ApplyModeEnable();
            panel.Children.Add(_modeBox);

            panel.Children.Add(Label("AI 난이도 (1 쉬움 ~ 5 어려움)"));
            _levelSlider.Minimum = 1;
            _levelSlider.Maximum = 5;
            _levelSlider.Value = 3;
            _levelSlider.TickFrequency = 1;
            _levelSlider.IsSnapToTickEnabled = true;
            _levelSlider.ValueChanged += (s, e) => _levelLabel.Text = "레벨 " + (int)_levelSlider.Value;
            _levelLabel.Text = "레벨 3";
            _levelLabel.Foreground = Br(255, 235, 235, 240);
            panel.Children.Add(_levelSlider);
            panel.Children.Add(_levelLabel);

            panel.Children.Add(Label("내 돌 (렌주)"));
            _colorBox.Items.Add("흑 (선공)");
            _colorBox.Items.Add("백 (후공)");
            _colorBox.Items.Add("랜덤");
            _colorBox.SelectedIndex = 0;
            panel.Children.Add(_colorBox);

            panel.Children.Add(Label("내 역할 (타라구치-10)"));
            _roleBox.Items.Add("오프닝 제시 (3수 배치)");
            _roleBox.Items.Add("교환 선택");
            _roleBox.SelectedIndex = 0;
            panel.Children.Add(_roleBox);

            var btnRow = new Wpf.StackPanel { Orientation = Wpf.Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            _startBtn.Content = "시작";
            _resetBtn.Content = "초기화";
            _surrenderBtn.Content = "항복 (판 뒤집기)";
            foreach (Wpf.Button b in new[] { _startBtn, _resetBtn, _surrenderBtn })
            {
                b.Padding = new Thickness(8, 3, 8, 3);
                b.Margin = new Thickness(0, 0, 6, 0);
                btnRow.Children.Add(b);
            }
            _startBtn.Click += (s, e) => { var h = StartRequested; if (h != null) h(); };
            _resetBtn.Click += (s, e) => { var h = ResetRequested; if (h != null) h(); };
            _surrenderBtn.Click += (s, e) => { var h = SurrenderRequested; if (h != null) h(); };
            panel.Children.Add(btnRow);

            var statusRow = new Wpf.StackPanel { Orientation = Wpf.Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            _dot.Width = 16;
            _dot.Height = 16;
            _dot.Margin = new Thickness(0, 2, 8, 0);
            _dot.Fill = Br(255, 120, 120, 120);
            _dot.Stroke = Br(255, 220, 220, 220);
            _status.Foreground = Br(255, 245, 245, 250);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.MaxWidth = 230;
            _status.Text = "시작을 누르세요.";
            statusRow.Children.Add(_dot);
            statusRow.Children.Add(_status);
            panel.Children.Add(statusRow);

            _info.Foreground = Br(255, 170, 178, 190);
            _info.FontSize = 11;
            _info.TextWrapping = TextWrapping.Wrap;
            _info.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(_info);

            _debug.Foreground = Br(255, 130, 200, 160);
            _debug.FontSize = 10;
            _debug.TextWrapping = TextWrapping.Wrap;
            _debug.MaxWidth = 250;
            _debug.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(_debug);

            _promptPanel.Margin = new Thickness(0, 8, 0, 0);
            _promptPanel.Visibility = System.Windows.Visibility.Collapsed;
            panel.Children.Add(_promptPanel);

            var root = new Wpf.Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Background = Br(0xE6, 0x1E, 0x22, 0x28),
                BorderBrush = Br(255, 0x50, 0x58, 0x66),
                BorderThickness = new Thickness(1),
                Child = panel
            };
            Content = root;

            ApplyModeEnable();
        }

        private void ApplyModeEnable()
        {
            bool tara = _modeBox.SelectedIndex == 1;
            _colorBox.IsEnabled = !tara;
            _roleBox.IsEnabled = tara;
        }

        public void ReadSettings(GameSettings s)
        {
            s.Mode = _modeBox.SelectedIndex == 1 ? RuleMode.Taraguchi10 : RuleMode.Renju;
            s.Level = (int)_levelSlider.Value;
            s.HumanColorChoice = Math.Max(0, _colorBox.SelectedIndex);
            s.HumanIsOpener = _roleBox.SelectedIndex != 1;
        }

        public void SetStatus(string text)
        {
            _status.Text = text;
        }

        public void SetInfo(string text)
        {
            _info.Text = text ?? "";
        }

        public void SetDebug(string text)
        {
            _debug.Text = text ?? "";
        }

        /// <summary>돌 색(1=흑, 2=백, 그 외=회색)으로 차례 표시 원 색 지정.</summary>
        public void SetTurn(int stoneColor)
        {
            if (stoneColor == 1) _dot.Fill = Br(255, 20, 20, 22);
            else if (stoneColor == 2) _dot.Fill = Br(255, 245, 243, 235);
            else _dot.Fill = Br(255, 120, 120, 120);
        }

        public void ShowPrompt(string title, IList<KeyValuePair<string, string>> buttons)
        {
            _promptPanel.Children.Clear();
            _promptPanel.Children.Add(new Wpf.TextBlock
            {
                Text = title,
                Foreground = Br(255, 255, 224, 140),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 250,
                Margin = new Thickness(0, 0, 0, 4)
            });

            var row = new Wpf.StackPanel { Orientation = Wpf.Orientation.Horizontal };
            foreach (KeyValuePair<string, string> kv in buttons)
            {
                var b = new Wpf.Button
                {
                    Content = kv.Value,
                    Tag = kv.Key,
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 6, 0)
                };
                b.Click += (s, e) =>
                {
                    var h = PromptChosen;
                    if (h != null) h((string)((Wpf.Button)s).Tag);
                };
                row.Children.Add(b);
            }
            _promptPanel.Children.Add(row);
            _promptPanel.Visibility = System.Windows.Visibility.Visible;
        }

        public void HidePrompt()
        {
            _promptPanel.Children.Clear();
            _promptPanel.Visibility = System.Windows.Visibility.Collapsed;
        }
    }

    // ======================================================================
    // 게임 컨트롤러: 입력(Idling 폴링) + 상태 진행 + Revit 요소/오버레이 갱신
    // ======================================================================
    public sealed class GameController
    {
        private enum GameState { Idle, Opening, Playing, Over, Flipping }
        private enum InputKind { None, Place, Candidate }

        private static MeshData _hoverMesh;
        private static MeshData _xMesh;
        private static MeshData _markerMesh;

        public static GameController Current { get; private set; }

        private readonly UIApplication _uiapp;
        private readonly UIDocument _uidoc;
        private readonly Document _doc;
        private readonly HudWindow _hud;
        private readonly IntPtr _hudHandle;
        private readonly GameSettings _settings = new GameSettings();
        private readonly Random _rng = new Random();
        private readonly EventHandler<IdlingEventArgs> _idlingHandler;
        private bool _disposed;

        // Revit 쪽
        private FamilySet _fs;
        private Level _level;
        private XYZ _origin;
        private readonly Dictionary<int, ElementId> _stoneIds = new Dictionary<int, ElementId>();

        // 게임 상태
        private GameState _state = GameState.Idle;
        private BoardState _board = new BoardState();
        private TaraguchiStateMachine _tara;
        private OpeningInfo _currentOpening;
        private int _humanColorRenju = Stone.Black;
        private int _turnColor = Stone.Black;

        // AI / 엔진
        private DifficultyEngine _engine;
        private Task<KeyValuePair<DifficultyEngine, string>> _engineTask;
        private Stopwatch _engineWait;
        private DifficultyEngine _fallbackEngine;
        private CancellationTokenSource _cts = new CancellationTokenSource();
        private Task<Action> _aiJob;

        // 입력/오버레이
        private bool _prevLeft;
        private int _clickCount;
        private bool _tickLogged;
        private Dictionary<int, ElementId> _ghostByCell = new Dictionary<int, ElementId>();
        private readonly Dictionary<int, int> _ghostCell = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _ghostState = new Dictionary<int, int>();
        private int _ghostSyncVer = -1;
        private string _dbgInput = "";
        private int _dbgTick;
        private int _hoverGx = -1;
        private int _hoverGy = -1;
        private string _overlayKey = "";
        private List<ForbiddenPoint> _forbidden = new List<ForbiddenPoint>();
        private int _forbiddenVersion;
        private readonly List<GridPoint> _draft = new List<GridPoint>();
        private int _draftVersion;
        private OpeningPhase? _promptPhase;

        // 종료/연출
        private List<ElementId> _flashIds = new List<ElementId>();
        private Stopwatch _flashSw;
        private int _flashStep;
        private FlipAnimation _flip;
        private int _flipRenderStart;

        // ---------------- 생성/종료 ----------------

        public static void Launch(UIApplication uiapp)
        {
            UIDocument ud = uiapp.ActiveUIDocument;
            if (ud == null) throw new InvalidOperationException("열려 있는 프로젝트가 없습니다.");
            if (ud.Document.IsFamilyDocument) throw new InvalidOperationException("프로젝트 파일에서 실행하세요.");

            if (GomokuDirectServer.Instance == null)
            {
                try { GomokuDirectServer.Register(); } catch (Exception) { }
            }

            if (Current != null && !Current._disposed)
            {
                Current._hud.Activate();
                return;
            }
            Current = new GameController(uiapp);
        }

        private GameController(UIApplication uiapp)
        {
            _uiapp = uiapp;
            _uidoc = uiapp.ActiveUIDocument;
            _doc = _uidoc.Document;

            if (_hoverMesh == null)
            {
                _hoverMesh = MeshFactory.StoneCap(
                    GomokuConstants.Ft(GomokuConstants.StoneDiameterMm) / 2.0,
                    GomokuConstants.Ft(GomokuConstants.StoneThicknessMm), 24, 5);
                double g = GomokuConstants.Ft(GomokuConstants.GridMm);
                _xMesh = MeshFactory.XMark(g * 0.6, g * 0.1, GomokuConstants.Ft(4.0));
                _markerMesh = MeshFactory.Cylinder(g * 0.3, 0, GomokuConstants.Ft(5.0), 20);
            }

            _hud = new HudWindow();
            var helper = new WindowInteropHelper(_hud);
            helper.Owner = uiapp.MainWindowHandle;
            _hud.Show();
            _hudHandle = helper.Handle;

            _hud.StartRequested += () => App.Actions.Enqueue(StartGame);
            _hud.ResetRequested += () => App.Actions.Enqueue(app => ResetBoard());
            _hud.SurrenderRequested += () => App.Actions.Enqueue(app => Surrender());
            _hud.PromptChosen += HandlePrompt;
            _hud.Closed += (s, e) => Dispose();

            App.Actions.ErrorOccurred += OnActionError;

            _idlingHandler = OnIdling;
            _uiapp.Idling += _idlingHandler;
        }

        private void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _uiapp.Idling -= _idlingHandler; } catch (Exception) { }
            App.Actions.ErrorOccurred -= OnActionError;
            CancelJobs();

            GomokuDirectServer srv = GomokuDirectServer.Instance;
            if (srv != null) srv.ClearAll();

            if (_engine != null) { try { _engine.Dispose(); } catch (Exception) { } }
            if (Current == this) Current = null;
        }

        private int _errorCount;

        private void HandleError(Exception ex)
        {
            GomokuLog.Write("[Game] " + ex);
            _errorCount++;
            string msg = "오류: " + ex.Message;
            if (_errorCount >= 3)
            {
                CancelJobs();
                if (_state == GameState.Opening || _state == GameState.Playing) _state = GameState.Idle;
                msg += "\n게임을 중단했습니다. gomoku.log 를 확인하세요.";
            }
            _hud.SetStatus(msg);
        }

        private void OnActionError(Exception ex)
        {
            GomokuLog.Write("[Action] " + ex);
            if (_disposed) return;
            _hud.SetStatus("오류: " + ex.Message);
            if (_state == GameState.Flipping) _state = GameState.Idle;
        }

        private void CancelJobs()
        {
            try { _cts.Cancel(); } catch (Exception) { }
            _cts = new CancellationTokenSource();
            _aiJob = null;
        }

        // ---------------- 도우미 ----------------

        private static string ColorName(int color)
        {
            return color == Stone.Black ? "흑" : "백";
        }

        private int HumanColor
        {
            get
            {
                if (_settings.Mode == RuleMode.Taraguchi10 && _tara != null)
                    return _tara.BlackPlayer == 0 ? Stone.Black : Stone.White;
                return _humanColorRenju;
            }
        }

        private static double ErrorMargin(int level)
        {
            double[] m = { 0.20, 0.15, 0.10, 0.05, 0.0 };
            return m[Math.Max(1, Math.Min(5, level)) - 1];
        }

        private string EngineStatusText;

        // ---------------- 시작 / 초기화 / 항복 (ExternalEvent 안에서 실행) ----------------

        private void StartGame(UIApplication app)
        {
            if (_disposed) return;

            CancelJobs();
            _errorCount = 0;
            ClearOverlay();
            _hud.HidePrompt();
            _hud.ReadSettings(_settings);

            GomokuLog.Write("StartGame: EnsureFamilies");
            FamilyBuilder.EnsureFamilies(app.Application, false);
            GomokuLog.Write("StartGame: LoadFamilies");
            BoardPlacer.LoadFamilies(_doc);
            GomokuLog.Write("StartGame: Place");

            _level = BoardPlacer.ResolveLevel(_doc);
            _origin = new XYZ(0, 0, _level.Elevation);
            GomokuDirectServer srv = GomokuDirectServer.Instance;
            if (srv != null) srv.SetBounds(_origin, 60.0);

            List<ElementId> boardIds = null;
            Dictionary<int, ElementId> ghostMap = null;
            using (var t = new Transaction(_doc, "Gomoku New Game"))
            {
                t.Start();
                BoardPlacer.ClearAll(_doc);
                _fs = BoardPlacer.GetFamilySet(_doc);
                BoardPlacer.EnsureMaterials(_doc, _fs);
                boardIds = BoardPlacer.PlaceBoard(_doc, _fs, _level, _origin);
                ghostMap = BoardPlacer.PlaceGhosts(_doc, _fs, _level, _origin);
                AnimationManager.ApplyGhostBase(_doc, ghostMap.Values);
                t.Commit();
            }
            if (boardIds != null && boardIds.Count > 0) _uidoc.ShowElements(boardIds[0]);

            _stoneIds.Clear();
            SetGhostMaps(ghostMap);
            _flashIds = new List<ElementId>();
            _flip = null;
            _forbidden = new List<ForbiddenPoint>();
            _forbiddenVersion++;
            _draft.Clear();
            _draftVersion++;
            _promptPhase = null;
            _currentOpening = null;
            _tara = null;
            _board = new BoardState();

            _engineWait = null;
            _fallbackEngine = null;
            StartEngineAsync();

            if (_settings.Mode == RuleMode.Renju)
            {
                int pick = _settings.HumanColorChoice;
                if (pick == 2) pick = _rng.Next(2);
                _humanColorRenju = pick == 0 ? Stone.Black : Stone.White;
                _turnColor = Stone.Black;
                _state = GameState.Playing;
                _hud.SetInfo("렌주 룰, 당신은 " + ColorName(_humanColorRenju));

                // 흑 첫 수는 항상 천원(중앙)에 자동 착수
                ApplyMove(BoardState.Size / 2, BoardState.Size / 2, Stone.Black);
            }
            else
            {
                StartTaraguchi();
            }

            RefreshForbidden();
            UpdateHud();
            UpdateOverlay(true);
        }

        private void StartEngineAsync()
        {
            if (_engine != null)
            {
                DifficultyEngine old = _engine;
                _engine = null;
                Task.Run(() => { try { old.Dispose(); } catch (Exception) { } });
            }

            string folder = _settings.RapfiFolder;
            int level = _settings.Level;
            _engineTask = Task.Run(() =>
            {
                string status;
                DifficultyEngine e = EngineFactory.Create(folder, level, new Random(), out status);
                return new KeyValuePair<DifficultyEngine, string>(e, status);
            });
        }

        private void StartTaraguchi()
        {
            string csv = Path.Combine(GomokuConstants.DataFolder, "openings.csv");
            List<OpeningInfo> book = OpeningBook.LoadOrCreate(csv);
            var selector = new WeightedOpeningSelector(book, 0.1);
            OpeningInfo opening = selector.Pick(_rng);
            int transform = WeightedOpeningSelector.PickTransform(_rng);

            _tara = new TaraguchiStateMachine(_settings.HumanIsOpener ? 0 : 1);
            string err;
            if (!OpeningApplier.Apply(_tara, opening, transform, out err))
                throw new InvalidOperationException("오프닝 적용 실패: " + err);

            _board = _tara.Board;
            _currentOpening = opening;
            _state = GameState.Opening;

            GridPoint[] stones = opening.GetStones(transform);
            int[] colors = { Stone.Black, Stone.White, Stone.Black };
            for (int i = 0; i < 3; i++) DropStone(stones[i].X, stones[i].Y, colors[i]);

            _hud.SetInfo("타라구치-10, 오프닝 " + opening.Id + " (흑 승률 "
                + (opening.BlackWinRate * 100.0).ToString("0") + "%"
                + (opening.Evaluated ? "" : ", 미평가") + "), 당신은 "
                + ColorName(HumanColor));
        }

        private void ResetBoard()
        {
            if (_disposed) return;
            CancelJobs();
            ClearOverlay();
            _hud.HidePrompt();

            if (_fs != null && _origin != null)
            {
                using (var t = new Transaction(_doc, "Gomoku Reset"))
                {
                    t.Start();
                    BoardPlacer.ClearAll(_doc);
                    BoardPlacer.PlaceBoard(_doc, _fs, _level, _origin);
                    t.Commit();
                }
            }

            _stoneIds.Clear();
            SetGhostMaps(null);
            _flashIds = new List<ElementId>();
            _flip = null;
            _forbidden = new List<ForbiddenPoint>();
            _forbiddenVersion++;
            _draft.Clear();
            _promptPhase = null;
            _tara = null;
            _currentOpening = null;
            _board = new BoardState();
            _state = GameState.Idle;
            UpdateHud();
        }

        private void Surrender()
        {
            if (_disposed) return;
            if (_state != GameState.Playing && _state != GameState.Opening) return;

            CancelJobs();
            _hud.HidePrompt();
            _promptPhase = null;

            // 2D 뷰였다면 3D 뷰로 전환
            View3D v3 = FindOr3DView();
            if (_uidoc.ActiveView.Id != v3.Id) _uidoc.ActiveView = v3;

            // 현재 돌 기록 후 실제 요소 삭제, 같은 모양의 임시 메시로 대체
            var stones = new List<KeyValuePair<GridPoint, int>>();
            for (int y = 0; y < BoardState.Size; y++)
            {
                for (int x = 0; x < BoardState.Size; x++)
                {
                    int c = _board.Get(x, y);
                    if (c == Stone.Black || c == Stone.White)
                        stones.Add(new KeyValuePair<GridPoint, int>(new GridPoint(x, y), c));
                }
            }

            using (var t = new Transaction(_doc, "Gomoku Table Flip"))
            {
                t.Start();
                BoardPlacer.ClearAll(_doc);
                t.Commit();
            }
            _stoneIds.Clear();
            SetGhostMaps(null);

            ClearOverlay();
            _flip = new FlipAnimation(stones, _origin, _rng);
            GomokuDirectServer srv = GomokuDirectServer.Instance;
            if (srv != null) srv.SetLayer("flip", _flip.Items);
            _flipRenderStart = srv == null ? -1 : srv.RenderCount;

            _state = GameState.Flipping;
            _hud.SetStatus("항복: 판을 뒤집었습니다.");
            _hud.SetTurn(0);
        }

        private View3D FindOr3DView()
        {
            List<View3D> all = new FilteredElementCollector(_doc).OfClass(typeof(View3D))
                .Cast<View3D>().Where(v => !v.IsTemplate).ToList();
            View3D v3 = all.FirstOrDefault(v => v.Name == "{3D}") ?? all.FirstOrDefault();
            if (v3 != null) return v3;

            ViewFamilyType vft = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>().FirstOrDefault(x => x.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) throw new InvalidOperationException("3D 뷰 타입을 찾지 못했습니다.");

            using (var t = new Transaction(_doc, "Create 3D view"))
            {
                t.Start();
                v3 = View3D.CreateIsometric(_doc, vft.Id);
                t.Commit();
            }
            return v3;
        }

        // ---------------- Idling 틱 ----------------

        private void OnIdling(object sender, IdlingEventArgs e)
        {
            if (_disposed) return;
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                HandleError(ex);
            }

            if (_state != GameState.Idle) e.SetRaiseWithoutDelay();
        }

        private void Tick()
        {
            UIDocument active = _uiapp.ActiveUIDocument;
            if (active == null) return;
            if (!ReferenceEquals(active.Document, _doc) && active.Document.Title != _doc.Title) return;

            if (!_tickLogged)
            {
                _tickLogged = true;
                GomokuLog.Write("Tick 시작 (Idling 동작 확인)");
            }

            TickEngine();

            if (_state == GameState.Flipping)
            {
                TickFlip();
                return;
            }

            TickFlash();

            bool clicked;
            int gx;
            int gy;
            PollInput(out clicked, out gx, out gy);
            if (gx != _hoverGx || gy != _hoverGy)
            {
                _hoverGx = gx;
                _hoverGy = gy;
            }

            UpdateDebug();

            TickAiJob();

            if (_state == GameState.Opening) PumpOpening(clicked, gx, gy);
            else if (_state == GameState.Playing) PumpPlaying(clicked, gx, gy);

            SyncGhostColors();
            UpdateOverlay(false);
        }

        private void UpdateDebug()
        {
            if (Environment.TickCount - _dbgTick < 250) return;
            _dbgTick = Environment.TickCount;

            GomokuDirectServer srv = GomokuDirectServer.Instance;
            int color;
            InputKind kind = CurrentInput(out color);
            string allowed = "-";
            if (kind != InputKind.None && _hoverGx >= 0 && _board != null)
                allowed = IsAllowed(kind, color, _hoverGx, _hoverGy) ? "가능" : "불가";

            _hud.SetDebug("입력: " + _dbgInput + " | 클릭 " + _clickCount
                + " | 착수 " + (kind == InputKind.None ? "대기아님" : allowed)
                + " | 점 " + _ghostByCell.Count
                + " | DC3D " + (srv == null ? "미등록" : srv.RenderCount.ToString()));
        }

        private void TickEngine()
        {
            if (_engine == null && _engineTask != null && _engineTask.IsCompleted)
            {
                if (_engineTask.IsFaulted)
                {
                    _hud.SetStatus("엔진 생성 실패: " + _engineTask.Exception.GetBaseException().Message);
                }
                else
                {
                    _engine = _engineTask.Result.Key;
                    EngineStatusText = _engineTask.Result.Value;
                    _hud.SetInfo(_hudInfoBase() + "\n" + EngineStatusText);
                }
                _engineTask = null;
            }
        }

        private string _hudInfoBase()
        {
            if (_settings.Mode == RuleMode.Renju) return "렌주 룰, 당신은 " + ColorName(HumanColor);
            return "타라구치-10, 당신은 " + ColorName(HumanColor);
        }

        private void TickAiJob()
        {
            if (_aiJob == null || !_aiJob.IsCompleted) return;

            Task<Action> job = _aiJob;
            _aiJob = null;
            if (job.IsCanceled) return;
            if (job.IsFaulted)
            {
                HandleError(job.Exception.GetBaseException());
                return;
            }

            try
            {
                job.Result();
                _errorCount = 0;
            }
            catch (Exception ex)
            {
                HandleError(ex);
            }
        }

        private void TickFlip()
        {
            if (_flip == null)
            {
                _state = GameState.Idle;
                return;
            }

            _flip.Update();
            _uidoc.RefreshActiveView();

            if (!_flip.Finished) return;

            GomokuDirectServer srv = GomokuDirectServer.Instance;
            if (srv != null) srv.ClearLayer("flip");
            string flipNote = "";
            if (srv == null) flipNote = "DirectContext3D 서버가 등록되지 않았습니다.";
            else if (srv.RenderCount == _flipRenderStart) flipNote = "뒤집기 화면이 렌더링되지 않았습니다 (DirectContext3D).";
            GomokuLog.Write("Flip 종료: RenderCount " + _flipRenderStart + " -> " + (srv == null ? -1 : srv.RenderCount)
                + " " + flipNote);
            _flip = null;

            using (var t = new Transaction(_doc, "Gomoku Reset after flip"))
            {
                t.Start();
                BoardPlacer.PlaceBoard(_doc, _fs, _level, _origin);
                t.Commit();
            }

            _tara = null;
            _board = new BoardState();
            _state = GameState.Idle;
            UpdateHud();
            _hud.SetStatus("판이 초기화되었습니다. 시작을 누르세요." + (flipNote.Length > 0 ? "\n" + flipNote : ""));
            _uidoc.RefreshActiveView();
        }

        private void TickFlash()
        {
            if (_state != GameState.Over || _flashIds.Count == 0 || _flashSw == null) return;
            if (_flashStep > 12) return;
            if (_flashSw.ElapsedMilliseconds < (_flashStep + 1) * 250L) return;

            Color gold = new Color(255, 200, 40);
            if (_flashStep < 12)
            {
                bool on = _flashStep % 2 == 0;
                AnimationManager.SetOverride(_doc, _doc.ActiveView, _flashIds, on ? gold : null, 0);
            }
            else
            {
                AnimationManager.SetOverride(_doc, _doc.ActiveView, _flashIds, gold, 0);
            }
            _flashStep++;
            _uidoc.RefreshActiveView();
        }

        // ---------------- 입력 ----------------

        private void PollInput(out bool clicked, out int gx, out int gy)
        {
            clicked = false;
            gx = -1;
            gy = -1;

            // 선택 기반 클릭: 교차점의 유령 돌을 클릭하면 Revit 이 그 요소를 선택한다
            if (_ghostCell.Count > 0)
            {
                ICollection<ElementId> sel = _uidoc.Selection.GetElementIds();
                foreach (ElementId sid in sel)
                {
                    int cell;
                    if (!_ghostCell.TryGetValue(sid.IntegerValue, out cell)) continue;

                    try { _uidoc.Selection.SetElementIds(new List<ElementId>()); } catch (Exception) { }
                    _clickCount++;
                    gx = cell % BoardState.Size;
                    gy = cell / BoardState.Size;
                    clicked = true;
                    _dbgInput = "선택 클릭 격자 " + gx + "," + gy;
                    return;
                }
            }

            bool left;
            bool since;
            NativeInput.ReadLeftButton(out left, out since);
            bool edge = (left && !_prevLeft) || since;
            _prevLeft = left;

            if (_origin == null)
            {
                _dbgInput = "원점 없음";
                return;
            }

            int sx;
            int sy;
            if (!NativeInput.TryGetCursor(out sx, out sy))
            {
                _dbgInput = "커서 읽기 실패";
                return;
            }
            if (NativeInput.IsPointInWindow(_hudHandle, sx, sy))
            {
                _dbgInput = "커서가 HUD 위";
                return;
            }

            XYZ ro;
            XYZ rd;
            if (!ViewPicker.TryGetRay(_uidoc, sx, sy, out ro, out rd))
            {
                _dbgInput = "커서 " + sx + "," + sy + " 뷰밖/계산실패 " + ViewPicker.LastInfo;
                return;
            }

            XYZ hit;
            if (!ViewPicker.IntersectZ(ro, rd, _origin.Z, out hit))
            {
                _dbgInput = "광선-판 교차 실패";
                return;
            }

            int x;
            int y;
            if (!BoardPlacer.TryToGrid(_origin, hit, out x, out y))
            {
                _dbgInput = "커서 " + sx + "," + sy + " 판밖 (" + hit.X.ToString("0.0") + "," + hit.Y.ToString("0.0") + ")";
                return;
            }
            _dbgInput = "커서 " + sx + "," + sy + " 격자 " + x + "," + y;
            if (edge) _clickCount++;

            gx = x;
            gy = y;
            clicked = edge;

            if (clicked)
            {
                try { _uidoc.Selection.SetElementIds(new List<ElementId>()); } catch (Exception) { }
            }
        }

        private InputKind CurrentInput(out int color)
        {
            color = 0;
            if (_state == GameState.Playing && _turnColor == HumanColor)
            {
                color = _turnColor;
                return InputKind.Place;
            }

            if (_state == GameState.Opening && _tara != null && !_tara.IsFinished
                && !_tara.IsSwapPhase && _tara.ActingPlayer == 0)
            {
                switch (_tara.Phase)
                {
                    case OpeningPhase.PlaceStone4:
                    case OpeningPhase.PlaceFifth:
                    case OpeningPhase.PlaceSixth:
                        color = _tara.ActingColor;
                        return InputKind.Place;
                    case OpeningPhase.OfferCandidates:
                        color = Stone.Black;
                        return InputKind.Candidate;
                }
            }
            return InputKind.None;
        }

        private bool IsAllowed(InputKind kind, int color, int gx, int gy)
        {
            if (!_board.IsEmpty(gx, gy)) return false;
            if (kind == InputKind.Place)
            {
                if (_state == GameState.Playing)
                {
                    if (color == Stone.Black) return RenjuRuleValidator.Check(_board, gx, gy) == ForbiddenType.None;
                    return true;
                }
                return _tara.IsValidPlacement(gx, gy);
            }
            return kind == InputKind.Candidate;
        }

        // ---------------- 일반 대국 ----------------

        private void PumpPlaying(bool clicked, int gx, int gy)
        {
            if (_turnColor == HumanColor)
            {
                if (!clicked || gx < 0) return;
                if (!_board.IsEmpty(gx, gy)) return;

                if (HumanColor == Stone.Black && RenjuRuleValidator.Check(_board, gx, gy) != ForbiddenType.None)
                {
                    _hud.SetStatus("금수 자리입니다 (흑은 둘 수 없음).");
                    return;
                }
                ApplyMove(gx, gy, _turnColor);
            }
            else
            {
                StartAiMove();
            }
        }

        private void StartAiMove()
        {
            if (_aiJob != null) return;

            DifficultyEngine eng = _engine;
            if (eng == null)
            {
                // 엔진(Rapfi 탐색 포함) 준비가 1.5초 넘게 걸리면 내장 AI 로 바로 진행
                if (_engineWait == null) _engineWait = Stopwatch.StartNew();
                if (_engineWait.ElapsedMilliseconds < 1500) return;

                if (_fallbackEngine == null)
                {
                    var builtIn = new BuiltInEngine();
                    _fallbackEngine = new DifficultyEngine(
                        builtIn, builtIn, DifficultySettings.FromLevel(_settings.Level), new Random(_rng.Next()));
                }
                eng = _fallbackEngine;
            }

            BoardState snap = _board.Clone();
            int side = _turnColor;
            CancellationToken ct = _cts.Token;

            _aiJob = Task.Run<Action>(() =>
            {
                var req = new EngineRequest(snap, side, RuleSet.Renju, null);
                GridPoint m = eng.GetBestMoveAsync(req, ct).GetAwaiter().GetResult();
                return (Action)(() => ApplyMove(m.X, m.Y, side));
            }, ct);
        }

        private void ApplyRandomLegalMove()
        {
            var cells = new List<GridPoint>();
            for (int x = 0; x < BoardState.Size; x++)
            {
                for (int y = 0; y < BoardState.Size; y++)
                {
                    if (!_board.IsEmpty(x, y)) continue;
                    if (_turnColor == Stone.Black && RenjuRuleValidator.Check(_board, x, y) != ForbiddenType.None) continue;
                    cells.Add(new GridPoint(x, y));
                }
            }
            if (cells.Count == 0) return;
            GridPoint p = cells[_rng.Next(cells.Count)];
            ApplyMove(p.X, p.Y, _turnColor);
        }

        private void ApplyMove(int x, int y, int color)
        {
            if (_state != GameState.Playing || color != _turnColor) return;
            if (!_board.IsEmpty(x, y)) return;

            _board.Set(x, y, color);
            try
            {
                DropStone(x, y, color);
            }
            catch (Exception)
            {
                _board.Remove(x, y);
                throw;
            }

            if (RenjuRuleValidator.IsWin(_board, x, y))
            {
                EndGame(color, x, y);
                return;
            }
            if (_board.StoneCount >= BoardState.Size * BoardState.Size)
            {
                _state = GameState.Over;
                _hud.SetStatus("무승부");
                _hud.SetTurn(0);
                ClearOverlay();
                return;
            }

            _turnColor = Stone.Opponent(color);
            RefreshForbidden();
            UpdateHud();
        }

        private void DropStone(int x, int y, int color)
        {
            ElementId id = AnimationManager.DropStone(_uidoc, _fs, _level, _origin, x, y, color, -1);
            _stoneIds[y * BoardState.Size + x] = id;
            RemoveGhost(x, y);
        }

        private void SetGhostMaps(Dictionary<int, ElementId> map)
        {
            _ghostByCell.Clear();
            _ghostCell.Clear();
            _ghostState.Clear();
            _ghostSyncVer = -1;
            if (map == null) return;
            foreach (KeyValuePair<int, ElementId> kv in map)
            {
                _ghostByCell[kv.Key] = kv.Value;
                _ghostCell[kv.Value.IntegerValue] = kv.Key;
            }
        }

        /// <summary>돌이 놓인 교차점의 유령 돌 삭제.</summary>
        private void RemoveGhost(int x, int y)
        {
            int cell = y * BoardState.Size + x;
            ElementId gid;
            if (!_ghostByCell.TryGetValue(cell, out gid)) return;

            _ghostByCell.Remove(cell);
            _ghostCell.Remove(gid.IntegerValue);
            _ghostState.Remove(cell);
            try
            {
                using (var t = new Transaction(_doc, "Remove ghost"))
                {
                    t.Start();
                    _doc.Delete(gid);
                    t.Commit();
                }
            }
            catch (Exception ex)
            {
                GomokuLog.Write("유령 돌 삭제 실패: " + ex.Message);
            }
        }

        /// <summary>금수 자리는 빨간색, 5수 후보는 파란색으로 유령 돌 색을 바꾼다 (변경분만 적용).</summary>
        private void SyncGhostColors()
        {
            if (_fs == null || _ghostByCell.Count == 0) return;

            int ver = _forbiddenVersion * 1000003 + _draftVersion;
            if (ver == _ghostSyncVer) return;
            _ghostSyncVer = ver;

            var desired = new Dictionary<int, int>();
            foreach (ForbiddenPoint f in _forbidden) desired[f.Y * BoardState.Size + f.X] = 1;
            foreach (GridPoint p in _draft) desired[p.Y * BoardState.Size + p.X] = 2;

            var changes = new List<KeyValuePair<int, int>>();
            foreach (KeyValuePair<int, int> kv in desired)
            {
                int cur;
                _ghostState.TryGetValue(kv.Key, out cur);
                if (cur != kv.Value) changes.Add(kv);
            }
            foreach (KeyValuePair<int, int> kv in _ghostState.ToList())
            {
                if (kv.Value != 0 && !desired.ContainsKey(kv.Key))
                    changes.Add(new KeyValuePair<int, int>(kv.Key, 0));
            }
            if (changes.Count == 0) return;

            OverrideGraphicSettings baseOgs = AnimationManager.GhostBase();
            OverrideGraphicSettings forbiddenOgs = AnimationManager.GhostState(_doc, new Color(230, 40, 40), 40);
            OverrideGraphicSettings candidateOgs = AnimationManager.GhostState(_doc, new Color(60, 140, 255), 35);

            using (var t = new Transaction(_doc, "Gomoku ghost colors"))
            {
                t.Start();
                foreach (KeyValuePair<int, int> ch in changes)
                {
                    ElementId gid;
                    if (_ghostByCell.TryGetValue(ch.Key, out gid))
                    {
                        try
                        {
                            _doc.ActiveView.SetElementOverrides(gid,
                                ch.Value == 1 ? forbiddenOgs : ch.Value == 2 ? candidateOgs : baseOgs);
                        }
                        catch (Exception)
                        {
                        }
                    }
                    if (ch.Value == 0) _ghostState.Remove(ch.Key);
                    else _ghostState[ch.Key] = ch.Value;
                }
                t.Commit();
            }
        }

        private List<GridPoint> FindWinningStones(int x, int y, int color)
        {
            int[] dx = { 1, 0, 1, 1 };
            int[] dy = { 0, 1, 1, -1 };
            for (int d = 0; d < 4; d++)
            {
                var cells = new List<GridPoint>();
                int cx = x - dx[d];
                int cy = y - dy[d];
                while (_board.Get(cx, cy) == color) { cells.Insert(0, new GridPoint(cx, cy)); cx -= dx[d]; cy -= dy[d]; }
                cells.Add(new GridPoint(x, y));
                cx = x + dx[d];
                cy = y + dy[d];
                while (_board.Get(cx, cy) == color) { cells.Add(new GridPoint(cx, cy)); cx += dx[d]; cy += dy[d]; }

                if (color == Stone.White ? cells.Count >= 5 : cells.Count == 5) return cells;
            }
            return new List<GridPoint> { new GridPoint(x, y) };
        }

        private void EndGame(int winnerColor, int x, int y)
        {
            _state = GameState.Over;
            ClearOverlay();

            List<GridPoint> five = FindWinningStones(x, y, winnerColor);
            var winIds = new List<ElementId>();
            foreach (GridPoint p in five)
            {
                ElementId id;
                if (_stoneIds.TryGetValue(p.Y * BoardState.Size + p.X, out id)) winIds.Add(id);
            }

            var loseIds = new List<ElementId>();
            foreach (KeyValuePair<int, ElementId> kv in _stoneIds)
            {
                int cx = kv.Key % BoardState.Size;
                int cy = kv.Key / BoardState.Size;
                if (_board.Get(cx, cy) == Stone.Opponent(winnerColor)) loseIds.Add(kv.Value);
            }

            AnimationManager.SetOverride(_doc, _doc.ActiveView, loseIds, new Color(120, 120, 120), 70);
            AnimationManager.RaiseStones(_uidoc, winIds, GomokuConstants.Ft(GomokuConstants.GridMm) * 0.35, 0.3);

            _flashIds = winIds;
            _flashStep = 0;
            _flashSw = Stopwatch.StartNew();

            _hud.SetTurn(winnerColor);
            _hud.SetStatus(winnerColor == HumanColor ? "승리! (" + ColorName(winnerColor) + ")" : "패배 (" + ColorName(winnerColor) + " 승)");
        }

        private void RefreshForbidden()
        {
            if (_state == GameState.Playing && _turnColor == Stone.Black && HumanColor == Stone.Black)
                _forbidden = RenjuRuleValidator.GetForbiddenPoints(_board);
            else
                _forbidden = new List<ForbiddenPoint>();
            _forbiddenVersion++;
        }

        // ---------------- 타라구치-10 진행 ----------------

        private void PumpOpening(bool clicked, int gx, int gy)
        {
            if (_tara == null) return;
            if (_aiJob != null) return;

            if (_tara.IsFinished)
            {
                FinishOpening();
                return;
            }

            bool human = _tara.ActingPlayer == 0;
            OpeningPhase ph = _tara.Phase;
            string err;

            if (_tara.IsSwapPhase)
            {
                if (human)
                {
                    PromptOnce(ph, "교환하시겠습니까? (현재 당신은 " + ColorName(HumanColor) + ")",
                        new[]
                        {
                            new KeyValuePair<string, string>("swap", "교환"),
                            new KeyValuePair<string, string>("keep", "유지")
                        });
                }
                else
                {
                    StartAiSwapDecision();
                }
                return;
            }

            switch (ph)
            {
                case OpeningPhase.ChooseFifthMethod:
                    if (human)
                    {
                        PromptOnce(ph, "5수 방식 선택",
                            new[]
                            {
                                new KeyValuePair<string, string>("direct", "직접 착수"),
                                new KeyValuePair<string, string>("offer", "후보 " + _tara.CandidateCount + "개 제시")
                            });
                    }
                    else
                    {
                        _tara.TryChooseFifthMethod(false, out err);
                        AfterOpeningStep();
                    }
                    break;

                case OpeningPhase.PlaceStone4:
                case OpeningPhase.PlaceFifth:
                case OpeningPhase.PlaceSixth:
                    if (human)
                    {
                        if (clicked && gx >= 0)
                        {
                            if (_tara.IsValidPlacement(gx, gy)) TaraPlace(gx, gy);
                            else _hud.SetStatus("허용 범위 밖입니다. " + OpeningText());
                        }
                    }
                    else
                    {
                        StartAiPlacement();
                    }
                    break;

                case OpeningPhase.OfferCandidates:
                    if (_promptPhase != ph)
                    {
                        _promptPhase = ph;
                        ShowCandidatePrompt();
                    }
                    if (clicked && gx >= 0) ToggleCandidate(gx, gy);
                    break;

                case OpeningPhase.ChooseCandidate:
                    StartAiChooseCandidate();
                    break;
            }
        }

        private void PromptOnce(OpeningPhase ph, string title, IList<KeyValuePair<string, string>> buttons)
        {
            if (_promptPhase == ph) return;
            _promptPhase = ph;
            _hud.ShowPrompt(title, buttons);
            UpdateHud();
        }

        private void ShowCandidatePrompt()
        {
            _hud.ShowPrompt(
                "5수 후보 " + _draft.Count + "/" + _tara.CandidateCount + " (판을 클릭해 추가/해제, 대칭 위치 불가)",
                new[]
                {
                    new KeyValuePair<string, string>("confirm", "확정"),
                    new KeyValuePair<string, string>("clear", "초기화")
                });
        }

        private void ToggleCandidate(int gx, int gy)
        {
            if (!_board.IsEmpty(gx, gy)) return;

            for (int i = 0; i < _draft.Count; i++)
            {
                if (_draft[i].X == gx && _draft[i].Y == gy)
                {
                    _draft.RemoveAt(i);
                    _draftVersion++;
                    ShowCandidatePrompt();
                    return;
                }
            }

            if (_draft.Count >= _tara.CandidateCount)
            {
                _hud.SetStatus("후보는 최대 " + _tara.CandidateCount + "개입니다.");
                return;
            }

            var pt = new GridPoint(gx, gy);
            foreach (GridPoint d in _draft)
            {
                if (_tara.AreSymmetric(pt, d))
                {
                    _hud.SetStatus("기존 후보와 대칭인 위치입니다.");
                    return;
                }
            }

            _draft.Add(pt);
            _draftVersion++;
            ShowCandidatePrompt();
        }

        private void HandlePrompt(string key)
        {
            if (_disposed || _tara == null) return;
            string err;

            switch (key)
            {
                case "swap":
                    if (_tara.TrySwap(out err))
                    {
                        _hud.SetInfo("색이 교환되었습니다. 당신은 " + ColorName(HumanColor));
                        AfterOpeningStep();
                    }
                    break;
                case "keep":
                    if (_tara.TryDeclineSwap(out err)) AfterOpeningStep();
                    break;
                case "direct":
                    if (_tara.TryChooseFifthMethod(false, out err)) AfterOpeningStep();
                    break;
                case "offer":
                    if (_tara.TryChooseFifthMethod(true, out err))
                    {
                        _draft.Clear();
                        _draftVersion++;
                        _promptPhase = null;
                        UpdateHud();
                    }
                    break;
                case "clear":
                    _draft.Clear();
                    _draftVersion++;
                    ShowCandidatePrompt();
                    break;
                case "confirm":
                    if (_tara.TrySubmitCandidates(_draft, out err))
                    {
                        _draft.Clear();
                        _draftVersion++;
                        AfterOpeningStep();
                    }
                    else
                    {
                        _hud.SetStatus(err);
                    }
                    break;
            }
        }

        private void TaraPlace(int x, int y)
        {
            int color = _tara.ActingColor;
            string err;
            if (!_tara.TryPlace(x, y, out err))
            {
                _hud.SetStatus(err);
                return;
            }
            DropStone(x, y, color);
            AfterOpeningStep();
        }

        private void AfterOpeningStep()
        {
            _promptPhase = null;
            _hud.HidePrompt();
            UpdateHud();
            UpdateOverlay(true);
        }

        private void FinishOpening()
        {
            _state = GameState.Playing;
            _turnColor = Stone.Black;
            _board = _tara.Board;
            _hud.HidePrompt();
            _hud.SetInfo("오프닝 종료, 이후 렌주 룰. 당신은 " + ColorName(HumanColor));
            RefreshForbidden();
            UpdateHud();
            UpdateOverlay(true);
        }

        private void StartAiSwapDecision()
        {
            OpeningPhase ph = _tara.Phase;
            BoardState snap = _tara.Board.Clone();
            int decider = _tara.ActingColor;
            OpeningInfo opening = _currentOpening;
            double margin = ErrorMargin(_settings.Level);
            CancellationToken ct = _cts.Token;

            _aiJob = Task.Run<Action>(() =>
            {
                var local = new Random(Guid.NewGuid().GetHashCode());
                bool swap;
                if (ph == OpeningPhase.SwapOffer3 && opening != null)
                {
                    swap = OpeningSwapDecider.ShouldSwap(opening, decider, margin, local);
                }
                else
                {
                    var req = new EngineRequest(snap, decider, RuleSet.Renju, DifficultySettings.FromLevel(1));
                    List<ScoredMove> r = new BuiltInEngine().RankMoves(req, CancellationToken.None);
                    double s = r.Count > 0 ? r[0].Score : 0.0;     // 교환 결정권자(다음에 둘 쪽) 관점
                    s += (local.NextDouble() * 2.0 - 1.0) * margin * 4000.0;
                    swap = s < -500.0;
                }

                return (Action)(() =>
                {
                    string err;
                    if (swap)
                    {
                        _tara.TrySwap(out err);
                        _hud.SetInfo("AI가 색을 교환했습니다. 당신은 " + ColorName(HumanColor));
                    }
                    else
                    {
                        _tara.TryDeclineSwap(out err);
                    }
                    AfterOpeningStep();
                });
            }, ct);
        }

        private void StartAiPlacement()
        {
            BoardState snap = _tara.Board.Clone();
            int color = _tara.ActingColor;
            DifficultySettings settings = DifficultySettings.FromLevel(_settings.Level);
            CancellationToken ct = _cts.Token;

            _aiJob = Task.Run<Action>(() =>
            {
                var req = new EngineRequest(snap, color, RuleSet.Renju, settings);
                List<ScoredMove> ranked = new BuiltInEngine().RankMoves(req, CancellationToken.None);
                return (Action)(() => ApplyAiPlacement(ranked, settings));
            }, ct);
        }

        private void ApplyAiPlacement(List<ScoredMove> ranked, DifficultySettings settings)
        {
            if (_tara == null) return;

            List<ScoredMove> valid = ranked.Where(m => _tara.IsValidPlacement(m.X, m.Y)).ToList();
            int x;
            int y;
            if (valid.Count > 0)
            {
                ScoredMove pick = valid[_rng.Next(Math.Min(settings.TopN, valid.Count))];
                x = pick.X;
                y = pick.Y;
            }
            else
            {
                var cells = new List<GridPoint>();
                for (int cx = 0; cx < BoardState.Size; cx++)
                {
                    for (int cy = 0; cy < BoardState.Size; cy++)
                    {
                        if (_tara.IsValidPlacement(cx, cy)) cells.Add(new GridPoint(cx, cy));
                    }
                }
                if (cells.Count == 0) return;
                GridPoint p = cells[_rng.Next(cells.Count)];
                x = p.X;
                y = p.Y;
            }
            TaraPlace(x, y);
        }

        private void StartAiChooseCandidate()
        {
            BoardState snap = _tara.Board.Clone();
            List<GridPoint> cands = _tara.Candidates.ToList();
            double margin = ErrorMargin(_settings.Level);
            CancellationToken ct = _cts.Token;

            _aiJob = Task.Run<Action>(() =>
            {
                var eng = new BuiltInEngine();
                DifficultySettings st = DifficultySettings.FromLevel(1);
                var local = new Random(Guid.NewGuid().GetHashCode());
                int best = 0;
                double bestScore = double.MinValue;

                for (int i = 0; i < cands.Count; i++)
                {
                    BoardState b = snap.Clone();
                    b.Set(cands[i].X, cands[i].Y, Stone.Black);
                    List<ScoredMove> r = eng.RankMoves(new EngineRequest(b, Stone.White, RuleSet.Renju, st), CancellationToken.None);
                    double s = r.Count > 0 ? r[0].Score : 0.0;     // 백 관점
                    s += (local.NextDouble() * 2.0 - 1.0) * margin * 4000.0;
                    if (s > bestScore)
                    {
                        bestScore = s;
                        best = i;
                    }
                }

                return (Action)(() =>
                {
                    if (_tara == null) return;
                    GridPoint pt = cands[best];
                    string err;
                    if (_tara.TrySelectCandidate(best, out err))
                    {
                        DropStone(pt.X, pt.Y, Stone.Black);
                        AfterOpeningStep();
                    }
                });
            }, ct);
        }

        // ---------------- HUD / 오버레이 ----------------

        private void UpdateHud()
        {
            switch (_state)
            {
                case GameState.Idle:
                    _hud.SetTurn(0);
                    break;

                case GameState.Playing:
                    _hud.SetTurn(_turnColor);
                    _hud.SetStatus(_turnColor == HumanColor
                        ? "내 차례 (" + ColorName(_turnColor) + ")"
                        : "AI 생각 중 (" + ColorName(_turnColor) + ")");
                    break;

                case GameState.Opening:
                    if (_tara != null)
                    {
                        _hud.SetTurn(_tara.ActingColor);
                        _hud.SetStatus(OpeningText());
                    }
                    break;
            }
        }

        private string OpeningText()
        {
            string who = _tara.ActingPlayer == 0 ? "내 차례" : "AI 차례";
            switch (_tara.Phase)
            {
                case OpeningPhase.SwapOffer3:
                case OpeningPhase.SwapOffer4:
                case OpeningPhase.SwapOfferFifth:
                    return who + ": 교환 선택";
                case OpeningPhase.PlaceStone4:
                    return who + ": 백 4수 (중앙 7x7 안)";
                case OpeningPhase.ChooseFifthMethod:
                    return who + ": 5수 방식 선택";
                case OpeningPhase.PlaceFifth:
                    return who + ": 흑 5수 (중앙 9x9 안)";
                case OpeningPhase.OfferCandidates:
                    return who + ": 5수 후보 제시";
                case OpeningPhase.ChooseCandidate:
                    return who + ": 후보 선택";
                case OpeningPhase.PlaceSixth:
                    return who + ": 백 6수 (판 전체)";
                default:
                    return who;
            }
        }

        private void ClearOverlay()
        {
            GomokuDirectServer srv = GomokuDirectServer.Instance;
            if (srv == null) return;
            srv.ClearLayer("hover");
            srv.ClearLayer("forbidden");
            srv.ClearLayer("candidates");
            _overlayKey = "";
        }

        private DrawItem MakeItem(MeshData mesh, int gx, int gy, double dz, Color color, Color emissive, double transparency)
        {
            XYZ p = BoardPlacer.ToWorld(_origin, gx, gy);
            return new DrawItem
            {
                Mesh = mesh,
                Transform = Transform.CreateTranslation(new XYZ(p.X, p.Y, p.Z + dz)),
                Color = color,
                Emissive = emissive,
                Transparency = transparency
            };
        }

        private void UpdateOverlay(bool force)
        {
            GomokuDirectServer srv = GomokuDirectServer.Instance;
            if (srv == null || _origin == null || _board == null) return;
            if (_state == GameState.Idle || _state == GameState.Over || _state == GameState.Flipping) return;

            int color;
            InputKind kind = CurrentInput(out color);
            bool hoverOnBoard = kind != InputKind.None && _hoverGx >= 0 && _hoverGy >= 0;
            bool allowed = hoverOnBoard && IsAllowed(kind, color, _hoverGx, _hoverGy);

            string key = (int)kind + "|" + color + "|" + (hoverOnBoard ? _hoverGx + "," + _hoverGy : "-")
                + "|" + allowed + "|" + _forbiddenVersion + "|" + _draftVersion + "|" + (int)_state;
            if (!force && key == _overlayKey) return;
            _overlayKey = key;

            double eps = GomokuConstants.Ft(1.5);

            // 호버 미리보기 (반투명 발광 돌 / 불가 위치는 빨간 X)
            var hover = new List<DrawItem>();
            if (hoverOnBoard && _board.IsEmpty(_hoverGx, _hoverGy))
            {
                if (allowed)
                {
                    if (kind == InputKind.Candidate)
                    {
                        hover.Add(MakeItem(_markerMesh, _hoverGx, _hoverGy, eps,
                            new Color(60, 140, 255), new Color(30, 90, 200), 0.45));
                    }
                    else if (color == Stone.Black)
                    {
                        hover.Add(MakeItem(_hoverMesh, _hoverGx, _hoverGy, eps,
                            new Color(18, 24, 48), new Color(30, 55, 120), 0.5));
                    }
                    else
                    {
                        hover.Add(MakeItem(_hoverMesh, _hoverGx, _hoverGy, eps,
                            new Color(255, 246, 228), new Color(255, 225, 160), 0.5));
                    }
                }
                else
                {
                    hover.Add(MakeItem(_xMesh, _hoverGx, _hoverGy, eps,
                        new Color(230, 30, 30), new Color(200, 20, 20), 0.15));
                }
            }
            srv.SetLayer("hover", hover);

            // 금수 표시
            var forb = new List<DrawItem>();
            foreach (ForbiddenPoint fp in _forbidden)
            {
                forb.Add(MakeItem(_xMesh, fp.X, fp.Y, eps,
                    new Color(230, 30, 30), new Color(200, 20, 20), 0.2));
            }
            srv.SetLayer("forbidden", forb);

            // 5수 후보 표시
            var cand = new List<DrawItem>();
            foreach (GridPoint p in _draft)
            {
                cand.Add(MakeItem(_markerMesh, p.X, p.Y, eps,
                    new Color(60, 140, 255), new Color(30, 90, 200), 0.35));
            }
            srv.SetLayer("candidates", cand);

            _uidoc.RefreshActiveView();
        }
    }

    // ======================================================================
    // 리본 버튼: 게임 시작 (HUD 열기)
    // ======================================================================
    [Transaction(TransactionMode.Manual)]
    public class GomokuPlayCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                GameController.Launch(commandData.Application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                return GomokuLog.Fail(GetType().Name, ex, ref message);
            }
        }
    }
}
