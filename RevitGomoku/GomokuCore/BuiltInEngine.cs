using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace GomokuCore
{
    public sealed class ScoredMove
    {
        public int X;
        public int Y;
        public int Score;

        public ScoredMove(int x, int y, int score)
        {
            X = x;
            Y = y;
            Score = score;
        }
    }

    /// <summary>
    /// 외부 프로그램 없이 동작하는 내장 AI.
    /// 렌주 룰이면 흑은 금수 자리를 두지 않는다. 한 인스턴스는 동시에 한 요청만 처리한다.
    /// </summary>
    public sealed class BuiltInEngine : IGomokuEngine
    {
        private const int Inf = 1000000000;
        private const int Win = 1000000;
        private const int BranchLimit = 10;
        private const int RootLimit = 16;
        private const int CandidateRadius = 2;
        private const int DefaultMaxDepth = 10;

        private static readonly int[] Dx = { 1, 0, 1, 1 };
        private static readonly int[] Dy = { 0, 1, 1, -1 };

        private readonly object _lock = new object();
        private RuleSet _rule;
        private Stopwatch _sw;
        private int _limitMs;
        private CancellationToken _ct;
        private bool _timeUp;
        private int _nodeCounter;

        public string Name { get { return "내장 AI"; } }

        public void Dispose() { }

        public Task<GridPoint> GetBestMoveAsync(EngineRequest request, CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                List<ScoredMove> ranked = RankMoves(request, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (ranked.Count == 0) throw new InvalidOperationException("둘 수 있는 위치가 없습니다.");
                return new GridPoint(ranked[0].X, ranked[0].Y);
            }, cancellationToken);
        }

        /// <summary>착수 후보를 좋은 순서로 반환 (첫 번째가 최선). 즉시 승리/필수 방어면 1개만 반환.</summary>
        public List<ScoredMove> RankMoves(EngineRequest request, CancellationToken ct)
        {
            lock (_lock)
            {
                BoardState b = request.Board.Clone();
                int me = request.SideToMove;
                int opp = Stone.Opponent(me);

                _rule = request.Rule;
                _ct = ct;
                _timeUp = false;
                _nodeCounter = 0;
                _limitMs = request.Settings.TimeoutTurnMs;
                _sw = Stopwatch.StartNew();

                List<ScoredMove> cands = Candidates(b, me);

                // 1) 즉시 승리
                foreach (ScoredMove m in cands)
                {
                    if (CellScore(b, m.X, m.Y, me) < Win) continue;
                    if (IsLegal(b, m.X, m.Y, me) && MakesFive(b, m.X, m.Y, me))
                        return Single(m.X, m.Y, Win);
                }

                // 2) 상대의 5목 완성 자리 방어
                foreach (ScoredMove m in cands)
                {
                    if (CellScore(b, m.X, m.Y, opp) < Win) continue;
                    if (IsLegal(b, m.X, m.Y, me) && MakesFive(b, m.X, m.Y, opp))
                        return Single(m.X, m.Y, Win / 2);
                }

                // 3) 탐색 대상(루트) 후보: 합법 수만, 휴리스틱 순
                var root = new List<ScoredMove>();
                foreach (ScoredMove m in cands)
                {
                    if (!IsLegal(b, m.X, m.Y, me)) continue;
                    root.Add(new ScoredMove(m.X, m.Y, m.Score));
                    if (root.Count >= RootLimit) break;
                }
                if (root.Count <= 1) return root;

                int maxDepth = request.Settings.MaxDepth > 0 ? request.Settings.MaxDepth : DefaultMaxDepth;
                bool needRanking = request.Settings.TopN > 1;
                List<ScoredMove> best = root;

                for (int depth = 1; depth <= maxDepth; depth++)
                {
                    var scored = new List<ScoredMove>();
                    int alpha = -Inf;

                    foreach (ScoredMove m in root)
                    {
                        int lo = needRanking ? -Inf : alpha;
                        b.Set(m.X, m.Y, me);
                        int s;
                        if (IsFive(b, m.X, m.Y, me)) s = Win;
                        else s = -Search(b, opp, depth - 1, -Inf, -lo, 1);
                        b.Set(m.X, m.Y, Stone.Empty);

                        if (_timeUp) break;
                        scored.Add(new ScoredMove(m.X, m.Y, s));
                        if (s > alpha) alpha = s;
                    }

                    if (_timeUp) break;

                    scored.Sort(CompareScoreDesc);
                    best = scored;
                    root = scored;
                    if (scored[0].Score >= Win - 100) break;
                }

                return best;
            }
        }

        // ---------------- 탐색 ----------------

        private int Search(BoardState b, int color, int depth, int alpha, int beta, int ply)
        {
            if (CheckTime()) return 0;
            if (depth <= 0) return Evaluate(b, color);

            int opp = Stone.Opponent(color);
            List<ScoredMove> cands = Candidates(b, color);
            int best = -Inf;
            int tried = 0;

            for (int i = 0; i < cands.Count && tried < BranchLimit; i++)
            {
                ScoredMove m = cands[i];
                if (!IsLegal(b, m.X, m.Y, color)) continue;
                tried++;

                b.Set(m.X, m.Y, color);
                int score;
                if (IsFive(b, m.X, m.Y, color)) score = Win - ply;
                else score = -Search(b, opp, depth - 1, -beta, -alpha, ply + 1);
                b.Set(m.X, m.Y, Stone.Empty);

                if (_timeUp) return 0;
                if (score > best) best = score;
                if (best > alpha) alpha = best;
                if (alpha >= beta) break;
            }

            if (tried == 0) return Evaluate(b, color);
            return best;
        }

        private bool CheckTime()
        {
            if (_timeUp) return true;
            _nodeCounter++;
            if ((_nodeCounter & 255) == 0)
            {
                if (_ct.IsCancellationRequested || _sw.ElapsedMilliseconds >= _limitMs) _timeUp = true;
            }
            return _timeUp;
        }

        // ---------------- 규칙 ----------------

        private bool IsLegal(BoardState b, int x, int y, int color)
        {
            if (!b.IsEmpty(x, y)) return false;
            if (_rule == RuleSet.Renju && color == Stone.Black)
                return RenjuRuleValidator.Check(b, x, y) == ForbiddenType.None;
            return true;
        }

        /// <summary>(x,y)에 이미 놓인 돌로 승리했는지. 렌주: 흑 정확히 5목, 백 5목 이상. 프리스타일: 5목 이상.</summary>
        private bool IsFive(BoardState b, int x, int y, int color)
        {
            if (_rule == RuleSet.Renju) return RenjuRuleValidator.IsWin(b, x, y);

            for (int d = 0; d < 4; d++)
            {
                int run = 1 + CountDir(b, x, y, Dx[d], Dy[d], color) + CountDir(b, x, y, -Dx[d], -Dy[d], color);
                if (run >= 5) return true;
            }
            return false;
        }

        private bool MakesFive(BoardState b, int x, int y, int color)
        {
            b.Set(x, y, color);
            bool r = IsFive(b, x, y, color);
            b.Set(x, y, Stone.Empty);
            return r;
        }

        // ---------------- 평가 ----------------

        private static int CountDir(BoardState b, int x, int y, int dx, int dy, int color)
        {
            int n = 0;
            int cx = x + dx;
            int cy = y + dy;
            while (b.Get(cx, cy) == color)
            {
                n++;
                cx += dx;
                cy += dy;
            }
            return n;
        }

        private static int LineValue(int count, int openEnds)
        {
            if (count >= 5) return Win;
            switch (count)
            {
                case 4: return openEnds == 2 ? 20000 : (openEnds == 1 ? 5000 : 0);
                case 3: return openEnds == 2 ? 2000 : (openEnds == 1 ? 100 : 0);
                case 2: return openEnds == 2 ? 100 : (openEnds == 1 ? 10 : 0);
                case 1: return openEnds == 2 ? 10 : (openEnds == 1 ? 1 : 0);
                default: return 0;
            }
        }

        /// <summary>빈칸 (x,y)에 color 돌을 놓았다고 가정했을 때의 줄 점수 합.</summary>
        private static int CellScore(BoardState b, int x, int y, int color)
        {
            int total = 0;
            for (int d = 0; d < 4; d++)
            {
                int dx = Dx[d];
                int dy = Dy[d];
                int n = 1;

                int cx = x + dx;
                int cy = y + dy;
                while (b.Get(cx, cy) == color) { n++; cx += dx; cy += dy; }
                int ends = b.Get(cx, cy) == Stone.Empty ? 1 : 0;

                cx = x - dx;
                cy = y - dy;
                while (b.Get(cx, cy) == color) { n++; cx -= dx; cy -= dy; }
                if (b.Get(cx, cy) == Stone.Empty) ends++;

                total += LineValue(n, ends);
            }
            return total;
        }

        /// <summary>정적 평가: color 관점에서 (내 줄 점수 - 상대 줄 점수).</summary>
        private static int Evaluate(BoardState b, int color)
        {
            int mine = 0;
            int theirs = 0;
            for (int d = 0; d < 4; d++)
            {
                int dx = Dx[d];
                int dy = Dy[d];
                for (int x = 0; x < BoardState.Size; x++)
                {
                    for (int y = 0; y < BoardState.Size; y++)
                    {
                        int v = b.Get(x, y);
                        if (v == Stone.Empty) continue;
                        if (b.Get(x - dx, y - dy) == v) continue;   // 줄의 시작이 아님

                        int n = 1;
                        int cx = x + dx;
                        int cy = y + dy;
                        while (b.Get(cx, cy) == v) { n++; cx += dx; cy += dy; }

                        int ends = 0;
                        if (b.Get(x - dx, y - dy) == Stone.Empty) ends++;
                        if (b.Get(cx, cy) == Stone.Empty) ends++;

                        int val = LineValue(n, ends);
                        if (v == color) mine += val; else theirs += val;
                    }
                }
            }
            return mine - theirs;
        }

        /// <summary>돌 주변(반경 2)의 빈칸을 휴리스틱 점수 내림차순으로 반환. 빈 판이면 중앙 1곳.</summary>
        private static List<ScoredMove> Candidates(BoardState b, int color)
        {
            int opp = Stone.Opponent(color);
            var list = new List<ScoredMove>();
            var near = new bool[BoardState.Size, BoardState.Size];
            bool any = false;

            for (int x = 0; x < BoardState.Size; x++)
            {
                for (int y = 0; y < BoardState.Size; y++)
                {
                    if (b.Get(x, y) == Stone.Empty) continue;
                    any = true;
                    for (int dx = -CandidateRadius; dx <= CandidateRadius; dx++)
                    {
                        for (int dy = -CandidateRadius; dy <= CandidateRadius; dy++)
                        {
                            int nx = x + dx;
                            int ny = y + dy;
                            if (b.Get(nx, ny) == Stone.Empty) near[nx, ny] = true;
                        }
                    }
                }
            }

            if (!any)
            {
                int c = BoardState.Size / 2;
                list.Add(new ScoredMove(c, c, 0));
                return list;
            }

            for (int x = 0; x < BoardState.Size; x++)
            {
                for (int y = 0; y < BoardState.Size; y++)
                {
                    if (!near[x, y]) continue;
                    int a = CellScore(b, x, y, color);
                    int d = CellScore(b, x, y, opp);
                    list.Add(new ScoredMove(x, y, a + d - d / 10));
                }
            }

            list.Sort(CompareScoreDesc);
            return list;
        }

        private static int CompareScoreDesc(ScoredMove a, ScoredMove b)
        {
            return b.Score.CompareTo(a.Score);
        }

        private static List<ScoredMove> Single(int x, int y, int score)
        {
            return new List<ScoredMove> { new ScoredMove(x, y, score) };
        }
    }
}
