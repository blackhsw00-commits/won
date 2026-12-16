using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using GomokuCore;

namespace GomokuCore.Tests
{
    [TestClass]
    public class OpeningEvaluatorTests
    {
        [TestMethod]
        public void PlayGame_ReturnsValidResult()
        {
            OpeningInfo o = OpeningBook.GenerateDefault()[0];
            var s = new OpeningEvaluatorSettings { Level = 1, MaxStones = 20 };

            double r = OpeningEvaluator.PlayGame(o, s, 1);

            Assert.IsTrue(r == 0.0 || r == 0.5 || r == 1.0, "결과: " + r);
        }

        [TestMethod]
        public void Evaluate_SmallRun_SetsRatesInsideRange()
        {
            List<OpeningInfo> list = OpeningBook.GenerateDefault().GetRange(0, 2);
            var s = new OpeningEvaluatorSettings
            {
                GamesPerOpening = 2,
                Level = 1,
                MaxStones = 20,
                MaxParallel = 2
            };

            OpeningEvaluator.Evaluate(list, s, null, CancellationToken.None);

            foreach (OpeningInfo o in list)
            {
                Assert.IsTrue(o.Evaluated, o.Id);
                Assert.IsTrue(o.BlackWinRate > 0.0 && o.BlackWinRate < 1.0, o.Id + ": " + o.BlackWinRate);
            }
        }
    }
}
