using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace RevitGomokuAddin
{
    // ======================================================================
    // 애드인 진입점: 리본 탭/패널/버튼 등록, ExternalEvent 핸들러 생성
    // ======================================================================
    public class App : IExternalApplication
    {
        /// <summary>Revit API 컨텍스트 밖(WPF, 백그라운드)에서 Revit 작업을 예약할 때 사용.</summary>
        public static RevitActionHandler Actions { get; private set; }

        public Result OnStartup(UIControlledApplication application)
        {
            Actions = new RevitActionHandler();
            Actions.Event = ExternalEvent.Create(Actions);

            try
            {
                GomokuDirectServer.Register();
            }
            catch (Exception)
            {
                // DirectContext3D 등록 실패 시에도 나머지 기능은 동작 (미리보기/표시만 비활성)
            }

            const string tabName = "Gomoku";
            try
            {
                application.CreateRibbonTab(tabName);
            }
            catch (Exception)
            {
                // 이미 존재하면 무시
            }

            RibbonPanel panel = application.CreateRibbonPanel(tabName, "오목");
            string asm = Assembly.GetExecutingAssembly().Location;

            panel.AddItem(new PushButtonData(
                "GomokuPlay", "게임 시작", asm, typeof(GomokuPlayCommand).FullName)
            {
                ToolTip = "오목 HUD를 열고 게임을 시작합니다 (렌주 / 타라구치-10)."
            });

            panel.AddItem(new PushButtonData(
                "GomokuSetup", "판 배치", asm, typeof(GomokuSetupCommand).FullName)
            {
                ToolTip = "오목판, 먹선, 시험용 돌(크기 7종)을 배치합니다. 패밀리가 없으면 자동 생성합니다."
            });

            panel.AddItem(new PushButtonData(
                "GomokuClear", "판 삭제", asm, typeof(GomokuClearCommand).FullName)
            {
                ToolTip = "배치된 오목판과 돌을 모두 삭제합니다."
            });

            panel.AddItem(new PushButtonData(
                "GomokuEvaluate", "오프닝 평가", asm, typeof(GomokuEvaluateCommand).FullName)
            {
                ToolTip = "26개 오프닝을 자기대국으로 평가해 흑 승률을 openings.csv에 저장합니다."
            });

            panel.AddItem(new PushButtonData(
                "GomokuRebuild", "패밀리 재생성", asm, typeof(GomokuRebuildFamiliesCommand).FullName)
            {
                ToolTip = "오목판/돌 패밀리(.rfa)를 다시 생성합니다 (직접 수정한 내용은 덮어써짐)."
            });

            panel.AddItem(new PushButtonData(
                "GomokuDiagnose", "진단", asm, typeof(GomokuDiagnoseCommand).FullName)
            {
                ToolTip = "패밀리, 재질, 뷰, DirectContext3D 상태를 점검해 gomoku.log 에 기록합니다."
            });

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                GomokuDirectServer.Unregister();
            }
            catch (Exception)
            {
            }
            return Result.Succeeded;
        }
    }

    // ======================================================================
    // ExternalEvent: 다른 스레드에서 받은 작업을 Revit 스레드에서 실행
    // ======================================================================
    public sealed class RevitActionHandler : IExternalEventHandler
    {
        private readonly ConcurrentQueue<Action<UIApplication>> _queue = new ConcurrentQueue<Action<UIApplication>>();

        public ExternalEvent Event { get; set; }

        public event Action<Exception> ErrorOccurred;

        public void Enqueue(Action<UIApplication> action)
        {
            _queue.Enqueue(action);
            if (Event != null) Event.Raise();
        }

        public void Execute(UIApplication app)
        {
            Action<UIApplication> action;
            while (_queue.TryDequeue(out action))
            {
                try
                {
                    action(app);
                }
                catch (Exception ex)
                {
                    Action<Exception> handler = ErrorOccurred;
                    if (handler != null) handler(ex);
                }
            }
        }

        public string GetName()
        {
            return "Gomoku Action Handler";
        }
    }

    // ======================================================================
    // 패밀리 로드 옵션: 이미 있으면 덮어쓰기 (직접 수정한 .rfa 반영)
    // ======================================================================
    public sealed class OverwriteFamilyLoadOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = true;
            return true;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source,
                                        out bool overwriteParameterValues)
        {
            source = FamilySource.Family;
            overwriteParameterValues = true;
            return true;
        }
    }

    /// <summary>프로젝트에 로드된 오목 패밀리 심볼/재질 묶음.</summary>
    public sealed class FamilySet
    {
        public FamilySymbol Board;
        public FamilySymbol Lines;
        public FamilySymbol[] Stones = new FamilySymbol[GomokuConstants.StoneSizeFactors.Length];
        public ElementId BlackMaterial = ElementId.InvalidElementId;
        public ElementId WhiteMaterial = ElementId.InvalidElementId;
        public ElementId BoardMaterial = ElementId.InvalidElementId;
        public ElementId InkMaterial = ElementId.InvalidElementId;
        public ElementId GhostMaterial = ElementId.InvalidElementId;
        public ElementId ForbiddenMaterial = ElementId.InvalidElementId;
        public ElementId CandidateMaterial = ElementId.InvalidElementId;
    }

    // ======================================================================
    // 배치/삭제/좌표 변환 (모든 Revit 모델 수정은 Revit API 컨텍스트 + Transaction 안에서 호출)
    // ======================================================================
    public static class BoardPlacer
    {
        public const int BoardSize = 15;

        /// <summary>격자 좌표(0~14) -> 월드 좌표. x는 +X, y는 아래쪽(-Y) 방향. 판 윗면 높이 = origin.Z.</summary>
        public static XYZ ToWorld(XYZ origin, int gx, int gy)
        {
            double g = GomokuConstants.Ft(GomokuConstants.GridMm);
            int c = BoardSize / 2;
            return new XYZ(origin.X + (gx - c) * g, origin.Y - (gy - c) * g, origin.Z);
        }

        /// <summary>월드 좌표 -> 가장 가까운 격자 좌표. 판 바깥(허용 반 칸 초과)이면 false.</summary>
        public static bool TryToGrid(XYZ origin, XYZ world, out int gx, out int gy)
        {
            double g = GomokuConstants.Ft(GomokuConstants.GridMm);
            int c = BoardSize / 2;
            gx = (int)Math.Round((world.X - origin.X) / g) + c;
            gy = (int)Math.Round(-(world.Y - origin.Y) / g) + c;
            return gx >= 0 && gx < BoardSize && gy >= 0 && gy < BoardSize;
        }

        /// <summary>활성 뷰가 평면도면 그 레벨, 아니면 가장 낮은 레벨.</summary>
        public static Level ResolveLevel(Document doc)
        {
            var vp = doc.ActiveView as ViewPlan;
            if (vp != null && vp.GenLevel != null) return vp.GenLevel;

            Level lowest = new FilteredElementCollector(doc)
                .OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(l => l.Elevation).FirstOrDefault();
            if (lowest == null) throw new InvalidOperationException("프로젝트에 레벨이 없습니다.");
            return lowest;
        }

        /// <summary>패밀리 파일을 프로젝트로 로드 (트랜잭션 밖에서 호출). 이미 있으면 덮어쓴다.</summary>
        public static void LoadFamilies(Document doc)
        {
            LoadOne(doc, FamilyBuilder.BoardPath);
            LoadOne(doc, FamilyBuilder.LinesPath);
            LoadOne(doc, FamilyBuilder.StonePath);
        }

        private static bool IsLoaded(Document doc, string familyName, out int symbolCount)
        {
            symbolCount = 0;
            foreach (Family f in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
            {
                if (f.Name == familyName)
                {
                    symbolCount = f.GetFamilySymbolIds().Count;
                    return true;
                }
            }
            return false;
        }

        /// <summary>.rfa 를 프로젝트로 로드. 방법 3가지를 순서대로 시도하고, 모두 실패하면 상세 내용과 함께 예외.</summary>
        private static void LoadOne(Document doc, string path)
        {
            if (!System.IO.File.Exists(path))
                throw new System.IO.FileNotFoundException("패밀리 파일이 없습니다: " + path);

            string name = System.IO.Path.GetFileNameWithoutExtension(path);
            var log = new System.Text.StringBuilder();
            int n;
            Family fam;

            // A) 덮어쓰기 옵션 (트랜잭션 밖)
            try
            {
                bool ok = doc.LoadFamily(path, new OverwriteFamilyLoadOptions(), out fam);
                log.AppendLine("A(옵션) 결과=" + ok);
            }
            catch (Exception ex)
            {
                log.AppendLine("A(옵션) 예외: " + ex.Message);
            }
            if (IsLoaded(doc, name, out n) && n > 0)
            {
                GomokuLog.Write("LoadFamily " + name + " 성공(A) 타입 " + n + "개");
                return;
            }

            // B) 단순 오버로드 (트랜잭션 밖)
            try
            {
                bool ok = doc.LoadFamily(path, out fam);
                log.AppendLine("B(단순) 결과=" + ok);
            }
            catch (Exception ex)
            {
                log.AppendLine("B(단순) 예외: " + ex.Message);
            }
            if (IsLoaded(doc, name, out n) && n > 0)
            {
                GomokuLog.Write("LoadFamily " + name + " 성공(B) 타입 " + n + "개");
                return;
            }

            // C) 트랜잭션 안에서
            try
            {
                using (var t = new Transaction(doc, "Load Gomoku family"))
                {
                    t.Start();
                    bool ok = doc.LoadFamily(path, new OverwriteFamilyLoadOptions(), out fam);
                    t.Commit();
                    log.AppendLine("C(트랜잭션) 결과=" + ok);
                }
            }
            catch (Exception ex)
            {
                log.AppendLine("C(트랜잭션) 예외: " + ex.Message);
            }
            if (IsLoaded(doc, name, out n) && n > 0)
            {
                GomokuLog.Write("LoadFamily " + name + " 성공(C) 타입 " + n + "개");
                return;
            }

            string state = IsLoaded(doc, name, out n) ? "로드됨 (타입 " + n + "개)" : "로드되지 않음";
            string detail = "패밀리 로드 실패: " + name + " - " + state + "\n" + log
                + "파일: " + path + " (" + new System.IO.FileInfo(path).Length + " bytes)\n"
                + "타입이 0개이면 '패밀리 재생성'을 다시 실행하세요.";
            GomokuLog.Write(detail);
            throw new InvalidOperationException(detail);
        }

        /// <summary>오목 패밀리를 못 찾았을 때 프로젝트에 로드된 오목 관련 패밀리 현황을 포함한 예외.</summary>
        private static Exception FamilyMissing(Document doc, string what)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("패밀리 또는 타입을 찾지 못했습니다: " + what);
            sb.AppendLine("프로젝트에 로드된 Gomoku 패밀리:");
            int count = 0;
            foreach (Family f in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
            {
                if (f.Name == null || !f.Name.StartsWith("Gomoku", StringComparison.OrdinalIgnoreCase)) continue;
                sb.AppendLine("  " + f.Name + " (타입 " + f.GetFamilySymbolIds().Count + "개)");
                count++;
            }
            if (count == 0) sb.AppendLine("  (없음)");
            sb.AppendLine("해결: '패밀리 재생성'을 먼저 실행한 뒤 다시 시도하세요.");
            return new InvalidOperationException(sb.ToString());
        }

        /// <summary>로드된 패밀리의 심볼을 찾아 활성화 (트랜잭션 안에서 호출).</summary>
        public static FamilySet GetFamilySet(Document doc)
        {
            var fs = new FamilySet();

            foreach (Family fam in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
            {
                if (fam.Name == GomokuConstants.BoardFamily)
                {
                    fs.Board = FirstSymbol(doc, fam);
                }
                else if (fam.Name == GomokuConstants.LinesFamily)
                {
                    fs.Lines = FirstSymbol(doc, fam);
                }
                else if (fam.Name == GomokuConstants.StoneFamily)
                {
                    foreach (ElementId id in fam.GetFamilySymbolIds())
                    {
                        var s = doc.GetElement(id) as FamilySymbol;
                        if (s == null) continue;
                        int idx = ParseVariant(s.Name);
                        if (idx >= 0 && idx < fs.Stones.Length) fs.Stones[idx] = s;
                    }
                }
            }

            if (fs.Board == null) throw FamilyMissing(doc, GomokuConstants.BoardFamily);
            if (fs.Lines == null) throw FamilyMissing(doc, GomokuConstants.LinesFamily);
            for (int i = 0; i < fs.Stones.Length; i++)
            {
                if (fs.Stones[i] == null)
                    throw FamilyMissing(doc, GomokuConstants.StoneFamily + " / " + GomokuConstants.StoneTypePrefix + (i + 1));
            }

            Activate(fs.Board);
            Activate(fs.Lines);
            foreach (FamilySymbol s in fs.Stones) Activate(s);
            return fs;
        }

        private static FamilySymbol FirstSymbol(Document doc, Family fam)
        {
            foreach (ElementId id in fam.GetFamilySymbolIds())
            {
                var s = doc.GetElement(id) as FamilySymbol;
                if (s != null) return s;
            }
            return null;
        }

        private static int ParseVariant(string typeName)
        {
            string prefix = GomokuConstants.StoneTypePrefix;
            if (typeName == null || !typeName.StartsWith(prefix, StringComparison.Ordinal)) return -1;
            int n;
            return int.TryParse(typeName.Substring(prefix.Length), out n) ? n - 1 : -1;
        }

        private static void Activate(FamilySymbol s)
        {
            if (!s.IsActive) s.Activate();
        }

        /// <summary>프로젝트 재질 생성 (없을 때만 생성하고 색을 지정, 이미 있으면 사용자가 수정한 값 유지).</summary>
        public static void EnsureMaterials(Document doc, FamilySet fs)
        {
            fs.BlackMaterial = EnsureMaterial(doc, GomokuConstants.BlackMaterialName, new Color(28, 28, 30), 80, 70);
            fs.WhiteMaterial = EnsureMaterial(doc, GomokuConstants.WhiteMaterialName, new Color(240, 238, 230), 60, 60);
            fs.BoardMaterial = EnsureMaterial(doc, GomokuConstants.BoardMaterialName, new Color(214, 170, 100), 20, 30);
            fs.InkMaterial = EnsureMaterial(doc, GomokuConstants.InkMaterialName, new Color(25, 20, 15), 10, 10);
            fs.GhostMaterial = EnsureMaterial(doc, "Gomoku_Ghost", new Color(150, 190, 255), 20, 30, 100);
            fs.ForbiddenMaterial = EnsureMaterial(doc, "Gomoku_Forbidden", new Color(230, 40, 40), 20, 30, 40);
            fs.CandidateMaterial = EnsureMaterial(doc, "Gomoku_Candidate", new Color(60, 140, 255), 20, 30, 35);
        }

        private static ElementId EnsureMaterial(Document doc, string name, Color color, int shininess, int smoothness, int transparency = -1)
        {
            Material m = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .FirstOrDefault(x => x.Name == name);
            if (m != null)
            {
                if (m.UseRenderAppearanceForShading) m.UseRenderAppearanceForShading = false;
                if (transparency >= 0) m.Transparency = transparency;
                return m.Id;
            }

            ElementId id = Material.Create(doc, name);
            m = doc.GetElement(id) as Material;
            if (m != null)
            {
                m.UseRenderAppearanceForShading = false;
                m.Color = color;
                m.Shininess = shininess;
                m.Smoothness = smoothness;
                if (transparency >= 0) m.Transparency = transparency;
            }
            return id;
        }

        private static void SetMaterialParam(Element e, string paramName, ElementId materialId)
        {
            Parameter p = e.LookupParameter(paramName);
            if (p != null && !p.IsReadOnly) p.Set(materialId);
        }

        /// <summary>오목판 + 먹선을 origin(판 중심, 윗면 높이)에 배치.</summary>
        public static List<ElementId> PlaceBoard(Document doc, FamilySet fs, Level level, XYZ origin)
        {
            var ids = new List<ElementId>();

            FamilyInstance board = doc.Create.NewFamilyInstance(origin, fs.Board, level, StructuralType.NonStructural);
            SetMaterialParam(board, GomokuConstants.BoardMaterialParam, fs.BoardMaterial);
            ids.Add(board.Id);

            FamilyInstance lines = doc.Create.NewFamilyInstance(origin, fs.Lines, level, StructuralType.NonStructural);
            SetMaterialParam(lines, GomokuConstants.LineMaterialParam, fs.InkMaterial);
            ids.Add(lines.Id);

            return ids;
        }

        /// <summary>
        /// 돌 1개 배치. color: 1=흑, 2=백 (GomokuCore.Stone 값과 동일).
        /// variant: 0~6 크기 타입 지정, -1이면 (좌표, 색) 기반 고정 난수로 선택 -> 같은 자리는 항상 같은 크기.
        /// </summary>
        public static ElementId PlaceStone(Document doc, FamilySet fs, Level level, XYZ origin,
                                           int gx, int gy, int color, int variant)
        {
            if (variant < 0)
            {
                int seed = gx * 1009 + gy * 31 + color * 7919;
                variant = new Random(seed).Next(fs.Stones.Length);
            }
            variant = Math.Max(0, Math.Min(fs.Stones.Length - 1, variant));

            XYZ p = ToWorld(origin, gx, gy);
            FamilyInstance stone = doc.Create.NewFamilyInstance(p, fs.Stones[variant], level, StructuralType.NonStructural);
            SetMaterialParam(stone, GomokuConstants.StoneMaterialParam, color == 1 ? fs.BlackMaterial : fs.WhiteMaterial);
            return stone.Id;
        }

        /// <summary>15x15 모든 교차점에 거의 투명한 '유령 돌'을 배치. 클릭(선택) 감지와 마우스 오버 강조에 사용.</summary>
        public static Dictionary<int, ElementId> PlaceGhosts(Document doc, FamilySet fs, Level level, XYZ origin)
        {
            var map = new Dictionary<int, ElementId>();
            FamilySymbol sym = fs.Stones[fs.Stones.Length / 2];
            for (int y = 0; y < BoardSize; y++)
            {
                for (int x = 0; x < BoardSize; x++)
                {
                    XYZ p = ToWorld(origin, x, y);
                    FamilyInstance g = doc.Create.NewFamilyInstance(p, sym, level, StructuralType.NonStructural);
                    SetMaterialParam(g, GomokuConstants.StoneMaterialParam, fs.GhostMaterial);
                    map[y * BoardSize + x] = g.Id;
                }
            }
            return map;
        }

        private static bool IsGomokuFamily(string name)
        {
            return name == GomokuConstants.BoardFamily
                || name == GomokuConstants.LinesFamily
                || name == GomokuConstants.StoneFamily;
        }

        /// <summary>오목 패밀리 인스턴스(판, 먹선, 돌)를 모두 삭제. 삭제 개수 반환 (트랜잭션 안에서 호출).</summary>
        public static int ClearAll(Document doc)
        {
            List<ElementId> ids = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                .Where(fi => fi.Symbol != null && fi.Symbol.Family != null && IsGomokuFamily(fi.Symbol.Family.Name))
                .Select(fi => fi.Id).ToList();

            if (ids.Count > 0) doc.Delete(ids);
            return ids.Count;
        }
    }

    // ======================================================================
    // 리본 버튼: 판 배치 (패밀리 생성/로드, 판+먹선, 크기 확인용 돌 14개)
    // ======================================================================
    [Transaction(TransactionMode.Manual)]
    public class GomokuSetupCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "열려 있는 프로젝트가 없습니다.";
                return Result.Failed;
            }

            Document doc = uidoc.Document;
            if (doc.IsFamilyDocument)
            {
                message = "프로젝트 파일에서 실행하세요 (패밀리 편집기 불가).";
                return Result.Failed;
            }

            try
            {
                // 1) .rfa 생성(없을 때만) -> 2) 프로젝트로 로드 (둘 다 트랜잭션 밖)
                GomokuLog.Write("Setup: EnsureFamilies");
                FamilyBuilder.EnsureFamilies(uiapp.Application, false);
                GomokuLog.Write("Setup: LoadFamilies");
                BoardPlacer.LoadFamilies(doc);
                GomokuLog.Write("Setup: Place");

                Level level = BoardPlacer.ResolveLevel(doc);
                XYZ origin = new XYZ(0, 0, level.Elevation);

                int placedStones = 0;
                List<ElementId> boardIds = null;
                using (var t = new Transaction(doc, "Gomoku Setup"))
                {
                    t.Start();

                    BoardPlacer.ClearAll(doc);
                    FamilySet fs = BoardPlacer.GetFamilySet(doc);
                    BoardPlacer.EnsureMaterials(doc, fs);
                    boardIds = BoardPlacer.PlaceBoard(doc, fs, level, origin);

                    // 크기 7종 확인용: 3행에 흑 7개(S1~S7), 11행에 백 7개(S1~S7)
                    for (int i = 0; i < fs.Stones.Length; i++)
                    {
                        BoardPlacer.PlaceStone(doc, fs, level, origin, 4 + i, 3, 1, i);
                        BoardPlacer.PlaceStone(doc, fs, level, origin, 4 + i, 11, 2, i);
                        placedStones += 2;
                    }

                    t.Commit();
                }

                if (boardIds != null && boardIds.Count > 0) uidoc.ShowElements(boardIds[0]);

                TaskDialog.Show("Gomoku",
                    "배치 완료\n레벨: " + level.Name + "\n돌: " + placedStones + "개\n패밀리 폴더: " + GomokuConstants.FamiliesFolder);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                return GomokuLog.Fail(GetType().Name, ex, ref message);
            }
        }
    }

    // ======================================================================
    // 리본 버튼: 판 삭제
    // ======================================================================
    [Transaction(TransactionMode.Manual)]
    public class GomokuClearCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "열려 있는 프로젝트가 없습니다.";
                return Result.Failed;
            }

            Document doc = uidoc.Document;
            try
            {
                int count;
                using (var t = new Transaction(doc, "Gomoku Clear"))
                {
                    t.Start();
                    count = BoardPlacer.ClearAll(doc);
                    t.Commit();
                }

                TaskDialog.Show("Gomoku", "삭제된 요소: " + count + "개");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                return GomokuLog.Fail(GetType().Name, ex, ref message);
            }
        }
    }
}
