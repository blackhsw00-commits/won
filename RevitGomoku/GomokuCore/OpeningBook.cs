using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace GomokuCore
{
    public enum OpeningKind
    {
        Direct = 0,   // 2수가 중앙 바로 옆(상하좌우)
        Indirect = 1  // 2수가 중앙 대각선
    }

    /// <summary>26개 기본 오프닝 중 하나. 흑1은 항상 중앙(7,7).</summary>
    public sealed class OpeningInfo
    {
        public string Id { get; private set; }
        public OpeningKind Kind { get; private set; }
        public GridPoint Second { get; private set; }   // 백 2수
        public GridPoint Third { get; private set; }    // 흑 3수
        public double BlackWinRate { get; set; }        // 0~1
        public bool Evaluated { get; set; }             // 엔진/DB로 평가된 값인지

        public OpeningInfo(string id, OpeningKind kind, GridPoint second, GridPoint third,
                           double blackWinRate, bool evaluated)
        {
            Id = id;
            Kind = kind;
            Second = second;
            Third = third;
            BlackWinRate = blackWinRate;
            Evaluated = evaluated;
        }

        public double WhiteWinRate { get { return 1.0 - BlackWinRate; } }

        /// <summary>흑1, 백2, 흑3 좌표를 대칭 변환(0~7)해서 반환. 0=원본.</summary>
        public GridPoint[] GetStones(int transformIndex)
        {
            int c = BoardState.Size / 2;
            return new[]
            {
                BoardSymmetry.Transform(transformIndex, c, c),
                BoardSymmetry.Transform(transformIndex, Second.X, Second.Y),
                BoardSymmetry.Transform(transformIndex, Third.X, Third.Y)
            };
        }
    }

    public static class OpeningBook
    {
        private const string Header = "Id,Kind,X2,Y2,X3,Y3,BlackWinRate,Evaluated";

        /// <summary>
        /// 26개 기본 오프닝 생성: 2수(직접 1 + 간접 1) x 3수(중앙 5x5 안, 대칭 제외 13곳).
        /// 승률은 전부 0.5, Evaluated=false (이후 Rapfi 평가로 갱신).
        /// ID는 D1~D13(직접), I1~I13(간접)이며 공식 오프닝 이름과는 무관한 생성 번호.
        /// </summary>
        public static List<OpeningInfo> GenerateDefault()
        {
            var list = new List<OpeningInfo>();
            AddKind(list, "D", OpeningKind.Direct, new GridPoint(8, 7));
            AddKind(list, "I", OpeningKind.Indirect, new GridPoint(8, 8));
            return list;
        }

        private static void AddKind(List<OpeningInfo> list, string prefix, OpeningKind kind, GridPoint second)
        {
            const int C = BoardState.Size / 2;

            // 흑1(중앙), 백2를 그대로 두는 대칭 변환만 수집
            var invariant = new List<int>();
            for (int t = 0; t < BoardSymmetry.Count; t++)
            {
                GridPoint m = BoardSymmetry.Transform(t, second.X, second.Y);
                if (m.X == second.X && m.Y == second.Y) invariant.Add(t);
            }

            int n = 0;
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    int x = C + dx;
                    int y = C + dy;
                    if (x == C && y == C) continue;
                    if (x == second.X && y == second.Y) continue;

                    // 같은 대칭 그룹에서 (y,x) 순서가 가장 앞선 칸만 대표로 채택
                    bool isRepresentative = true;
                    foreach (int t in invariant)
                    {
                        GridPoint m = BoardSymmetry.Transform(t, x, y);
                        if (m.Y < y || (m.Y == y && m.X < x))
                        {
                            isRepresentative = false;
                            break;
                        }
                    }
                    if (!isRepresentative) continue;

                    n++;
                    list.Add(new OpeningInfo(prefix + n, kind, second, new GridPoint(x, y), 0.5, false));
                }
            }
        }

        // ---------------- CSV ----------------

        public static string ToCsv(IList<OpeningInfo> openings)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Header);
            foreach (OpeningInfo o in openings)
            {
                sb.Append(o.Id).Append(',')
                  .Append(o.Kind).Append(',')
                  .Append(o.Second.X.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(o.Second.Y.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(o.Third.X.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(o.Third.Y.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(o.BlackWinRate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                  .AppendLine(o.Evaluated ? "true" : "false");
            }
            return sb.ToString();
        }

        public static List<OpeningInfo> ParseCsv(string text)
        {
            var list = new List<OpeningInfo>();
            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.StartsWith("Id,", StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    string[] f = line.Split(',');
                    if (f.Length != 8) throw new FormatException("열 개수가 8개가 아닙니다.");

                    OpeningKind kind = (OpeningKind)Enum.Parse(typeof(OpeningKind), f[1].Trim(), true);
                    int x2 = int.Parse(f[2].Trim(), CultureInfo.InvariantCulture);
                    int y2 = int.Parse(f[3].Trim(), CultureInfo.InvariantCulture);
                    int x3 = int.Parse(f[4].Trim(), CultureInfo.InvariantCulture);
                    int y3 = int.Parse(f[5].Trim(), CultureInfo.InvariantCulture);
                    double rate = double.Parse(f[6].Trim(), CultureInfo.InvariantCulture);
                    bool evaluated = bool.Parse(f[7].Trim());

                    if (rate < 0.0 || rate > 1.0) throw new FormatException("승률은 0~1 범위여야 합니다.");
                    if (!BoardState.InBounds(x2, y2) || !BoardState.InBounds(x3, y3))
                        throw new FormatException("좌표가 판 범위를 벗어났습니다.");

                    list.Add(new OpeningInfo(f[0].Trim(), kind, new GridPoint(x2, y2), new GridPoint(x3, y3), rate, evaluated));
                }
                catch (Exception ex)
                {
                    throw new FormatException("openings.csv " + (i + 1) + "번째 줄 오류: " + ex.Message);
                }
            }
            return list;
        }

        public static void SaveCsv(string path, IList<OpeningInfo> openings)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, ToCsv(openings), new UTF8Encoding(false));
        }

        public static List<OpeningInfo> LoadCsv(string path)
        {
            return ParseCsv(File.ReadAllText(path, Encoding.UTF8));
        }

        /// <summary>파일이 있으면 읽고, 없으면 기본 26개를 만들어 저장 후 반환.</summary>
        public static List<OpeningInfo> LoadOrCreate(string path)
        {
            if (File.Exists(path)) return LoadCsv(path);
            List<OpeningInfo> defaults = GenerateDefault();
            SaveCsv(path, defaults);
            return defaults;
        }
    }
}
