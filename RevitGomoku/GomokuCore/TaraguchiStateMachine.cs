using System;
using System.Collections.Generic;

namespace GomokuCore
{
    /// <summary>타라구치-10 오프닝 진행 단계.</summary>
    public enum OpeningPhase
    {
        PlaceStone1,        // 흑: 중앙(7,7)
        SwapOffer1,         // 백 보유자: 교환 여부
        PlaceStone2,        // 백: 중앙 3x3 안
        SwapOffer2,         // 흑 보유자: 교환 여부
        PlaceStone3,        // 흑: 중앙 5x5 안
        SwapOffer3,         // 백 보유자: 교환 여부
        PlaceStone4,        // 백: 중앙 7x7 안
        SwapOffer4,         // 흑 보유자: 교환 여부
        ChooseFifthMethod,  // 흑: 5수 직접 착수(9x9) 또는 후보 N개 제시
        PlaceFifth,         // 흑: 중앙 9x9 안 (선택 1)
        SwapOfferFifth,     // 백 보유자: 교환 여부 (선택 1)
        OfferCandidates,    // 흑: 5수 후보 N개 제시, 판 전체, 대칭 불가 (선택 2)
        ChooseCandidate,    // 백: 후보 중 하나 선택 (선택 2)
        PlaceSixth,         // 백: 6수, 판 전체
        Finished            // 오프닝 종료, 이후 일반 렌주 룰 (다음 차례 흑)
    }

    /// <summary>
    /// 타라구치-N 오프닝 상태머신 (기본 N=10). Revit/UI 의존성 없음.
    /// 플레이어는 0/1 인덱스로 구분하고, 교환(Swap) 시 흑/백 보유자가 서로 바뀐다.
    /// 교환해도 착수 순서(흑, 백, 흑, ...)는 변하지 않는다.
    /// </summary>
    public sealed class TaraguchiStateMachine
    {
        public const int DefaultCandidateCount = 10;
        private const int Center = BoardState.Size / 2; // 7

        private readonly BoardState _board = new BoardState();
        private readonly List<GridPoint> _candidates = new List<GridPoint>();
        private int _blackPlayer;

        public TaraguchiStateMachine(int firstBlackPlayer = 0, int candidateCount = DefaultCandidateCount)
        {
            if (firstBlackPlayer != 0 && firstBlackPlayer != 1)
                throw new ArgumentOutOfRangeException("firstBlackPlayer");
            if (candidateCount < 1)
                throw new ArgumentOutOfRangeException("candidateCount");

            _blackPlayer = firstBlackPlayer;
            CandidateCount = candidateCount;
            Phase = OpeningPhase.PlaceStone1;
        }

        public BoardState Board { get { return _board; } }
        public OpeningPhase Phase { get; private set; }
        public int CandidateCount { get; private set; }
        public int SwapCount { get; private set; }
        public int BlackPlayer { get { return _blackPlayer; } }
        public int WhitePlayer { get { return 1 - _blackPlayer; } }
        public bool IsFinished { get { return Phase == OpeningPhase.Finished; } }
        public IList<GridPoint> Candidates { get { return _candidates.AsReadOnly(); } }

        /// <summary>현재 단계에서 행동해야 하는 색 (교환 단계는 교환 여부를 정하는 쪽).</summary>
        public int ActingColor
        {
            get
            {
                switch (Phase)
                {
                    case OpeningPhase.PlaceStone2:
                    case OpeningPhase.SwapOffer1:
                    case OpeningPhase.SwapOffer3:
                    case OpeningPhase.PlaceStone4:
                    case OpeningPhase.SwapOfferFifth:
                    case OpeningPhase.ChooseCandidate:
                    case OpeningPhase.PlaceSixth:
                        return Stone.White;
                    default:
                        return Stone.Black;
                }
            }
        }

        /// <summary>현재 단계에서 행동해야 하는 플레이어 인덱스 (0/1).</summary>
        public int ActingPlayer
        {
            get { return ActingColor == Stone.Black ? _blackPlayer : 1 - _blackPlayer; }
        }

        public bool IsSwapPhase
        {
            get
            {
                switch (Phase)
                {
                    case OpeningPhase.SwapOffer1:
                    case OpeningPhase.SwapOffer2:
                    case OpeningPhase.SwapOffer3:
                    case OpeningPhase.SwapOffer4:
                    case OpeningPhase.SwapOfferFifth:
                        return true;
                    default:
                        return false;
                }
            }
        }

        // ---------------- 착수 ----------------

        /// <summary>착수 단계별 허용 반경(중앙 기준). -1=판 전체, -2=착수 단계 아님.</summary>
        private int PlacementRadius()
        {
            switch (Phase)
            {
                case OpeningPhase.PlaceStone1: return 0;
                case OpeningPhase.PlaceStone2: return 1;
                case OpeningPhase.PlaceStone3: return 2;
                case OpeningPhase.PlaceStone4: return 3;
                case OpeningPhase.PlaceFifth: return 4;
                case OpeningPhase.PlaceSixth: return -1;
                default: return -2;
            }
        }

        /// <summary>현재 단계에서 (x,y) 착수가 가능한지 (호버 미리보기용).</summary>
        public bool IsValidPlacement(int x, int y)
        {
            int r = PlacementRadius();
            if (r == -2) return false;
            if (!_board.IsEmpty(x, y)) return false;
            if (r == -1) return true;
            return Math.Abs(x - Center) <= r && Math.Abs(y - Center) <= r;
        }

        public bool TryPlace(int x, int y, out string error)
        {
            if (PlacementRadius() == -2)
                return Fail(out error, "착수 단계가 아닙니다: " + Phase);
            if (!IsValidPlacement(x, y))
                return Fail(out error, "착수할 수 없는 위치입니다: (" + x + "," + y + ")");

            _board.Set(x, y, ActingColor);
            switch (Phase)
            {
                case OpeningPhase.PlaceStone1: Phase = OpeningPhase.SwapOffer1; break;
                case OpeningPhase.PlaceStone2: Phase = OpeningPhase.SwapOffer2; break;
                case OpeningPhase.PlaceStone3: Phase = OpeningPhase.SwapOffer3; break;
                case OpeningPhase.PlaceStone4: Phase = OpeningPhase.SwapOffer4; break;
                case OpeningPhase.PlaceFifth: Phase = OpeningPhase.SwapOfferFifth; break;
                case OpeningPhase.PlaceSixth: Phase = OpeningPhase.Finished; break;
            }
            error = null;
            return true;
        }

        // ---------------- 교환 ----------------

        /// <summary>교환 수락: 흑/백 보유자가 서로 바뀐다.</summary>
        public bool TrySwap(out string error)
        {
            if (!IsSwapPhase) return Fail(out error, "교환 단계가 아닙니다: " + Phase);
            _blackPlayer = 1 - _blackPlayer;
            SwapCount++;
            AdvanceFromSwap();
            error = null;
            return true;
        }

        /// <summary>교환 거절: 그대로 진행.</summary>
        public bool TryDeclineSwap(out string error)
        {
            if (!IsSwapPhase) return Fail(out error, "교환 단계가 아닙니다: " + Phase);
            AdvanceFromSwap();
            error = null;
            return true;
        }

        private void AdvanceFromSwap()
        {
            switch (Phase)
            {
                case OpeningPhase.SwapOffer1: Phase = OpeningPhase.PlaceStone2; break;
                case OpeningPhase.SwapOffer2: Phase = OpeningPhase.PlaceStone3; break;
                case OpeningPhase.SwapOffer3: Phase = OpeningPhase.PlaceStone4; break;
                case OpeningPhase.SwapOffer4: Phase = OpeningPhase.ChooseFifthMethod; break;
                case OpeningPhase.SwapOfferFifth: Phase = OpeningPhase.PlaceSixth; break;
            }
        }

        // ---------------- 5수 선택 ----------------

        /// <summary>offerCandidates=false: 5수 직접 착수(9x9), true: 후보 N개 제시.</summary>
        public bool TryChooseFifthMethod(bool offerCandidates, out string error)
        {
            if (Phase != OpeningPhase.ChooseFifthMethod)
                return Fail(out error, "5수 방식 선택 단계가 아닙니다: " + Phase);
            Phase = offerCandidates ? OpeningPhase.OfferCandidates : OpeningPhase.PlaceFifth;
            error = null;
            return true;
        }

        /// <summary>흑이 5수 후보를 정확히 CandidateCount개 제시. 빈칸이어야 하고 서로 대칭이면 안 된다.</summary>
        public bool TrySubmitCandidates(IList<GridPoint> points, out string error)
        {
            if (Phase != OpeningPhase.OfferCandidates)
                return Fail(out error, "후보 제시 단계가 아닙니다: " + Phase);
            if (points == null || points.Count != CandidateCount)
                return Fail(out error, "후보는 정확히 " + CandidateCount + "개여야 합니다.");

            for (int i = 0; i < points.Count; i++)
            {
                if (!_board.IsEmpty(points[i].X, points[i].Y))
                    return Fail(out error, "빈칸이 아닌 후보가 있습니다: " + points[i]);
                for (int j = 0; j < i; j++)
                {
                    if (AreSymmetric(points[i], points[j]))
                        return Fail(out error, "중복 또는 대칭인 후보가 있습니다: " + points[j] + ", " + points[i]);
                }
            }

            _candidates.Clear();
            _candidates.AddRange(points);
            Phase = OpeningPhase.ChooseCandidate;
            error = null;
            return true;
        }

        /// <summary>백이 후보 중 하나를 선택. 해당 위치에 흑돌이 놓이고 6수 단계로 넘어간다.</summary>
        public bool TrySelectCandidate(int index, out string error)
        {
            if (Phase != OpeningPhase.ChooseCandidate)
                return Fail(out error, "후보 선택 단계가 아닙니다: " + Phase);
            if (index < 0 || index >= _candidates.Count)
                return Fail(out error, "후보 번호가 범위를 벗어났습니다: " + index);

            GridPoint p = _candidates[index];
            _board.Set(p.X, p.Y, Stone.Black);
            _candidates.Clear();
            Phase = OpeningPhase.PlaceSixth;
            error = null;
            return true;
        }

        // ---------------- 대칭 ----------------

        /// <summary>현재 배치를 그대로 두는 대칭 변환으로 a가 b로 옮겨지는지 (a==b 포함).</summary>
        public bool AreSymmetric(GridPoint a, GridPoint b)
        {
            for (int t = 0; t < 8; t++)
            {
                if (!IsPositionInvariant(t)) continue;
                GridPoint m = Transform(t, a.X, a.Y);
                if (m.X == b.X && m.Y == b.Y) return true;
            }
            return false;
        }

        private bool IsPositionInvariant(int t)
        {
            for (int x = 0; x < BoardState.Size; x++)
            {
                for (int y = 0; y < BoardState.Size; y++)
                {
                    int v = _board.Get(x, y);
                    if (v == Stone.Empty) continue;
                    GridPoint m = Transform(t, x, y);
                    if (_board.Get(m.X, m.Y) != v) return false;
                }
            }
            return true;
        }

        /// <summary>중앙 기준 8가지 대칭 변환 (회전 4 + 반사 4).</summary>
        private static GridPoint Transform(int t, int x, int y)
        {
            int dx = x - Center;
            int dy = y - Center;
            int nx;
            int ny;
            switch (t)
            {
                case 0: nx = dx; ny = dy; break;
                case 1: nx = -dx; ny = dy; break;
                case 2: nx = dx; ny = -dy; break;
                case 3: nx = -dx; ny = -dy; break;
                case 4: nx = dy; ny = dx; break;
                case 5: nx = -dy; ny = dx; break;
                case 6: nx = dy; ny = -dx; break;
                default: nx = -dy; ny = -dx; break;
            }
            return new GridPoint(Center + nx, Center + ny);
        }

        private static bool Fail(out string error, string message)
        {
            error = message;
            return false;
        }
    }
}
