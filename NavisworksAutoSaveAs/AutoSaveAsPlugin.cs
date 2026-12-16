using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;

namespace AutoSaveAs
{
    [Plugin("AutoSaveAsPlugin", "ASAS",
        DisplayName = "Auto - Save As",
        ToolTip = "Excel 목록을 읽어 Navisworks 파일을 일괄 저장합니다.")]
    [AddInPlugin(AddInLocation.AddIn)]
    public class AutoSaveAsPlugin : AddInPlugin
    {
        private const string StSuccess = "성공";
        private const string StSkip = "건너뜀";
        private const string StFail = "실패";

        private sealed class RowResult
        {
            public string Status;
            public string Message;
            public RowResult(string status, string message)
            {
                Status = status;
                Message = message;
            }
        }

        public override int Execute(params string[] parameters)
        {
            try
            {
                if (Autodesk.Navisworks.Api.Application.ActiveDocument == null)
                {
                    MessageBox.Show("Navisworks 문서를 사용할 수 없습니다.",
                        "Auto - Save As", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }

                using (OpenFileDialog dialog = new OpenFileDialog())
                {
                    dialog.Title = "작업할 Excel 파일 선택";
                    dialog.Filter = "Excel 파일 (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls";
                    dialog.Multiselect = false;

                    if (dialog.ShowDialog() != DialogResult.OK)
                        return 0;

                    return RunBatch(dialog.FileName);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "Auto - Save As 오류",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private int RunBatch(string excelPath)
        {
            dynamic excel = null;
            dynamic workbook = null;
            dynamic sheet = null;

            int success = 0;
            int skip = 0;
            int fail = 0;
            int total = 0;

            try
            {
                Type excelType = Type.GetTypeFromProgID("Excel.Application");
                if (excelType == null)
                    throw new Exception("Microsoft Excel을 찾을 수 없습니다.");

                excel = Activator.CreateInstance(excelType);
                excel.Visible = false;
                excel.DisplayAlerts = false;

                workbook = excel.Workbooks.Open(excelPath);

                if ((bool)workbook.ReadOnly)
                    throw new Exception("Excel 파일이 읽기 전용입니다. 다른 프로그램에서 열려 있는지 확인하세요.");

                sheet = workbook.Worksheets[1];

                int lastRow = GetLastRow(sheet);
                if (lastRow < 2)
                {
                    MessageBox.Show("처리할 데이터가 없습니다.", "Auto - Save As",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                total = lastRow - 1;

                sheet.Range["F2", "F" + lastRow].ClearContents();
                sheet.Cells[1, 6].Value2 = "로그";
                workbook.Save();

                using (ProgressForm progress = new ProgressForm(total))
                {
                    progress.Show();
                    progress.Refresh();

                    for (int row = 2; row <= lastRow; row++)
                    {
                        int index = row - 1;
                        string sourceName = ReadCell(sheet, row, 3);

                        progress.SetProgress(index - 1, total,
                            "처리 중: " + (sourceName == "" ? "(빈 행)" : sourceName));
                        System.Windows.Forms.Application.DoEvents();

                        RowResult result;
                        try
                        {
                            result = ProcessRow(sheet, row);
                        }
                        catch (UnauthorizedAccessException)
                        {
                            result = new RowResult(StFail, "저장 권한 없음");
                        }
                        catch (Exception ex)
                        {
                            result = new RowResult(StFail, ex.Message);
                        }

                        if (result.Status == StSuccess) success++;
                        else if (result.Status == StSkip) skip++;
                        else fail++;

                        WriteLog(sheet, workbook, row, MakeLog(result.Status, result.Message));
                        progress.SetProgress(index, total, "처리 완료: " + index + " / " + total);
                        System.Windows.Forms.Application.DoEvents();
                    }

                    progress.SetDone("작업 완료 - 성공 " + success +
                        " / 건너뜀 " + skip + " / 실패 " + fail);
                    System.Threading.Thread.Sleep(500);
                }

                MessageBox.Show(
                    "Auto - Save As 작업이 완료되었습니다.\n\n" +
                    "전체 행: " + total + "\n" +
                    "성공: " + success + "\n" +
                    "건너뜀: " + skip + "\n" +
                    "실패: " + fail + "\n\n" +
                    "상세 결과는 Excel F열을 확인하세요.",
                    "작업 완료", MessageBoxButtons.OK, MessageBoxIcon.Information);

                return fail > 0 ? 1 : 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("작업 중 오류가 발생했습니다.\n\n" + ex,
                    "Auto - Save As", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            finally
            {
                try { if (workbook != null) workbook.Close(true); } catch { }
                try { if (excel != null) excel.Quit(); } catch { }

                ReleaseCom(sheet);
                ReleaseCom(workbook);
                ReleaseCom(excel);

                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        private RowResult ProcessRow(dynamic sheet, int row)
        {
            string outputName = ReadCell(sheet, row, 1);
            string outputDirectory = ReadCell(sheet, row, 2);
            string sourceName = ReadCell(sheet, row, 3);
            string sourceDirectory = ReadCell(sheet, row, 4);
            string format = ReadCell(sheet, row, 5);

            if (sourceName == "")
                return new RowResult(StSkip, "원본 파일 이름이 비어 있음");

            string sourcePath = BuildPath(sourceDirectory, sourceName);

            if (!File.Exists(sourcePath))
                return new RowResult(StSkip, "원본 파일 없음: " + sourcePath);

            string sourceExt = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (sourceExt != ".nwf" && sourceExt != ".nwd")
                return new RowResult(StSkip, "지원하지 않는 원본 형식: " + sourceExt);

            if (outputName == "")
                return new RowResult(StFail, "저장할 파일 이름이 비어 있음");

            if (outputDirectory == "")
                return new RowResult(StFail, "저장 경로가 비어 있음");

            string normalized = NormalizeFormat(format);
            string outputExt = GetOutputExtension(normalized, sourceExt, outputName);

            if (outputExt == null)
            {
                if (normalized == "ALLFILES(*.*)")
                    return new RowResult(StFail, "저장 형식 오류 - All Files 선택 시 A열에 .nwd 또는 .nwf 확장자 필요");

                return new RowResult(StFail, "저장 형식 오류 - " + format);
            }

            if (!Directory.Exists(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            string finalPath = Path.GetFullPath(Path.Combine(
                outputDirectory, EnsureExtension(outputName, outputExt)));

            if (string.Equals(Path.GetFullPath(sourcePath), finalPath,
                StringComparison.OrdinalIgnoreCase))
            {
                return new RowResult(StFail, "원본 파일과 저장 파일의 경로가 같음");
            }

            bool overwritten = File.Exists(finalPath);

            Document document = Autodesk.Navisworks.Api.Application.ActiveDocument;

            if (!document.TryOpenFile(sourcePath))
                return new RowResult(StFail, "Navisworks에서 원본 파일을 열지 못함");

            document = Autodesk.Navisworks.Api.Application.ActiveDocument;

            if (normalized.EndsWith("(2015)"))
                document.SaveFile(finalPath, DocumentFileVersion.Navisworks2015);
            else
                document.SaveFile(finalPath);

            if (!File.Exists(finalPath))
                return new RowResult(StFail, "저장 후 결과 파일이 생성되지 않음");

            return overwritten
                ? new RowResult(StSuccess, "기존 파일 덮어쓰기 완료: " + finalPath)
                : new RowResult(StSuccess, "저장 완료: " + finalPath);
        }

        private static int GetLastRow(dynamic sheet)
        {
            int last = 1;

            for (int col = 1; col <= 5; col++)
            {
                dynamic cell = sheet.Cells[sheet.Rows.Count, col].End(-4162);
                int r = (int)cell.Row;
                ReleaseCom(cell);

                if (r > last) last = r;
            }

            return last;
        }

        private static string NormalizeFormat(string format)
        {
            string s = (format ?? "").Replace(" ", "").Trim().ToUpperInvariant();
            if (s == "빈칸") s = "";
            return s;
        }

        private static string GetOutputExtension(
            string normalized, string sourceExt, string outputName)
        {
            switch (normalized)
            {
                case "":
                    return sourceExt;
                case "NWD":
                case "NWD(2015)":
                    return ".nwd";
                case "NWF":
                case "NWF(2015)":
                    return ".nwf";
                case "ALLFILES(*.*)":
                    string ext = Path.GetExtension(outputName).ToLowerInvariant();
                    if (ext == ".nwd" || ext == ".nwf") return ext;
                    return null;
                default:
                    return null;
            }
        }

        private static string EnsureExtension(string fileName, string extension)
        {
            string current = Path.GetExtension(fileName).ToLowerInvariant();

            if (current == extension)
                return fileName;

            if (current == ".nwd" || current == ".nwf")
                return Path.GetFileNameWithoutExtension(fileName) + extension;

            return fileName + extension;
        }

        private static string BuildPath(string directory, string fileName)
        {
            if (Path.IsPathRooted(fileName))
                return Path.GetFullPath(fileName);

            return Path.GetFullPath(Path.Combine(directory ?? "", fileName));
        }

        private static string ReadCell(dynamic sheet, int row, int column)
        {
            object value = sheet.Cells[row, column].Value2;
            return value == null ? "" : Convert.ToString(value).Trim();
        }

        private static string MakeLog(string status, string message)
        {
            return "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] "
                + status + " - " + message;
        }

        private static void WriteLog(dynamic sheet, dynamic workbook, int row, string log)
        {
            sheet.Cells[row, 6].Value2 = log;
            workbook.Save();
        }

        private static void ReleaseCom(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.FinalReleaseComObject(obj); }
                catch { }
            }
        }
    }

    public class ProgressForm : System.Windows.Forms.Form
    {
        private readonly System.Windows.Forms.ProgressBar _bar;
        private readonly System.Windows.Forms.Label _count;
        private readonly System.Windows.Forms.Label _status;

        public ProgressForm(int total)
        {
            Text = "Auto - Save As 진행 상황";
            Width = 480;
            Height = 160;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            _count = new System.Windows.Forms.Label();
            _count.Left = 20;
            _count.Top = 15;
            _count.Width = 420;
            _count.Height = 25;
            _count.Text = "0 / " + total + " (0%)";

            _bar = new System.Windows.Forms.ProgressBar();
            _bar.Left = 20;
            _bar.Top = 45;
            _bar.Width = 420;
            _bar.Height = 25;
            _bar.Minimum = 0;
            _bar.Maximum = 100;

            _status = new System.Windows.Forms.Label();
            _status.Left = 20;
            _status.Top = 80;
            _status.Width = 420;
            _status.Height = 30;
            _status.Text = "작업 준비 중...";

            Controls.Add(_count);
            Controls.Add(_bar);
            Controls.Add(_status);
        }

        public void SetProgress(int completed, int total, string status)
        {
            int percent = total == 0 ? 100 : (int)((double)completed / total * 100.0);
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;

            _bar.Value = percent;
            _count.Text = completed + " / " + total + " (" + percent + "%)";
            _status.Text = status;
            Refresh();
        }

        public void SetDone(string message)
        {
            _bar.Value = 100;
            _status.Text = message;
            Refresh();
        }
    }
}
