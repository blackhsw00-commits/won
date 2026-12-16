using System;
using System.Collections.Generic;

namespace GomokuCore
{
    public enum ForbiddenType
    {
        None = 0,
        Overline = 1,     // 장목 (6목 이상)
        DoubleFour = 2,   // 4-4 (쌍사)
        DoubleThree = 3   // 3-3 (쌍삼)
    }

    public struct ForbiddenPoint
    {
        public readonly int X;
        public readonly int Y;
        public readonly ForbiddenType Type;

        public ForbiddenPoint(int x, int y, ForbiddenType type)
        {
            X = x;
            Y = y;
            Type = type;
        }
    }

    /// <summary>
    /// 렌주 룰 금수 판정 (흑에게만 적용). 백은 제한 없음.
    /// 판정 순서: 정확히 5목(승리) → 장목 → 4-4 → 3-3(재귀).
    /// </summary>
    public static class RenjuRuleValidator
    {
        // 4방향: 가로, 세로, 대각(\), 대각(/)
        private static readonly int[] Dx = { 1, 0, 1, 1 };
        private static readonly int[] Dy = { 0, 1, 1, -1 };

        // 3-3 재귀 검사 깊이 제한 (무한 재귀 방지용 안전장치)
        private const int MaxDepth = 12;

        /// <summary>
        /// (x,y)에 흑을 두었을 때의 금수 종류. 빈칸이 아니거나 판 바깥이면 None.
        /// 판은 검사 후 원래 상태로 복원된다.
        /// </summary>
        public static ForbiddenType Check(BoardState board, int x, int y)
        {
            if (board == null) throw new ArgumentNullException("board");
            if (!BoardState.InBounds(x, y) || board.Get(x, y) != Stone.Empty) return ForbiddenType.None;

            board.Set(x, y, Stone.Black);
            try
            {
                return Evaluate(board, x, y, 0);
            }
            finally
            {
                board.Set(x, y, Stone.Empty);
            }
        }

        public static bool IsForbidden(BoardState board, int x, int y)
        {
            return Check(board, x, y) != ForbiddenType.None;
        }

        /// <summary>현재 판에서 흑의 금수 자리를 모두 반환 (금수 X 표시용).</summary>
        public static List<ForbiddenPoint> GetForbiddenPoints(BoardState board)
        {
            var list = new List<ForbiddenPoint>();
            for (int x = 0; x < BoardState.Size; x++)
            {
                for (int y = 0; y < BoardState.Size; y++)
                {
                    if (board.Get(x, y) != Stone.Empty) continue;
                    ForbiddenType t = Check(board, x, y);
                    if (t != ForbiddenType.None) list.Add(new ForbiddenPoint(x, y, t));
                }
            }
            return list;
        }

        /// <summary>
        /// (x,y)의 돌(이미 놓여 있어야 함)로 승리했는지.
        /// 흑: 정확히 5목, 백: 5목 이상.
        /// </summary>
        public static bool IsWin(BoardState board, int x, int y)
        {
            int color = board.Get(x, y);
            if (color != Stone.Black && color != Stone.White) return false;

            for (int i = 0; i < 4; i++)
            {
                int run = RunLength(board, x, y, i);
                if (color == Stone.Black ? run == 5 : run >= 5) return true;
            }
            return false;
        }

        // ------------------------------------------------------------
        // 내부 구현. Evaluate는 (x,y)에 흑돌이 이미 놓여 있다고 가정한다.
        // ------------------------------------------------------------

        private static ForbiddenType Evaluate(BoardState board, int x, int y, int depth)
        {
            // 1) 5목 우선: 정확히 5목이면 금수가 아니라 승리. 6목 이상이면 장목.
            bool five = false;
            bool over = false;
            for (int i = 0; i < 4; i++)
            {
                int run = RunLength(board, x, y, i);
                if (run == 5) five = true;
                else if (run >= 6) over = true;
            }
            if (five) return ForbiddenType.None;
            if (over) return ForbiddenType.Overline;

            // 2) 4-4: 이 수를 포함하는 서로 다른 4가 둘 이상
            int fours = 0;
            bool[] lineHasFour = new bool[4];
            for (int i = 0; i < 4; i++)
            {
                int f = CountFours(board, x, y, i);
                lineHasFour[i] = f > 0;
                fours += f;
            }
            if (fours >= 2) return ForbiddenType.DoubleFour;

            // 3) 3-3: 열린 3이 둘 이상 (4가 있는 줄은 3으로 세지 않는다)
            if (depth >= MaxDepth) return ForbiddenType.None;

            int threes = 0;
            for (int i = 0; i < 4; i++)
            {
                if (lineHasFour[i]) continue;
                if (HasOpenThree(board, x, y, i, depth))
                {
                    threes++;
                    if (threes >= 2) return ForbiddenType.DoubleThree;
                }
            }
            return ForbiddenType.None;
        }

        /// <summary>(x,y)를 지나는 해당 방향의 연속 같은 색 돌 개수 (자기 자신 포함).</summary>
        private static int RunLength(BoardState board, int x, int y, int dir)
        {
            int color = board.Get(x, y);
            return 1
                + CountDir(board, x, y, Dx[dir], Dy[dir], color)
                + CountDir(board, x, y, -Dx[dir], -Dy[dir], color);
        }

        private static int CountDir(BoardState board, int x, int y, int dx, int dy, int color)
        {
            int n = 0;
            int cx = x + dx;
            int cy = y + dy;
            while (board.Get(cx, cy) == color)
            {
                n++;
                cx += dx;
                cy += dy;
            }
            return n;
        }

        /// <summary>
        /// 해당 방향에서 이 수(x,y)를 포함하는 서로 다른 4의 개수.
        /// 연속 5칸 창(window) 중 흑 4개 + 빈칸 1개이고, 빈칸을 채웠을 때
        /// 정확히 5목(장목 아님)이 되는 창을 찾는다.
        /// 열린 4(_XXXX_)는 창이 둘이지만 돌 집합이 같으므로 1개로 센다.
        /// </summary>
        private static int CountFours(BoardState board, int x, int y, int dir)
        {
            int dx = Dx[dir];
            int dy = Dy[dir];
            var masks = new HashSet<int>();

            for (int s = -4; s <= 0; s++)
            {
                int black = 0;
                int empty = 0;
                int mask = 0;
                bool valid = true;

                for (int i = 0; i < 5; i++)
                {
                    int t = s + i;
                    int v = board.Get(x + dx * t, y + dy * t);
                    if (v == Stone.Black)
                    {
                        black++;
                        mask |= 1 << (t + 4);
                    }
                    else if (v == Stone.Empty)
                    {
                        empty++;
                    }
                    else
                    {
                        valid = false; // 백돌 또는 판 바깥
                        break;
                    }
                }

                if (!valid || black != 4 || empty != 1) continue;

                // 창 바로 바깥이 흑이면 완성 시 6목 이상(장목)이므로 4가 아님
                int before = board.Get(x + dx * (s - 1), y + dy * (s - 1));
                int after = board.Get(x + dx * (s + 5), y + dy * (s + 5));
                if (before == Stone.Black || after == Stone.Black) continue;

                masks.Add(mask);
            }

            return masks.Count;
        }

        /// <summary>
        /// 해당 방향에 열린 3이 있는가.
        /// 빈칸 c에 흑을 두었을 때 (x,y)를 포함한 '진짜 열린 4'가 되고,
        /// c가 흑의 금수 자리가 아니면(재귀 검사) 열린 3으로 인정한다.
        /// </summary>
        private static bool HasOpenThree(BoardState board, int x, int y, int dir, int depth)
        {
            int dx = Dx[dir];
            int dy = Dy[dir];

            for (int t = -4; t <= 4; t++)
            {
                if (t == 0) continue;
                int cx = x + dx * t;
                int cy = y + dy * t;
                if (board.Get(cx, cy) != Stone.Empty) continue;

                board.Set(cx, cy, Stone.Black);
                bool valid = false;
                try
                {
                    if (IsOpenFour(board, x, y, cx, cy, dir))
                    {
                        valid = Evaluate(board, cx, cy, depth + 1) == ForbiddenType.None;
                    }
                }
                finally
                {
                    board.Set(cx, cy, Stone.Empty);
                }

                if (valid) return true;
            }
            return false;
        }

        /// <summary>
        /// (px,py)를 지나는 연속 흑돌이 정확히 4개이고 (cx,cy)를 포함하며,
        /// 양쪽 끝이 비어 있고 그 바깥이 흑이 아닌 경우(양쪽 모두 정확히 5목 가능) = 진짜 열린 4.
        /// </summary>
        private static bool IsOpenFour(BoardState board, int px, int py, int cx, int cy, int dir)
        {
            int dx = Dx[dir];
            int dy = Dy[dir];

            int neg = CountDir(board, px, py, -dx, -dy, Stone.Black);
            int pos = CountDir(board, px, py, dx, dy, Stone.Black);
            if (neg + pos + 1 != 4) return false;

            int tc = dx != 0 ? (cx - px) / dx : (cy - py) / dy;
            if (tc < -neg || tc > pos) return false;

            int e1x = px + dx * (pos + 1);
            int e1y = py + dy * (pos + 1);
            int e2x = px - dx * (neg + 1);
            int e2y = py - dy * (neg + 1);
            if (board.Get(e1x, e1y) != Stone.Empty || board.Get(e2x, e2y) != Stone.Empty) return false;

            int b1 = board.Get(px + dx * (pos + 2), py + dy * (pos + 2));
            int b2 = board.Get(px - dx * (neg + 2), py - dy * (neg + 2));
            if (b1 == Stone.Black || b2 == Stone.Black) return false;

            return true;
        }
    }
}
