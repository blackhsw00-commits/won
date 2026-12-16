using System;

namespace GomokuCore
{
    /// <summary>돌 색상 상수. 0=빈칸, 1=흑, 2=백.</summary>
    public static class Stone
    {
        public const int Empty = 0;
        public const int Black = 1;
        public const int White = 2;

        public static int Opponent(int color)
        {
            return color == Black ? White : Black;
        }
    }

    /// <summary>격자 좌표 (0~14). X=가로(열), Y=세로(행).</summary>
    public struct GridPoint
    {
        public readonly int X;
        public readonly int Y;

        public GridPoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public override string ToString()
        {
            return "(" + X + "," + Y + ")";
        }
    }

    /// <summary>15x15 오목판 상태. Revit API 의존성 없음.</summary>
    public sealed class BoardState
    {
        public const int Size = 15;

        /// <summary>판 바깥 좌표를 Get 했을 때 반환되는 값.</summary>
        public const int Outside = -1;

        private readonly int[,] _cells = new int[Size, Size];

        public static bool InBounds(int x, int y)
        {
            return x >= 0 && x < Size && y >= 0 && y < Size;
        }

        /// <summary>해당 칸의 값. 판 바깥이면 Outside(-1).</summary>
        public int Get(int x, int y)
        {
            return InBounds(x, y) ? _cells[x, y] : Outside;
        }

        public bool IsEmpty(int x, int y)
        {
            return Get(x, y) == Stone.Empty;
        }

        /// <summary>값을 직접 설정 (빈칸 지정 포함). 판 바깥이면 예외.</summary>
        public void Set(int x, int y, int color)
        {
            if (!InBounds(x, y)) throw new ArgumentOutOfRangeException("x/y");
            if (color < Stone.Empty || color > Stone.White) throw new ArgumentOutOfRangeException("color");
            _cells[x, y] = color;
        }

        /// <summary>빈칸일 때만 착수. 성공하면 true.</summary>
        public bool Place(int x, int y, int color)
        {
            if (color == Stone.Empty || !IsEmpty(x, y)) return false;
            _cells[x, y] = color;
            return true;
        }

        public void Remove(int x, int y)
        {
            if (InBounds(x, y)) _cells[x, y] = Stone.Empty;
        }

        public int StoneCount
        {
            get
            {
                int n = 0;
                foreach (int v in _cells)
                {
                    if (v != Stone.Empty) n++;
                }
                return n;
            }
        }

        public BoardState Clone()
        {
            var b = new BoardState();
            Array.Copy(_cells, b._cells, _cells.Length);
            return b;
        }

        public void Clear()
        {
            Array.Clear(_cells, 0, _cells.Length);
        }
    }
}
