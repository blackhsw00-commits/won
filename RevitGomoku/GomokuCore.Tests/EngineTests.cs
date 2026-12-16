using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using GomokuCore;

namespace GomokuCore.Tests
{
    [TestClass]
    public class EngineTests
    {
        private sealed class FailingEngine : IGomokuEngine
        {
            public string Name { get { return "Failing"; } }

            public Task<GridPoint> GetBestMoveAsync(EngineRequest request, CancellationToken cancellationToken)
            {
                throw new InvalidOperationException("fail");
            }

            public void Dispose() { }
        }

        private static void Put(BoardState b, int color, params int[] xy)
        {
            for (int i = 0; i < xy.Length; i += 2) b.Set(xy[i], xy[i + 1], color);
        }

        [TestMethod]
        public void BuiltIn_TakesImmediateWin()
        {
            var b = new BoardState();
            Put(b, Stone.Black, 5, 7, 6, 7, 7, 7, 8, 7);
            Put(b, Stone.White, 0, 0, 2, 0, 4, 0, 6, 0);

            var req = new EngineRequest(b, Stone.Black, RuleSet.Renju, DifficultySettings.FromLevel(1));
            List<ScoredMove> ranked = new BuiltInEngine().RankMoves(req, CancellationToken.None);

            Assert.AreEqual(1, ranked.Count);
            Assert.AreEqual(7, ranked[0].Y);
            Assert.IsTrue(ranked[0].X == 4 || ranked[0].X == 9);
        }

        [TestMethod]
        public void BuiltIn_BlocksOpponentFive()
        {
            var b = new BoardState();
            Put(b, Stone.Black, 5, 7, 6, 7, 7, 7, 8, 7);
            Put(b, Stone.White, 4, 7, 0, 0, 2, 0);

            var req = new EngineRequest(b, Stone.White, RuleSet.Renju, DifficultySettings.FromLevel(1));
            List<ScoredMove> ranked = new BuiltInEngine().RankMoves(req, CancellationToken.None);

            Assert.AreEqual(1, ranked.Count);
            Assert.AreEqual(9, ranked[0].X);
            Assert.AreEqual(7, ranked[0].Y);
        }

        [TestMethod]
        public void BuiltIn_NeverReturnsForbiddenPointsForBlack()
        {
            var b = new BoardState();
            Put(b, Stone.Black, 6, 4, 6, 5, 4, 6, 5, 6);
            Put(b, Stone.White, 0, 0, 2, 0, 4, 0, 0, 2);
            Assert.AreEqual(ForbiddenType.DoubleThree, RenjuRuleValidator.Check(b, 6, 6));

            var req = new EngineRequest(b, Stone.Black, RuleSet.Renju, DifficultySettings.FromLevel(1));
            List<ScoredMove> ranked = new BuiltInEngine().RankMoves(req, CancellationToken.None);

            Assert.IsTrue(ranked.Count > 0);
            foreach (ScoredMove m in ranked)
            {
                Assert.AreEqual(ForbiddenType.None, RenjuRuleValidator.Check(b, m.X, m.Y), m.X + "," + m.Y);
            }
        }

        [TestMethod]
        public void Difficulty_LevelsScaleMonotonically()
        {
            for (int level = 1; level < DifficultySettings.MaxLevel; level++)
            {
                DifficultySettings a = DifficultySettings.FromLevel(level);
                DifficultySettings c = DifficultySettings.FromLevel(level + 1);
                Assert.IsTrue(a.TimeoutTurnMs < c.TimeoutTurnMs);
                Assert.IsTrue(a.TopN >= c.TopN);
                Assert.IsTrue(a.BlunderChance >= c.BlunderChance);
            }
        }

        [TestMethod]
        public void Rapfi_TryParseMove_Works()
        {
            int x;
            int y;
            Assert.IsTrue(RapfiEngineWrapper.TryParseMove("7,7", out x, out y));
            Assert.AreEqual(7, x);
            Assert.AreEqual(7, y);
            Assert.IsTrue(RapfiEngineWrapper.TryParseMove("  10 , 3 ", out x, out y));
            Assert.AreEqual(10, x);
            Assert.AreEqual(3, y);
            Assert.IsFalse(RapfiEngineWrapper.TryParseMove("MESSAGE thinking", out x, out y));
            Assert.IsFalse(RapfiEngineWrapper.TryParseMove("OK", out x, out y));
            Assert.IsFalse(RapfiEngineWrapper.TryParseMove("", out x, out y));
        }

        [TestMethod]
        public void Rapfi_BuildBoardCommand_UsesOwnAndOpponentFields()
        {
            var b = new BoardState();
            b.Set(7, 7, Stone.Black);
            b.Set(8, 7, Stone.White);

            string[] lines = RapfiEngineWrapper.BuildBoardCommand(b, Stone.Black)
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            CollectionAssert.AreEqual(new[] { "BOARD", "7,7,1", "8,7,2", "DONE" }, lines);

            lines = RapfiEngineWrapper.BuildBoardCommand(b, Stone.White)
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            CollectionAssert.AreEqual(new[] { "BOARD", "7,7,2", "8,7,1", "DONE" }, lines);
        }

        [TestMethod]
        public void Rapfi_FindExecutables_MissingFolder_ReturnsEmpty()
        {
            Assert.AreEqual(0, RapfiEngineWrapper.FindExecutables(@"C:\__no_such_folder__").Count);
            Assert.AreEqual(0, RapfiEngineWrapper.FindExecutables(null).Count);
        }

        [TestMethod]
        public void DifficultyEngine_FallsBackToBuiltIn_WhenPrimaryFails()
        {
            var engine = new DifficultyEngine(new FailingEngine(), new BuiltInEngine(),
                DifficultySettings.FromLevel(5), new Random(1));
            var req = new EngineRequest(new BoardState(), Stone.Black, RuleSet.Renju, null);

            GridPoint m = engine.GetBestMoveAsync(req, CancellationToken.None).GetAwaiter().GetResult();

            Assert.IsTrue(engine.LastUsedFallback);
            Assert.AreEqual(7, m.X);
            Assert.AreEqual(7, m.Y);
        }

        [TestMethod]
        public void EngineFactory_WithoutRapfiFolder_UsesBuiltIn()
        {
            string status;
            DifficultyEngine engine = EngineFactory.Create(null, 3, new Random(1), out status);
            Assert.AreEqual("내장 AI", engine.Name);
            Assert.AreEqual(3, engine.Settings.Level);
        }
    }
}
