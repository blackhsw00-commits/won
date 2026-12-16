// LaserCore.cs
// 위치: RevitLaserPuzzle/LaserCore/LaserCore.cs
// 대상: .NET Framework 4.8 클래스 라이브러리 (C# 7.3 호환, Revit 의존 없음)
// 포함: Model(Int3, Cell, Orient, Grid) + Simulation(LaserSimulator) + Debug(GridDebug) + SelfTest

using System;
using System.Collections.Generic;
using System.Text;

namespace LaserCore
{
    // =====================================================================
    // Model
    // =====================================================================

    public struct Int3 : IEquatable<Int3>
    {
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public Int3(int x, int y, int z) { X = x; Y = y; Z = z; }

        public static Int3 operator +(Int3 a, Int3 b) { return new Int3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Int3 operator -(Int3 a, Int3 b) { return new Int3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Int3 operator *(Int3 a, int k) { return new Int3(a.X * k, a.Y * k, a.Z * k); }
        public static bool operator ==(Int3 a, Int3 b) { return a.X == b.X && a.Y == b.Y && a.Z == b.Z; }
        public static bool operator !=(Int3 a, Int3 b) { return !(a == b); }

        public int Dot(Int3 o) { return X * o.X + Y * o.Y + Z * o.Z; }

        public bool Equals(Int3 o) { return this == o; }
        public override bool Equals(object obj) { return obj is Int3 && Equals((Int3)obj); }
        public override int GetHashCode()
        {
            unchecked
            {
                int h = X;
                h = h * 397 ^ Y;
                h = h * 397 ^ Z;
                return h;
            }
        }
        public override string ToString() { return "(" + X + "," + Y + "," + Z + ")"; }
    }

    public enum CellType
    {
        Empty = 0,
        Void,             // 윤곽 밖 사용 불가 칸
        Wall,             // 배치/제거 가능한 벽
        UnbreakableWall,  // 제거 불가 벽
        Mirror,
        Splitter,         // 분광기 (맵 고정 요소)
        Target,
        Emitter           // 레이저 발사점
    }

    public struct Cell
    {
        public CellType Type;
        public int Orientation;   // Mirror/Splitter: 0~11 (Orient.MirrorNormals), Emitter: 0~3 (Orient.HorizontalDirs)
        public bool IsFixed;      // 맵이 제공한 고정 거울 (플레이어가 제거/회전 불가)
        public bool IsWaypoint;   // 경유 미션 지정 거울 (반드시 반사되어야 함)

        public static Cell Make(CellType type, int orientation = 0, bool isFixed = false, bool isWaypoint = false)
        {
            Cell c = new Cell();
            c.Type = type;
            c.Orientation = orientation;
            c.IsFixed = isFixed;
            c.IsWaypoint = isWaypoint;
            return c;
        }

        public static Cell Empty { get { return Make(CellType.Empty); } }
    }

    public static class Orient
    {
        // 수평 방향 (발사 방향): 0=동(+X) 1=북(+Y) 2=서(-X) 3=남(-Y)
        public static readonly Int3[] HorizontalDirs =
        {
            new Int3(1, 0, 0), new Int3(0, 1, 0), new Int3(-1, 0, 0), new Int3(0, -1, 0)
        };

        // 거울 반사면의 법선 (열린 쪽을 향함). 0~3: 수평 거울(층 유지), 4~11: 위/아래로 꺾는 거울
        public static readonly Int3[] MirrorNormals =
        {
            new Int3( 1,  1,  0), new Int3(-1,  1,  0), new Int3(-1, -1,  0), new Int3( 1, -1,  0),
            new Int3( 1,  0,  1), new Int3( 0,  1,  1), new Int3(-1,  0,  1), new Int3( 0, -1,  1),
            new Int3( 1,  0, -1), new Int3( 0,  1, -1), new Int3(-1,  0, -1), new Int3( 0, -1, -1)
        };

        public const int MirrorOrientationCount = 12;
        public const int HorizontalMirrorCount = 4;

        // 법선 n (n·n = 2)에 대한 반사: d' = d - n * (d·n)
        public static Int3 Reflect(Int3 d, Int3 n)
        {
            return d - n * d.Dot(n);
        }

        public static int NextMirrorOrientation(int current, int step)
        {
            int v = (current + step) % MirrorOrientationCount;
            if (v < 0) v += MirrorOrientationCount;
            return v;
        }
    }

    public sealed class Grid
    {
        public readonly int SizeX;
        public readonly int SizeY;
        public readonly int SizeZ;
        private readonly Cell[,,] cells;

        public Grid(int sizeX, int sizeY, int sizeZ)
        {
            SizeX = sizeX;
            SizeY = sizeY;
            SizeZ = sizeZ;
            cells = new Cell[sizeX, sizeY, sizeZ];
        }

        private Grid(int sizeX, int sizeY, int sizeZ, Cell[,,] arr)
        {
            SizeX = sizeX;
            SizeY = sizeY;
            SizeZ = sizeZ;
            cells = arr;
        }

        public Grid Clone()
        {
            return new Grid(SizeX, SizeY, SizeZ, (Cell[,,])cells.Clone());
        }

        public bool InBounds(Int3 p)
        {
            return p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < SizeX && p.Y < SizeY && p.Z < SizeZ;
        }

        // 범위 밖은 Void 칸으로 취급
        public Cell Get(Int3 p)
        {
            if (!InBounds(p)) return Cell.Make(CellType.Void);
            return cells[p.X, p.Y, p.Z];
        }

        public void Set(Int3 p, Cell c)
        {
            if (!InBounds(p)) throw new ArgumentOutOfRangeException("p");
            cells[p.X, p.Y, p.Z] = c;
        }

        public bool IsUsable(Int3 p)
        {
            return InBounds(p) && cells[p.X, p.Y, p.Z].Type != CellType.Void;
        }

        // 층 z의 평면 윤곽 적용: usable[x, y] == false 인 칸은 Void 처리
        public void ApplyOutline(int z, bool[,] usable)
        {
            for (int x = 0; x < SizeX; x++)
                for (int y = 0; y < SizeY; y++)
                    if (!usable[x, y])
                        cells[x, y, z] = Cell.Make(CellType.Void);
        }

        public IEnumerable<Int3> AllPositions()
        {
            for (int z = 0; z < SizeZ; z++)
                for (int y = 0; y < SizeY; y++)
                    for (int x = 0; x < SizeX; x++)
                        yield return new Int3(x, y, z);
        }

        public List<Int3> Find(CellType type)
        {
            List<Int3> list = new List<Int3>();
            foreach (Int3 p in AllPositions())
                if (cells[p.X, p.Y, p.Z].Type == type)
                    list.Add(p);
            return list;
        }

        public int CountPlacedMirrors()
        {
            int n = 0;
            foreach (Int3 p in AllPositions())
            {
                Cell c = cells[p.X, p.Y, p.Z];
                if (c.Type == CellType.Mirror && !c.IsFixed) n++;
            }
            return n;
        }

        // ---------- 플레이어 행동 (규칙 검사만 수행, 턴 소모는 Progress에서 처리) ----------

        public bool CanPlace(Int3 p)
        {
            return InBounds(p) && cells[p.X, p.Y, p.Z].Type == CellType.Empty;
        }

        public bool TryPlaceMirror(Int3 p, int orientation)
        {
            if (!CanPlace(p)) return false;
            cells[p.X, p.Y, p.Z] = Cell.Make(CellType.Mirror, orientation, false, false);
            return true;
        }

        public bool TryPlaceWall(Int3 p)
        {
            if (!CanPlace(p)) return false;
            cells[p.X, p.Y, p.Z] = Cell.Make(CellType.Wall);
            return true;
        }

        public bool TryRemoveWall(Int3 p)
        {
            if (!InBounds(p)) return false;
            if (cells[p.X, p.Y, p.Z].Type != CellType.Wall) return false;
            cells[p.X, p.Y, p.Z] = Cell.Empty;
            return true;
        }

        public bool TryRemovePlacedMirror(Int3 p)
        {
            if (!InBounds(p)) return false;
            Cell c = cells[p.X, p.Y, p.Z];
            if (c.Type != CellType.Mirror || c.IsFixed) return false;
            cells[p.X, p.Y, p.Z] = Cell.Empty;
            return true;
        }
    }

    // =====================================================================
    // Simulation
    // =====================================================================

    public enum EndKind
    {
        Mirror,      // 거울에서 반사됨 (선분 종료, 새 선분 시작)
        Splitter,    // 분광기에서 분기
        Wall,        // 벽/발사점에 막힘 (To = 막은 칸)
        Target,      // 목표물 명중 (To = 목표 칸)
        MirrorBack,  // 거울 뒷면에 막힘 (To = 거울 칸)
        OutOfMap,    // 맵 밖 또는 사용 불가 칸으로 나감 (To = 마지막 칸)
        Cycle        // 이미 지난 상태로 되돌아옴 (순환 종료)
    }

    public sealed class BeamSegment
    {
        public Int3 From;
        public Int3 To;
        public Int3 Dir;
        public int Branch;             // 분기 번호 (분광기마다 증가)
        public int ReflectionsBefore;  // 이 선분 시작 시점까지의 반사 횟수
        public EndKind End;
    }

    public sealed class LaserResult
    {
        public readonly List<BeamSegment> Segments = new List<BeamSegment>();
        public readonly HashSet<Int3> TargetsHit = new HashSet<Int3>();
        public readonly Dictionary<Int3, int> TargetMinReflections = new Dictionary<Int3, int>();
        public readonly Dictionary<Int3, int> TargetMaxReflections = new Dictionary<Int3, int>();
        public readonly HashSet<Int3> WaypointsHit = new HashSet<Int3>();
        public int MaxReflections;        // 어떤 빔이든 도달한 최대 반사 횟수
        public int TotalReflectionEvents; // 반사 이벤트 총합
        public int BranchCount;

        public bool AllTargetsHit(Grid grid)
        {
            foreach (Int3 t in grid.Find(CellType.Target))
                if (!TargetsHit.Contains(t)) return false;
            return true;
        }

        public bool AllWaypointsHit(Grid grid)
        {
            foreach (Int3 p in grid.AllPositions())
            {
                Cell c = grid.Get(p);
                if (c.Type == CellType.Mirror && c.IsWaypoint && !WaypointsHit.Contains(p))
                    return false;
            }
            return true;
        }
    }

    public static class LaserSimulator
    {
        // 분광기에서 반사로 갈라진 빔도 반사 1회로 계산할지 여부
        public static bool CountSplitterBounce = true;

        private const int MaxBeamSteps = 100000;

        private sealed class Beam
        {
            public Int3 Pos;
            public Int3 Dir;
            public int Reflections;
            public int Branch;
        }

        public static LaserResult Trace(Grid grid)
        {
            LaserResult res = new LaserResult();
            HashSet<long> visited = new HashSet<long>();
            Queue<Beam> queue = new Queue<Beam>();

            foreach (Int3 e in grid.Find(CellType.Emitter))
            {
                Cell ec = grid.Get(e);
                Int3 dir = Orient.HorizontalDirs[((ec.Orientation % 4) + 4) % 4];
                queue.Enqueue(new Beam { Pos = e, Dir = dir, Reflections = 0, Branch = res.BranchCount++ });
            }

            while (queue.Count > 0)
            {
                Beam b = queue.Dequeue();
                TraceBeam(grid, b, res, queue, visited);
            }
            return res;
        }

        private static long StateKey(Int3 p, Int3 d)
        {
            int di = (d.X + 1) + (d.Y + 1) * 3 + (d.Z + 1) * 9;
            return (((long)p.X * 1024 + p.Y) * 1024 + p.Z) * 27 + di;
        }

        private static void AddSeg(LaserResult r, Int3 from, Int3 to, Int3 dir, int branch, int refl, EndKind kind)
        {
            if (from == to) return;
            r.Segments.Add(new BeamSegment
            {
                From = from,
                To = to,
                Dir = dir,
                Branch = branch,
                ReflectionsBefore = refl,
                End = kind
            });
        }

        private static void TraceBeam(Grid grid, Beam b, LaserResult res, Queue<Beam> queue, HashSet<long> visited)
        {
            Int3 pos = b.Pos;
            Int3 segStart = b.Pos;
            Int3 dir = b.Dir;
            int refl = b.Reflections;

            for (int guard = 0; guard < MaxBeamSteps; guard++)
            {
                Int3 next = pos + dir;
                Cell c = grid.Get(next);

                if (c.Type == CellType.Void)
                {
                    AddSeg(res, segStart, pos, dir, b.Branch, refl, EndKind.OutOfMap);
                    return;
                }

                if (c.Type == CellType.Wall || c.Type == CellType.UnbreakableWall || c.Type == CellType.Emitter)
                {
                    AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.Wall);
                    return;
                }

                if (c.Type == CellType.Target)
                {
                    res.TargetsHit.Add(next);
                    int mn;
                    if (!res.TargetMinReflections.TryGetValue(next, out mn) || refl < mn)
                        res.TargetMinReflections[next] = refl;
                    int mx;
                    if (!res.TargetMaxReflections.TryGetValue(next, out mx) || refl > mx)
                        res.TargetMaxReflections[next] = refl;
                    AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.Target);
                    return;
                }

                if (!visited.Add(StateKey(next, dir)))
                {
                    AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.Cycle);
                    return;
                }

                switch (c.Type)
                {
                    case CellType.Empty:
                        {
                            pos = next;
                            break;
                        }

                    case CellType.Mirror:
                        {
                            Int3 n = Orient.MirrorNormals[c.Orientation];
                            int dot = dir.Dot(n);
                            if (dot > 0)
                            {
                                AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.MirrorBack);
                                return;
                            }
                            if (dot == 0)
                            {
                                pos = next; // 반사면과 평행하게 지나감
                                break;
                            }
                            AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.Mirror);
                            refl++;
                            res.TotalReflectionEvents++;
                            if (refl > res.MaxReflections) res.MaxReflections = refl;
                            if (c.IsWaypoint) res.WaypointsHit.Add(next);
                            dir = Orient.Reflect(dir, n);
                            pos = next;
                            segStart = next;
                            break;
                        }

                    case CellType.Splitter:
                        {
                            Int3 n = Orient.MirrorNormals[c.Orientation];
                            int dot = dir.Dot(n);
                            AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.Splitter);
                            queue.Enqueue(new Beam { Pos = next, Dir = dir, Reflections = refl, Branch = res.BranchCount++ });
                            if (dot != 0)
                            {
                                int r2 = refl + (CountSplitterBounce ? 1 : 0);
                                if (CountSplitterBounce)
                                {
                                    res.TotalReflectionEvents++;
                                    if (r2 > res.MaxReflections) res.MaxReflections = r2;
                                }
                                queue.Enqueue(new Beam
                                {
                                    Pos = next,
                                    Dir = Orient.Reflect(dir, n),
                                    Reflections = r2,
                                    Branch = res.BranchCount++
                                });
                            }
                            return;
                        }

                    default:
                        {
                            AddSeg(res, segStart, next, dir, b.Branch, refl, EndKind.Wall);
                            return;
                        }
                }
            }

            AddSeg(res, segStart, pos, dir, b.Branch, refl, EndKind.Cycle);
        }
    }

    // =====================================================================
    // Debug
    // =====================================================================

    public static class GridDebug
    {
        public static string Dump(Grid g, LaserResult r)
        {
            HashSet<Int3> path = new HashSet<Int3>();
            if (r != null)
            {
                foreach (BeamSegment s in r.Segments)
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
            for (int z = 0; z < g.SizeZ; z++)
            {
                sb.AppendLine("Floor " + (z + 1));
                for (int y = g.SizeY - 1; y >= 0; y--)
                {
                    for (int x = 0; x < g.SizeX; x++)
                    {
                        Int3 p = new Int3(x, y, z);
                        sb.Append(CellChar(g.Get(p), path.Contains(p)));
                    }
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        private static char CellChar(Cell c, bool onPath)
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
                        Int3 n = Orient.MirrorNormals[c.Orientation];
                        if (n.Z == 0) return (n.X * n.Y) > 0 ? '\\' : '/';
                        return n.Z > 0 ? 'u' : 'd';
                    }
            }
            return '?';
        }
    }

    // =====================================================================
    // SelfTest (콘솔 또는 애드인에서 LaserCoreSelfTest.Run() 호출)
    // =====================================================================

    public static class LaserCoreSelfTest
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

            // 1. 직진 명중
            {
                Grid g = new Grid(5, 3, 1);
                g.Set(new Int3(0, 1, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(4, 1, 0), Cell.Make(CellType.Target));
                LaserResult r = LaserSimulator.Trace(g);
                check("직진 명중", r.AllTargetsHit(g) && r.TargetMinReflections[new Int3(4, 1, 0)] == 0);
            }

            // 2. 거울 반사 1회 + 경유 표시
            {
                Grid g = new Grid(5, 5, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(3, 0, 0), Cell.Make(CellType.Mirror, 1, true, true));
                g.Set(new Int3(3, 3, 0), Cell.Make(CellType.Target));
                LaserResult r = LaserSimulator.Trace(g);
                check("거울 반사 후 명중", r.AllTargetsHit(g));
                check("반사 횟수 1", r.TargetMinReflections[new Int3(3, 3, 0)] == 1);
                check("경유 거울 통과 기록", r.AllWaypointsHit(g));
            }

            // 3. 거울 뒷면 차단
            {
                Grid g = new Grid(5, 5, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(3, 0, 0), Cell.Make(CellType.Mirror, 0, true));
                g.Set(new Int3(3, 3, 0), Cell.Make(CellType.Target));
                LaserResult r = LaserSimulator.Trace(g);
                check("거울 뒷면 차단", !r.AllTargetsHit(g));
            }

            // 4. 위로 꺾기 (층 이동)
            {
                Grid g = new Grid(4, 2, 3);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(2, 0, 0), Cell.Make(CellType.Mirror, 6, true));
                g.Set(new Int3(2, 0, 2), Cell.Make(CellType.Target));
                LaserResult r = LaserSimulator.Trace(g);
                check("위로 꺾어 3층 목표 명중", r.AllTargetsHit(g));
            }

            // 5. 분광기 두 갈래
            {
                Grid g = new Grid(6, 4, 1);
                g.Set(new Int3(0, 2, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(2, 2, 0), Cell.Make(CellType.Splitter, 0, true));
                g.Set(new Int3(5, 2, 0), Cell.Make(CellType.Target));
                g.Set(new Int3(2, 0, 0), Cell.Make(CellType.Target));
                LaserResult r = LaserSimulator.Trace(g);
                check("분광기 두 목표 동시 명중", r.AllTargetsHit(g) && r.TargetsHit.Count == 2);
            }

            // 6. 순환 종료
            {
                Grid g = new Grid(4, 5, 1);
                g.Set(new Int3(1, 0, 0), Cell.Make(CellType.Emitter, 1));
                g.Set(new Int3(1, 1, 0), Cell.Make(CellType.Splitter, 0, true));
                g.Set(new Int3(0, 1, 0), Cell.Make(CellType.Mirror, 0, true));
                g.Set(new Int3(0, 3, 0), Cell.Make(CellType.Mirror, 3, true));
                g.Set(new Int3(2, 3, 0), Cell.Make(CellType.Mirror, 2, true));
                g.Set(new Int3(2, 1, 0), Cell.Make(CellType.Mirror, 1, true));
                LaserResult r = LaserSimulator.Trace(g);
                check("순환 경로에서 종료", r.Segments.Count > 4 && r.Segments.Count < 200);
            }

            // 7. 플레이어 행동 규칙
            {
                Grid g = new Grid(3, 3, 1);
                g.Set(new Int3(1, 1, 0), Cell.Make(CellType.UnbreakableWall));
                g.Set(new Int3(2, 2, 0), Cell.Make(CellType.Wall));
                check("빈 칸에 거울 배치", g.TryPlaceMirror(new Int3(0, 0, 0), 0));
                check("벽 칸에 거울 배치 불가", !g.TryPlaceMirror(new Int3(2, 2, 0), 0));
                check("일반 벽 제거", g.TryRemoveWall(new Int3(2, 2, 0)));
                check("파괴 불가 벽 제거 불가", !g.TryRemoveWall(new Int3(1, 1, 0)));
                check("배치 거울 개수 1", g.CountPlacedMirrors() == 1);
            }

            sb.AppendLine();
            sb.AppendLine("결과: " + pass + " 통과, " + fail + " 실패");
            return sb.ToString();
        }
    }
}
