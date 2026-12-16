using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using GomokuCore;

namespace GomokuCore.Tests
{
    [TestClass]
    public class OpeningTests
    {
        [TestMethod]
        public void GenerateDefault_Has26Openings_13PerKind()
        {
            List<OpeningInfo> list = OpeningBook.GenerateDefault();
            Assert.AreEqual(26, list.Count);
            Assert.AreEqual(13, list.Count(o => o.Kind == OpeningKind.Direct));
            Assert.AreEqual(13, list.Count(o => o.Kind == OpeningKind.Indirect));
            Assert.AreEqual(26, list.Select(o => o.Id).Distinct().Count());
            Assert.AreEqual(26, list.Select(o => o.Kind + ":" + o.Third.X + "," + o.Third.Y).Distinct().Count());
        }

        [TestMethod]
        public void GenerateDefault_ThirdStones_AreInside5x5_AndEmpty()
        {
            foreach (OpeningInfo o in OpeningBook.GenerateDefault())
            {
                Assert.IsTrue(Math.Abs(o.Third.X - 7) <= 2 && Math.Abs(o.Third.Y - 7) <= 2, o.Id);
                Assert.IsFalse(o.Third.X == 7 && o.Third.Y == 7, o.Id);
                Assert.IsFalse(o.Third.X == o.Second.X && o.Third.Y == o.Second.Y, o.Id);
            }
        }

        [TestMethod]
        public void Csv_RoundTrip_KeepsData()
        {
            List<OpeningInfo> src = OpeningBook.GenerateDefault();
            src[3].BlackWinRate = 0.6234;
            src[3].Evaluated = true;

            List<OpeningInfo> back = OpeningBook.ParseCsv(OpeningBook.ToCsv(src));
            Assert.AreEqual(26, back.Count);
            for (int i = 0; i < src.Count; i++)
            {
                Assert.AreEqual(src[i].Id, back[i].Id);
                Assert.AreEqual(src[i].Kind, back[i].Kind);
                Assert.AreEqual(src[i].Third.X, back[i].Third.X);
                Assert.AreEqual(src[i].Third.Y, back[i].Third.Y);
                Assert.AreEqual(src[i].BlackWinRate, back[i].BlackWinRate, 1e-9);
                Assert.AreEqual(src[i].Evaluated, back[i].Evaluated);
            }
        }

        [TestMethod]
        [ExpectedException(typeof(FormatException))]
        public void Csv_InvalidRate_Throws()
        {
            OpeningBook.ParseCsv("D1,Direct,8,7,9,7,1.5,false");
        }

        [TestMethod]
        public void Weight_BalancedIsHighest_SkewedIsMin()
        {
            var sel = new WeightedOpeningSelector(OpeningBook.GenerateDefault(), 0.1);
            var balanced = new OpeningInfo("A", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(9, 7), 0.5, true);
            var skewed = new OpeningInfo("B", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(9, 7), 1.0, true);
            Assert.AreEqual(1.0, sel.GetWeight(balanced), 1e-9);
            Assert.AreEqual(0.1, sel.GetWeight(skewed), 1e-9);
        }

        [TestMethod]
        public void Pick_PrefersBalancedOpenings()
        {
            var a = new OpeningInfo("A", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(9, 7), 0.5, true);
            var b = new OpeningInfo("B", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(6, 7), 0.0, true);
            var sel = new WeightedOpeningSelector(new List<OpeningInfo> { a, b }, 0.1);

            var rng = new Random(12345);
            int countA = 0;
            int countB = 0;
            for (int i = 0; i < 10000; i++)
            {
                if (sel.Pick(rng).Id == "A") countA++; else countB++;
            }
            Assert.IsTrue(countB > 0, "편향 오프닝도 가끔 나와야 함");
            Assert.IsTrue(countA > countB * 5, "균형 오프닝이 훨씬 자주 나와야 함");
        }

        [TestMethod]
        public void ShouldSwap_FollowsWinRate_WithoutError()
        {
            var rng = new Random(1);
            var blackFavored = new OpeningInfo("A", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(9, 7), 0.7, true);
            var whiteFavored = new OpeningInfo("B", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(9, 7), 0.3, true);
            var even = new OpeningInfo("C", OpeningKind.Direct, new GridPoint(8, 7), new GridPoint(9, 7), 0.5, true);

            Assert.IsTrue(OpeningSwapDecider.ShouldSwap(blackFavored, Stone.White, 0.0, rng));
            Assert.IsFalse(OpeningSwapDecider.ShouldSwap(blackFavored, Stone.Black, 0.0, rng));
            Assert.IsFalse(OpeningSwapDecider.ShouldSwap(whiteFavored, Stone.White, 0.0, rng));
            Assert.IsTrue(OpeningSwapDecider.ShouldSwap(whiteFavored, Stone.Black, 0.0, rng));
            Assert.IsFalse(OpeningSwapDecider.ShouldSwap(even, Stone.White, 0.0, rng));
            Assert.IsFalse(OpeningSwapDecider.ShouldSwap(even, Stone.Black, 0.0, rng));
        }

        [TestMethod]
        public void Apply_PlacesThreeStones_AndStopsAtSwapOffer3()
        {
            List<OpeningInfo> list = OpeningBook.GenerateDefault();
            for (int t = 0; t < BoardSymmetry.Count; t++)
            {
                var sm = new TaraguchiStateMachine();
                string e;
                Assert.IsTrue(OpeningApplier.Apply(sm, list[5], t, out e), e);
                Assert.AreEqual(OpeningPhase.SwapOffer3, sm.Phase);
                Assert.AreEqual(3, sm.Board.StoneCount);
                Assert.AreEqual(Stone.Black, sm.Board.Get(7, 7));
                Assert.AreEqual(Stone.White, sm.ActingColor);
            }
        }
    }
}
