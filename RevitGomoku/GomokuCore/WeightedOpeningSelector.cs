using System;
using System.Collections.Generic;

namespace GomokuCore
{
    /// <summary>
    /// 승률 기반 가중 랜덤 오프닝 선택.
    /// 가중치: 흑 승률 0.5면 1.0, 0 또는 1이면 MinWeight, 그 사이는 선형.
    /// </summary>
    public sealed class WeightedOpeningSelector
    {
        private readonly IList<OpeningInfo> _openings;

        public double MinWeight { get; private set; }

        public WeightedOpeningSelector(IList<OpeningInfo> openings, double minWeight = 0.1)
        {
            if (openings == null || openings.Count == 0) throw new ArgumentException("오프닝 목록이 비어 있습니다.");
            if (minWeight <= 0.0 || minWeight > 1.0) throw new ArgumentOutOfRangeException("minWeight");
            _openings = openings;
            MinWeight = minWeight;
        }

        public double GetWeight(OpeningInfo opening)
        {
            double d = Math.Abs(opening.BlackWinRate - 0.5) / 0.5;
            if (d > 1.0) d = 1.0;
            return MinWeight + (1.0 - MinWeight) * (1.0 - d);
        }

        public OpeningInfo Pick(Random rng)
        {
            double total = 0.0;
            for (int i = 0; i < _openings.Count; i++) total += GetWeight(_openings[i]);

            double r = rng.NextDouble() * total;
            double acc = 0.0;
            for (int i = 0; i < _openings.Count; i++)
            {
                acc += GetWeight(_openings[i]);
                if (r < acc) return _openings[i];
            }
            return _openings[_openings.Count - 1];
        }

        /// <summary>오프닝 방향 다양화를 위한 무작위 대칭 변환 번호(0~7).</summary>
        public static int PickTransform(Random rng)
        {
            return rng.Next(BoardSymmetry.Count);
        }
    }

    /// <summary>스마트 교환 판단: 승률이 높은 색 쪽으로 교환한다.</summary>
    public static class OpeningSwapDecider
    {
        /// <summary>
        /// deciderColor: 교환 여부를 정하는 쪽이 현재 잡고 있는 색.
        /// errorMargin: 인식 오차 (0=정확, 값이 클수록 오판 증가). 낮은 난이도에서 크게 설정.
        /// </summary>
        public static bool ShouldSwap(OpeningInfo opening, int deciderColor, double errorMargin, Random rng)
        {
            double perceived = opening.BlackWinRate;
            if (errorMargin > 0.0) perceived += (rng.NextDouble() * 2.0 - 1.0) * errorMargin;

            if (deciderColor == Stone.White) return perceived > 0.5;   // 흑이 유리하면 흑을 가져온다
            if (deciderColor == Stone.Black) return perceived < 0.5;   // 백이 유리하면 백을 가져온다
            return false;
        }
    }

    /// <summary>선택된 오프닝(흑1, 백2, 흑3)을 상태머신에 반영한다.</summary>
    public static class OpeningApplier
    {
        /// <summary>
        /// 1~3수를 착수하고 1,2수 뒤 교환은 거절 처리한다.
        /// 결과 단계는 SwapOffer3 (3수 뒤 교환 여부 결정 단계).
        /// </summary>
        public static bool Apply(TaraguchiStateMachine sm, OpeningInfo opening, int transformIndex, out string error)
        {
            if (sm.Phase != OpeningPhase.PlaceStone1)
            {
                error = "오프닝은 PlaceStone1 단계에서만 적용할 수 있습니다: " + sm.Phase;
                return false;
            }

            GridPoint[] s = opening.GetStones(transformIndex);
            if (!sm.TryPlace(s[0].X, s[0].Y, out error)) return false;
            if (!sm.TryDeclineSwap(out error)) return false;
            if (!sm.TryPlace(s[1].X, s[1].Y, out error)) return false;
            if (!sm.TryDeclineSwap(out error)) return false;
            if (!sm.TryPlace(s[2].X, s[2].Y, out error)) return false;
            return true;
        }
    }
}
