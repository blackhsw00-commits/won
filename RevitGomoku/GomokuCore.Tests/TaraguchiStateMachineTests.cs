using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using GomokuCore;

namespace GomokuCore.Tests
{
    [TestClass]
    public class TaraguchiStateMachineTests
    {
        // 교환 없이 4수까지 진행: 흑(7,7) 백(8,7) 흑(9,7) 백(6,7). 결과 단계: ChooseFifthMethod
        private static TaraguchiStateMachine ToFourStones()
        {
            var sm = new TaraguchiStateMachine();
            string e;
            Assert.IsTrue(sm.TryPlace(7, 7, out e), e);
            Assert.IsTrue(sm.TryDeclineSwap(out e), e);
            Assert.IsTrue(sm.TryPlace(8, 7, out e), e);
            Assert.IsTrue(sm.TryDeclineSwap(out e), e);
            Assert.IsTrue(sm.TryPlace(9, 7, out e), e);
            Assert.IsTrue(sm.TryDeclineSwap(out e), e);
            Assert.IsTrue(sm.TryPlace(6, 7, out e), e);
            Assert.IsTrue(sm.TryDeclineSwap(out e), e);
            Assert.AreEqual(OpeningPhase.ChooseFifthMethod, sm.Phase);
            return sm;
        }

        [TestMethod]
        public void Flow_DirectFifth_NoSwap_Finishes()
        {
            var sm = ToFourStones();
            string e;
            Assert.IsTrue(sm.TryChooseFifthMethod(false, out e), e);
            Assert.AreEqual(OpeningPhase.PlaceFifth, sm.Phase);
            Assert.IsTrue(sm.TryPlace(11, 7, out e), e);          // 9x9 안 (dx=4)
            Assert.AreEqual(OpeningPhase.SwapOfferFifth, sm.Phase);
            Assert.IsTrue(sm.TryDeclineSwap(out e), e);
            Assert.IsTrue(sm.TryPlace(0, 0, out e), e);           // 6수: 판 전체
            Assert.IsTrue(sm.IsFinished);
            Assert.AreEqual(6, sm.Board.StoneCount);
            Assert.AreEqual(Stone.White, sm.Board.Get(0, 0));
        }

        [TestMethod]
        public void Swap_ExchangesPlayers_ButNotColorOrder()
        {
            var sm = new TaraguchiStateMachine(0);
            string e;
            Assert.IsTrue(sm.TryPlace(7, 7, out e), e);
            Assert.AreEqual(OpeningPhase.SwapOffer1, sm.Phase);
            Assert.AreEqual(1, sm.ActingPlayer);                   // 백 보유자(플레이어1)가 교환 여부 결정
            Assert.IsTrue(sm.TrySwap(out e), e);
            Assert.AreEqual(1, sm.BlackPlayer);
            Assert.AreEqual(OpeningPhase.PlaceStone2, sm.Phase);
            Assert.AreEqual(Stone.White, sm.ActingColor);          // 다음 착수는 여전히 백
            Assert.AreEqual(0, sm.ActingPlayer);
            Assert.AreEqual(1, sm.SwapCount);
        }

        [TestMethod]
        public void PlacementRegion_IsEnforced()
        {
            var sm = new TaraguchiStateMachine();
            string e;
            Assert.IsFalse(sm.TryPlace(6, 7, out e));              // 1수는 중앙만
            Assert.IsTrue(sm.TryPlace(7, 7, out e), e);
            Assert.IsFalse(sm.TryPlace(8, 7, out e));              // 교환 단계에서는 착수 불가
            Assert.IsTrue(sm.TryDeclineSwap(out e), e);
            Assert.IsFalse(sm.TryPlace(9, 7, out e));              // 2수는 3x3 안 (dx=2 불가)
            Assert.IsTrue(sm.TryPlace(8, 8, out e), e);
        }

        [TestMethod]
        public void WrongPhaseCalls_AreRejected()
        {
            var sm = new TaraguchiStateMachine();
            string e;
            Assert.IsFalse(sm.TrySwap(out e));
            Assert.IsFalse(sm.TryDeclineSwap(out e));
            Assert.IsFalse(sm.TryChooseFifthMethod(true, out e));
            Assert.IsFalse(sm.TrySelectCandidate(0, out e));
        }

        [TestMethod]
        public void Candidates_SymmetryAndCountAreValidated_ThenSelected()
        {
            var sm = ToFourStones();   // 가로 일렬 배치: 상하 반사 대칭
            string e;
            Assert.IsTrue(sm.TryChooseFifthMethod(true, out e), e);

            var valid = new List<GridPoint>();
            for (int x = 0; x < 10; x++) valid.Add(new GridPoint(x, 8));

            // 개수 부족
            Assert.IsFalse(sm.TrySubmitCandidates(valid.GetRange(0, 9), out e));

            // (0,6)은 (0,8)의 상하 대칭 → 거부
            var symmetric = new List<GridPoint>(valid);
            symmetric[9] = new GridPoint(0, 6);
            Assert.IsFalse(sm.TrySubmitCandidates(symmetric, out e));

            // 정상 제시
            Assert.IsTrue(sm.TrySubmitCandidates(valid, out e), e);
            Assert.AreEqual(OpeningPhase.ChooseCandidate, sm.Phase);
            Assert.AreEqual(10, sm.Candidates.Count);

            // 백이 3번째 후보 선택 → 해당 위치에 흑돌, 6수 단계
            Assert.IsTrue(sm.TrySelectCandidate(2, out e), e);
            Assert.AreEqual(Stone.Black, sm.Board.Get(2, 8));
            Assert.AreEqual(OpeningPhase.PlaceSixth, sm.Phase);
            Assert.AreEqual(0, sm.Candidates.Count);

            Assert.IsTrue(sm.TryPlace(0, 0, out e), e);
            Assert.IsTrue(sm.IsFinished);
        }
    }
}
