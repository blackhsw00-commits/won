using Microsoft.VisualStudio.TestTools.UnitTesting;
using GomokuCore;

namespace GomokuCore.Tests
{
    [TestClass]
    public class RenjuRuleValidatorTests
    {
        // 문자열 그림으로 판을 만든다. X=흑, O=백, .=빈칸, *=검사할 착수 위치.
        // 판 안쪽 (4,4)부터 배치해서 가장자리 영향을 피한다.
        private static BoardState FromRows(out int mx, out int my, params string[] rows)
        {
            const int Ox = 4;
            const int Oy = 4;
            var b = new BoardState();
            mx = -1;
            my = -1;
            for (int r = 0; r < rows.Length; r++)
            {
                for (int c = 0; c < rows[r].Length; c++)
                {
                    char ch = rows[r][c];
                    int x = Ox + c;
                    int y = Oy + r;
                    if (ch == 'X') b.Set(x, y, Stone.Black);
                    else if (ch == 'O') b.Set(x, y, Stone.White);
                    else if (ch == '*') { mx = x; my = y; }
                }
            }
            return b;
        }

        [TestMethod]
        public void Overline_SixInRow_IsForbidden()
        {
            int x, y;
            var b = FromRows(out x, out y, "XXXXX*");
            Assert.AreEqual(ForbiddenType.Overline, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void ExactFive_IsNotForbidden_AndIsWin()
        {
            int x, y;
            var b = FromRows(out x, out y, "XXXX*");
            Assert.AreEqual(ForbiddenType.None, RenjuRuleValidator.Check(b, x, y));

            b.Set(x, y, Stone.Black);
            Assert.IsTrue(RenjuRuleValidator.IsWin(b, x, y));
        }

        [TestMethod]
        public void DoubleFour_TwoDirections_IsForbidden()
        {
            int x, y;
            var b = FromRows(out x, out y,
                "...X",
                "...X",
                "...X",
                "XXX*");
            Assert.AreEqual(ForbiddenType.DoubleFour, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void DoubleFour_SameLine_IsForbidden()
        {
            // ●●_●●_●● 형태: 가운데 쪽 돌을 두면 한 줄에서 4가 둘 생긴다.
            int x, y;
            var b = FromRows(out x, out y, "XX.X*.XX");
            Assert.AreEqual(ForbiddenType.DoubleFour, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void DoubleThree_Cross_IsForbidden()
        {
            int x, y;
            var b = FromRows(out x, out y,
                "..X",
                "..X",
                "XX*");
            Assert.AreEqual(ForbiddenType.DoubleThree, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void DoubleThree_SplitThrees_IsForbidden()
        {
            int x, y;
            var b = FromRows(out x, out y,
                "..X.",
                "....",
                "X.*X",
                "..X.");
            Assert.AreEqual(ForbiddenType.DoubleThree, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void FourThree_IsAllowed()
        {
            int x, y;
            var b = FromRows(out x, out y,
                "...X",
                "...X",
                "XXX*");
            Assert.AreEqual(ForbiddenType.None, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void SingleOpenThree_IsAllowed()
        {
            int x, y;
            var b = FromRows(out x, out y, "XX*");
            Assert.AreEqual(ForbiddenType.None, RenjuRuleValidator.Check(b, x, y));
        }

        [TestMethod]
        public void DoubleThree_Recursion_ThreeWhoseOpenFourPointIsForbidden_IsNotCounted()
        {
            // 기본 배치: (7,6)에 두면 가로 띈 3(x=4,6,7)과 세로 3(y=4,5,6)이 생겨 3-3.
            var baseBoard = new BoardState();
            baseBoard.Set(4, 6, Stone.Black);
            baseBoard.Set(6, 6, Stone.Black);
            baseBoard.Set(7, 4, Stone.Black);
            baseBoard.Set(7, 5, Stone.Black);
            Assert.AreEqual(ForbiddenType.DoubleThree, RenjuRuleValidator.Check(baseBoard, 7, 6));

            // 가로 3이 열린 4가 되는 자리 (5,6)을 장목 금수로 만든다:
            // x=5 세로에 위 3개(y=3,4,5) + 아래 2개(y=7,8)를 깔면 (5,6)에서 6목.
            var b = baseBoard.Clone();
            b.Set(5, 3, Stone.Black);
            b.Set(5, 4, Stone.Black);
            b.Set(5, 5, Stone.Black);
            b.Set(5, 7, Stone.Black);
            b.Set(5, 8, Stone.Black);

            Assert.AreEqual(ForbiddenType.Overline, RenjuRuleValidator.Check(b, 5, 6));
            // 가로 3은 인정되지 않으므로 열린 3은 세로 하나뿐 → 금수 아님
            Assert.AreEqual(ForbiddenType.None, RenjuRuleValidator.Check(b, 7, 6));
        }

        [TestMethod]
        public void Check_RestoresBoard()
        {
            int x, y;
            var b = FromRows(out x, out y,
                "..X",
                "..X",
                "XX*");
            int before = b.StoneCount;
            RenjuRuleValidator.Check(b, x, y);
            Assert.AreEqual(Stone.Empty, b.Get(x, y));
            Assert.AreEqual(before, b.StoneCount);
        }

        [TestMethod]
        public void Check_OccupiedCell_ReturnsNone()
        {
            var b = new BoardState();
            b.Set(7, 7, Stone.White);
            Assert.AreEqual(ForbiddenType.None, RenjuRuleValidator.Check(b, 7, 7));
        }

        [TestMethod]
        public void IsWin_BlackSixIsNotWin_WhiteSixIsWin()
        {
            var black = new BoardState();
            for (int i = 0; i < 6; i++) black.Set(4 + i, 7, Stone.Black);
            Assert.IsFalse(RenjuRuleValidator.IsWin(black, 4, 7));

            var white = new BoardState();
            for (int i = 0; i < 6; i++) white.Set(4 + i, 7, Stone.White);
            Assert.IsTrue(RenjuRuleValidator.IsWin(white, 4, 7));
        }
    }
}
