using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GomokuCore
{
    /// <summary>
    /// Rapfi(Gomocup 프로토콜) 래퍼. 요청마다 BOARD ... DONE 으로 전체 국면을 보내고 응답 수를 읽는다.
    /// 오류/시간 초과/취소 시 프로세스를 종료하고, 다음 요청에서 다시 시작한다.
    /// </summary>
    public sealed class RapfiEngineWrapper : IGomokuEngine
    {
        // 앞쪽일수록 우선 시도. 실행 실패(CPU 미지원 등) 시 다음 파일로 넘어간다.
        private static readonly string[] PreferredOrder = { "avx512vnni", "avx512", "avxvnni", "avx2", "sse", "neon" };
        private static readonly Regex MoveRegex = new Regex(@"^(\d+)\s*,\s*(\d+)$", RegexOptions.Compiled);

        private const int HandshakeTimeoutMs = 10000;
        private const int GraceMs = 10000;

        private readonly string _exePath;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private Process _proc;
        private string _lastError = "";

        public RapfiEngineWrapper(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) throw new ArgumentException("exePath");
            _exePath = exePath;
        }

        public string ExePath { get { return _exePath; } }
        public string LastError { get { return _lastError; } }
        public string Name { get { return "Rapfi (" + Path.GetFileName(_exePath) + ")"; } }

        // ---------------- 실행 파일 탐색 ----------------

        /// <summary>폴더(하위 포함)에서 이름에 "rapfi"가 들어간 exe를 우선순위 순으로 반환.</summary>
        public static List<string> FindExecutables(string folder)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return result;

            string[] files;
            try
            {
                files = Directory.GetFiles(folder, "*.exe", SearchOption.AllDirectories);
            }
            catch (Exception)
            {
                return result;
            }

            foreach (string f in files)
            {
                if (Path.GetFileName(f).IndexOf("rapfi", StringComparison.OrdinalIgnoreCase) >= 0) result.Add(f);
            }

            result.Sort((a, b) =>
            {
                int c = Rank(a).CompareTo(Rank(b));
                return c != 0 ? c : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private static int Rank(string path)
        {
            string n = Path.GetFileName(path).ToLowerInvariant();
            for (int i = 0; i < PreferredOrder.Length; i++)
            {
                if (n.Contains(PreferredOrder[i])) return i;
            }
            return PreferredOrder.Length;
        }

        /// <summary>폴더의 exe를 차례로 실행해 START 핸드셰이크에 성공한 첫 엔진을 반환. 실패 시 null.</summary>
        public static RapfiEngineWrapper TryOpenFromFolder(string folder, out string error)
        {
            List<string> exes = FindExecutables(folder);
            if (exes.Count == 0)
            {
                error = "rapfi 실행 파일을 찾지 못했습니다: " + folder;
                return null;
            }

            var errors = new StringBuilder();
            foreach (string exe in exes)
            {
                var w = new RapfiEngineWrapper(exe);
                try
                {
                    Task.Run(() => w.EnsureStartedAsync(CancellationToken.None)).GetAwaiter().GetResult();
                    error = null;
                    return w;
                }
                catch (Exception ex)
                {
                    errors.AppendLine(Path.GetFileName(exe) + ": " + ex.Message);
                    w.Dispose();
                }
            }

            error = errors.ToString();
            return null;
        }

        // ---------------- 프로토콜 ----------------

        /// <summary>Gomocup BOARD 명령 문자열. 흑/백을 번갈아 나열하고 field는 1=자신(차례인 쪽), 2=상대.</summary>
        public static string BuildBoardCommand(BoardState board, int sideToMove)
        {
            var blacks = new List<GridPoint>();
            var whites = new List<GridPoint>();
            for (int y = 0; y < BoardState.Size; y++)
            {
                for (int x = 0; x < BoardState.Size; x++)
                {
                    int v = board.Get(x, y);
                    if (v == Stone.Black) blacks.Add(new GridPoint(x, y));
                    else if (v == Stone.White) whites.Add(new GridPoint(x, y));
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine("BOARD");
            int n = Math.Max(blacks.Count, whites.Count);
            for (int i = 0; i < n; i++)
            {
                if (i < blacks.Count)
                    sb.AppendLine(blacks[i].X + "," + blacks[i].Y + "," + (sideToMove == Stone.Black ? 1 : 2));
                if (i < whites.Count)
                    sb.AppendLine(whites[i].X + "," + whites[i].Y + "," + (sideToMove == Stone.White ? 1 : 2));
            }
            sb.AppendLine("DONE");
            return sb.ToString();
        }

        /// <summary>"x,y" 형식의 응답 줄을 파싱.</summary>
        public static bool TryParseMove(string line, out int x, out int y)
        {
            x = -1;
            y = -1;
            if (string.IsNullOrWhiteSpace(line)) return false;
            Match m = MoveRegex.Match(line.Trim());
            if (!m.Success) return false;
            return int.TryParse(m.Groups[1].Value, out x) && int.TryParse(m.Groups[2].Value, out y);
        }

        public async Task<GridPoint> GetBestMoveAsync(EngineRequest request, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

                try
                {
                    DifficultySettings s = request.Settings;
                    var sb = new StringBuilder();
                    sb.AppendLine("INFO rule " + (int)request.Rule);
                    sb.AppendLine("INFO timeout_turn " + s.TimeoutTurnMs);
                    sb.AppendLine("INFO timeout_match 3600000");
                    sb.AppendLine("INFO time_left 3600000");
                    sb.AppendLine("INFO max_depth " + (s.MaxDepth > 0 ? s.MaxDepth : 100));
                    sb.Append(BuildBoardCommand(request.Board, request.SideToMove));
                    _proc.StandardInput.Write(sb.ToString());

                    int waitMs = s.TimeoutTurnMs + GraceMs;
                    while (true)
                    {
                        string line = await ReadLineAsync(waitMs, cancellationToken).ConfigureAwait(false);
                        if (line == null)
                            throw new InvalidOperationException("Rapfi 프로세스가 종료되었습니다. " + _lastError);

                        line = line.Trim();
                        int x;
                        int y;
                        if (TryParseMove(line, out x, out y))
                        {
                            if (!request.Board.IsEmpty(x, y))
                                throw new InvalidOperationException("Rapfi가 둘 수 없는 위치를 반환했습니다: " + line);
                            return new GridPoint(x, y);
                        }

                        if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) ||
                            line.StartsWith("UNKNOWN", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Rapfi 오류: " + line);
                        // MESSAGE / DEBUG 등은 무시
                    }
                }
                catch
                {
                    KillProcess();
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        // ---------------- 프로세스 관리 ----------------

        private async Task EnsureStartedAsync(CancellationToken ct)
        {
            if (_proc != null && !_proc.HasExited) return;
            KillProcess();

            var psi = new ProcessStartInfo
            {
                FileName = _exePath,
                WorkingDirectory = Path.GetDirectoryName(_exePath),
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var p = new Process { StartInfo = psi };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) _lastError = e.Data; };
            p.Start();
            p.BeginErrorReadLine();
            p.StandardInput.AutoFlush = true;
            _proc = p;

            try
            {
                p.StandardInput.WriteLine("START " + BoardState.Size);
                while (true)
                {
                    string line = await ReadLineAsync(HandshakeTimeoutMs, ct).ConfigureAwait(false);
                    if (line == null)
                        throw new InvalidOperationException("Rapfi가 시작 직후 종료되었습니다. " + _lastError);

                    line = line.Trim();
                    if (line.StartsWith("OK", StringComparison.OrdinalIgnoreCase)) return;
                    if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Rapfi START 오류: " + line);
                }
            }
            catch
            {
                KillProcess();
                throw;
            }
        }

        private async Task<string> ReadLineAsync(int timeoutMs, CancellationToken ct)
        {
            Task<string> read = _proc.StandardOutput.ReadLineAsync();
            Task delay = Task.Delay(timeoutMs, ct);
            Task done = await Task.WhenAny(read, delay).ConfigureAwait(false);
            if (done != read)
            {
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                throw new TimeoutException("Rapfi 응답 시간 초과 (" + timeoutMs + "ms)");
            }
            return await read.ConfigureAwait(false);
        }

        private void KillProcess()
        {
            Process p = _proc;
            _proc = null;
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
            try { p.Dispose(); } catch (Exception) { }
        }

        public void Dispose()
        {
            KillProcess();
        }
    }
}
