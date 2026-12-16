using System;
using System.Threading;
using System.Threading.Tasks;

namespace GomokuCore
{
    /// <summary>값은 Gomocup 프로토콜의 INFO rule 번호와 동일 (0=프리스타일, 4=렌주).</summary>
    public enum RuleSet
    {
        Freestyle = 0,
        Renju = 4
    }

    /// <summary>난이도 1~5. 제한 시간, 탐색 깊이, 후보 수(TopN), 비최적 수 선택 확률로 조절.</summary>
    public sealed class DifficultySettings
    {
        public const int MinLevel = 1;
        public const int MaxLevel = 5;

        private static readonly int[] Timeouts = { 300, 600, 1000, 2000, 5000 };
        private static readonly int[] Depths = { 2, 4, 6, 0, 0 };            // 0 = 제한 없음
        private static readonly int[] TopNs = { 6, 4, 3, 2, 1 };
        private static readonly double[] Blunders = { 0.50, 0.30, 0.15, 0.05, 0.0 };

        public int Level { get; private set; }
        public int TimeoutTurnMs { get; private set; }
        public int MaxDepth { get; private set; }
        public int TopN { get; private set; }
        public double BlunderChance { get; private set; }

        private DifficultySettings() { }

        public static DifficultySettings FromLevel(int level)
        {
            if (level < MinLevel) level = MinLevel;
            if (level > MaxLevel) level = MaxLevel;
            int i = level - 1;
            return new DifficultySettings
            {
                Level = level,
                TimeoutTurnMs = Timeouts[i],
                MaxDepth = Depths[i],
                TopN = TopNs[i],
                BlunderChance = Blunders[i]
            };
        }
    }

    public sealed class EngineRequest
    {
        public BoardState Board { get; private set; }
        public int SideToMove { get; private set; }
        public RuleSet Rule { get; private set; }
        public DifficultySettings Settings { get; private set; }

        /// <summary>board는 호출 측이 넘기는 스냅샷(Clone)을 권장한다.</summary>
        public EngineRequest(BoardState board, int sideToMove, RuleSet rule, DifficultySettings settings)
        {
            if (board == null) throw new ArgumentNullException("board");
            if (sideToMove != Stone.Black && sideToMove != Stone.White)
                throw new ArgumentOutOfRangeException("sideToMove");
            Board = board;
            SideToMove = sideToMove;
            Rule = rule;
            Settings = settings ?? DifficultySettings.FromLevel(DifficultySettings.MaxLevel);
        }
    }

    public interface IGomokuEngine : IDisposable
    {
        string Name { get; }
        Task<GridPoint> GetBestMoveAsync(EngineRequest request, CancellationToken cancellationToken);
    }
}
