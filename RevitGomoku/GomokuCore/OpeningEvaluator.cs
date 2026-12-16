using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GomokuCore
{
    public sealed class OpeningEvaluatorSettings
    {
        /// <summary>오프닝 1개당 자기대국 판 수.</summary>
        public int GamesPerOpening = 8;

        /// <summary>대국에 쓰는 엔진 난이도(1~5). 낮은 난이도는 무작위성이 있어 판마다 결과가 달라진다.</summary>
        public int Level = 2;

        /// <summary>판 위 돌이 이 개수에 도달하면 무승부(0.5)로 처리.</summary>
        public int MaxStones = 80;

        /// <summary>동시 대국 수. 0이면 CPU 코어 수 - 1 (최소 1).</summary>
        public int MaxParallel = 0;

        /// <summary>지정하면 판마다 Rapfi를 실행(느림). null이면 내장 AI만 사용.</summary>
        public string RapfiFolder = null;

        /// <summary>승률 보정용 가상 무승부 판 수 (표본이 적을 때 0.5 쪽으로 당김).</summary>
        public double PriorGames = 2.0;
    }

    /// <summary>
    /// 26개 오프닝(흑1, 백2, 흑3 배치 후 백 차례)을 자기대국으로 평가해
    /// OpeningInfo.BlackWinRate / Evaluated 를 갱신한다. 렌주 룰 적용.
    /// </summary>
    public static class OpeningEvaluator
    {
        public static IList<OpeningInfo> Evaluate(IList<OpeningInfo> openings, OpeningEvaluatorSettings settings,
                                                  IProgress<string> progress, CancellationToken ct)
        {
            if (openings == null) throw new ArgumentNullException("openings");
            if (settings == null) settings = new OpeningEvaluatorSettings();

            int n = openings.Count;
            int games = Math.Max(1, settings.GamesPerOpening);
            var score = new double[n];
            var done = new int[n];

            var jobs = new List<int[]>();
            for (int i = 0; i < n; i++)
            {
                for (int g = 0; g < games; g++) jobs.Add(new[] { i, g });
            }

            int total = jobs.Count;
            int completed = 0;
            object gate = new object();
            int par = settings.MaxParallel > 0 ? settings.MaxParallel : Math.Max(1, Environment.ProcessorCount - 1);
            var options = new ParallelOptions { MaxDegreeOfParallelism = par, CancellationToken = ct };

            Parallel.ForEach(jobs, options, job =>
            {
                double r;
                try
                {
                    r = PlayGame(openings[job[0]], settings, job[0] * 1000 + job[1]);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    r = 0.5;
                    if (progress != null) progress.Report("대국 오류(무승부 처리): " + openings[job[0]].Id + " - " + ex.Message);
                }

                lock (gate)
                {
                    score[job[0]] += r;
                    done[job[0]]++;
                    completed++;
                    if (progress != null && (completed % 5 == 0 || completed == total))
                        progress.Report("진행 " + completed + "/" + total);
                }
            });

            for (int i = 0; i < n; i++)
            {
                double prior = Math.Max(0.0, settings.PriorGames);
                double rate = (score[i] + 0.5 * prior) / (done[i] + prior);
                openings[i].BlackWinRate = Math.Max(0.0, Math.Min(1.0, rate));
                openings[i].Evaluated = true;
                if (progress != null)
                    progress.Report(openings[i].Id + " 흑 승률 " + (openings[i].BlackWinRate * 100.0).ToString("0.0") + "%");
            }
            return openings;
        }

        /// <summary>한 판 진행. 흑 승리 1.0, 백 승리 0.0, 무승부/미결 0.5.</summary>
        public static double PlayGame(OpeningInfo opening, OpeningEvaluatorSettings settings, int seed)
        {
            var rng = new Random(seed ^ Environment.TickCount);
            var board = new BoardState();

            GridPoint[] st = opening.GetStones(0);
            board.Set(st[0].X, st[0].Y, Stone.Black);
            board.Set(st[1].X, st[1].Y, Stone.White);
            board.Set(st[2].X, st[2].Y, Stone.Black);

            string status;
            using (DifficultyEngine eng = EngineFactory.Create(settings.RapfiFolder, settings.Level, rng, out status))
            {
                int side = Stone.White;
                while (board.StoneCount < settings.MaxStones)
                {
                    var req = new EngineRequest(board.Clone(), side, RuleSet.Renju, null);
                    GridPoint m = eng.GetBestMoveAsync(req, CancellationToken.None).GetAwaiter().GetResult();

                    board.Set(m.X, m.Y, side);
                    if (RenjuRuleValidator.IsWin(board, m.X, m.Y))
                        return side == Stone.Black ? 1.0 : 0.0;

                    side = Stone.Opponent(side);
                }
            }
            return 0.5;
        }
    }
}
