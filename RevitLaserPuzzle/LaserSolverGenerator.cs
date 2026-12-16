// LaserSolverGenerator.cs
// 위치: RevitLaserPuzzle/LaserCore/LaserSolverGenerator.cs
// 의존: LaserCore.cs (같은 프로젝트, 수정 없음)
// 대상: .NET Framework 4.8 클래스 라이브러리 (C# 7.3 호환, Revit 의존 없음)
// 포함: Mission/Rules + RuleTracer + PuzzleSolver + OutlineBuilder + PuzzleGenerator + SelfTest

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace LaserCore
{
    // =====================================================================
    // Mission / Rules
    // =====================================================================

    [Flags]
    public enum MissionFlags
    {
        None = 0,
        MinBounce = 1,      // 최소 쿠션: 반사 N번 이상
        MaxBounce = 2,      // 최대 쿠션: 반사 N번 이하
        Waypoint = 4,       // 경유: 고정 거울 통과 필수
        MirrorLimit = 8,    // 거울 제한: 배치 가능 거울 수 제한
        MultiTarget = 16,   // 다중 목표 (분광기)
        Unbreakable = 32    // 파괴 불가 벽 포함
    }

    public sealed class Mission
    {
        public MissionFlags Flags;
        public int MinBounce;
        public int MaxBounce;
        public int MirrorLimit = -1;

        public bool Has(MissionFlags f) { return (Flags & f) == f; }

        public Mission Clone()
        {
            return new Mission { Flags = Flags, MinBounce = MinBounce, MaxBounce = MaxBounce, MirrorLimit = MirrorLimit };
        }

        public static Mission Basic() { return new Mission(); }

        // 목표물에 도달한 빔의 반사 횟수 c가 쿠션 규칙을 만족하는지
        public bool Qualifies(int c)
        {
            if (Has(MissionFlags.MinBounce) && c < MinBounce) return false;
            if (Has(MissionFlags.MaxBounce) && c > MaxBounce) return false;
            return true;
        }
    }

    public sealed class RuleResult
    {
        public readonly Dictionary<Int3, HashSet<int>> TargetCounts = new Dictionary<Int3, HashSet<int>>();
        public readonly HashSet<Int3> WaypointsHit = new HashSet<Int3>();
        public bool Aborted;
    }

    // 목표물별 "도달한 빔의 반사 횟수 집합"을 구하는 추적기 (분기 계보별 순환 검사)
    public static class RuleTracer
    {
        private const int MaxTotalSteps = 200000;

        private sealed class Ctx
        {
            public Grid G;
            public RuleResult R;
            public int Cap;
            public int Total;
        }

        public static int StepCap(Grid g)
        {
            return g.SizeX * g.SizeY * g.SizeZ * 6 + 6;
        }

        public static RuleResult Trace(Grid grid)
        {
            Ctx ctx = new Ctx();
            ctx.G = grid;
            ctx.R = new RuleResult();
            ctx.Cap = StepCap(grid);
            ctx.Total = 0;

            foreach (Int3 e in grid.Find(CellType.Emitter))
            {
                Cell ec = grid.Get(e);
                Int3 dir = Orient.HorizontalDirs[((ec.Orientation % 4) + 4) % 4];
                Run(ctx, e, dir, 0, 0);
            }
            return ctx.R;
        }

        private static void Run(Ctx ctx, Int3 pos, Int3 dir, int refl, int steps)
        {
            Grid g = ctx.G;
            while (true)
            {
                if (ctx.R.Aborted) return;
                steps++;
                ctx.Total++;
                if (ctx.Total > MaxTotalSteps) { ctx.R.Aborted = true; return; }
                if (steps > ctx.Cap) return;

                Int3 next = pos + dir;
                Cell c = g.Get(next);

                switch (c.Type)
                {
                    case CellType.Void:
                    case CellType.Wall:
                    case CellType.UnbreakableWall:
                    case CellType.Emitter:
                        return;

                    case CellType.Target:
                        {
                            HashSet<int> s;
                            if (!ctx.R.TargetCounts.TryGetValue(next, out s))
                            {
                                s = new HashSet<int>();
                                ctx.R.TargetCounts[next] = s;
                            }
                            s.Add(refl);
                            return;
                        }

                    case CellType.Empty:
                        {
                            pos = next;
                            break;
                        }

                    case CellType.Mirror:
                        {
                            Int3 n = Orient.MirrorNormals[c.Orientation];
                            int dot = dir.Dot(n);
                            if (dot > 0) return;
                            if (dot == 0) { pos = next; break; }
                            refl++;
                            if (c.IsWaypoint) ctx.R.WaypointsHit.Add(next);
                            dir = Orient.Reflect(dir, n);
                            pos = next;
                            break;
                        }

                    case CellType.Splitter:
                        {
                            Int3 n = Orient.MirrorNormals[c.Orientation];
                            int dot = dir.Dot(n);
                            if (dot != 0)
                            {
                                int r2 = refl + (LaserSimulator.CountSplitterBounce ? 1 : 0);
                                Run(ctx, next, Orient.Reflect(dir, n), r2, steps);
                            }
                            pos = next;
                            break;
                        }

                    default:
                        return;
                }
            }
        }
    }

    public static class MissionRules
    {
        public static bool Check(Grid grid, Mission m, RuleResult r)
        {
            if (r.Aborted) return false;

            foreach (Int3 t in grid.Find(CellType.Target))
            {
                HashSet<int> s;
                if (!r.TargetCounts.TryGetValue(t, out s)) return false;
                bool ok = false;
                foreach (int c in s)
                {
                    if (m.Qualifies(c)) { ok = true; break; }
                }
                if (!ok) return false;
            }

            foreach (Int3 p in grid.AllPositions())
            {
                Cell cc = grid.Get(p);
                if (cc.Type == CellType.Mirror && cc.IsWaypoint && !r.WaypointsHit.Contains(p))
                    return false;
            }

            if (m.MirrorLimit >= 0 && grid.CountPlacedMirrors() > m.MirrorLimit) return false;
            return true;
        }

        public static bool IsSolved(Grid grid, Mission m)
        {
            return Check(grid, m, RuleTracer.Trace(grid));
        }
    }

    // =====================================================================
    // Solver
    // =====================================================================

    public enum ActionKind { PlaceMirror, RemoveWall }

    public sealed class SolverAction
    {
        public ActionKind Kind;
        public Int3 Pos;
        public int Orientation;
    }

    public sealed class SolveResult
    {
        public bool Solved;
        public int MinTurns;
        public bool Proven;    // 더 적은 턴의 풀이가 없음을 전수 탐색으로 확인
        public bool Aborted;   // 노드 제한으로 일부 탐색이 중단됨
        public long Nodes;
        public List<SolverAction> Actions = new List<SolverAction>();
    }

    public static class PuzzleSolver
    {
        // 턴 예산 0..maxTurns를 차례로 탐색해 최소 턴 풀이를 찾음
        public static SolveResult Solve(Grid grid, Mission mission, int maxTurns, long nodeLimitPerBudget)
        {
            return Solve(grid, mission, maxTurns, nodeLimitPerBudget, 0);
        }

        // timeLimitMs > 0 이면 전체 탐색 시간 제한(밀리초)
        public static SolveResult Solve(Grid grid, Mission mission, int maxTurns, long nodeLimitPerBudget, long timeLimitMs)
        {
            SolveResult result = new SolveResult();
            bool anyAbort = false;
            long deadline = timeLimitMs > 0 ? Stopwatch.GetTimestamp() + timeLimitMs * Stopwatch.Frequency / 1000 : 0;
            for (int budget = 0; budget <= maxTurns; budget++)
            {
                Search s = new Search(grid, mission, budget, nodeLimitPerBudget, deadline);
                bool ok = s.Run();
                result.Nodes += s.Nodes;
                if (ok)
                {
                    result.Solved = true;
                    result.MinTurns = budget;
                    result.Proven = !anyAbort;
                    result.Aborted = anyAbort;
                    result.Actions = s.Solution;
                    return result;
                }
                if (s.Aborted) anyAbort = true;
                if (deadline > 0 && Stopwatch.GetTimestamp() > deadline) break;
            }
            result.Aborted = anyAbort;
            return result;
        }

        private sealed class Beam
        {
            public Int3 Pos;
            public Int3 Dir;
            public int Refl;
            public int Steps;
        }

        private sealed class Pend
        {
            public Beam B;
            public Pend Next;
        }

        // 빔 진행 방향을 따라가며 (거울 배치 / 벽 제거 / 통과) 를 선택하는 깊이 우선 탐색
        private sealed class Search
        {
            private readonly Grid g;
            private readonly Mission mission;
            private readonly int budget;
            private readonly long nodeLimit;
            private readonly long deadline;
            private readonly int stepCap;
            private readonly int[,,] touch;
            private readonly int[,,] hitCnt;
            private readonly int totalTargets;
            private readonly List<Int3> emitters;
            private readonly bool lbEnabled;
            private readonly bool singleBeam;
            private readonly Int3 lbTarget;
            private readonly int fixedTurns;
            private readonly List<SolverAction> actions = new List<SolverAction>();
            private int hitDistinct;
            private int used;
            private int placed;
            private long stepsTotal;

            public List<SolverAction> Solution;
            public long Nodes;
            public bool Aborted;

            public Search(Grid grid, Mission m, int budget, long nodeLimit, long deadline)
            {
                g = grid.Clone();
                mission = m;
                this.budget = budget;
                this.nodeLimit = nodeLimit;
                this.deadline = deadline;
                stepCap = RuleTracer.StepCap(g);
                touch = new int[g.SizeX, g.SizeY, g.SizeZ];
                hitCnt = new int[g.SizeX, g.SizeY, g.SizeZ];
                emitters = g.Find(CellType.Emitter);
                List<Int3> targets = g.Find(CellType.Target);
                totalTargets = targets.Count;
                int splitters = g.Find(CellType.Splitter).Count;
                fixedTurns = g.Find(CellType.Mirror).Count;
                singleBeam = emitters.Count == 1 && splitters == 0;
                lbEnabled = singleBeam && targets.Count == 1;
                lbTarget = targets.Count > 0 ? targets[0] : new Int3(0, 0, 0);
                placed = g.CountPlacedMirrors();
            }

            public bool Run()
            {
                Pend p = null;
                for (int i = emitters.Count - 1; i >= 0; i--)
                {
                    Cell ec = g.Get(emitters[i]);
                    Int3 d = Orient.HorizontalDirs[((ec.Orientation % 4) + 4) % 4];
                    Beam b = new Beam { Pos = emitters[i], Dir = d, Refl = 0, Steps = 0 };
                    p = new Pend { B = b, Next = p };
                }
                return Dfs(p);
            }

            private int Lb(Int3 pos, Int3 dir)
            {
                Int3 dl = lbTarget - pos;
                int nz = (dl.X != 0 ? 1 : 0) + (dl.Y != 0 ? 1 : 0) + (dl.Z != 0 ? 1 : 0);
                int lb = nz - (dl.Dot(dir) > 0 ? 1 : 0) - fixedTurns;
                return lb < 0 ? 0 : lb;
            }

            private bool Dfs(Pend p)
            {
                if (Aborted) return false;
                if (p == null) return Leaf();
                Beam b = p.B;
                return Advance(b.Pos, b.Dir, b.Refl, b.Steps, p.Next);
            }

            private bool Leaf()
            {
                Nodes++;
                if (Nodes > nodeLimit) { Aborted = true; return false; }
                if (hitDistinct < totalTargets) return false;
                RuleResult rr = RuleTracer.Trace(g);
                if (!MissionRules.Check(g, mission, rr)) return false;
                Solution = new List<SolverAction>();
                for (int i = 0; i < actions.Count; i++)
                {
                    SolverAction a = actions[i];
                    Solution.Add(new SolverAction { Kind = a.Kind, Pos = a.Pos, Orientation = a.Orientation });
                }
                return true;
            }

            private void Mark(Int3 p, ref List<Int3> marks)
            {
                touch[p.X, p.Y, p.Z]++;
                if (marks == null) marks = new List<Int3>();
                marks.Add(p);
            }

            private bool Advance(Int3 pos, Int3 dir, int refl, int steps, Pend pending)
            {
                List<Int3> marks = null;
                List<Int3> hits = null;
                bool r = Core(pos, dir, refl, steps, pending, ref marks, ref hits);
                if (marks != null)
                {
                    for (int i = 0; i < marks.Count; i++)
                    {
                        Int3 m = marks[i];
                        touch[m.X, m.Y, m.Z]--;
                    }
                }
                if (hits != null)
                {
                    for (int i = 0; i < hits.Count; i++)
                    {
                        Int3 h = hits[i];
                        hitCnt[h.X, h.Y, h.Z]--;
                        if (hitCnt[h.X, h.Y, h.Z] == 0) hitDistinct--;
                    }
                }
                return r;
            }

            private bool Core(Int3 pos, Int3 dir, int refl, int steps, Pend pending,
                              ref List<Int3> marks, ref List<Int3> hits)
            {
                while (true)
                {
                    if (Aborted) return false;
                    stepsTotal++;
                    if (stepsTotal > 3000000) { Aborted = true; return false; }
                    if (deadline > 0 && (stepsTotal & 1023) == 0 && Stopwatch.GetTimestamp() > deadline)
                    {
                        Aborted = true;
                        return false;
                    }

                    int remaining = budget - used;
                    if (lbEnabled && Lb(pos, dir) > remaining) return false;
                    if (singleBeam && mission.Has(MissionFlags.MaxBounce) && refl > mission.MaxBounce) return false;

                    steps++;
                    if (steps > stepCap) return Dfs(pending);

                    Int3 next = pos + dir;
                    Cell c = g.Get(next);

                    switch (c.Type)
                    {
                        case CellType.Void:
                        case CellType.UnbreakableWall:
                        case CellType.Emitter:
                            return Dfs(pending);

                        case CellType.Wall:
                            {
                                if (remaining > 0 && touch[next.X, next.Y, next.Z] == 0)
                                {
                                    Nodes++;
                                    if (Nodes > nodeLimit) { Aborted = true; return false; }
                                    g.Set(next, Cell.Empty);
                                    used++;
                                    actions.Add(new SolverAction { Kind = ActionKind.RemoveWall, Pos = next });
                                    bool rw = Advance(pos, dir, refl, steps - 1, pending);
                                    actions.RemoveAt(actions.Count - 1);
                                    used--;
                                    g.Set(next, c);
                                    if (rw) return true;
                                    if (Aborted) return false;
                                }
                                if (remaining > 0) Mark(next, ref marks);
                                return Dfs(pending);
                            }

                        case CellType.Target:
                            {
                                if (hitCnt[next.X, next.Y, next.Z] == 0) hitDistinct++;
                                hitCnt[next.X, next.Y, next.Z]++;
                                if (hits == null) hits = new List<Int3>();
                                hits.Add(next);
                                return Dfs(pending);
                            }

                        case CellType.Empty:
                            {
                                if (remaining > 0)
                                {
                                    bool canPlace = touch[next.X, next.Y, next.Z] == 0
                                                    && (mission.MirrorLimit < 0 || placed < mission.MirrorLimit);
                                    if (canPlace)
                                    {
                                        for (int oi = 0; oi < Orient.MirrorOrientationCount; oi++)
                                        {
                                            Int3 n = Orient.MirrorNormals[oi];
                                            if (dir.Dot(n) >= 0) continue;
                                            Int3 nd = Orient.Reflect(dir, n);
                                            if (nd.Z != 0 && g.SizeZ == 1) continue;
                                            Cell after = g.Get(next + nd);
                                            if (after.Type == CellType.Void
                                                || after.Type == CellType.UnbreakableWall
                                                || after.Type == CellType.Emitter) continue;
                                            if (after.Type == CellType.Wall && remaining < 2) continue;

                                            Nodes++;
                                            if (Nodes > nodeLimit) { Aborted = true; return false; }

                                            g.Set(next, Cell.Make(CellType.Mirror, oi, false, false));
                                            used++;
                                            placed++;
                                            actions.Add(new SolverAction { Kind = ActionKind.PlaceMirror, Pos = next, Orientation = oi });
                                            bool rp = Advance(next, nd, refl + 1, steps, pending);
                                            actions.RemoveAt(actions.Count - 1);
                                            used--;
                                            placed--;
                                            g.Set(next, Cell.Empty);
                                            if (rp) return true;
                                            if (Aborted) return false;
                                        }
                                    }
                                    Mark(next, ref marks);
                                }
                                pos = next;
                                break;
                            }

                        case CellType.Mirror:
                            {
                                Int3 n = Orient.MirrorNormals[c.Orientation];
                                int dot = dir.Dot(n);
                                if (dot > 0) return Dfs(pending);
                                if (dot == 0) { pos = next; break; }
                                refl++;
                                dir = Orient.Reflect(dir, n);
                                pos = next;
                                break;
                            }

                        case CellType.Splitter:
                            {
                                Int3 n = Orient.MirrorNormals[c.Orientation];
                                int dot = dir.Dot(n);
                                if (dot != 0)
                                {
                                    Beam child = new Beam();
                                    child.Pos = next;
                                    child.Dir = Orient.Reflect(dir, n);
                                    child.Refl = refl + (LaserSimulator.CountSplitterBounce ? 1 : 0);
                                    child.Steps = steps;
                                    pending = new Pend { B = child, Next = pending };
                                }
                                pos = next;
                                break;
                            }

                        default:
                            return Dfs(pending);
                    }
                }
            }
        }
    }

    // =====================================================================
    // Outline (층별 평면 윤곽)
    // =====================================================================

    public enum MapShape
    {
        Rectangle,       // 모든 층이 같은 직사각형
        NonRectangle,    // L자, 십자, U자, 빈 칸 등 (모든 층 동일)
        PartialOverlap   // 층마다 윤곽이 달라 위아래가 일부만 겹침
    }

    public static class OutlineBuilder
    {
        public static bool[][,] Build(MapShape shape, int floors, int sx, int sy, Random rng)
        {
            bool[][,] res = new bool[floors][,];

            if (shape == MapShape.Rectangle)
            {
                for (int z = 0; z < floors; z++) res[z] = Full(sx, sy);
            }
            else if (shape == MapShape.NonRectangle)
            {
                bool[,] one = NonRect(sx, sy, rng);
                for (int z = 0; z < floors; z++) res[z] = (bool[,])one.Clone();
            }
            else
            {
                int w = Math.Max(2, (int)Math.Ceiling(sx * 0.65));
                int h = Math.Max(2, (int)Math.Ceiling(sy * 0.70));
                if (w > sx) w = sx;
                if (h > sy) h = sy;
                for (int z = 0; z < floors; z++)
                {
                    int ox = (z % 2 == 0) ? 0 : sx - w;
                    int oy = ((z / 2) % 2 == 0) ? 0 : sy - h;
                    bool[,] a = new bool[sx, sy];
                    for (int x = ox; x < ox + w; x++)
                        for (int y = oy; y < oy + h; y++)
                            a[x, y] = true;
                    res[z] = a;
                }
            }
            return res;
        }

        private static bool[,] Full(int sx, int sy)
        {
            bool[,] a = new bool[sx, sy];
            for (int x = 0; x < sx; x++)
                for (int y = 0; y < sy; y++)
                    a[x, y] = true;
            return a;
        }

        private static void Clear(bool[,] a, int x0, int y0, int w, int h, int sx, int sy)
        {
            for (int x = x0; x < x0 + w; x++)
                for (int y = y0; y < y0 + h; y++)
                    if (x >= 0 && y >= 0 && x < sx && y < sy)
                        a[x, y] = false;
        }

        private static int CountTrue(bool[,] a, int sx, int sy)
        {
            int n = 0;
            for (int x = 0; x < sx; x++)
                for (int y = 0; y < sy; y++)
                    if (a[x, y]) n++;
            return n;
        }

        private static bool[,] NonRect(int sx, int sy, Random rng)
        {
            bool[,] a = Full(sx, sy);
            int type = rng.Next(5);

            if (type == 0)
            {
                // L자: 한쪽 모서리 블록 제거
                int bw = Math.Max(1, sx / 2);
                int bh = Math.Max(1, sy / 2);
                int cx = rng.Next(2) == 0 ? 0 : sx - bw;
                int cy = rng.Next(2) == 0 ? 0 : sy - bh;
                Clear(a, cx, cy, bw, bh, sx, sy);
            }
            else if (type == 1)
            {
                // 십자: 네 모서리 제거
                int cw = Math.Max(1, sx / 3);
                int ch = Math.Max(1, sy / 3);
                Clear(a, 0, 0, cw, ch, sx, sy);
                Clear(a, sx - cw, 0, cw, ch, sx, sy);
                Clear(a, 0, sy - ch, cw, ch, sx, sy);
                Clear(a, sx - cw, sy - ch, cw, ch, sx, sy);
            }
            else if (type == 2)
            {
                // U자: 한쪽 변 중앙 홈
                int nw = Math.Max(1, sx - 2 * (sx / 3));
                int nh = Math.Max(1, sy / 2);
                int nx = sx / 3;
                int ny = rng.Next(2) == 0 ? 0 : sy - nh;
                Clear(a, nx, ny, nw, nh, sx, sy);
            }
            else if (type == 3)
            {
                // 가운데 빈 칸(구멍)
                int hw = Math.Max(1, sx / 4);
                int hh = Math.Max(1, sy / 4);
                int hx = rng.Next(1, Math.Max(2, sx - hw));
                int hy = rng.Next(1, Math.Max(2, sy - hh));
                Clear(a, hx, hy, hw, hh, sx, sy);
            }
            else
            {
                // 모서리 사선 절단
                int k = Math.Max(1, Math.Min(sx, sy) / 3);
                for (int x = 0; x < sx; x++)
                {
                    for (int y = 0; y < sy; y++)
                    {
                        if (x + y < k) a[x, y] = false;
                        if ((sx - 1 - x) + y < k) a[x, y] = false;
                        if (x + (sy - 1 - y) < k) a[x, y] = false;
                        if ((sx - 1 - x) + (sy - 1 - y) < k) a[x, y] = false;
                    }
                }
            }

            a = LargestComponent(a, sx, sy);
            int total = sx * sy;
            int cnt = CountTrue(a, sx, sy);
            if (cnt == total)
            {
                a[0, 0] = false;
                a = LargestComponent(a, sx, sy);
            }
            else if (cnt * 2 < total)
            {
                a = Full(sx, sy);
                a[0, 0] = false;
                a[sx - 1, sy - 1] = false;
            }
            return a;
        }

        private static bool[,] LargestComponent(bool[,] a, int sx, int sy)
        {
            int[,] comp = new int[sx, sy];
            int best = 0, bestId = 0, id = 0;
            int[] dx = { 1, -1, 0, 0 };
            int[] dy = { 0, 0, 1, -1 };

            for (int x = 0; x < sx; x++)
            {
                for (int y = 0; y < sy; y++)
                {
                    if (!a[x, y] || comp[x, y] != 0) continue;
                    id++;
                    int count = 0;
                    Queue<int> q = new Queue<int>();
                    q.Enqueue(x * sy + y);
                    comp[x, y] = id;
                    while (q.Count > 0)
                    {
                        int v = q.Dequeue();
                        int cx = v / sy;
                        int cy = v % sy;
                        count++;
                        for (int d = 0; d < 4; d++)
                        {
                            int nx = cx + dx[d];
                            int ny = cy + dy[d];
                            if (nx < 0 || ny < 0 || nx >= sx || ny >= sy) continue;
                            if (!a[nx, ny] || comp[nx, ny] != 0) continue;
                            comp[nx, ny] = id;
                            q.Enqueue(nx * sy + ny);
                        }
                    }
                    if (count > best) { best = count; bestId = id; }
                }
            }

            bool[,] r = new bool[sx, sy];
            for (int x = 0; x < sx; x++)
                for (int y = 0; y < sy; y++)
                    r[x, y] = a[x, y] && comp[x, y] == bestId;
            return r;
        }
    }

    // =====================================================================
    // Generator
    // =====================================================================

    public sealed class PuzzleSpec
    {
        public int Floors = 1;
        public int SizeX = 6;
        public int SizeY = 6;
        public MapShape Shape = MapShape.Rectangle;
        public Mission Mission = new Mission();

        public int PathMirrors = 2;          // 경로 위 거울 수 (고정 경유 거울 포함)
        public int MaxSegmentLength = 5;     // 직선 구간 최대 길이
        public int WaypointMirrors = 0;      // PathMirrors 중 고정 경유 거울 수
        public int TargetCount = 1;          // 2 이상이면 분광기로 분기
        public int BranchMirrors = 1;        // 분기 경로의 최대 거울 수
        public int PathWalls = 0;            // 경로 위 제거 가능 벽 (제거 필요)
        public int DecoyWalls = 0;           // 경로 밖 제거 가능 벽
        public int UnbreakableWalls = 0;     // 경로 밖 파괴 불가 벽
        public int DecoyMirrors = 0;         // 경로 밖 고정 거울
        public int TurnSlack = 0;            // 최소 턴 대비 여유 턴
        public int MirrorLimitSlack = 0;     // 거울 제한 미션의 여유 개수
        public int MaxShortcut = 1;          // 생성 경로보다 이만큼 짧은 풀이까지 허용
        public int Seed = 1;
        public long SolverNodeLimit = 40000; // 턴 예산별 탐색 노드 한도
        public int ExtraThinkMs = 4500;      // 최소 턴 미증명 시 추가 탐색 시간(밀리초), 0이면 생략
    }

    public sealed class Puzzle
    {
        public Grid Grid;
        public Mission Mission;
        public MapShape Shape;
        public int Floors;
        public int TurnLimit;
        public int MinTurns;
        public bool MinTurnsProven;
        public int Seed;
        public List<Int3> Emitters;
        public List<Int3> Targets;
        public List<SolverAction> Solution;
    }

    public static class PuzzleGenerator
    {
        private static readonly Int3[] AllDirs =
        {
            new Int3(1, 0, 0), new Int3(0, 1, 0), new Int3(-1, 0, 0), new Int3(0, -1, 0),
            new Int3(0, 0, 1), new Int3(0, 0, -1)
        };

        private sealed class PathCell
        {
            public Int3 Pos;
            public Int3 Dir;
            public int Kind;   // 0 일반, 1 거울, 2 발사점, 3 목표, 4 분광기
        }

        private sealed class PlacedMirror
        {
            public Int3 Pos;
            public int Orientation;
            public bool Fixed;
        }

        private sealed class Branch
        {
            public List<PathCell> Cells = new List<PathCell>();
            public List<PlacedMirror> Mirrors = new List<PlacedMirror>();
            public HashSet<Int3> Used = new HashSet<Int3>();
            public Int3 Target;
        }

        private sealed class Layout
        {
            public Grid G;
            public HashSet<Int3> Used = new HashSet<Int3>();
            public List<PathCell> Cells = new List<PathCell>();
            public List<PlacedMirror> Mirrors = new List<PlacedMirror>();
            public List<PlacedMirror> Splitters = new List<PlacedMirror>();
            public List<Int3> Targets = new List<Int3>();
            public Int3 Emitter;
            public int EmitterOrient;
        }

        public static Puzzle Generate(PuzzleSpec spec)
        {
            return Generate(spec, 60);
        }

        public static Puzzle Generate(PuzzleSpec spec, int maxAttempts)
        {
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                int s = unchecked(spec.Seed * 7919 + attempt * 104729 + 17);
                Random rng = new Random(s);
                Puzzle p = TryGenerate(spec, rng);
                if (p != null) return p;
            }
            return null;
        }

        // ---------- helpers ----------

        private static int FindNormalIndex(Int3 n)
        {
            for (int i = 0; i < Orient.MirrorNormals.Length; i++)
                if (Orient.MirrorNormals[i] == n) return i;
            return -1;
        }

        private static int FindHorizontalIndex(Int3 d)
        {
            for (int i = 0; i < Orient.HorizontalDirs.Length; i++)
                if (Orient.HorizontalDirs[i] == d) return i;
            return -1;
        }

        private static void Shuffle<T>(List<T> list, Random rng)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                T tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
        }

        public static void ApplyActions(Grid g, List<SolverAction> acts)
        {
            for (int i = 0; i < acts.Count; i++)
            {
                SolverAction a = acts[i];
                if (a.Kind == ActionKind.PlaceMirror)
                    g.Set(a.Pos, Cell.Make(CellType.Mirror, a.Orientation, false, false));
                else
                    g.Set(a.Pos, Cell.Empty);
            }
        }

        // ---------- main path: 목표에서 거꾸로 생성 ----------

        private static bool BuildMainPathReverse(PuzzleSpec spec, Random rng, Layout L)
        {
            Grid grid = L.G;
            int floors = grid.SizeZ;
            int K = Math.Max(0, spec.PathMirrors);
            int maxLen = Math.Max(1, spec.MaxSegmentLength);

            for (int tries = 0; tries < 300; tries++)
            {
                // 목표 위치
                Int3 T = new Int3(-1, -1, -1);
                bool found = false;
                for (int k = 0; k < 100; k++)
                {
                    Int3 cand = new Int3(rng.Next(grid.SizeX), rng.Next(grid.SizeY), rng.Next(floors));
                    if (grid.IsUsable(cand)) { T = cand; found = true; break; }
                }
                if (!found) return false;

                // 목표에 도달하는 방향
                List<Int3> dirChoices = new List<Int3>();
                foreach (Int3 d0 in AllDirs)
                {
                    if (d0.Z != 0 && (floors == 1 || K == 0)) continue;
                    dirChoices.Add(d0);
                }
                Int3 d = dirChoices[rng.Next(dirChoices.Count)];

                HashSet<Int3> used = new HashSet<Int3>();
                used.Add(T);
                List<PathCell> cells = new List<PathCell>();
                cells.Add(new PathCell { Pos = T, Dir = d, Kind = 3 });
                List<PlacedMirror> mirrors = new List<PlacedMirror>();
                Int3 cur = T;
                Int3 emitterPos = T;
                bool ok = true;

                for (int i = 0; i <= K; i++)
                {
                    int avail = 0;
                    while (avail < maxLen)
                    {
                        Int3 cell = cur - d * (avail + 1);
                        if (!grid.IsUsable(cell) || used.Contains(cell)) break;
                        avail++;
                    }
                    if (avail < 1) { ok = false; break; }

                    int len = 1 + rng.Next(avail);
                    for (int j = 1; j <= len; j++) used.Add(cur - d * j);
                    for (int j = 1; j < len; j++)
                        cells.Add(new PathCell { Pos = cur - d * j, Dir = d, Kind = 0 });
                    Int3 endCell = cur - d * len;

                    if (i == K)
                    {
                        if (d.Z != 0) { ok = false; break; }
                        emitterPos = endCell;
                        cells.Add(new PathCell { Pos = endCell, Dir = d, Kind = 2 });
                    }
                    else
                    {
                        List<Int3> pc = new List<Int3>();
                        foreach (Int3 cd in AllDirs)
                        {
                            if (cd.Dot(d) != 0) continue;
                            if (cd.Z != 0 && floors == 1) continue;
                            if (i + 1 == K && cd.Z != 0) continue;
                            pc.Add(cd);
                        }
                        if (pc.Count == 0) { ok = false; break; }
                        Int3 prev = pc[rng.Next(pc.Count)];
                        int oi = FindNormalIndex(d - prev);
                        if (oi < 0) { ok = false; break; }
                        mirrors.Add(new PlacedMirror { Pos = endCell, Orientation = oi, Fixed = false });
                        cells.Add(new PathCell { Pos = endCell, Dir = d, Kind = 1 });
                        cur = endCell;
                        d = prev;
                    }
                }

                if (!ok) continue;
                int ei = FindHorizontalIndex(d);
                if (ei < 0) continue;

                L.Used = used;
                L.Cells = cells;
                L.Mirrors = mirrors;
                L.Targets.Clear();
                L.Targets.Add(T);
                L.Emitter = emitterPos;
                L.EmitterOrient = ei;
                return true;
            }
            return false;
        }

        // ---------- 분광기 분기 (목표 추가) ----------

        private static Branch BuildBranch(PuzzleSpec spec, Random rng, Layout L, Int3 start, Int3 dir0, int m)
        {
            Grid grid = L.G;
            int floors = grid.SizeZ;
            int maxLen = Math.Max(1, spec.MaxSegmentLength);

            for (int tries = 0; tries < 30; tries++)
            {
                Branch br = new Branch();
                Int3 cur = start;
                Int3 d = dir0;
                bool ok = true;

                for (int i = 0; i <= m; i++)
                {
                    int avail = 0;
                    while (avail < maxLen)
                    {
                        Int3 cell = cur + d * (avail + 1);
                        if (!grid.IsUsable(cell) || L.Used.Contains(cell) || br.Used.Contains(cell)) break;
                        avail++;
                    }
                    if (avail < 1) { ok = false; break; }

                    int len = 1 + rng.Next(avail);
                    for (int j = 1; j <= len; j++) br.Used.Add(cur + d * j);
                    for (int j = 1; j < len; j++)
                        br.Cells.Add(new PathCell { Pos = cur + d * j, Dir = d, Kind = 0 });
                    Int3 endCell = cur + d * len;

                    if (i == m)
                    {
                        br.Target = endCell;
                        br.Cells.Add(new PathCell { Pos = endCell, Dir = d, Kind = 3 });
                    }
                    else
                    {
                        List<Int3> pc = new List<Int3>();
                        foreach (Int3 cd in AllDirs)
                        {
                            if (cd.Dot(d) != 0) continue;
                            if (cd.Z != 0 && floors == 1) continue;
                            pc.Add(cd);
                        }
                        if (pc.Count == 0) { ok = false; break; }
                        Int3 nd = pc[rng.Next(pc.Count)];
                        int oi = FindNormalIndex(nd - d);
                        if (oi < 0) { ok = false; break; }
                        br.Mirrors.Add(new PlacedMirror { Pos = endCell, Orientation = oi, Fixed = false });
                        br.Cells.Add(new PathCell { Pos = endCell, Dir = nd, Kind = 1 });
                        cur = endCell;
                        d = nd;
                    }
                }

                if (ok) return br;
            }
            return null;
        }

        private static bool AddBranch(PuzzleSpec spec, Random rng, Layout L)
        {
            List<PathCell> hosts = new List<PathCell>();
            foreach (PathCell pc in L.Cells)
                if (pc.Kind == 0) hosts.Add(pc);
            Shuffle(hosts, rng);
            int floors = L.G.SizeZ;

            foreach (PathCell host in hosts)
            {
                List<Int3> dirs = new List<Int3>();
                foreach (Int3 r in AllDirs)
                {
                    if (r.Dot(host.Dir) != 0) continue;
                    if (r.Z != 0 && floors == 1) continue;
                    dirs.Add(r);
                }
                Shuffle(dirs, rng);

                foreach (Int3 r in dirs)
                {
                    int m = rng.Next(0, Math.Max(0, spec.BranchMirrors) + 1);
                    Branch br = BuildBranch(spec, rng, L, host.Pos, r, m);
                    if (br == null) continue;
                    int oi = FindNormalIndex(r - host.Dir);
                    if (oi < 0) continue;

                    host.Kind = 4;
                    L.Splitters.Add(new PlacedMirror { Pos = host.Pos, Orientation = oi, Fixed = true });
                    L.Used.UnionWith(br.Used);
                    L.Cells.AddRange(br.Cells);
                    L.Mirrors.AddRange(br.Mirrors);
                    L.Targets.Add(br.Target);
                    return true;
                }
            }
            return false;
        }

        // ---------- puzzle ----------

        private static Puzzle TryGenerate(PuzzleSpec spec, Random rng)
        {
            int floors = Math.Max(1, spec.Floors);
            MapShape shape = spec.Shape;
            if (floors == 1 && shape == MapShape.PartialOverlap) shape = MapShape.NonRectangle;

            Grid grid = new Grid(spec.SizeX, spec.SizeY, floors);
            bool[][,] outline = OutlineBuilder.Build(shape, floors, spec.SizeX, spec.SizeY, rng);
            for (int z = 0; z < floors; z++) grid.ApplyOutline(z, outline[z]);

            Layout L = new Layout();
            L.G = grid;
            if (!BuildMainPathReverse(spec, rng, L)) return null;

            // 경유 거울 지정
            int wp = spec.WaypointMirrors;
            if (spec.Mission.Has(MissionFlags.Waypoint) && wp < 1) wp = 1;
            wp = Math.Min(wp, L.Mirrors.Count - 1);
            if (spec.Mission.Has(MissionFlags.Waypoint) && wp < 1) return null;
            if (wp > 0)
            {
                List<int> idx = new List<int>();
                for (int i = 0; i < L.Mirrors.Count; i++) idx.Add(i);
                Shuffle(idx, rng);
                for (int i = 0; i < wp; i++) L.Mirrors[idx[i]].Fixed = true;
            }

            // 분기 (다중 목표)
            int wanted = Math.Max(1, spec.TargetCount);
            for (int b = 1; b < wanted; b++)
                if (!AddBranch(spec, rng, L)) return null;

            // 격자 반영
            List<SolverAction> constructed = new List<SolverAction>();
            grid.Set(L.Emitter, Cell.Make(CellType.Emitter, L.EmitterOrient));
            foreach (Int3 t in L.Targets) grid.Set(t, Cell.Make(CellType.Target));
            foreach (PlacedMirror sp in L.Splitters)
                grid.Set(sp.Pos, Cell.Make(CellType.Splitter, sp.Orientation, true, false));
            foreach (PlacedMirror pm in L.Mirrors)
            {
                if (pm.Fixed)
                    grid.Set(pm.Pos, Cell.Make(CellType.Mirror, pm.Orientation, true, true));
                else
                    constructed.Add(new SolverAction { Kind = ActionKind.PlaceMirror, Pos = pm.Pos, Orientation = pm.Orientation });
            }

            // 경로 위 벽 (제거 필요)
            if (spec.PathWalls > 0)
            {
                List<PathCell> plain = new List<PathCell>();
                foreach (PathCell pc in L.Cells)
                    if (pc.Kind == 0) plain.Add(pc);
                Shuffle(plain, rng);
                int take = Math.Min(spec.PathWalls, plain.Count);
                for (int i = 0; i < take; i++)
                {
                    grid.Set(plain[i].Pos, Cell.Make(CellType.Wall));
                    constructed.Add(new SolverAction { Kind = ActionKind.RemoveWall, Pos = plain[i].Pos });
                }
            }

            if (constructed.Count < 1) return null;

            // 경로 밖 장애물
            List<Int3> free = new List<Int3>();
            foreach (Int3 p in grid.AllPositions())
                if (grid.Get(p).Type == CellType.Empty && !L.Used.Contains(p)) free.Add(p);
            Shuffle(free, rng);
            int fi = 0;
            for (int i = 0; i < spec.UnbreakableWalls && fi < free.Count; i++, fi++)
                grid.Set(free[fi], Cell.Make(CellType.UnbreakableWall));
            for (int i = 0; i < spec.DecoyWalls && fi < free.Count; i++, fi++)
                grid.Set(free[fi], Cell.Make(CellType.Wall));
            for (int i = 0; i < spec.DecoyMirrors && fi < free.Count; i++, fi++)
            {
                int oi = rng.Next(floors > 1 ? Orient.MirrorOrientationCount : Orient.HorizontalMirrorCount);
                grid.Set(free[fi], Cell.Make(CellType.Mirror, oi, true, false));
            }

            // 미션 확정
            Mission mission = spec.Mission.Clone();
            mission.MirrorLimit = -1;
            if (wp > 0) mission.Flags |= MissionFlags.Waypoint;
            if (L.Targets.Count > 1) mission.Flags |= MissionFlags.MultiTarget;
            if (spec.UnbreakableWalls > 0) mission.Flags |= MissionFlags.Unbreakable;

            Grid solvedGrid = grid.Clone();
            ApplyActions(solvedGrid, constructed);
            RuleResult rr = RuleTracer.Trace(solvedGrid);

            int minOfMax = int.MaxValue, maxOfMax = 0, minOfMin = int.MaxValue, maxOfMin = 0;
            foreach (Int3 t in L.Targets)
            {
                HashSet<int> s;
                if (!rr.TargetCounts.TryGetValue(t, out s) || s.Count == 0) return null;
                int mn = int.MaxValue, mx = -1;
                foreach (int c in s)
                {
                    if (c < mn) mn = c;
                    if (c > mx) mx = c;
                }
                if (mx < minOfMax) minOfMax = mx;
                if (mx > maxOfMax) maxOfMax = mx;
                if (mn < minOfMin) minOfMin = mn;
                if (mn > maxOfMin) maxOfMin = mn;
            }

            bool hasMin = mission.Has(MissionFlags.MinBounce);
            bool hasMax = mission.Has(MissionFlags.MaxBounce);
            if (hasMin && hasMax)
            {
                mission.MinBounce = Math.Max(0, minOfMin - rng.Next(0, 2));
                mission.MaxBounce = maxOfMax + rng.Next(0, 2);
            }
            else if (hasMin)
            {
                mission.MinBounce = Math.Max(0, minOfMax - rng.Next(0, 2));
            }
            else if (hasMax)
            {
                mission.MaxBounce = maxOfMin + rng.Next(0, 2);
            }

            if (!MissionRules.Check(solvedGrid, mission, rr)) return null;

            // 지름길 탐색 (생성 경로보다 짧은 풀이)
            int kc = constructed.Count;
            SolveResult sr = PuzzleSolver.Solve(grid, mission, kc - 1, spec.SolverNodeLimit);
            if (sr.Aborted && spec.ExtraThinkMs > 0)
                sr = PuzzleSolver.Solve(grid, mission, kc - 1, long.MaxValue, spec.ExtraThinkMs);
            int minTurns;
            bool proven;
            List<SolverAction> actions;
            if (sr.Solved)
            {
                minTurns = sr.MinTurns;
                proven = sr.Proven;
                actions = sr.Actions;
            }
            else
            {
                minTurns = kc;
                proven = !sr.Aborted;
                actions = constructed;
            }
            if (minTurns < 1) return null;
            if (minTurns < kc - Math.Max(0, spec.MaxShortcut)) return null;

            // 거울 제한 미션
            if (spec.Mission.Has(MissionFlags.MirrorLimit))
            {
                int mp = 0;
                foreach (SolverAction a in actions)
                    if (a.Kind == ActionKind.PlaceMirror) mp++;
                if (mp < 1) return null;
                mission.Flags |= MissionFlags.MirrorLimit;
                mission.MirrorLimit = mp + Math.Max(0, spec.MirrorLimitSlack);
            }

            // 최종 검증
            Grid chk = grid.Clone();
            ApplyActions(chk, actions);
            if (!MissionRules.IsSolved(chk, mission)) return null;

            Puzzle pz = new Puzzle();
            pz.Grid = grid;
            pz.Mission = mission;
            pz.Shape = shape;
            pz.Floors = floors;
            pz.Seed = spec.Seed;
            pz.MinTurns = minTurns;
            pz.MinTurnsProven = proven;
            pz.TurnLimit = minTurns + Math.Max(0, spec.TurnSlack);
            pz.Solution = actions;
            pz.Emitters = grid.Find(CellType.Emitter);
            pz.Targets = grid.Find(CellType.Target);
            return pz;
        }
    }

    // =====================================================================
    // SelfTest (콘솔 또는 애드인에서 LaserSolverSelfTest.Run() 호출)
    // =====================================================================

    public static class LaserSolverSelfTest
    {
        public static string Run()
        {
            StringBuilder sb = new StringBuilder();
            int pass = 0, fail = 0;
            Action<string, bool> check = (name, ok) =>
            {
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + name);
                if (ok) pass++; else fail++;
            };

            // ----- 솔버 -----
            {
                Grid g = new Grid(5, 5, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(3, 3, 0), Cell.Make(CellType.Target));
                SolveResult r = PuzzleSolver.Solve(g, Mission.Basic(), 4, 100000);
                check("솔버: 거울 1개 풀이 (최소 1턴)", r.Solved && r.MinTurns == 1 && r.Proven);
            }
            {
                Grid g = new Grid(5, 1, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(2, 0, 0), Cell.Make(CellType.Wall));
                g.Set(new Int3(4, 0, 0), Cell.Make(CellType.Target));
                SolveResult r = PuzzleSolver.Solve(g, Mission.Basic(), 3, 100000);
                check("솔버: 벽 제거 1턴", r.Solved && r.MinTurns == 1 && r.Actions.Count == 1
                      && r.Actions[0].Kind == ActionKind.RemoveWall);
            }
            {
                Grid g = new Grid(5, 1, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(2, 0, 0), Cell.Make(CellType.UnbreakableWall));
                g.Set(new Int3(4, 0, 0), Cell.Make(CellType.Target));
                SolveResult r = PuzzleSolver.Solve(g, Mission.Basic(), 3, 100000);
                check("솔버: 파괴 불가 벽은 풀이 불가", !r.Solved);
            }
            {
                Grid g = new Grid(4, 2, 3);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(2, 0, 2), Cell.Make(CellType.Target));
                SolveResult r = PuzzleSolver.Solve(g, Mission.Basic(), 3, 100000);
                check("솔버: 위로 꺾는 거울 1턴 (3차원)", r.Solved && r.MinTurns == 1);
            }
            {
                Grid g = new Grid(6, 6, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(5, 3, 0), Cell.Make(CellType.Target));
                Mission m = new Mission();
                m.Flags = MissionFlags.MinBounce;
                m.MinBounce = 2;
                SolveResult r = PuzzleSolver.Solve(g, m, 4, 200000);
                check("솔버: 최소 쿠션 2회 미션은 거울 2개 필요", r.Solved && r.MinTurns == 2);
            }

            // ----- 생성기 -----
            Stopwatch sw = new Stopwatch();
            List<KeyValuePair<string, PuzzleSpec>> specs = new List<KeyValuePair<string, PuzzleSpec>>();

            specs.Add(new KeyValuePair<string, PuzzleSpec>("튜토리얼(사각형 6x6x1, 거울 1)",
                new PuzzleSpec { Floors = 1, SizeX = 6, SizeY = 6, Shape = MapShape.Rectangle, PathMirrors = 1, Seed = 11 }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("기본(비사각형 8x8x1, 거울 3, 경로 벽 1)",
                new PuzzleSpec { Floors = 1, SizeX = 8, SizeY = 8, Shape = MapShape.NonRectangle, PathMirrors = 3, PathWalls = 1, DecoyWalls = 3, Seed = 12 }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("2층 사각형 6x6x2, 거울 3",
                new PuzzleSpec { Floors = 2, SizeX = 6, SizeY = 6, Shape = MapShape.Rectangle, PathMirrors = 3, Seed = 13 }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("최소 쿠션(비사각형 8x8x2, 거울 4)",
                new PuzzleSpec
                {
                    Floors = 2, SizeX = 8, SizeY = 8, Shape = MapShape.NonRectangle, PathMirrors = 4,
                    Mission = new Mission { Flags = MissionFlags.MinBounce }, Seed = 14
                }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("최대 쿠션(사각형 7x7x1, 거울 3)",
                new PuzzleSpec
                {
                    Floors = 1, SizeX = 7, SizeY = 7, Shape = MapShape.Rectangle, PathMirrors = 3,
                    Mission = new Mission { Flags = MissionFlags.MaxBounce }, Seed = 15
                }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("경유(사각형 7x7x1, 거울 3, 경유 1)",
                new PuzzleSpec
                {
                    Floors = 1, SizeX = 7, SizeY = 7, Shape = MapShape.Rectangle, PathMirrors = 3, WaypointMirrors = 1,
                    Mission = new Mission { Flags = MissionFlags.Waypoint }, DecoyMirrors = 2, Seed = 16
                }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("거울 제한(비사각형 8x8x1, 거울 3)",
                new PuzzleSpec
                {
                    Floors = 1, SizeX = 8, SizeY = 8, Shape = MapShape.NonRectangle, PathMirrors = 3,
                    Mission = new Mission { Flags = MissionFlags.MirrorLimit }, Seed = 17
                }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("다중 목표(사각형 8x8x1, 목표 2)",
                new PuzzleSpec
                {
                    Floors = 1, SizeX = 8, SizeY = 8, Shape = MapShape.Rectangle, PathMirrors = 2, TargetCount = 2,
                    BranchMirrors = 1, Mission = new Mission { Flags = MissionFlags.MultiTarget }, Seed = 18
                }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("파괴 불가 벽(사각형 8x8x1, 거울 3)",
                new PuzzleSpec
                {
                    Floors = 1, SizeX = 8, SizeY = 8, Shape = MapShape.Rectangle, PathMirrors = 3, PathWalls = 1,
                    UnbreakableWalls = 4, DecoyWalls = 3, Mission = new Mission { Flags = MissionFlags.Unbreakable }, Seed = 19
                }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("겹침 맵(8x8x3, 거울 4)",
                new PuzzleSpec { Floors = 3, SizeX = 8, SizeY = 8, Shape = MapShape.PartialOverlap, PathMirrors = 4, Seed = 20 }));

            specs.Add(new KeyValuePair<string, PuzzleSpec>("보스형(겹침 9x9x4, 쿠션 범위+경유+다중 목표)",
                new PuzzleSpec
                {
                    Floors = 4, SizeX = 9, SizeY = 9, Shape = MapShape.PartialOverlap, PathMirrors = 5, WaypointMirrors = 1,
                    TargetCount = 2, BranchMirrors = 1, PathWalls = 1, DecoyWalls = 4, UnbreakableWalls = 3, DecoyMirrors = 2,
                    Mission = new Mission { Flags = MissionFlags.MinBounce | MissionFlags.MaxBounce | MissionFlags.Waypoint | MissionFlags.MultiTarget },
                    Seed = 21
                }));

            Puzzle overlapSample = null;
            foreach (KeyValuePair<string, PuzzleSpec> kv in specs)
            {
                sw.Restart();
                Puzzle p = PuzzleGenerator.Generate(kv.Value);
                sw.Stop();

                if (p == null)
                {
                    check("생성: " + kv.Key + " (" + sw.ElapsedMilliseconds + "ms)", false);
                    continue;
                }

                Grid chk = p.Grid.Clone();
                PuzzleGenerator.ApplyActions(chk, p.Solution);
                bool solved = MissionRules.IsSolved(chk, p.Mission);
                bool simAgree = LaserSimulator.Trace(chk).AllTargetsHit(chk);
                bool turnsOk = p.Solution.Count <= p.TurnLimit && p.MinTurns <= p.TurnLimit && p.MinTurns >= 1;

                check("생성: " + kv.Key + " | 최소턴 " + p.MinTurns + (p.MinTurnsProven ? "(증명)" : "(미증명)")
                      + " 제한 " + p.TurnLimit + " | " + sw.ElapsedMilliseconds + "ms",
                      solved && simAgree && turnsOk);

                if (kv.Key.StartsWith("겹침 맵")) overlapSample = p;
            }

            if (overlapSample != null)
            {
                Grid chk = overlapSample.Grid.Clone();
                PuzzleGenerator.ApplyActions(chk, overlapSample.Solution);
                sb.AppendLine();
                sb.AppendLine("[겹침 맵 풀이 결과 미리보기]");
                sb.AppendLine(GridDebug.Dump(chk, LaserSimulator.Trace(chk)));
            }

            sb.AppendLine();
            sb.AppendLine("결과: " + pass + " 통과, " + fail + " 실패");
            return sb.ToString();
        }
    }
}
