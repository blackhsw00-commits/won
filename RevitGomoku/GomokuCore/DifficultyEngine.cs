using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GomokuCore
{
    /// <summary>
    /// 난이도 적용 + 자동 대체 엔진.
    /// - BlunderChance 확률로 내장 AI 상위 TopN 수 중 무작위 선택 (비최적 수)
    /// - 그 외에는 primary(Rapfi 또는 내장 AI)의 수를 사용
    /// - primary 실패/불법 수 반환 시 내장 AI로 대체
    /// </summary>
    public sealed class DifficultyEngine : IGomokuEngine
    {
        private readonly IGomokuEngine _primary;
        private readonly BuiltInEngine _builtIn;
        private readonly DifficultySettings _settings;
        private readonly Random _rng;

        public DifficultyEngine(IGomokuEngine primary, BuiltInEngine builtIn, DifficultySettings settings, Random rng)
        {
            if (primary == null) throw new ArgumentNullException("primary");
            if (builtIn == null) throw new ArgumentNullException("builtIn");
            _primary = primary;
            _builtIn = builtIn;
            _settings = settings ?? DifficultySettings.FromLevel(DifficultySettings.MaxLevel);
            _rng = rng ?? new Random();
        }

        public string Name { get { return _primary.Name; } }
        public DifficultySettings Settings { get { return _settings; } }
        public string LastEngineName { get; private set; }
        public bool LastUsedFallback { get; private set; }

        public async Task<GridPoint> GetBestMoveAsync(EngineRequest request, CancellationToken cancellationToken)
        {
            // 엔진이 보드를 임시로 수정할 수 있으므로 복사본을 넘긴다.
            var r = new EngineRequest(request.Board.Clone(), request.SideToMove, request.Rule, _settings);
            LastUsedFallback = false;

            if (_settings.BlunderChance > 0.0 && _rng.NextDouble() < _settings.BlunderChance)
            {
                List<ScoredMove> ranked = await Task.Run(() => _builtIn.RankMoves(r, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
                if (ranked.Count > 0)
                {
                    int n = Math.Min(_settings.TopN, ranked.Count);
                    ScoredMove pick = ranked[_rng.Next(n)];
                    LastEngineName = _builtIn.Name + " (난이도 랜덤)";
                    return new GridPoint(pick.X, pick.Y);
                }
            }

            try
            {
                GridPoint m = await _primary.GetBestMoveAsync(r, cancellationToken).ConfigureAwait(false);
                if (IsLegalMove(r, m))
                {
                    LastEngineName = _primary.Name;
                    return m;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 아래에서 내장 AI로 대체
            }

            LastUsedFallback = true;
            LastEngineName = _builtIn.Name + " (대체)";
            return await _builtIn.GetBestMoveAsync(r, cancellationToken).ConfigureAwait(false);
        }

        private static bool IsLegalMove(EngineRequest r, GridPoint m)
        {
            if (!r.Board.IsEmpty(m.X, m.Y)) return false;
            if (r.Rule == RuleSet.Renju && r.SideToMove == Stone.Black)
                return RenjuRuleValidator.Check(r.Board, m.X, m.Y) == ForbiddenType.None;
            return true;
        }

        public void Dispose()
        {
            _primary.Dispose();
            if (!ReferenceEquals(_primary, _builtIn)) _builtIn.Dispose();
        }
    }

    public static class EngineFactory
    {
        /// <summary>
        /// rapfiFolder에 실행 가능한 Rapfi가 있으면 사용하고, 없거나 실행 실패 시 내장 AI를 사용한다.
        /// rapfiFolder가 null/빈 문자열이면 내장 AI만 사용.
        /// </summary>
        public static DifficultyEngine Create(string rapfiFolder, int level, Random rng, out string statusMessage)
        {
            var builtIn = new BuiltInEngine();
            IGomokuEngine primary = builtIn;
            statusMessage = "내장 AI 사용";

            if (!string.IsNullOrEmpty(rapfiFolder))
            {
                string err;
                RapfiEngineWrapper rapfi = RapfiEngineWrapper.TryOpenFromFolder(rapfiFolder, out err);
                if (rapfi != null)
                {
                    primary = rapfi;
                    statusMessage = "Rapfi 사용: " + rapfi.Name;
                }
                else
                {
                    statusMessage = "Rapfi 사용 불가, 내장 AI 사용: " + (err ?? "").Trim();
                }
            }

            return new DifficultyEngine(primary, builtIn, DifficultySettings.FromLevel(level), rng);
        }
    }
}
