using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using GomokuCore;

namespace RevitGomokuAddin
{
    internal sealed class FileLogProgress : IProgress<string>
    {
        private readonly string _path;
        private readonly object _lock = new object();

        public FileLogProgress(string path)
        {
            _path = path;
        }

        public void Report(string value)
        {
            lock (_lock)
            {
                try
                {
                    File.AppendAllText(_path, value + Environment.NewLine, Encoding.UTF8);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    // ======================================================================
    // 리본 버튼: 오프닝 평가 (백그라운드 자기대국 -> openings.csv 갱신)
    // ======================================================================
    [Transaction(TransactionMode.Manual)]
    public class GomokuEvaluateCommand : IExternalCommand
    {
        private static int _running;   // 0=대기, 1=실행 중

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                TaskDialog.Show("Gomoku", "오프닝 평가가 이미 실행 중입니다.");
                return Result.Cancelled;
            }

            try
            {
                var settings = new OpeningEvaluatorSettings { GamesPerOpening = 8, Level = 2, MaxStones = 80 };

                var td = new TaskDialog("Gomoku 오프닝 평가")
                {
                    MainContent = "26개 오프닝 x " + settings.GamesPerOpening
                        + "판 자기대국을 백그라운드로 실행합니다.\n수 분~수십 분 걸릴 수 있으며, 진행 상황은 evaluate.log 에 기록됩니다.\n"
                        + "완료되면 openings.csv 가 갱신되고, 다음 게임 시작부터 반영됩니다.\n\n계속하시겠습니까?",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (td.Show() != TaskDialogResult.Yes)
                {
                    Interlocked.Exchange(ref _running, 0);
                    return Result.Cancelled;
                }

                Directory.CreateDirectory(GomokuConstants.DataFolder);
                string csv = Path.Combine(GomokuConstants.DataFolder, "openings.csv");
                string log = Path.Combine(GomokuConstants.DataFolder, "evaluate.log");
                List<OpeningInfo> book = OpeningBook.LoadOrCreate(csv);
                File.WriteAllText(log, "시작 " + DateTime.Now + Environment.NewLine, Encoding.UTF8);

                Task.Run(() => RunEvaluation(book, settings, csv, log));
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _running, 0);
                return GomokuLog.Fail(GetType().Name, ex, ref message);
            }
        }

        private static void RunEvaluation(List<OpeningInfo> book, OpeningEvaluatorSettings settings, string csv, string log)
        {
            string summary;
            try
            {
                var progress = new FileLogProgress(log);
                DateTime start = DateTime.Now;
                OpeningEvaluator.Evaluate(book, settings, progress, CancellationToken.None);
                OpeningBook.SaveCsv(csv, book);

                var sb = new StringBuilder();
                sb.AppendLine("오프닝 평가 완료 (" + (DateTime.Now - start).TotalMinutes.ToString("0.0") + "분)");
                sb.AppendLine("저장: " + csv);
                sb.AppendLine();
                foreach (OpeningInfo o in book.OrderBy(x => Math.Abs(x.BlackWinRate - 0.5)))
                {
                    sb.AppendLine(o.Id + "  흑 " + (o.BlackWinRate * 100.0).ToString("0.0") + "%");
                }
                summary = sb.ToString();
            }
            catch (Exception ex)
            {
                summary = "오프닝 평가 실패: " + ex.Message;
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }

            string text = summary;
            App.Actions.Enqueue(app => TaskDialog.Show("Gomoku", text));
        }
    }

    // ======================================================================
    // 리본 버튼: 패밀리 재생성 (.rfa 강제 재생성)
    // ======================================================================
    [Transaction(TransactionMode.Manual)]
    public class GomokuRebuildFamiliesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var td = new TaskDialog("Gomoku 패밀리 재생성")
                {
                    MainContent = "오목판/먹선/돌 패밀리(.rfa)를 다시 생성합니다.\n"
                        + "직접 수정한 내용은 덮어써집니다.\n폴더: " + GomokuConstants.FamiliesFolder + "\n\n계속하시겠습니까?",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (td.Show() != TaskDialogResult.Yes) return Result.Cancelled;

                FamilyBuilder.EnsureFamilies(commandData.Application.Application, true);
                TaskDialog.Show("Gomoku", "패밀리를 다시 생성했습니다.\n'판 배치' 또는 '게임 시작'을 누르면 프로젝트에 반영됩니다.");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                return GomokuLog.Fail(GetType().Name, ex, ref message);
            }
        }
    }
    // ======================================================================
    // 리본 버튼: 진단 (패밀리/인스턴스/재질/뷰/DirectContext3D 상태 점검 -> gomoku.log)
    // ======================================================================
    [Transaction(TransactionMode.Manual)]
    public class GomokuDiagnoseCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication uiapp = commandData.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                var sb = new StringBuilder();

                sb.AppendLine("Revit " + uiapp.Application.VersionNumber + " / " + uiapp.Application.Language);
                sb.AppendLine("패밀리 폴더: " + GomokuConstants.FamiliesFolder);
                if (Directory.Exists(GomokuConstants.FamiliesFolder))
                {
                    foreach (string f in Directory.GetFiles(GomokuConstants.FamiliesFolder))
                    {
                        var fi = new FileInfo(f);
                        sb.AppendLine("  " + fi.Name + "  " + fi.Length + " bytes  " + fi.LastWriteTime);
                    }
                }
                else
                {
                    sb.AppendLine("  (폴더 없음)");
                }

                if (uidoc == null)
                {
                    sb.AppendLine("열려 있는 프로젝트 없음");
                }
                else
                {
                    Document doc = uidoc.Document;
                    View view = doc.ActiveView;
                    sb.AppendLine("활성 뷰: " + view.Name + " (" + view.ViewType + ", 스타일 " + view.DisplayStyle
                        + ", 상세 수준 " + view.DetailLevel + ")");

                    sb.AppendLine("로드된 Gomoku 패밀리:");
                    foreach (Family f in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
                    {
                        if (f.Name == null || !f.Name.StartsWith("Gomoku", StringComparison.OrdinalIgnoreCase)) continue;
                        sb.AppendLine("  " + f.Name + " (타입 " + f.GetFamilySymbolIds().Count + "개)");
                    }

                    sb.AppendLine("배치된 인스턴스:");
                    List<FamilyInstance> inst = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance))
                        .Cast<FamilyInstance>()
                        .Where(fi => fi.Symbol != null && fi.Symbol.Family != null
                            && fi.Symbol.Family.Name.StartsWith("Gomoku", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    foreach (IGrouping<string, FamilyInstance> grp in inst.GroupBy(fi => fi.Symbol.Family.Name))
                    {
                        FamilyInstance first = grp.First();
                        BoundingBoxXYZ bb = first.get_BoundingBox(null);
                        string matText = "-";
                        string[] names = { GomokuConstants.BoardMaterialParam, GomokuConstants.LineMaterialParam, GomokuConstants.StoneMaterialParam };
                        foreach (string pn in names)
                        {
                            Parameter p = first.LookupParameter(pn);
                            if (p == null) continue;
                            Element me = p.AsElementId() == ElementId.InvalidElementId ? null : doc.GetElement(p.AsElementId());
                            matText = pn + "=" + (me == null ? "(미설정)" : me.Name);
                        }
                        sb.AppendLine("  " + grp.Key + " x" + grp.Count() + "  재질 " + matText + "  범위 "
                            + (bb == null ? "null (형상 없음 또는 비가시)" : bb.Min + " ~ " + bb.Max));
                    }
                    if (inst.Count == 0) sb.AppendLine("  (없음)");

                    sb.AppendLine("재질:");
                    string[] mats = { GomokuConstants.BlackMaterialName, GomokuConstants.WhiteMaterialName,
                                      GomokuConstants.BoardMaterialName, GomokuConstants.InkMaterialName };
                    foreach (string mn in mats)
                    {
                        Material m = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                            .FirstOrDefault(x => x.Name == mn);
                        if (m == null) { sb.AppendLine("  " + mn + ": 없음"); continue; }
                        sb.AppendLine("  " + mn + ": 색 " + m.Color.Red + "," + m.Color.Green + "," + m.Color.Blue
                            + "  렌더 외관 음영 사용=" + m.UseRenderAppearanceForShading);
                    }
                }

                GomokuDirectServer srv = GomokuDirectServer.Instance;
                sb.AppendLine("DirectContext3D 서버: " + (srv == null ? "등록되지 않음" : "등록됨, 렌더 호출 " + srv.RenderCount + "회"));

                string text = sb.ToString();
                GomokuLog.Write("[진단]" + Environment.NewLine + text);
                TaskDialog.Show("Gomoku 진단", text + "\n(같은 내용이 gomoku.log 에 기록되었습니다)");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                return GomokuLog.Fail(GetType().Name, ex, ref message);
            }
        }
    }
}
