using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;

namespace RevitGomokuAddin
{
    /// <summary>
    /// 치수/이름 상수. 단위는 mm 로 적고 Ft()로 Revit 내부 단위(feet)로 변환한다.
    /// 패밀리를 직접 수정해도 아래 "이름"(패밀리명, 타입명, 파라미터명)이 같으면 코드는 그대로 동작한다.
    /// </summary>
    public static class GomokuConstants
    {
        // 전체 배율 (실제 오목판 대비). 1.0 = 실제 크기, 기본 10배.
        public const double Scale = 10.0;
        public const double MmToFeet = 1.0 / 304.8;

        // 판 (실제 기준 mm x Scale)
        public const double GridMm = 22.0 * Scale;            // 칸 간격 220 mm
        public const double MarginMm = 18.0 * Scale;          // 바깥 줄에서 판 가장자리까지
        public const double BoardThicknessMm = 36.0 * Scale;
        public const double GrooveWidthMm = 1.6 * Scale;      // 줄 홈 폭
        public const double GrooveDepthMm = 1.2 * Scale;      // 줄 홈 깊이
        public const double InkThicknessMm = 0.3 * Scale;     // 홈 바닥 먹선 두께
        public const double InkRecessMm = 0.4 * Scale;        // 먹선 윗면이 판 윗면보다 낮은 깊이
        public const double LineLiftMm = 0.2 * Scale;         // 3D에서 항상 보이는 모델 선의 판 윗면 위 높이
        public const double HoshiRadiusMm = 1.6 * Scale;      // 화점 반지름

        // 돌
        public const double StoneDiameterMm = 21.0 * Scale;   // 기준 지름 (칸 간격보다 작게)
        public const double StoneThicknessMm = 8.0 * Scale;   // 양면 볼록 렌즈의 전체 두께
        public static readonly double[] StoneSizeFactors = { 0.97, 0.98, 0.99, 1.00, 1.01, 1.02, 1.03 };
        public const double StoneThicknessSpread = 1.3;       // 지름 편차 대비 두께 편차 배수

        // 패밀리/타입/파라미터 이름
        public const string BoardFamily = "GomokuBoard";
        public const string LinesFamily = "GomokuBoardLines";
        public const string StoneFamily = "GomokuStone";
        public const string StoneTypePrefix = "S";            // 타입명: S1 ~ S7
        public const string BoardMaterialParam = "BoardMaterial";
        public const string StoneMaterialParam = "StoneMaterial";
        public const string LineMaterialParam = "LineMaterial";
        public const string ShowParamPrefix = "Show_S";

        // 프로젝트 재질 이름
        public const string BlackMaterialName = "Gomoku_Black";
        public const string WhiteMaterialName = "Gomoku_White";
        public const string BoardMaterialName = "Gomoku_Board";
        public const string InkMaterialName = "Gomoku_LineInk";

        public static double Ft(double mm)
        {
            return mm * MmToFeet;
        }

        public static string DataFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitGomoku");
            }
        }

        public static string FamiliesFolder
        {
            get { return Path.Combine(DataFolder, "Families"); }
        }
    }

    /// <summary>진단 로그: %AppData%\RevitGomoku\gomoku.log</summary>
    public static class GomokuLog
    {
        public static string LogPath
        {
            get { return Path.Combine(GomokuConstants.DataFolder, "gomoku.log"); }
        }

        public static void Write(string text)
        {
            try
            {
                Directory.CreateDirectory(GomokuConstants.DataFolder);
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>명령 실행 중 예외 처리: 로그 기록 + 상세 대화상자. IExternalCommand.Execute 의 catch 에서 사용.</summary>
        public static Autodesk.Revit.UI.Result Fail(string where, Exception ex, ref string message)
        {
            Write("[" + where + "] " + ex);
            Autodesk.Revit.UI.TaskDialog.Show("Gomoku 오류 (" + where + ")",
                ex.Message + "\n\n로그 파일:\n" + LogPath);
            message = "";
            return Autodesk.Revit.UI.Result.Failed;
        }
    }

    /// <summary>
    /// 오목판/먹선/돌 패밀리(.rfa)를 코드로 생성한다.
    /// 파일은 %AppData%\RevitGomoku\Families 에 저장되며, 이미 있으면 다시 만들지 않는다
    /// (직접 수정한 파일 유지). 초기화하려면 해당 .rfa 파일을 삭제한다.
    /// </summary>
    public static class FamilyBuilder
    {
        public static string BoardPath
        {
            get { return Path.Combine(GomokuConstants.FamiliesFolder, GomokuConstants.BoardFamily + ".rfa"); }
        }

        public static string LinesPath
        {
            get { return Path.Combine(GomokuConstants.FamiliesFolder, GomokuConstants.LinesFamily + ".rfa"); }
        }

        public static string StonePath
        {
            get { return Path.Combine(GomokuConstants.FamiliesFolder, GomokuConstants.StoneFamily + ".rfa"); }
        }

        /// <summary>없는 패밀리 파일만 생성. forceRebuild=true면 전부 다시 생성(덮어쓰기).</summary>
        /// <summary>패밀리 형상 코드가 바뀔 때마다 올린다. 저장된 버전과 다르면 .rfa 를 자동으로 다시 만든다.</summary>
        public const string FamilyVersion = "4";

        public static void EnsureFamilies(Application app, bool forceRebuild)
        {
            Directory.CreateDirectory(GomokuConstants.FamiliesFolder);

            string versionPath = Path.Combine(GomokuConstants.FamiliesFolder, "version.txt");
            bool stale = !File.Exists(versionPath) || File.ReadAllText(versionPath).Trim() != FamilyVersion;
            if (stale) forceRebuild = true;

            bool needBoard = forceRebuild || !File.Exists(BoardPath);
            bool needLines = forceRebuild || !File.Exists(LinesPath);
            bool needStone = forceRebuild || !File.Exists(StonePath);
            if (!needBoard && !needLines && !needStone) return;

            GomokuLog.Write("EnsureFamilies force=" + forceRebuild + " board=" + needBoard
                + " lines=" + needLines + " stone=" + needStone + " folder=" + GomokuConstants.FamiliesFolder);

            string template = FindGenericModelTemplate(app);
            GomokuLog.Write("template=" + template);

            if (needBoard) { BuildBoardFamily(app, template, BoardPath); GomokuLog.Write("built " + BoardPath); }
            if (needLines) { BuildLinesFamily(app, template, LinesPath); GomokuLog.Write("built " + LinesPath); }
            if (needStone) { BuildStoneFamily(app, template, StonePath); GomokuLog.Write("built " + StonePath); }

            File.WriteAllText(versionPath, FamilyVersion);
        }

        // ------------------------------------------------------------------
        // 템플릿(.rft) 찾기
        // ------------------------------------------------------------------

        /// <summary>
        /// 일반 모델(Generic Model) 패밀리 템플릿 경로.
        /// 우선순위: (1) %AppData%\RevitGomoku\template.txt 의 첫 줄 경로
        ///          (2) Revit 템플릿 폴더에서 이름으로 탐색
        /// </summary>
        public static string FindGenericModelTemplate(Application app)
        {
            string overrideFile = Path.Combine(GomokuConstants.DataFolder, "template.txt");
            if (File.Exists(overrideFile))
            {
                string first = File.ReadAllLines(overrideFile).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(first) && File.Exists(first.Trim())) return first.Trim();
            }

            var roots = new List<string>();
            string root = app.FamilyTemplatePath;
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            {
                roots.Add(root);
                DirectoryInfo parent = Directory.GetParent(root);
                if (parent != null && !roots.Contains(parent.FullName)) roots.Add(parent.FullName);
            }

            string common = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk", "RVT " + app.VersionNumber, "Family Templates");
            if (Directory.Exists(common) && !roots.Contains(common)) roots.Add(common);

            var all = new List<string>();
            foreach (string r in roots)
            {
                try
                {
                    all.AddRange(Directory.GetFiles(r, "*.rft", SearchOption.AllDirectories));
                }
                catch (Exception)
                {
                    // 접근 불가 폴더는 건너뜀
                }
            }

            string[] preferred =
            {
                "Metric Generic Model.rft", "Generic Model.rft",
                "미터법 일반 모델.rft", "일반 모델.rft"
            };
            foreach (string name in preferred)
            {
                string hit = all.FirstOrDefault(
                    f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }

            string[] excluded =
            {
                "adaptive", "face", "wall", "ceiling", "floor", "roof", "line", "pattern", "profile",
                "window", "door", "pointbased", "work plane", "작업", "벽", "천장", "바닥", "지붕", "창", "문"
            };
            string loose = all.FirstOrDefault(f =>
            {
                string n = Path.GetFileName(f).ToLowerInvariant();
                bool isGeneric = n.Contains("generic model") || n.Contains("일반 모델");
                return isGeneric && !excluded.Any(x => n.Contains(x));
            });
            if (loose != null) return loose;

            var sb = new StringBuilder();
            sb.AppendLine("일반 모델 패밀리 템플릿(.rft)을 찾지 못했습니다.");
            sb.AppendLine("탐색 폴더: " + (roots.Count > 0 ? string.Join(" | ", roots) : "(없음)"));
            sb.AppendLine("발견된 .rft 파일(최대 30개):");
            foreach (string f in all.Take(30)) sb.AppendLine("  " + f);
            sb.AppendLine("해결: 사용할 .rft 전체 경로를 다음 파일 첫 줄에 적으세요 -> " + overrideFile);
            throw new InvalidOperationException(sb.ToString());
        }

        // ------------------------------------------------------------------
        // 공통 도우미
        // ------------------------------------------------------------------

        private static double Ft(double mm)
        {
            return GomokuConstants.Ft(mm);
        }

        private static SketchPlane PlaneAtZ(Document fd, double z)
        {
            return SketchPlane.Create(fd, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, z)));
        }

        private static CurveArrArray RectProfile(double x0, double y0, double x1, double y1, double z)
        {
            XYZ a = new XYZ(x0, y0, z);
            XYZ b = new XYZ(x1, y0, z);
            XYZ c = new XYZ(x1, y1, z);
            XYZ d = new XYZ(x0, y1, z);

            var ca = new CurveArray();
            ca.Append(Line.CreateBound(a, b));
            ca.Append(Line.CreateBound(b, c));
            ca.Append(Line.CreateBound(c, d));
            ca.Append(Line.CreateBound(d, a));

            var caa = new CurveArrArray();
            caa.Append(ca);
            return caa;
        }

        private static CurveArrArray CircleProfile(double cx, double cy, double z, double radius)
        {
            Plane plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(cx, cy, z));
            var ca = new CurveArray();
            ca.Append(Arc.Create(plane, radius, 0, Math.PI));
            ca.Append(Arc.Create(plane, radius, Math.PI, 2 * Math.PI));

            var caa = new CurveArrArray();
            caa.Append(ca);
            return caa;
        }

        /// <summary>z=zBottom 평면에 사각형을 그려 위(+Z)로 height 만큼 압출.</summary>
        private static Extrusion ExtrudeRect(Document fd, bool solid, double x0, double y0, double x1, double y1,
                                             double zBottom, double height)
        {
            SketchPlane sp = PlaneAtZ(fd, zBottom);
            return fd.FamilyCreate.NewExtrusion(solid, RectProfile(x0, y0, x1, y1, zBottom), sp, height);
        }

        private static Extrusion ExtrudeCircle(Document fd, bool solid, double cx, double cy, double radius,
                                               double zBottom, double height)
        {
            SketchPlane sp = PlaneAtZ(fd, zBottom);
            return fd.FamilyCreate.NewExtrusion(solid, CircleProfile(cx, cy, zBottom, radius), sp, height);
        }

        private static void Associate(FamilyManager fm, Element form, BuiltInParameter bip, FamilyParameter fp)
        {
            Parameter p = form.get_Parameter(bip);
            if (p == null)
                throw new InvalidOperationException("패밀리 형상에서 파라미터를 찾지 못했습니다: " + bip);
            fm.AssociateElementParameterToFamilyParameter(p, fp);
        }

        private static void SaveAndClose(Document fd, string path)
        {
            var so = new SaveAsOptions { OverwriteExistingFile = true };
            fd.SaveAs(path, so);
        }

        // ------------------------------------------------------------------
        // 오목판 본체: 두꺼운 슬랩 + 줄 홈(보이드 30개). 윗면 z=0, 중심 (0,0).
        // ------------------------------------------------------------------

        private static void BuildBoardFamily(Application app, string template, string outPath)
        {
            Document fd = app.NewFamilyDocument(template);
            try
            {
                using (var t = new Transaction(fd, "Build GomokuBoard"))
                {
                    t.Start();

                    FamilyManager fm = fd.FamilyManager;
                    FamilyParameter pMat = fm.AddParameter(
                        GomokuConstants.BoardMaterialParam, GroupTypeId.Materials,
                        SpecTypeId.Reference.Material, true);

                    double g = Ft(GomokuConstants.GridMm);
                    double span = 14 * g;
                    double half = span / 2 + Ft(GomokuConstants.MarginMm);
                    double thick = Ft(GomokuConstants.BoardThicknessMm);

                    Extrusion body = ExtrudeRect(fd, true, -half, -half, half, half, -thick, thick);
                    Associate(fm, body, BuiltInParameter.MATERIAL_ID_PARAM, pMat);

                    double w = Ft(GomokuConstants.GrooveWidthMm);
                    double depth = Ft(GomokuConstants.GrooveDepthMm);
                    double over = Ft(5.0);

                    for (int i = 0; i < 15; i++)
                    {
                        double p = -span / 2 + i * g;
                        // 가로 홈
                        ExtrudeRect(fd, false, -span / 2, p - w / 2, span / 2, p + w / 2, -depth, depth + over);
                        // 세로 홈
                        ExtrudeRect(fd, false, p - w / 2, -span / 2, p + w / 2, span / 2, -depth, depth + over);
                    }

                    // 타입이 하나도 없으면 프로젝트에 로드 시 심볼이 생기지 않을 수 있어 명시적으로 생성
                    FamilyType stdType = fm.NewType("Standard");
                    fm.CurrentType = stdType;

                    t.Commit();
                }
                SaveAndClose(fd, outPath);
            }
            finally
            {
                fd.Close(false);
            }
        }

        // ------------------------------------------------------------------
        // 먹선: 홈 바닥의 얇은 어두운 띠 30개 + 화점 5개. 재질은 패밀리 내부에 포함.
        // ------------------------------------------------------------------

        private static void BuildLinesFamily(Application app, string template, string outPath)
        {
            Document fd = app.NewFamilyDocument(template);
            try
            {
                using (var t = new Transaction(fd, "Build GomokuBoardLines"))
                {
                    t.Start();

                    FamilyManager linesFm = fd.FamilyManager;
                    FamilyParameter pInk = linesFm.AddParameter(
                        GomokuConstants.LineMaterialParam, GroupTypeId.Materials,
                        SpecTypeId.Reference.Material, true);

                    ElementId inkId = Material.Create(fd, "Gomoku_LineInk");
                    var ink = fd.GetElement(inkId) as Material;
                    if (ink != null)
                    {
                        ink.UseRenderAppearanceForShading = false;
                        ink.Color = new Color(25, 20, 15);
                        ink.Shininess = 10;
                        ink.Smoothness = 10;
                    }

                    double g = Ft(GomokuConstants.GridMm);
                    double span = 14 * g;
                    double depth = Ft(GomokuConstants.GrooveDepthMm);
                    double w = Ft(GomokuConstants.GrooveWidthMm) * 0.9;
                    double stripH = Math.Max(Ft(1.0), depth - Ft(GomokuConstants.InkRecessMm));   // 홈을 거의 채우는 먹선
                    double dotH = Ft(GomokuConstants.InkThicknessMm);                              // 화점 두께

                    var forms = new List<Extrusion>();
                    for (int i = 0; i < 15; i++)
                    {
                        double p = -span / 2 + i * g;
                        forms.Add(ExtrudeRect(fd, true, -span / 2, p - w / 2, span / 2, p + w / 2, -depth, stripH));
                        forms.Add(ExtrudeRect(fd, true, p - w / 2, -span / 2, p + w / 2, span / 2, -depth, stripH));
                    }

                    // 화점 5개: (3,3) (3,11) (11,3) (11,11) (7,7)
                    int[][] hoshi = { new[] { 3, 3 }, new[] { 3, 11 }, new[] { 11, 3 }, new[] { 11, 11 }, new[] { 7, 7 } };
                    double hr = Ft(GomokuConstants.HoshiRadiusMm);
                    foreach (int[] h in hoshi)
                    {
                        double cx = (h[0] - 7) * g;
                        double cy = -(h[1] - 7) * g;
                        forms.Add(ExtrudeCircle(fd, true, cx, cy, hr, 0, dotH));
                    }

                    // 3D/평면 어디서든 항상 보이는 모델 선 (판 윗면보다 살짝 위)
                    double lz = Ft(GomokuConstants.LineLiftMm);
                    SketchPlane linePlane = PlaneAtZ(fd, lz);
                    for (int i = 0; i < 15; i++)
                    {
                        double lp = -span / 2 + i * g;
                        fd.FamilyCreate.NewModelCurve(
                            Line.CreateBound(new XYZ(-span / 2, lp, lz), new XYZ(span / 2, lp, lz)), linePlane);
                        fd.FamilyCreate.NewModelCurve(
                            Line.CreateBound(new XYZ(lp, -span / 2, lz), new XYZ(lp, span / 2, lz)), linePlane);
                    }

                    // 평면도(2D)용 심볼릭 선: 평면 뷰에서 15x15 줄이 선명하게 보이도록
                    SketchPlane symPlane = PlaneAtZ(fd, 0);
                    for (int i = 0; i < 15; i++)
                    {
                        double sp = -span / 2 + i * g;
                        fd.FamilyCreate.NewSymbolicCurve(
                            Line.CreateBound(new XYZ(-span / 2, sp, 0), new XYZ(span / 2, sp, 0)), symPlane);
                        fd.FamilyCreate.NewSymbolicCurve(
                            Line.CreateBound(new XYZ(sp, -span / 2, 0), new XYZ(sp, span / 2, 0)), symPlane);
                    }

                    foreach (Extrusion e in forms)
                    {
                        Associate(linesFm, e, BuiltInParameter.MATERIAL_ID_PARAM, pInk);
                    }

                    FamilyType linesType = linesFm.NewType("Standard");
                    linesFm.CurrentType = linesType;

                    t.Commit();
                }
                SaveAndClose(fd, outPath);
            }
            finally
            {
                fd.Close(false);
            }
        }

        // ------------------------------------------------------------------
        // 돌: 크기가 다른 7개 형상을 한 패밀리에 넣고, 타입 S1~S7 별로 하나만 보이게 한다.
        // 재질은 인스턴스 파라미터(StoneMaterial)로 흑/백을 바꾼다.
        // 형상은 아랫면 평평, 윗면 볼록한 렌즈 모양(회전체). 아랫면 z=0.
        // ------------------------------------------------------------------

        private static void BuildStoneFamily(Application app, string template, string outPath)
        {
            Document fd = app.NewFamilyDocument(template);
            try
            {
                using (var t = new Transaction(fd, "Build GomokuStone"))
                {
                    t.Start();

                    FamilyManager fm = fd.FamilyManager;
                    FamilyParameter pMat = fm.AddParameter(
                        GomokuConstants.StoneMaterialParam, GroupTypeId.Materials,
                        SpecTypeId.Reference.Material, true);

                    double[] factors = GomokuConstants.StoneSizeFactors;
                    int n = factors.Length;

                    var show = new List<FamilyParameter>();
                    for (int i = 0; i < n; i++)
                    {
                        show.Add(fm.AddParameter(
                            GomokuConstants.ShowParamPrefix + (i + 1), GroupTypeId.Visibility,
                            SpecTypeId.Boolean.YesNo, false));
                    }

                    // 회전체를 그릴 XZ 평면 (법선 Y)
                    SketchPlane xz = SketchPlane.Create(fd, Plane.CreateByNormalAndOrigin(XYZ.BasisY, XYZ.Zero));

                    for (int i = 0; i < n; i++)
                    {
                        double f = factors[i];
                        double r = Ft(GomokuConstants.StoneDiameterMm * f) / 2.0;
                        double h = Ft(GomokuConstants.StoneThicknessMm * (1.0 + (f - 1.0) * GomokuConstants.StoneThicknessSpread));

                        Revolution rev = CreateStoneRevolution(fd, xz, r, h);
                        Associate(fm, rev, BuiltInParameter.MATERIAL_ID_PARAM, pMat);
                        Associate(fm, rev, BuiltInParameter.IS_VISIBLE_PARAM, show[i]);
                    }

                    for (int i = 0; i < n; i++)
                    {
                        FamilyType ft = fm.NewType(GomokuConstants.StoneTypePrefix + (i + 1));
                        fm.CurrentType = ft;
                        for (int j = 0; j < n; j++) fm.Set(show[j], j == i ? 1 : 0);
                    }

                    t.Commit();
                }
                SaveAndClose(fd, outPath);
            }
            finally
            {
                fd.Close(false);
            }
        }

        /// <summary>반지름 r, 전체 두께 h 의 양면 볼록 렌즈형 돌 (위아래 대칭). 아래 꼭짓점 z=0. Z축 회전체.</summary>
        private static Revolution CreateStoneRevolution(Document fd, SketchPlane xz, double r, double h)
        {
            double H = h / 2.0;
            double c = (H * H - r * r) / (2.0 * H);           // 위쪽 구의 중심 높이 (적도면 기준)
            double R = Math.Sqrt(r * r + c * c);
            double phi1 = Math.Atan2(0.0 - c, r);
            double mid = (phi1 + Math.PI / 2.0) / 2.0;

            XYZ pole0 = new XYZ(0, 0, 0);
            XYZ pole1 = new XYZ(0, 0, h);
            XYZ eq = new XYZ(r, 0, H);
            double mx = R * Math.Cos(mid);
            double mzTop = H + c + R * Math.Sin(mid);
            XYZ midTop = new XYZ(mx, 0, mzTop);
            XYZ midBottom = new XYZ(mx, 0, h - mzTop);

            var ca = new CurveArray();
            ca.Append(Arc.Create(pole0, eq, midBottom));
            ca.Append(Arc.Create(eq, pole1, midTop));
            ca.Append(Line.CreateBound(pole1, pole0));

            var caa = new CurveArrArray();
            caa.Append(ca);

            Line axis = Line.CreateBound(XYZ.Zero, XYZ.BasisZ);
            return fd.FamilyCreate.NewRevolution(true, caa, xz, axis, 0, 2 * Math.PI);
        }
    }
}
