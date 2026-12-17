// RevitLaserAddin.cs
// 위치: RevitLaserAddin 프로젝트 루트
// 대상: Revit 2023, .NET Framework 4.8 클래스 라이브러리 (C# 7.3 호환)
// 참조: RevitAPI.dll, RevitAPIUI.dll (로컬 복사 False), PresentationCore, PresentationFramework, WindowsBase, System.Xaml,
//       프로젝트 참조 RevitLaserPuzzle (LaserCore)
// 포함: App(리본) + StartCommand + GameHost(ExternalEvent, 게임 문서, 평면 뷰 클릭 입력) + KeyHook(키보드 후킹) + GameWindow(모델리스 WPF 창)
// 그래픽(DirectContext3D)은 같은 폴더의 LaserGraphics.cs (LaserDirectServer, LaserScene) 사용

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

using LaserCore;

using LGrid = LaserCore.Grid;
using LCell = LaserCore.Cell;
using CellType = LaserCore.CellType;
using WTextBox = System.Windows.Controls.TextBox;
using WTextBlock = System.Windows.Controls.TextBlock;
using WButton = System.Windows.Controls.Button;
using WCheckBox = System.Windows.Controls.CheckBox;
using WStackPanel = System.Windows.Controls.StackPanel;
using WWrapPanel = System.Windows.Controls.WrapPanel;
using WScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility;
using WOrientation = System.Windows.Controls.Orientation;

namespace RevitLaserAddin
{
    // =====================================================================
    // 리본 / 명령
    // =====================================================================

    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            string tab = "Laser Puzzle";
            try { application.CreateRibbonTab(tab); } catch (Exception) { }
            RibbonPanel panel = application.CreateRibbonPanel(tab, "Laser Puzzle");
            PushButtonData pbd = new PushButtonData(
                "LaserPuzzleStart", "레이저 퍼즐",
                Assembly.GetExecutingAssembly().Location, typeof(StartCommand).FullName);
            pbd.ToolTip = "레이저 반사 퍼즐 게임 시작";
            panel.AddItem(pbd);
            try { LaserDirectServer.Register(); } catch (Exception) { }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            GameHost.Shutdown();
            try { LaserDirectServer.Unregister(); } catch (Exception) { }
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class StartCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                return GameHost.Start(commandData.Application);
            }
            catch (Exception ex)
            {
                message = ex.ToString();
                return Result.Failed;
            }
        }
    }

    // =====================================================================
    // ExternalEvent 핸들러
    // =====================================================================

    internal sealed class LaserEventHandler : IExternalEventHandler
    {
        private readonly ConcurrentQueue<Action<UIApplication>> queue = new ConcurrentQueue<Action<UIApplication>>();

        public void Enqueue(Action<UIApplication> a) { queue.Enqueue(a); }

        public void Execute(UIApplication app)
        {
            Action<UIApplication> a;
            while (queue.TryDequeue(out a))
            {
                try { a(app); }
                catch (Exception ex) { GameHost.Log("오류: " + ex.Message); }
            }
        }

        public string GetName() { return "LaserPuzzleEventHandler"; }
    }

    // =====================================================================
    // GameHost: 게임 문서, 층/뷰 준비, 평면 뷰 클릭 입력 루프
    // =====================================================================

    internal static class GameHost
    {
        public const double CellFt = 1.0 / 0.3048;   // 칸 1m (Revit 내부 단위 feet)

        private static LaserEventHandler handler;
        private static ExternalEvent ev;
        private static GameWindow window;
        private static UIApplication uiApp;
        private static Document gameDoc;
        private static string gameDocPath;
        private static bool running;
        private static bool pickActive;
        private static int pickErrors;
        private static bool refreshPending;
        private static bool watch3d;          // 3D 뷰 관람 중에는 클릭 입력과 평면 뷰 자동 복귀를 중단
        private static bool pickIdle;         // 클릭 입력 루프가 3D 관람 때문에 멈춘 상태

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public static void Log(string s)
        {
            GameWindow w = window;
            if (w != null) w.LogFromHost(s);
        }

        public static Result Start(UIApplication app)
        {
            uiApp = app;
            if (LaserDirectServer.Instance == null)
            {
                try { LaserDirectServer.Register(); } catch (Exception) { }
            }
            if (window != null)
            {
                window.Activate();
                return Result.Succeeded;
            }

            if (handler == null)
            {
                handler = new LaserEventHandler();
                ev = ExternalEvent.Create(handler);
            }

            // 게임 전용 새 문서 생성
            Autodesk.Revit.ApplicationServices.Application rapp = app.Application;
            Document doc;
            string tpl = rapp.DefaultProjectTemplate;
            if (!string.IsNullOrEmpty(tpl) && File.Exists(tpl)) doc = rapp.NewProjectDocument(tpl);
            else doc = rapp.NewProjectDocument(UnitSystem.Metric);

            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RevitLaserPuzzle");
            Directory.CreateDirectory(dir);
            string path = System.IO.Path.Combine(dir, "LaserPuzzle_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".rvt");
            doc.SaveAs(path);
            doc.Close(false);

            UIDocument uidoc = app.OpenAndActivateDocument(path);
            gameDoc = uidoc.Document;
            gameDocPath = path;

            BuildFloors(gameDoc, 1);
            ViewPlan vp = FindPlan(gameDoc, 0);
            if (vp != null) uidoc.ActiveView = vp;
            Fit(uidoc, 8, 8);

            window = new GameWindow();
            WindowInteropHelper helper = new WindowInteropHelper(window);
            helper.Owner = app.MainWindowHandle;
            window.Show();
            return Result.Succeeded;
        }

        public static void OnWindowClosed()
        {
            running = false;
            InterruptPick();
            KeyHook.Uninstall();
            window = null;
            watch3d = false;
            pickIdle = false;
            LaserScene.ClearAll();
            RequestRefresh();
        }

        // 화면 다시 그리기 요청 (DirectContext3D 갱신용). 짧은 시간에 여러 번 호출되어도 한 번만 처리
        public static void RequestRefresh()
        {
            if (handler == null || refreshPending) return;
            refreshPending = true;
            Request(delegate (UIApplication app)
            {
                refreshPending = false;
                try
                {
                    UIDocument ud = app.ActiveUIDocument;
                    if (ud != null) ud.RefreshActiveView();
                }
                catch (Exception) { }
            });
        }

        public static void ShowPlan(UIApplication app, int floor, int sx, int sy)
        {
            watch3d = false;
            ActivateFloor(app, floor, sx, sy, true);
            if (running && pickIdle)
            {
                pickIdle = false;
                handler.Enqueue(PickOnce);
            }
        }

        public static void Show3D(UIApplication app, int sx, int sy, int sz)
        {
            UIDocument uidoc = app.ActiveUIDocument;
            if (uidoc == null || gameDoc == null) return;
            if (!string.Equals(uidoc.Document.PathName, gameDocPath, StringComparison.OrdinalIgnoreCase)) return;

            View3D v3 = new FilteredElementCollector(gameDoc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name == "LP_3D");
            if (v3 == null) return;

            watch3d = true;
            if (uidoc.ActiveView.Id.IntegerValue != v3.Id.IntegerValue) uidoc.ActiveView = v3;
            foreach (UIView uv in uidoc.GetOpenUIViews())
            {
                if (uv.ViewId.IntegerValue != v3.Id.IntegerValue) continue;
                uv.ZoomAndCenterRectangle(new XYZ(-CellFt, -CellFt, -CellFt),
                    new XYZ((sx + 1) * CellFt, (sy + 1) * CellFt, (sz + 1) * CellFt));
            }
        }

        public static void Shutdown()
        {
            running = false;
            KeyHook.Uninstall();
            if (window != null)
            {
                try { window.Close(); } catch (Exception) { }
                window = null;
            }
        }

        // ---------- 요청 큐 ----------

        public static void Enqueue(Action<UIApplication> a)
        {
            if (handler != null) handler.Enqueue(a);
        }

        // 큐에 넣고 이벤트 발생, 대기 중인 클릭 입력은 중단
        public static void Request(Action<UIApplication> a)
        {
            if (handler == null) return;
            handler.Enqueue(a);
            ev.Raise();
            InterruptPick();
        }

        private static void InterruptPick()
        {
            if (!pickActive || uiApp == null) return;
            IntPtr h = uiApp.MainWindowHandle;
            PostMessage(h, 0x0100, (IntPtr)0x1B, IntPtr.Zero);   // WM_KEYDOWN, VK_ESCAPE
            PostMessage(h, 0x0101, (IntPtr)0x1B, IntPtr.Zero);   // WM_KEYUP
        }

        // ---------- 평면 뷰 클릭 입력 루프 ----------

        public static void StartPicking()
        {
            if (handler == null || running) return;
            running = true;
            pickErrors = 0;
            handler.Enqueue(PickOnce);
            ev.Raise();
        }

        private static void PickOnce(UIApplication app)
        {
            if (!running || window == null) return;
            if (watch3d) { pickIdle = true; return; }

            UIDocument uidoc = app.ActiveUIDocument;
            if (uidoc == null || !string.Equals(uidoc.Document.PathName, gameDocPath, StringComparison.OrdinalIgnoreCase))
            {
                running = false;
                Log("게임 문서가 활성 문서가 아니어서 클릭 입력을 중단했습니다. 게임 창에서 새 스테이지를 시작하십시오.");
                return;
            }

            if (!(uidoc.ActiveView is ViewPlan))
            {
                ActivateFloor(app, window.CurrentFloor, 0, 0, false);
            }

            pickActive = true;
            try
            {
                XYZ p = uidoc.Selection.PickPoint(ObjectSnapTypes.None, "칸을 클릭하십시오 (다른 조작은 게임 창 버튼/키 사용)");
                pickActive = false;
                pickErrors = 0;
                window.OnPlanClick(p);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                pickActive = false;
            }
            catch (Exception ex)
            {
                pickActive = false;
                pickErrors++;
                Log("클릭 입력 오류: " + ex.Message);
                if (pickErrors > 5)
                {
                    running = false;
                    Log("클릭 입력을 중단했습니다.");
                    return;
                }
            }

            if (running && handler != null) handler.Enqueue(PickOnce);
        }

        // ---------- 층 / 뷰 준비 ----------

        public static void BuildFloors(Document doc, int floors)
        {
            using (Transaction t = new Transaction(doc, "Laser Puzzle: floors"))
            {
                t.Start();

                List<Level> levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
                ViewFamilyType planType = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>().FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);
                ViewFamilyType type3d = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>().FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);

                for (int z = 0; z < floors; z++)
                {
                    string lname = "LP_F" + (z + 1);
                    Level lv = levels.FirstOrDefault(l => l.Name == lname);
                    if (lv == null)
                    {
                        lv = levels.FirstOrDefault(l => !l.Name.StartsWith("LP_"));
                        if (lv == null)
                        {
                            lv = Level.Create(doc, z * CellFt);
                            levels.Add(lv);
                        }
                        lv.Name = lname;
                    }
                    lv.Elevation = z * CellFt;

                    int lvId = lv.Id.IntegerValue;
                    ViewPlan vp = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                        .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan
                                             && v.GenLevel != null && v.GenLevel.Id.IntegerValue == lvId);
                    if (vp == null && planType != null) vp = ViewPlan.Create(doc, planType.Id, lv.Id);

                    if (vp != null)
                    {
                        try { vp.Name = "LP_Plan_F" + (z + 1); } catch (Exception) { }
                        try { vp.DisplayStyle = DisplayStyle.Shading; } catch (Exception) { }
                        try
                        {
                            PlanViewRange vr = vp.GetViewRange();
                            vr.SetLevelId(PlanViewPlane.TopClipPlane, lv.Id);
                            vr.SetOffset(PlanViewPlane.TopClipPlane, CellFt);
                            vr.SetLevelId(PlanViewPlane.CutPlane, lv.Id);
                            vr.SetOffset(PlanViewPlane.CutPlane, CellFt * 0.5);
                            vr.SetLevelId(PlanViewPlane.BottomClipPlane, lv.Id);
                            vr.SetOffset(PlanViewPlane.BottomClipPlane, 0.0);
                            vr.SetLevelId(PlanViewPlane.ViewDepthPlane, lv.Id);
                            vr.SetOffset(PlanViewPlane.ViewDepthPlane, 0.0);
                            vp.SetViewRange(vr);
                        }
                        catch (Exception) { }
                    }
                }

                View3D v3 = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "LP_3D");
                if (v3 == null && type3d != null)
                {
                    v3 = View3D.CreateIsometric(doc, type3d.Id);
                    try { v3.Name = "LP_3D"; } catch (Exception) { }
                }
                if (v3 != null)
                {
                    try { v3.DisplayStyle = DisplayStyle.Shading; } catch (Exception) { }
                }

                t.Commit();
            }
        }

        public static ViewPlan FindPlan(Document doc, int floor)
        {
            string name = "LP_Plan_F" + (floor + 1);
            return new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name == name);
        }

        public static void PrepareStage(UIApplication app, int floors, int sx, int sy, int floor)
        {
            if (gameDoc == null) return;
            watch3d = false;
            BuildFloors(gameDoc, floors);
            ActivateFloor(app, floor, sx, sy, sx > 0);
        }

        public static void ActivateFloor(UIApplication app, int floor, int sx, int sy, bool fit)
        {
            if (watch3d) return;
            UIDocument uidoc = app.ActiveUIDocument;
            if (uidoc == null || gameDoc == null) return;
            if (!string.Equals(uidoc.Document.PathName, gameDocPath, StringComparison.OrdinalIgnoreCase)) return;

            ViewPlan vp = FindPlan(gameDoc, floor);
            if (vp == null) return;
            if (uidoc.ActiveView.Id.IntegerValue != vp.Id.IntegerValue) uidoc.ActiveView = vp;
            if (fit) Fit(uidoc, sx, sy);
        }

        private static void Fit(UIDocument uidoc, int sx, int sy)
        {
            int activeId = uidoc.ActiveView.Id.IntegerValue;
            foreach (UIView uv in uidoc.GetOpenUIViews())
            {
                if (uv.ViewId.IntegerValue != activeId) continue;
                uv.ZoomAndCenterRectangle(new XYZ(-CellFt, -CellFt, 0), new XYZ((sx + 1) * CellFt, (sy + 1) * CellFt, 0));
            }
        }
    }

    // =====================================================================
    // 키보드 후킹 (게임 활성 중 Revit/게임 창이 포그라운드일 때만 동작)
    // =====================================================================

    internal static class KeyHook
    {
        private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

        private static readonly LowLevelProc proc = Callback;
        private static IntPtr hookId = IntPtr.Zero;
        private static readonly HashSet<int> swallowed = new HashSet<int>();

        public static Func<int, bool> OnKeyDown;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        public static bool ShiftDown() { return (GetKeyState(0x10) & 0x8000) != 0; }

        public static void Install()
        {
            if (hookId != IntPtr.Zero) return;
            using (Process p = Process.GetCurrentProcess())
            using (ProcessModule m = p.MainModule)
            {
                hookId = SetWindowsHookEx(13, proc, GetModuleHandle(m.ModuleName), 0);
            }
        }

        public static void Uninstall()
        {
            if (hookId == IntPtr.Zero) return;
            UnhookWindowsHookEx(hookId);
            hookId = IntPtr.Zero;
            swallowed.Clear();
        }

        private static bool OurProcessForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            return pid == (uint)Process.GetCurrentProcess().Id;
        }

        private static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == 0x0100 || msg == 0x0104;
                    bool up = msg == 0x0101 || msg == 0x0105;
                    if (down || up)
                    {
                        int vk = Marshal.ReadInt32(lParam);
                        if (up)
                        {
                            if (swallowed.Remove(vk)) return (IntPtr)1;
                        }
                        else if (OurProcessForeground() && OnKeyDown != null)
                        {
                            if (OnKeyDown(vk))
                            {
                                swallowed.Add(vk);
                                return (IntPtr)1;
                            }
                        }
                    }
                }
                catch (Exception) { }
            }
            return CallNextHookEx(hookId, nCode, wParam, lParam);
        }
    }

    // =====================================================================
    // 게임 창 (모델리스 WPF, 코드로 구성) - 4단계에서는 입력/세션 검증용 텍스트 보드 사용
    // =====================================================================

    internal sealed class GameWindow : Window
    {
        private readonly RecordStore store;
        private GameSession session;
        private StageInfo stage;
        private Int3 cursor;
        private int mirrorOri;
        private int tool;                 // 0 거울, 1 벽 배치, 2 벽 제거
        private LaserResult lastBeam;
        private bool busy;
        private CancellationTokenSource cts;
        private bool objDirty = true;
        private bool beamDone;
        private double beamFrac;
        private DispatcherTimer beamTimer;

        private readonly WTextBox stageBox;
        private readonly WTextBox boardBox;
        private readonly WTextBox logBox;
        private readonly WTextBlock statusText;
        private readonly WTextBlock missionText;
        private readonly WCheckBox ignoreLock;
        private readonly DispatcherTimer timer;

        public GameWindow()
        {
            store = RecordStore.Load(RecordStore.DefaultPath());

            Title = "레이저 반사 퍼즐";
            Width = 560;
            Height = 800;
            Left = 40;
            Top = 60;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 34));

            WStackPanel root = new WStackPanel();
            root.Margin = new Thickness(8);

            // 스테이지 선택
            WStackPanel top = new WStackPanel();
            top.Orientation = WOrientation.Horizontal;
            top.Children.Add(Label("스테이지"));
            stageBox = new WTextBox();
            stageBox.Text = "1";
            stageBox.Width = 50;
            stageBox.Margin = new Thickness(4, 0, 8, 0);
            top.Children.Add(stageBox);
            top.Children.Add(MakeButton("시작", delegate { StartStage(ParseStage()); }));
            top.Children.Add(MakeButton("새 맵(재시작)", delegate { if (stage != null) StartStage(stage.Id); }));
            top.Children.Add(MakeButton("다음 스테이지", delegate { if (stage != null) StartStage(Math.Min(100, stage.Id + 1)); }));
            ignoreLock = new WCheckBox();
            ignoreLock.Content = "잠금 무시(테스트)";
            ignoreLock.IsChecked = true;
            ignoreLock.Foreground = Brushes.White;
            ignoreLock.Margin = new Thickness(8, 4, 0, 0);
            ignoreLock.Focusable = false;
            top.Children.Add(ignoreLock);
            root.Children.Add(top);

            statusText = new WTextBlock();
            statusText.Foreground = Brushes.Cyan;
            statusText.Margin = new Thickness(0, 8, 0, 0);
            statusText.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(statusText);

            missionText = new WTextBlock();
            missionText.Foreground = Brushes.Orange;
            missionText.Margin = new Thickness(0, 2, 0, 6);
            missionText.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(missionText);

            boardBox = new WTextBox();
            boardBox.IsReadOnly = true;
            boardBox.FontFamily = new FontFamily("Consolas");
            boardBox.FontSize = 15;
            boardBox.Height = 300;
            boardBox.Focusable = false;
            boardBox.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(8, 10, 16));
            boardBox.Foreground = Brushes.LightGreen;
            boardBox.HorizontalScrollBarVisibility = WScrollBarVisibility.Auto;
            boardBox.VerticalScrollBarVisibility = WScrollBarVisibility.Auto;
            root.Children.Add(boardBox);

            WWrapPanel buttons = new WWrapPanel();
            buttons.Margin = new Thickness(0, 6, 0, 0);
            buttons.Children.Add(MakeButton("발사 (F)", delegate { Fire(); }));
            buttons.Children.Add(MakeButton("되돌리기 (U)", delegate { Undo(); }));
            buttons.Children.Add(MakeButton("배치 (Space)", delegate { DoTool(); }));
            buttons.Children.Add(MakeButton("회전 (R)", delegate { Rotate(false); }));
            buttons.Children.Add(MakeButton("수직 회전 (Shift+R)", delegate { Rotate(true); }));
            buttons.Children.Add(MakeButton("도구: 거울 (1)", delegate { SetTool(0); }));
            buttons.Children.Add(MakeButton("도구: 벽 (2)", delegate { SetTool(1); }));
            buttons.Children.Add(MakeButton("도구: 벽 제거 (3)", delegate { SetTool(2); }));
            buttons.Children.Add(MakeButton("층 ▲", delegate { ChangeFloor(1); }));
            buttons.Children.Add(MakeButton("층 ▼", delegate { ChangeFloor(-1); }));
            buttons.Children.Add(MakeButton("평면 뷰", delegate { ShowPlanView(); }));
            buttons.Children.Add(MakeButton("3D 뷰", delegate { Show3DView(); }));
            buttons.Children.Add(MakeButton("나가기", delegate { Close(); }));
            root.Children.Add(buttons);

            logBox = new WTextBox();
            logBox.IsReadOnly = true;
            logBox.Height = 170;
            logBox.Margin = new Thickness(0, 6, 0, 0);
            logBox.FontSize = 12;
            logBox.TextWrapping = TextWrapping.Wrap;
            logBox.VerticalScrollBarVisibility = WScrollBarVisibility.Auto;
            logBox.Focusable = false;
            root.Children.Add(logBox);

            Content = root;

            timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(500);
            timer.Tick += delegate { RefreshStatus(); };
            timer.Start();

            Loaded += delegate
            {
                KeyHook.OnKeyDown = HandleKey;
                KeyHook.Install();
                Log("게임 창이 열렸습니다. 스테이지 번호를 확인하고 [시작]을 누르십시오.");
                Log("조작: 방향키 이동, PgUp/PgDn 층 이동, R 회전, Shift+R 수직 회전, 1/2/3 도구, Space 배치, F 발사, U 되돌리기");
                Log("평면 뷰에서 칸을 클릭하면 커서가 이동합니다 (Esc: 클릭 대기 재시작).");
            };
            Closed += delegate
            {
                timer.Stop();
                if (beamTimer != null) beamTimer.Stop();
                if (cts != null) cts.Cancel();
                KeyHook.OnKeyDown = null;
                GameHost.OnWindowClosed();
            };
        }

        private static WTextBlock Label(string text)
        {
            WTextBlock t = new WTextBlock();
            t.Text = text;
            t.Foreground = Brushes.White;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        private WButton MakeButton(string text, RoutedEventHandler h)
        {
            WButton b = new WButton();
            b.Content = text;
            b.Margin = new Thickness(2);
            b.Padding = new Thickness(6, 2, 6, 2);
            b.Focusable = false;
            b.Click += h;
            return b;
        }

        public int CurrentFloor { get { return session == null ? 0 : cursor.Z; } }

        // ---------- 로그 / 갱신 ----------

        private void Log(string s)
        {
            logBox.AppendText(s + Environment.NewLine);
            logBox.ScrollToEnd();
        }

        public void LogFromHost(string s)
        {
            Dispatcher.BeginInvoke(new Action(delegate { Log(s); }));
        }

        private static string ToolName(int t)
        {
            return t == 0 ? "거울" : (t == 1 ? "벽 배치" : "벽 제거");
        }

        private void RefreshStatus()
        {
            if (session == null)
            {
                statusText.Text = busy ? "스테이지 생성 중..." : "대기 중";
                return;
            }
            statusText.Text = string.Format(
                "{0} | 턴 {1}/{2} | 기회 {3} | 되돌리기 {4} | 층 {5}/{6} | 커서 ({7},{8}) | 도구 {9} | 거울방향 {10} | {11:0.0}초 | 상태 {12}",
                stage != null ? stage.Title : "-", session.TurnsUsed, session.TurnLimit, session.ChancesLeft, session.UndoLeft,
                cursor.Z + 1, session.Board.SizeZ, cursor.X, cursor.Y, ToolName(tool), mirrorOri,
                session.ElapsedSeconds, session.State);
            LaserDirectServer gs = LaserDirectServer.Instance;
            statusText.Text += " | 그래픽 " + (gs == null ? "미등록" : "렌더 " + gs.RenderCount + "회")
                + ((gs != null && gs.LastError.Length > 0) ? " 오류: " + gs.LastError : "");

            int targets = session.Puzzle.Targets != null ? session.Puzzle.Targets.Count : 1;
            missionText.Text = "미션: " + string.Join(" / ", MissionText.Describe(session.Puzzle.Mission, targets).ToArray());
        }

        private static char CellChar(LCell c, bool onPath)
        {
            switch (c.Type)
            {
                case CellType.Empty: return onPath ? '*' : '.';
                case CellType.Void: return ' ';
                case CellType.Wall: return 'W';
                case CellType.UnbreakableWall: return 'X';
                case CellType.Target: return 'T';
                case CellType.Splitter: return 'S';
                case CellType.Emitter: return ">^<v"[((c.Orientation % 4) + 4) % 4];
                case CellType.Mirror:
                    {
                        Int3 n = LaserCore.Orient.MirrorNormals[c.Orientation];
                        if (n.Z == 0) return (n.X * n.Y) > 0 ? '\\' : '/';
                        return n.Z > 0 ? 'u' : 'd';
                    }
            }
            return '?';
        }

        private string RenderBoard()
        {
            LGrid g = session.Board;
            int z = cursor.Z;

            HashSet<Int3> path = new HashSet<Int3>();
            if (lastBeam != null)
            {
                foreach (BeamSegment s in lastBeam.Segments)
                {
                    Int3 p = s.From;
                    for (int i = 0; i < 10000 && p != s.To; i++)
                    {
                        p = p + s.Dir;
                        if (p != s.To) path.Add(p);
                    }
                }
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("층 " + (z + 1) + "  (@ = 커서, * = 마지막 발사 경로)");
            for (int y = g.SizeY - 1; y >= 0; y--)
            {
                for (int x = 0; x < g.SizeX; x++)
                {
                    Int3 p = new Int3(x, y, z);
                    char ch = CellChar(g.Get(p), path.Contains(p));
                    sb.Append(ch);
                    sb.Append(p == cursor ? '@' : ' ');
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private void RefreshAll()
        {
            RefreshStatus();
            if (session != null)
            {
                boardBox.Text = RenderBoard();
                UpdateScene();
            }
        }

        // ---------- 그래픽 (DirectContext3D) ----------

        private void UpdateScene()
        {
            if (session == null) return;
            if (objDirty)
            {
                LaserScene.BuildObjects(session.Board, beamDone ? lastBeam : null);
                objDirty = false;
            }
            LaserScene.BuildCursor(session.Board, cursor, tool, mirrorOri);
            GameHost.RequestRefresh();
        }

        private void StopBeam()
        {
            if (beamTimer != null) beamTimer.Stop();
            beamDone = false;
            lastBeam = null;
            LaserScene.ClearBeam();
        }

        private void StartBeamAnim()
        {
            beamFrac = 0.0;
            beamDone = false;
            if (beamTimer == null)
            {
                beamTimer = new DispatcherTimer();
                beamTimer.Interval = TimeSpan.FromMilliseconds(70);
                beamTimer.Tick += delegate { BeamTick(); };
            }
            beamTimer.Start();
        }

        private void BeamTick()
        {
            if (session == null || lastBeam == null) { beamTimer.Stop(); return; }
            beamFrac += 0.09;
            if (beamFrac >= 1.0)
            {
                beamFrac = 1.0;
                beamTimer.Stop();
                beamDone = true;
                objDirty = true;
            }
            LaserScene.BuildBeam(session.Board, lastBeam, beamFrac);
            RefreshAll();
        }

        private void ShowPlanView()
        {
            if (session == null) return;
            int fl = cursor.Z, sx = session.Board.SizeX, sy = session.Board.SizeY;
            GameHost.Request(delegate (UIApplication app) { GameHost.ShowPlan(app, fl, sx, sy); });
        }

        private void Show3DView()
        {
            if (session == null) return;
            int sx = session.Board.SizeX, sy = session.Board.SizeY, sz = session.Board.SizeZ;
            GameHost.Request(delegate (UIApplication app) { GameHost.Show3D(app, sx, sy, sz); });
        }

        // ---------- 스테이지 ----------

        private int ParseStage()
        {
            int id;
            if (!int.TryParse(stageBox.Text, out id)) id = 1;
            if (id < 1) id = 1;
            if (id > 100) id = 100;
            stageBox.Text = id.ToString();
            return id;
        }

        private void StartStage(int id)
        {
            if (busy) { Log("생성 중입니다. 잠시만 기다리십시오."); return; }
            bool bypass = ignoreLock.IsChecked == true;
            if (!bypass && !store.IsUnlocked(id)) { Log("잠긴 스테이지입니다."); return; }

            StageInfo st = StageCatalog.Get(id);
            stageBox.Text = id.ToString();
            busy = true;
            session = null;
            RefreshStatus();
            Log("[" + st.Title + "] 맵 생성 중... (수 초~수십 초)");

            if (cts != null) cts.Cancel();
            cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            int seed = Environment.TickCount;
            Stopwatch sw = Stopwatch.StartNew();

            Task<Puzzle> task = Task.Run<Puzzle>(delegate { return StageGenerator.Generate(st, seed, token); });
            task.ContinueWith(delegate (Task<Puzzle> t)
            {
                busy = false;
                sw.Stop();
                if (t.IsFaulted || t.IsCanceled || t.Result == null)
                {
                    Log("맵 생성에 실패했습니다. 다시 시도하십시오.");
                    RefreshStatus();
                    return;
                }
                Log("맵 생성 완료 (" + sw.ElapsedMilliseconds + "ms, 최소 턴 " + t.Result.MinTurns
                    + (t.Result.MinTurnsProven ? ", 증명" : ", 미증명") + ")");
                BeginSession(st, t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void BeginSession(StageInfo st, Puzzle p)
        {
            stage = st;
            session = new GameSession(p, st);
            store.SubmitPlay(st.Id);
            SafeSave();
            StopBeam();
            mirrorOri = 0;
            tool = 0;
            cursor = p.Emitters.Count > 0 ? p.Emitters[0] : new Int3(0, 0, 0);
            LaserScene.SetActiveFloor(cursor.Z);
            LaserScene.BuildStage(session.Board);
            objDirty = true;

            int fl = p.Floors, sx = p.Grid.SizeX, sy = p.Grid.SizeY, floor = cursor.Z;
            GameHost.Request(delegate (UIApplication app) { GameHost.PrepareStage(app, fl, sx, sy, floor); });
            session.StartClock();
            GameHost.StartPicking();
            RefreshAll();
        }

        private void SafeSave()
        {
            try { store.Save(); }
            catch (Exception ex) { Log("기록 저장 실패: " + ex.Message); }
        }

        // ---------- 입력 ----------

        public bool HandleKey(int vk)
        {
            try
            {
                if (session == null || session.State != SessionState.Playing) return false;
                if (System.Windows.Input.Keyboard.FocusedElement is WTextBox) return false;

                switch (vk)
                {
                    case 0x25: MoveCursor(-1, 0); return true;    // Left
                    case 0x27: MoveCursor(1, 0); return true;     // Right
                    case 0x26: MoveCursor(0, 1); return true;     // Up
                    case 0x28: MoveCursor(0, -1); return true;    // Down
                    case 0x21: ChangeFloor(1); return true;       // PageUp
                    case 0x22: ChangeFloor(-1); return true;      // PageDown
                    case 0x20: DoTool(); return true;             // Space
                    case 0x52: Rotate(KeyHook.ShiftDown()); return true;   // R
                    case 0x46: Fire(); return true;               // F
                    case 0x55: Undo(); return true;               // U
                    case 0x31: SetTool(0); return true;
                    case 0x32: SetTool(1); return true;
                    case 0x33: SetTool(2); return true;
                }
            }
            catch (Exception ex)
            {
                Log("입력 처리 오류: " + ex.Message);
            }
            return false;
        }

        public void OnPlanClick(XYZ p)
        {
            if (session == null || session.State != SessionState.Playing) return;
            int cx = (int)Math.Floor(p.X / GameHost.CellFt);
            int cy = (int)Math.Floor(p.Y / GameHost.CellFt);
            Int3 c = new Int3(cx, cy, cursor.Z);
            if (!session.Board.InBounds(c))
            {
                Log("격자 범위 밖입니다: (" + cx + "," + cy + ")");
                return;
            }
            cursor = c;
            RefreshAll();
        }

        private void MoveCursor(int dx, int dy)
        {
            LGrid g = session.Board;
            int nx = Math.Max(0, Math.Min(g.SizeX - 1, cursor.X + dx));
            int ny = Math.Max(0, Math.Min(g.SizeY - 1, cursor.Y + dy));
            cursor = new Int3(nx, ny, cursor.Z);
            RefreshAll();
        }

        private void ChangeFloor(int d)
        {
            if (session == null) return;
            int nz = Math.Max(0, Math.Min(session.Board.SizeZ - 1, cursor.Z + d));
            if (nz == cursor.Z) return;
            cursor = new Int3(cursor.X, cursor.Y, nz);
            LaserScene.SetActiveFloor(nz);
            int sx = session.Board.SizeX, sy = session.Board.SizeY;
            GameHost.Request(delegate (UIApplication app) { GameHost.ActivateFloor(app, nz, sx, sy, false); });
            RefreshAll();
        }

        private void SetTool(int t)
        {
            tool = t;
            RefreshAll();
        }

        private void Rotate(bool vertical)
        {
            if (session == null) return;
            if (vertical)
            {
                if (session.Board.SizeZ == 1) { Log("1층 맵에서는 수직 거울을 사용할 수 없습니다."); return; }
                mirrorOri = mirrorOri < 4 ? 4 : 4 + ((mirrorOri - 4 + 1) % 8);
            }
            else
            {
                mirrorOri = mirrorOri >= 4 ? 0 : (mirrorOri + 1) % 4;
            }
            RefreshAll();
        }

        private static string ResultText(ActionResult r)
        {
            switch (r)
            {
                case ActionResult.Ok: return "";
                case ActionResult.GameOver: return "게임이 끝났습니다.";
                case ActionResult.NoTurns: return "남은 턴이 없습니다. 발사하십시오.";
                case ActionResult.InvalidCell: return "배치할 수 없는 칸입니다.";
                case ActionResult.MirrorLimitReached: return "배치 가능한 거울을 모두 사용했습니다.";
                default: return "제거할 수 없습니다.";
            }
        }

        private void DoTool()
        {
            if (session == null || session.State != SessionState.Playing) return;
            ActionResult r;
            if (tool == 0) r = session.TryPlaceMirror(cursor, mirrorOri);
            else if (tool == 1) r = session.TryPlaceWall(cursor);
            else r = session.TryRemoveWall(cursor);

            if (r != ActionResult.Ok) Log(ResultText(r));
            else
            {
                StopBeam();
                objDirty = true;
            }
            RefreshAll();
        }

        private void Undo()
        {
            if (session == null) return;
            if (!session.TryUndo()) Log("되돌릴 수 없습니다.");
            else
            {
                StopBeam();
                objDirty = true;
            }
            RefreshAll();
        }

        private void Fire()
        {
            if (session == null) return;
            FireReport rep = session.Fire();
            if (rep == null) return;
            lastBeam = rep.Beam;
            objDirty = true;
            StartBeamAnim();

            switch (rep.Outcome)
            {
                case FireOutcome.Won:
                    {
                        StageResult r = rep.Result;
                        Log("클리어! 등급 " + GradeCalculator.ToText(r.Grade) + " | 턴 " + r.TurnsUsed + " (최소 " + r.MinTurns
                            + (r.BeatAi ? ", AI 돌파" : "") + ") | " + r.ElapsedSeconds.ToString("0.0") + "초");
                        store.SubmitWin(stage.Id, r);
                        SafeSave();
                        break;
                    }
                case FireOutcome.Miss:
                    Log("명중하지 못했습니다. 남은 턴 " + session.TurnsLeft);
                    break;
                case FireOutcome.RuleViolation:
                    Log("미션 규칙 위반: 기회 1번 소진 (남은 기회 " + rep.ChancesLeft + ")");
                    break;
                case FireOutcome.TurnsExhausted:
                    Log("턴 소진: 기회 1번 소진 (남은 기회 " + rep.ChancesLeft + ")");
                    break;
            }

            if (rep.State == SessionState.Failed)
                Log("스테이지 실패: 기회를 모두 소진했습니다. [새 맵(재시작)]으로 재도전하십시오.");
            RefreshAll();
        }
    }
}
