// LaserStageProgress.cs
// 위치: RevitLaserPuzzle(클래스 라이브러리)/LaserStageProgress.cs
// 의존: LaserCore.cs, LaserSolverGenerator.cs (같은 프로젝트, 수정 없음)
// 대상: .NET Framework 4.8 클래스 라이브러리 (C# 7.3 호환, Revit 의존 없음)
// 포함: Stage(100스테이지 정의/명세/생성) + Progress(세션: 턴·기회·되돌리기) + 등급 + 기록/설정 저장 + SelfTest

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace LaserCore
{
    // =====================================================================
    // Stage
    // =====================================================================

    public enum StageKind
    {
        Tutorial,
        Basic,
        MinBounce,
        MaxBounce,
        BossMid1,
        Waypoint,
        MirrorLimit,
        BossMid2,
        MultiTarget,
        Unbreakable,
        BossFinal
    }

    public sealed class StageInfo
    {
        public int Id;            // 1..100
        public int FloorLevel;    // 1..4 (층 단계)
        public int No;            // 1..25 (단계 내 번호)
        public StageKind Kind;
        public MapShape Shape;
        public int Floors;        // 맵 층 수 (100번만 5)
        public bool IsBoss;
        public bool IsFinal100;
        public string Title;
    }

    public static class StageCatalog
    {
        public const int TotalStages = 100;
        public const int StagesPerLevel = 25;

        private static readonly List<StageInfo> all = Build();

        public static IList<StageInfo> All { get { return all; } }

        public static StageInfo Get(int id)
        {
            if (id < 1 || id > TotalStages) throw new ArgumentOutOfRangeException("id");
            return all[id - 1];
        }

        public static StageInfo Get(int floorLevel, int no)
        {
            return Get((floorLevel - 1) * StagesPerLevel + no);
        }

        public static StageKind KindOf(int no)
        {
            if (no == 1) return StageKind.Tutorial;
            if (no <= 4) return StageKind.Basic;
            if (no <= 7) return StageKind.MinBounce;
            if (no <= 10) return StageKind.MaxBounce;
            if (no == 11) return StageKind.BossMid1;
            if (no <= 14) return StageKind.Waypoint;
            if (no <= 17) return StageKind.MirrorLimit;
            if (no == 18) return StageKind.BossMid2;
            if (no <= 21) return StageKind.MultiTarget;
            if (no <= 24) return StageKind.Unbreakable;
            return StageKind.BossFinal;
        }

        public static string KindName(StageKind k)
        {
            switch (k)
            {
                case StageKind.Tutorial: return "튜토리얼";
                case StageKind.Basic: return "기본";
                case StageKind.MinBounce: return "최소 쿠션";
                case StageKind.MaxBounce: return "최대 쿠션";
                case StageKind.BossMid1: return "중간 보스 1";
                case StageKind.Waypoint: return "경유";
                case StageKind.MirrorLimit: return "거울 제한";
                case StageKind.BossMid2: return "중간 보스 2";
                case StageKind.MultiTarget: return "다중 목표";
                case StageKind.Unbreakable: return "파괴 불가 벽";
                default: return "최종 보스";
            }
        }

        private static MapShape ShapeOf(int no, int level)
        {
            StageKind k = KindOf(no);
            if (k == StageKind.Tutorial) return MapShape.Rectangle;

            MapShape shape;
            if (k == StageKind.BossMid1 || k == StageKind.BossMid2 || k == StageKind.BossFinal)
            {
                shape = MapShape.PartialOverlap;
            }
            else
            {
                int[] starts = { 2, 5, 8, 12, 15, 19, 22 };
                int start = 2;
                for (int i = 0; i < starts.Length; i++)
                    if (starts[i] <= no) start = starts[i];
                int idx = no - start;
                shape = idx == 0 ? MapShape.Rectangle : (idx == 1 ? MapShape.NonRectangle : MapShape.PartialOverlap);
            }

            // 1층 단계는 둘째·셋째 규칙이 같음 (비사각형)
            if (level == 1 && shape == MapShape.PartialOverlap) shape = MapShape.NonRectangle;
            return shape;
        }

        private static List<StageInfo> Build()
        {
            List<StageInfo> list = new List<StageInfo>();
            for (int level = 1; level <= 4; level++)
            {
                for (int no = 1; no <= StagesPerLevel; no++)
                {
                    StageInfo s = new StageInfo();
                    s.FloorLevel = level;
                    s.No = no;
                    s.Id = (level - 1) * StagesPerLevel + no;
                    s.Kind = KindOf(no);
                    s.Shape = ShapeOf(no, level);
                    s.Floors = level;
                    s.IsBoss = s.Kind == StageKind.BossMid1 || s.Kind == StageKind.BossMid2 || s.Kind == StageKind.BossFinal;
                    s.IsFinal100 = s.Id == TotalStages;
                    if (s.IsFinal100) s.Floors = 5;
                    s.Title = level + "층 단계 " + no + "번 - " + KindName(s.Kind) + (s.IsFinal100 ? " (최종)" : "");
                    list.Add(s);
                }
            }
            return list;
        }
    }

    public static class MissionText
    {
        public static List<string> Describe(Mission m, int targetCount)
        {
            List<string> l = new List<string>();
            bool mn = m.Has(MissionFlags.MinBounce);
            bool mx = m.Has(MissionFlags.MaxBounce);
            if (mn && mx) l.Add("반사 " + m.MinBounce + "~" + m.MaxBounce + "회");
            else if (mn) l.Add("반사 " + m.MinBounce + "회 이상");
            else if (mx) l.Add("반사 " + m.MaxBounce + "회 이하");
            if (m.Has(MissionFlags.Waypoint)) l.Add("지정 거울 경유");
            if (m.MirrorLimit >= 0) l.Add("배치 가능 거울 " + m.MirrorLimit + "개");
            if (m.Has(MissionFlags.MultiTarget)) l.Add("목표 " + targetCount + "개 동시 타격");
            if (m.Has(MissionFlags.Unbreakable)) l.Add("파괴 불가 벽 주의");
            if (l.Count == 0) l.Add("목표물을 레이저로 타격");
            return l;
        }
    }

    // 스테이지 정의 -> 퍼즐 생성 명세 (수치는 추천값, 추후 조정 대상)
    public static class StageSpecBuilder
    {
        public static PuzzleSpec Build(StageInfo st, Random rng, int seed)
        {
            int lv = st.FloorLevel;
            int no = st.No;
            PuzzleSpec sp = new PuzzleSpec();
            sp.Seed = seed;
            sp.Floors = st.Floors;
            sp.Shape = st.Shape;

            // 격자 크기
            int size = 6 + lv + (no >= 12 ? 1 : 0) + (no >= 19 ? 1 : 0);
            if (st.Kind == StageKind.Tutorial) size = 6;
            if (size > 11) size = 11;
            if (st.IsFinal100) size = 12;
            sp.SizeX = size;
            sp.SizeY = size;

            // 미션 플래그
            MissionFlags flags = MissionFlags.None;
            MissionFlags[] pool4 = { MissionFlags.MinBounce, MissionFlags.MaxBounce, MissionFlags.Waypoint, MissionFlags.MirrorLimit };
            MissionFlags[] pool6 = { MissionFlags.MinBounce, MissionFlags.MaxBounce, MissionFlags.Waypoint,
                                     MissionFlags.MirrorLimit, MissionFlags.MultiTarget, MissionFlags.Unbreakable };
            switch (st.Kind)
            {
                case StageKind.MinBounce: flags = MissionFlags.MinBounce; break;
                case StageKind.MaxBounce: flags = MissionFlags.MaxBounce; break;
                case StageKind.BossMid1: flags = MissionFlags.MinBounce | MissionFlags.MaxBounce; break;
                case StageKind.Waypoint: flags = MissionFlags.Waypoint; break;
                case StageKind.MirrorLimit: flags = MissionFlags.MirrorLimit; break;
                case StageKind.BossMid2: flags = PickFlags(rng, pool4, 3); break;
                case StageKind.MultiTarget: flags = MissionFlags.MultiTarget; break;
                case StageKind.Unbreakable: flags = MissionFlags.Unbreakable; break;
                case StageKind.BossFinal: flags = PickFlags(rng, pool6, 4); break;
            }
            if (st.IsFinal100)
            {
                flags = MissionFlags.MinBounce | MissionFlags.MaxBounce | MissionFlags.Waypoint
                        | MissionFlags.MirrorLimit | MissionFlags.MultiTarget | MissionFlags.Unbreakable;
            }

            // 경로 위 거울 수
            int pm = 1 + (lv - 1) + (no - 1) / 5;
            if (st.Kind == StageKind.Tutorial) pm = 1;
            if (st.Kind == StageKind.MinBounce) pm += 1;
            if (st.Kind == StageKind.BossMid1 || st.Kind == StageKind.BossMid2) pm += 2;
            if (st.Kind == StageKind.BossFinal) pm += 3;
            if (st.IsFinal100) pm = 10;

            if ((flags & MissionFlags.Waypoint) != 0)
            {
                sp.WaypointMirrors = 1 + (lv >= 3 ? 1 : 0);
                if (pm < sp.WaypointMirrors + 1) pm = sp.WaypointMirrors + 1;
            }
            if (pm > 10) pm = 10;
            sp.PathMirrors = pm;
            sp.MaxSegmentLength = 4 + lv;

            // 다중 목표
            if ((flags & MissionFlags.MultiTarget) != 0)
            {
                sp.TargetCount = ((lv >= 3 && no >= 20) || st.IsFinal100) ? 3 : 2;
                sp.BranchMirrors = lv >= 3 ? 2 : 1;
            }

            // 장애물
            if (st.Kind == StageKind.Tutorial)
            {
                sp.PathWalls = 0;
                sp.DecoyWalls = 0;
                sp.DecoyMirrors = 0;
            }
            else
            {
                sp.PathWalls = Math.Min(3, (no >= 6 ? 1 : 0) + (no >= 14 ? 1 : 0) + (no >= 20 ? 1 : 0));
                sp.DecoyWalls = 1 + lv + no / 6;
                if ((flags & MissionFlags.Waypoint) != 0) sp.DecoyMirrors = 2 + lv;
                else sp.DecoyMirrors = no >= 10 ? 1 + (lv >= 3 ? 1 : 0) : 0;
            }
            if ((flags & MissionFlags.Unbreakable) != 0)
                sp.UnbreakableWalls = 3 + lv + Math.Max(0, no - 22);

            // 턴 여유 (어려운 단계는 여유 없음)
            int baseSlack = st.Kind == StageKind.Tutorial ? 4 : (no <= 4 ? 3 : (no <= 10 ? 2 : 1));
            int slack = Math.Max(0, baseSlack - (lv - 1));
            if (lv >= 3 || no >= 18) slack = 0;
            sp.TurnSlack = slack;

            sp.MirrorLimitSlack = lv == 1 ? 1 : 0;
            sp.MaxShortcut = st.Kind == StageKind.Tutorial ? 0 : 1;
            sp.SolverNodeLimit = lv >= 3 ? 60000 : 40000;
            sp.Mission = new Mission { Flags = flags };
            return sp;
        }

        private static MissionFlags PickFlags(Random rng, MissionFlags[] pool, int count)
        {
            List<MissionFlags> l = new List<MissionFlags>(pool);
            for (int i = l.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                MissionFlags t = l[i];
                l[i] = l[j];
                l[j] = t;
            }
            MissionFlags r = MissionFlags.None;
            for (int i = 0; i < count && i < l.Count; i++) r |= l[i];
            return r;
        }
    }

    public static class StageGenerator
    {
        // 조건(미션 플래그)을 유지한 채 수치만 완화하며 재시도. 취소되거나 모두 실패하면 null
        public static Puzzle Generate(StageInfo st, int seed)
        {
            return Generate(st, seed, CancellationToken.None);
        }

        public static Puzzle Generate(StageInfo st, int seed, CancellationToken ct)
        {
            Random rng = new Random(seed);
            PuzzleSpec spec = StageSpecBuilder.Build(st, rng, seed);

            for (int relax = 0; relax <= 6; relax++)
            {
                for (int k = 0; k < 3; k++)
                {
                    if (ct.IsCancellationRequested) return null;
                    spec.Seed = unchecked(seed + relax * 101 + k * 13);
                    Puzzle p = PuzzleGenerator.Generate(spec, 30);
                    if (p != null) return p;
                }
                Relax(spec, relax);
            }
            return null;
        }

        public static GameSession NewSession(StageInfo st, int seed, CancellationToken ct)
        {
            Puzzle p = Generate(st, seed, ct);
            if (p == null) return null;
            return new GameSession(p, st);
        }

        private static void Relax(PuzzleSpec sp, int level)
        {
            if (sp.PathMirrors > 2) sp.PathMirrors--;
            if (sp.DecoyMirrors > 0) sp.DecoyMirrors--;
            if (sp.DecoyWalls > 1) sp.DecoyWalls--;
            if (level >= 2 && sp.PathWalls > 0) sp.PathWalls--;
            if (level >= 3 && sp.UnbreakableWalls > 2) sp.UnbreakableWalls--;
            if (level >= 3 && sp.TargetCount > 2) sp.TargetCount--;
            if (sp.SizeX < 12)
            {
                sp.SizeX++;
                sp.SizeY++;
            }
        }
    }

    // =====================================================================
    // Grade
    // =====================================================================

    public enum Grade { SS = 0, SPlus, S, APlus, A, BPlus, B, CPlus, C, D }

    public sealed class StageResult
    {
        public Grade Grade;
        public double Score;
        public int TurnsUsed;
        public int MinTurns;
        public double ElapsedSeconds;
        public int ChancesLost;
        public bool BeatAi;   // 솔버(AI) 최소 턴보다 적은 턴으로 클리어
    }

    public static class GradeCalculator
    {
        public static string ToText(Grade g)
        {
            switch (g)
            {
                case Grade.SS: return "SS";
                case Grade.SPlus: return "S+";
                case Grade.S: return "S";
                case Grade.APlus: return "A+";
                case Grade.A: return "A";
                case Grade.BPlus: return "B+";
                case Grade.B: return "B";
                case Grade.CPlus: return "C+";
                case Grade.C: return "C";
                default: return "D";
            }
        }

        // 기준 시간(초): 최소 턴이 많고 층이 많을수록 길어짐
        public static double ParSeconds(int minTurns, int floors)
        {
            return 20.0 + 15.0 * minTurns + 5.0 * (floors - 1);
        }

        public static Grade Evaluate(int minTurns, int turnsUsed, double elapsedSeconds, double parSeconds,
                                     int chancesLost, out double score)
        {
            // AI(솔버)보다 적은 턴으로 풀면 시간과 무관하게 SS
            if (turnsUsed < minTurns)
            {
                score = 100.0 + (minTurns - turnsUsed);
                return Grade.SS;
            }

            double turnScore = Math.Min(1.0, (double)minTurns / Math.Max(1, turnsUsed));
            double turnPoints = 70.0 * turnScore * turnScore;

            double ratio = parSeconds > 0 ? elapsedSeconds / parSeconds : 1.0;
            double timeFactor = ratio <= 1.0 ? 1.0 : (ratio >= 4.0 ? 0.0 : (4.0 - ratio) / 3.0);
            double timePoints = 30.0 * timeFactor;

            double penalty = 5.0 * Math.Max(0, chancesLost);
            score = turnPoints + timePoints - penalty;

            if (score >= 97) return Grade.SPlus;
            if (score >= 92) return Grade.S;
            if (score >= 85) return Grade.APlus;
            if (score >= 78) return Grade.A;
            if (score >= 70) return Grade.BPlus;
            if (score >= 62) return Grade.B;
            if (score >= 52) return Grade.CPlus;
            if (score >= 40) return Grade.C;
            return Grade.D;
        }
    }

    // =====================================================================
    // Session (턴 / 기회 / 되돌리기 / 발사)
    // =====================================================================

    public enum SessionState { Playing, Won, Failed }

    public enum ActionResult { Ok, GameOver, NoTurns, InvalidCell, MirrorLimitReached, NotRemovable }

    public enum FireOutcome
    {
        Won,                 // 클리어
        Miss,                // 실패했지만 턴이 남아 계속 진행
        RuleViolation,       // 목표는 맞췄으나 미션 규칙 위반 (기회 1번 소진)
        TurnsExhausted       // 턴 소진 (기회 1번 소진)
    }

    public sealed class FireReport
    {
        public FireOutcome Outcome;
        public bool ChanceLost;
        public int ChancesLeft;
        public SessionState State;
        public LaserResult Beam;      // 렌더링용 선분 정보
        public RuleResult Rule;
        public StageResult Result;    // Won일 때만
    }

    public sealed class GameSession
    {
        public const int MaxChances = 3;
        public const int MaxUndo = 3;

        private sealed class ActionRecord
        {
            public Int3 Pos;
            public Cell Prev;
        }

        public readonly Puzzle Puzzle;
        public readonly StageInfo Stage;   // 직접 만든 퍼즐이면 null

        public Grid Board { get; private set; }
        public int TurnsUsed { get; private set; }
        public int ChancesLeft { get; private set; }
        public int UndoLeft { get; private set; }
        public SessionState State { get; private set; }
        public StageResult Result { get; private set; }

        private readonly List<ActionRecord> history = new List<ActionRecord>();
        private readonly Stopwatch clock = new Stopwatch();

        public GameSession(Puzzle puzzle, StageInfo stage)
        {
            Puzzle = puzzle;
            Stage = stage;
            Board = puzzle.Grid.Clone();
            TurnsUsed = 0;
            ChancesLeft = MaxChances;
            UndoLeft = MaxUndo;
            State = SessionState.Playing;
        }

        public int TurnLimit { get { return Puzzle.TurnLimit; } }
        public int TurnsLeft { get { return Puzzle.TurnLimit - TurnsUsed; } }
        public int PlacedMirrors { get { return Board.CountPlacedMirrors(); } }

        // 남은 배치 가능 거울 수 (제한 없으면 -1)
        public int MirrorsLeft
        {
            get
            {
                if (Puzzle.Mission.MirrorLimit < 0) return -1;
                return Math.Max(0, Puzzle.Mission.MirrorLimit - PlacedMirrors);
            }
        }

        public double ElapsedSeconds { get { return clock.Elapsed.TotalSeconds; } }
        public void StartClock() { if (State == SessionState.Playing) clock.Start(); }
        public void PauseClock() { clock.Stop(); }

        private ActionResult Precheck()
        {
            if (State != SessionState.Playing) return ActionResult.GameOver;
            if (TurnsUsed >= Puzzle.TurnLimit) return ActionResult.NoTurns;
            return ActionResult.Ok;
        }

        public ActionResult TryPlaceMirror(Int3 pos, int orientation)
        {
            ActionResult pre = Precheck();
            if (pre != ActionResult.Ok) return pre;
            if (!Board.CanPlace(pos)) return ActionResult.InvalidCell;
            if (Puzzle.Mission.MirrorLimit >= 0 && PlacedMirrors >= Puzzle.Mission.MirrorLimit)
                return ActionResult.MirrorLimitReached;

            Board.TryPlaceMirror(pos, orientation);
            history.Add(new ActionRecord { Pos = pos, Prev = Cell.Empty });
            TurnsUsed++;
            return ActionResult.Ok;
        }

        public ActionResult TryPlaceWall(Int3 pos)
        {
            ActionResult pre = Precheck();
            if (pre != ActionResult.Ok) return pre;
            if (!Board.CanPlace(pos)) return ActionResult.InvalidCell;

            Board.TryPlaceWall(pos);
            history.Add(new ActionRecord { Pos = pos, Prev = Cell.Empty });
            TurnsUsed++;
            return ActionResult.Ok;
        }

        public ActionResult TryRemoveWall(Int3 pos)
        {
            ActionResult pre = Precheck();
            if (pre != ActionResult.Ok) return pre;
            Cell c = Board.Get(pos);
            if (c.Type != CellType.Wall) return ActionResult.NotRemovable;

            Board.TryRemoveWall(pos);
            history.Add(new ActionRecord { Pos = pos, Prev = c });
            TurnsUsed++;
            return ActionResult.Ok;
        }

        // 되돌리기: 최대 3회, 턴 반환
        public bool TryUndo()
        {
            if (State != SessionState.Playing) return false;
            if (UndoLeft <= 0 || history.Count == 0) return false;
            ActionRecord rec = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);
            Board.Set(rec.Pos, rec.Prev);
            TurnsUsed--;
            UndoLeft--;
            return true;
        }

        private void ResetBoard()
        {
            Board = Puzzle.Grid.Clone();
            TurnsUsed = 0;
            UndoLeft = MaxUndo;
            history.Clear();
        }

        private void LoseChance()
        {
            ChancesLeft--;
            if (ChancesLeft <= 0)
            {
                ChancesLeft = 0;
                State = SessionState.Failed;
                clock.Stop();
            }
            else
            {
                ResetBoard();
            }
        }

        // 발사 버튼: 판정 후 결과 보고 (게임이 끝난 상태면 null)
        public FireReport Fire()
        {
            if (State != SessionState.Playing) return null;

            FireReport rep = new FireReport();
            rep.Beam = LaserSimulator.Trace(Board);
            rep.Rule = RuleTracer.Trace(Board);

            bool win = MissionRules.Check(Board, Puzzle.Mission, rep.Rule);
            if (win)
            {
                clock.Stop();
                State = SessionState.Won;

                StageResult r = new StageResult();
                r.TurnsUsed = TurnsUsed;
                r.MinTurns = Puzzle.MinTurns;
                r.ElapsedSeconds = clock.Elapsed.TotalSeconds;
                r.ChancesLost = MaxChances - ChancesLeft;
                r.BeatAi = TurnsUsed < Puzzle.MinTurns;
                double score;
                r.Grade = GradeCalculator.Evaluate(Puzzle.MinTurns, TurnsUsed, r.ElapsedSeconds,
                    GradeCalculator.ParSeconds(Puzzle.MinTurns, Puzzle.Floors), r.ChancesLost, out score);
                r.Score = score;
                Result = r;

                rep.Outcome = FireOutcome.Won;
                rep.Result = r;
            }
            else
            {
                bool allHit = true;
                foreach (Int3 t in Board.Find(CellType.Target))
                {
                    if (!rep.Rule.TargetCounts.ContainsKey(t)) { allHit = false; break; }
                }

                if (allHit)
                {
                    rep.Outcome = FireOutcome.RuleViolation;
                    rep.ChanceLost = true;
                    LoseChance();
                }
                else if (TurnsUsed >= Puzzle.TurnLimit)
                {
                    rep.Outcome = FireOutcome.TurnsExhausted;
                    rep.ChanceLost = true;
                    LoseChance();
                }
                else
                {
                    rep.Outcome = FireOutcome.Miss;
                }
            }

            rep.ChancesLeft = ChancesLeft;
            rep.State = State;
            return rep;
        }
    }

    // =====================================================================
    // Record / Settings (파일 저장)
    // =====================================================================

    public sealed class StageRecord
    {
        public int StageId;
        public bool Cleared;
        public Grade BestGrade = Grade.D;
        public int BestTurns;
        public double BestSeconds;
        public int Plays;
        public int Clears;
        public int BeatAiCount;
    }

    public sealed class GameSettings
    {
        public double SfxVolume = 0.8;
        public double BgmVolume = 0.6;
        public double MotionSpeed = 1.0;      // 0.5 ~ 2.0
        public double ParticleAmount = 1.0;   // 0.2 ~ 2.0
        public double GlowIntensity = 1.0;    // 0.2 ~ 2.0

        public void Clamp()
        {
            SfxVolume = Math.Max(0.0, Math.Min(1.0, SfxVolume));
            BgmVolume = Math.Max(0.0, Math.Min(1.0, BgmVolume));
            MotionSpeed = Math.Max(0.5, Math.Min(2.0, MotionSpeed));
            ParticleAmount = Math.Max(0.2, Math.Min(2.0, ParticleAmount));
            GlowIntensity = Math.Max(0.2, Math.Min(2.0, GlowIntensity));
        }
    }

    public sealed class RecordStore
    {
        public readonly string FilePath;
        public readonly GameSettings Settings = new GameSettings();
        public int LastStageId = 1;

        private readonly Dictionary<int, StageRecord> records = new Dictionary<int, StageRecord>();

        public RecordStore(string path)
        {
            FilePath = path;
        }

        public static string DefaultPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitLaserPuzzle");
            return Path.Combine(dir, "progress.txt");
        }

        public StageRecord GetRecord(int stageId)
        {
            StageRecord r;
            if (records.TryGetValue(stageId, out r)) return r;
            r = new StageRecord();
            r.StageId = stageId;
            return r;
        }

        private StageRecord GetOrCreate(int stageId)
        {
            StageRecord r;
            if (!records.TryGetValue(stageId, out r))
            {
                r = new StageRecord();
                r.StageId = stageId;
                records[stageId] = r;
            }
            return r;
        }

        public bool IsCleared(int stageId) { return GetRecord(stageId).Cleared; }

        // 순차 해금: 1번은 항상, 그 외는 바로 앞 스테이지를 클리어해야 해금
        public bool IsUnlocked(int stageId)
        {
            if (stageId < 1 || stageId > StageCatalog.TotalStages) return false;
            return stageId == 1 || IsCleared(stageId - 1);
        }

        public int HighestUnlocked()
        {
            int h = 1;
            for (int id = 1; id <= StageCatalog.TotalStages; id++)
                if (IsUnlocked(id)) h = id;
            return h;
        }

        public void SubmitPlay(int stageId)
        {
            GetOrCreate(stageId).Plays++;
            LastStageId = stageId;
        }

        public void SubmitWin(int stageId, StageResult r)
        {
            StageRecord rec = GetOrCreate(stageId);
            bool first = !rec.Cleared;
            rec.Cleared = true;
            rec.Clears++;
            if (r.BeatAi) rec.BeatAiCount++;
            if (first || r.Grade < rec.BestGrade) rec.BestGrade = r.Grade;
            if (first || r.TurnsUsed < rec.BestTurns) rec.BestTurns = r.TurnsUsed;
            if (first || r.ElapsedSeconds < rec.BestSeconds) rec.BestSeconds = r.ElapsedSeconds;
            LastStageId = stageId;
        }

        private static string F(double d) { return d.ToString("R", CultureInfo.InvariantCulture); }

        public void Save()
        {
            string dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("V|1");
            sb.AppendLine("L|" + LastStageId);
            Settings.Clamp();
            sb.AppendLine("SET|SfxVolume|" + F(Settings.SfxVolume));
            sb.AppendLine("SET|BgmVolume|" + F(Settings.BgmVolume));
            sb.AppendLine("SET|MotionSpeed|" + F(Settings.MotionSpeed));
            sb.AppendLine("SET|ParticleAmount|" + F(Settings.ParticleAmount));
            sb.AppendLine("SET|GlowIntensity|" + F(Settings.GlowIntensity));
            foreach (StageRecord r in records.Values)
            {
                sb.AppendLine("R|" + r.StageId + "|" + (r.Cleared ? 1 : 0) + "|" + (int)r.BestGrade + "|" + r.BestTurns
                              + "|" + F(r.BestSeconds) + "|" + r.Plays + "|" + r.Clears + "|" + r.BeatAiCount);
            }

            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }

        public static RecordStore Load(string path)
        {
            RecordStore st = new RecordStore(path);
            if (!File.Exists(path)) return st;
            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                foreach (string line in lines) st.ParseLine(line);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            st.Settings.Clamp();
            return st;
        }

        private void ParseLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            string[] p = line.Split('|');
            try
            {
                if (p[0] == "L" && p.Length >= 2)
                {
                    LastStageId = int.Parse(p[1], CultureInfo.InvariantCulture);
                }
                else if (p[0] == "SET" && p.Length >= 3)
                {
                    double v = double.Parse(p[2], CultureInfo.InvariantCulture);
                    switch (p[1])
                    {
                        case "SfxVolume": Settings.SfxVolume = v; break;
                        case "BgmVolume": Settings.BgmVolume = v; break;
                        case "MotionSpeed": Settings.MotionSpeed = v; break;
                        case "ParticleAmount": Settings.ParticleAmount = v; break;
                        case "GlowIntensity": Settings.GlowIntensity = v; break;
                    }
                }
                else if (p[0] == "R" && p.Length >= 9)
                {
                    StageRecord r = new StageRecord();
                    r.StageId = int.Parse(p[1], CultureInfo.InvariantCulture);
                    r.Cleared = p[2] == "1";
                    r.BestGrade = (Grade)int.Parse(p[3], CultureInfo.InvariantCulture);
                    r.BestTurns = int.Parse(p[4], CultureInfo.InvariantCulture);
                    r.BestSeconds = double.Parse(p[5], CultureInfo.InvariantCulture);
                    r.Plays = int.Parse(p[6], CultureInfo.InvariantCulture);
                    r.Clears = int.Parse(p[7], CultureInfo.InvariantCulture);
                    r.BeatAiCount = int.Parse(p[8], CultureInfo.InvariantCulture);
                    records[r.StageId] = r;
                }
            }
            catch (FormatException) { }
            catch (OverflowException) { }
        }
    }

    // =====================================================================
    // SelfTest (콘솔 또는 애드인에서 LaserStageSelfTest.Run() 호출)
    // =====================================================================

    public static class LaserStageSelfTest
    {
        private static Puzzle MakeSimplePuzzle(Mission mission, int turnLimit, int minTurns)
        {
            Grid g = new Grid(5, 5, 1);
            g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
            g.Set(new Int3(3, 3, 0), Cell.Make(CellType.Target));
            Puzzle p = new Puzzle();
            p.Grid = g;
            p.Mission = mission;
            p.Shape = MapShape.Rectangle;
            p.Floors = 1;
            p.TurnLimit = turnLimit;
            p.MinTurns = minTurns;
            p.MinTurnsProven = true;
            p.Seed = 0;
            p.Emitters = g.Find(CellType.Emitter);
            p.Targets = g.Find(CellType.Target);
            p.Solution = new List<SolverAction>();
            return p;
        }

        public static string Run()
        {
            StringBuilder sb = new StringBuilder();
            int pass = 0, fail = 0;
            Action<string, bool> check = (name, ok) =>
            {
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + name);
                if (ok) pass++; else fail++;
            };

            // ----- 카탈로그 -----
            check("카탈로그: 스테이지 100개", StageCatalog.All.Count == 100);
            check("카탈로그: 1번 튜토리얼 사각형", StageCatalog.Get(1).Kind == StageKind.Tutorial
                  && StageCatalog.Get(1).Shape == MapShape.Rectangle);
            check("카탈로그: 4층 단계 2/3/4번 = 사각/비사각/겹침",
                  StageCatalog.Get(4, 2).Shape == MapShape.Rectangle
                  && StageCatalog.Get(4, 3).Shape == MapShape.NonRectangle
                  && StageCatalog.Get(4, 4).Shape == MapShape.PartialOverlap);
            check("카탈로그: 1층 단계 4번은 비사각형 (둘째·셋째 동일)", StageCatalog.Get(1, 4).Shape == MapShape.NonRectangle);
            check("카탈로그: 보스 11/18/25는 겹침(2층 이상)", StageCatalog.Get(2, 11).IsBoss
                  && StageCatalog.Get(2, 11).Shape == MapShape.PartialOverlap
                  && StageCatalog.Get(2, 18).Kind == StageKind.BossMid2
                  && StageCatalog.Get(2, 25).Kind == StageKind.BossFinal);
            check("카탈로그: 100번 최종 5층", StageCatalog.Get(100).IsFinal100 && StageCatalog.Get(100).Floors == 5);
            check("카탈로그: 특수 라운드 번호 배치", StageCatalog.Get(3, 5).Kind == StageKind.MinBounce
                  && StageCatalog.Get(3, 9).Kind == StageKind.MaxBounce
                  && StageCatalog.Get(3, 13).Kind == StageKind.Waypoint
                  && StageCatalog.Get(3, 16).Kind == StageKind.MirrorLimit
                  && StageCatalog.Get(3, 20).Kind == StageKind.MultiTarget
                  && StageCatalog.Get(3, 23).Kind == StageKind.Unbreakable);

            // ----- 등급 -----
            double sc;
            check("등급: AI보다 적은 턴 = SS", GradeCalculator.Evaluate(5, 4, 999, 50, 0, out sc) == Grade.SS);
            check("등급: 최소 턴 + 빠른 시간 = S+", GradeCalculator.Evaluate(5, 5, 10, 100, 0, out sc) == Grade.SPlus);
            check("등급: 턴 1 초과 + 빠른 시간 = A", GradeCalculator.Evaluate(5, 6, 10, 100, 0, out sc) == Grade.A);
            check("등급: 기회 2번 소진 감점 (S+ -> A+)", GradeCalculator.Evaluate(5, 5, 10, 100, 2, out sc) == Grade.APlus);
            check("등급: 느려도 최소 턴이면 B+ 이상", GradeCalculator.Evaluate(5, 5, 9999, 100, 0, out sc) <= Grade.BPlus);

            // ----- 세션 -----
            {
                GameSession s = new GameSession(MakeSimplePuzzle(Mission.Basic(), 3, 1), null);
                check("세션: 초기 상태 (턴 0, 기회 3, 되돌리기 3)", s.TurnsUsed == 0 && s.ChancesLeft == 3 && s.UndoLeft == 3);
                check("세션: 아무것도 안 하고 발사 = Miss", s.Fire().Outcome == FireOutcome.Miss);
                check("세션: 거울 배치 Ok", s.TryPlaceMirror(new Int3(3, 0, 0), 1) == ActionResult.Ok && s.TurnsUsed == 1);
                check("세션: 같은 칸 재배치 불가", s.TryPlaceMirror(new Int3(3, 0, 0), 1) == ActionResult.InvalidCell);
                check("세션: 되돌리기 (턴 반환)", s.TryUndo() && s.TurnsUsed == 0 && s.UndoLeft == 2
                      && s.Board.Get(new Int3(3, 0, 0)).Type == CellType.Empty);
                s.TryPlaceMirror(new Int3(3, 0, 0), 1);
                s.StartClock();
                FireReport rep = s.Fire();
                check("세션: 올바른 배치 후 발사 = 클리어", rep.Outcome == FireOutcome.Won && s.State == SessionState.Won
                      && rep.Result != null && rep.Result.Grade == Grade.SPlus);
                check("세션: 클리어 후 행동 불가", s.TryPlaceMirror(new Int3(1, 0, 0), 1) == ActionResult.GameOver && s.Fire() == null);
            }
            {
                GameSession s = new GameSession(MakeSimplePuzzle(Mission.Basic(), 1, 1), null);
                s.TryPlaceMirror(new Int3(3, 0, 0), 0);
                check("세션: 턴 한도 초과 행동 불가", s.TryPlaceMirror(new Int3(1, 0, 0), 1) == ActionResult.NoTurns);
                FireReport r1 = s.Fire();
                check("세션: 턴 소진 발사 = 기회 소진 후 판 초기화",
                      r1.Outcome == FireOutcome.TurnsExhausted && r1.ChanceLost && s.ChancesLeft == 2 && s.TurnsUsed == 0
                      && s.Board.Get(new Int3(3, 0, 0)).Type == CellType.Empty);
                s.TryPlaceMirror(new Int3(3, 0, 0), 0);
                s.Fire();
                s.TryPlaceMirror(new Int3(3, 0, 0), 0);
                FireReport r3 = s.Fire();
                check("세션: 기회 3번 모두 소진 = 실패", r3.State == SessionState.Failed && s.ChancesLeft == 0);
            }
            {
                Grid g = new Grid(5, 1, 1);
                g.Set(new Int3(0, 0, 0), Cell.Make(CellType.Emitter, 0));
                g.Set(new Int3(4, 0, 0), Cell.Make(CellType.Target));
                Puzzle p = new Puzzle();
                p.Grid = g;
                p.Mission = new Mission { Flags = MissionFlags.MinBounce, MinBounce = 2 };
                p.Shape = MapShape.Rectangle;
                p.Floors = 1;
                p.TurnLimit = 3;
                p.MinTurns = 2;
                p.Emitters = g.Find(CellType.Emitter);
                p.Targets = g.Find(CellType.Target);
                p.Solution = new List<SolverAction>();
                GameSession s = new GameSession(p, null);
                FireReport rep = s.Fire();
                check("세션: 목표 명중이나 쿠션 규칙 위반 = 기회 소진", rep.Outcome == FireOutcome.RuleViolation && s.ChancesLeft == 2);
            }
            {
                Mission m = new Mission { Flags = MissionFlags.MirrorLimit, MirrorLimit = 1 };
                GameSession s = new GameSession(MakeSimplePuzzle(m, 5, 1), null);
                s.TryPlaceMirror(new Int3(1, 0, 0), 1);
                check("세션: 거울 제한 초과 배치 불가", s.TryPlaceMirror(new Int3(2, 0, 0), 1) == ActionResult.MirrorLimitReached
                      && s.MirrorsLeft == 0);
            }

            // ----- 기록 저장 -----
            {
                string path = Path.Combine(Path.GetTempPath(), "laser_test_" + Guid.NewGuid().ToString("N") + ".txt");
                try
                {
                    RecordStore st = new RecordStore(path);
                    check("기록: 1번만 해금", st.IsUnlocked(1) && !st.IsUnlocked(2));
                    StageResult r = new StageResult();
                    r.Grade = Grade.A;
                    r.TurnsUsed = 5;
                    r.MinTurns = 4;
                    r.ElapsedSeconds = 41.5;
                    r.BeatAi = false;
                    st.SubmitPlay(1);
                    st.SubmitWin(1, r);
                    st.Settings.BgmVolume = 0.35;
                    st.Settings.MotionSpeed = 5.0;
                    st.Save();

                    RecordStore ld = RecordStore.Load(path);
                    StageRecord rec = ld.GetRecord(1);
                    check("기록: 저장 후 불러오기", rec.Cleared && rec.BestGrade == Grade.A && rec.BestTurns == 5
                          && Math.Abs(rec.BestSeconds - 41.5) < 1e-9 && rec.Plays == 1);
                    check("기록: 클리어 후 2번 해금", ld.IsUnlocked(2) && !ld.IsUnlocked(3) && ld.HighestUnlocked() == 2);
                    check("기록: 설정 저장 및 범위 보정", Math.Abs(ld.Settings.BgmVolume - 0.35) < 1e-9
                          && Math.Abs(ld.Settings.MotionSpeed - 2.0) < 1e-9);

                    StageResult better = new StageResult();
                    better.Grade = Grade.SPlus;
                    better.TurnsUsed = 4;
                    better.MinTurns = 4;
                    better.ElapsedSeconds = 30.0;
                    ld.SubmitWin(1, better);
                    StageRecord rec2 = ld.GetRecord(1);
                    check("기록: 최고 기록 갱신", rec2.BestGrade == Grade.SPlus && rec2.BestTurns == 4 && rec2.Clears == 2);
                }
                finally
                {
                    if (File.Exists(path)) File.Delete(path);
                }
            }

            // ----- 스테이지 생성 -----
            int[] ids = { 1, 8, 36, 68, 100 };
            foreach (int id in ids)
            {
                StageInfo st = StageCatalog.Get(id);
                Stopwatch sw = Stopwatch.StartNew();
                CancellationTokenSource cts = new CancellationTokenSource(60000);
                Puzzle p = StageGenerator.Generate(st, 1000 + id, cts.Token);
                sw.Stop();
                cts.Dispose();

                if (p == null)
                {
                    check("생성: " + st.Title + " (" + sw.ElapsedMilliseconds + "ms)", false);
                    continue;
                }

                Grid chk = p.Grid.Clone();
                PuzzleGenerator.ApplyActions(chk, p.Solution);
                bool solved = MissionRules.IsSolved(chk, p.Mission);
                check("생성: " + st.Title + " | 최소턴 " + p.MinTurns + (p.MinTurnsProven ? "(증명)" : "(미증명)")
                      + " 제한 " + p.TurnLimit + " 층 " + p.Floors + " 격자 " + p.Grid.SizeX + "x" + p.Grid.SizeY
                      + " | " + sw.ElapsedMilliseconds + "ms", solved);
            }

            sb.AppendLine();
            sb.AppendLine("결과: " + pass + " 통과, " + fail + " 실패");
            return sb.ToString();
        }
    }
}
