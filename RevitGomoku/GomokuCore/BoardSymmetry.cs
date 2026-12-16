namespace GomokuCore
{
    /// <summary>중앙(7,7) 기준 8가지 대칭 변환 (회전 4 + 반사 4).</summary>
    public static class BoardSymmetry
    {
        public const int Count = 8;
        private const int Center = BoardState.Size / 2;

        public static GridPoint Transform(int t, int x, int y)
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
    }
}
