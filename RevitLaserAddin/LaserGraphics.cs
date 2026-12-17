// LaserGraphics.cs
// 위치: RevitLaserAddin 프로젝트 루트 (RevitLaserAddin.cs 와 같은 폴더)
// 내용: DirectContext3D 서버(MeshData/DrawItem/LaserDirectServer) + 씬 생성기(LaserScene: 바닥, 벽, 거울, 목표, 발사점, 커서, 레이저)
// 좌표: 칸 (x,y,z) 의 한 변 = GameHost.CellFt, 칸 원점 = (x*C, y*C, z*C), 칸 중심 = ((x+0.5)C, (y+0.5)C, (z+0.5)C)

using System;
using System.Collections.Generic;
using System.Linq;

using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

using LaserCore;

using LGrid = LaserCore.Grid;
using LCell = LaserCore.Cell;
using CellType = LaserCore.CellType;
using Int3 = LaserCore.Int3;

namespace RevitLaserAddin
{
    // =====================================================================
    // 메시 데이터 (CPU). GPU 버퍼는 렌더 스레드에서 한 번만 생성하여 GpuCache 에 보관
    // =====================================================================

    internal sealed class MeshData
    {
        public readonly List<XYZ> Positions = new List<XYZ>();
        public readonly List<XYZ> Normals = new List<XYZ>();
        public readonly List<int> Triangles = new List<int>();

        public object GpuCache;   // 렌더 스레드 전용

        public int AddVertex(XYZ p, XYZ n)
        {
            Positions.Add(p);
            Normals.Add(n);
            return Positions.Count - 1;
        }

        public void AddTri(int a, int b, int c)
        {
            Triangles.Add(a);
            Triangles.Add(b);
            Triangles.Add(c);
        }

        // 바깥에서 볼 때 반시계 방향 (a,b,c,d)
        public void AddQuad(XYZ a, XYZ b, XYZ c, XYZ d)
        {
            XYZ n = (b - a).CrossProduct(d - a).Normalize();
            int i0 = AddVertex(a, n);
            int i1 = AddVertex(b, n);
            int i2 = AddVertex(c, n);
            int i3 = AddVertex(d, n);
            AddTri(i0, i1, i2);
            AddTri(i0, i2, i3);
        }

        // 바깥에서 볼 때 반시계 방향 (a,b,c)
        public void AddFace(XYZ a, XYZ b, XYZ c)
        {
            XYZ n = (b - a).CrossProduct(c - a).Normalize();
            int i0 = AddVertex(a, n);
            int i1 = AddVertex(b, n);
            int i2 = AddVertex(c, n);
            AddTri(i0, i1, i2);
        }
    }

    internal static class MeshFactory
    {
        // 직교 정규 오른손 좌표계(ax, ay, az) 방향의 직육면체. 반폭 hx, hy, hz
        public static void AppendOrientedBox(MeshData m, XYZ c, XYZ ax, XYZ ay, XYZ az, double hx, double hy, double hz)
        {
            XYZ b0 = c + ax * (-hx) + ay * (-hy) + az * (-hz);
            XYZ b1 = c + ax * (hx) + ay * (-hy) + az * (-hz);
            XYZ b2 = c + ax * (hx) + ay * (hy) + az * (-hz);
            XYZ b3 = c + ax * (-hx) + ay * (hy) + az * (-hz);
            XYZ t0 = c + ax * (-hx) + ay * (-hy) + az * (hz);
            XYZ t1 = c + ax * (hx) + ay * (-hy) + az * (hz);
            XYZ t2 = c + ax * (hx) + ay * (hy) + az * (hz);
            XYZ t3 = c + ax * (-hx) + ay * (hy) + az * (hz);

            m.AddQuad(b0, b3, b2, b1);   // 아래
            m.AddQuad(t0, t1, t2, t3);   // 위
            m.AddQuad(b0, b1, t1, t0);   // -Y
            m.AddQuad(b1, b2, t2, t1);   // +X
            m.AddQuad(b2, b3, t3, t2);   // +Y
            m.AddQuad(b3, b0, t0, t3);   // -X
        }

        // 축 정렬 직육면체 (min ~ max)
        public static void AppendAabb(MeshData m, double x0, double y0, double z0, double x1, double y1, double z1)
        {
            XYZ c = new XYZ((x0 + x1) * 0.5, (y0 + y1) * 0.5, (z0 + z1) * 0.5);
            AppendOrientedBox(m, c, XYZ.BasisX, XYZ.BasisY, XYZ.BasisZ,
                (x1 - x0) * 0.5, (y1 - y0) * 0.5, (z1 - z0) * 0.5);
        }

        // 팔면체 (목표 크리스털). rx, ry, rz = 각 축 반지름
        public static void AppendOctahedron(MeshData m, XYZ c, double rx, double ry, double rz)
        {
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        XYZ a = c + new XYZ(sx * rx, 0, 0);
                        XYZ b = c + new XYZ(0, sy * ry, 0);
                        XYZ d = c + new XYZ(0, 0, sz * rz);
                        if (sx * sy * sz > 0) m.AddFace(a, b, d);
                        else m.AddFace(a, d, b);
                    }
                }
            }
        }
    }

    // 화면에 그릴 메시 1개
    internal sealed class DrawItem
    {
        public MeshData Mesh;
        public Transform Transform = Transform.Identity;
        public Color Color = new Color(255, 255, 255);
        public Color Emissive = new Color(0, 0, 0);
        public double Transparency;            // 평면 뷰 기준 (0 불투명 ~ 1 투명)
        public double Transparency3D = -1.0;   // 3D 뷰에서 다르게 쓸 값, 음수면 Transparency 와 동일
        public int Floor = -1;                 // 평면 뷰에서는 현재 층과 같은 항목만 표시, -1 이면 항상 표시

        public EffectInstance EffectPlan;      // 렌더 스레드 전용 캐시
        public EffectInstance Effect3D;
    }

    // 같은 (층, 색, 투명도) 조합의 메시를 하나로 합쳐 DrawItem 수를 줄인다.
    internal sealed class ItemBag
    {
        private readonly Dictionary<string, DrawItem> map = new Dictionary<string, DrawItem>();

        public MeshData Mesh(int floor, Color color, Color emissive, double tr, double tr3d)
        {
            string key = floor + "|" + color.Red + "," + color.Green + "," + color.Blue
                + "|" + emissive.Red + "," + emissive.Green + "," + emissive.Blue
                + "|" + ((int)(tr * 100)) + "|" + ((int)(tr3d * 100));
            DrawItem it;
            if (!map.TryGetValue(key, out it))
            {
                it = new DrawItem();
                it.Mesh = new MeshData();
                it.Color = color;
                it.Emissive = emissive;
                it.Transparency = tr;
                it.Transparency3D = tr3d;
                it.Floor = floor;
                map[key] = it;
            }
            return it.Mesh;
        }

        public List<DrawItem> Items()
        {
            return new List<DrawItem>(map.Values);
        }
    }

    // =====================================================================
    // IDirectContext3DServer: 레이어(이름별 DrawItem 목록)를 GPU 로 그린다. 트랜잭션/요소 생성 없음.
    // =====================================================================

    internal sealed class LaserDirectServer : IDirectContext3DServer
    {
        public static readonly Guid ServerGuid = new Guid("5b8d3e2a-91c4-4f6e-a7d0-3c2e9b1f4a68");
        public static LaserDirectServer Instance { get; private set; }

        // 평면 뷰에서 표시할 층 (0부터). 메인 스레드에서 갱신
        public static volatile int ActiveFloor;

        public int RenderCount;
        public string LastError = "";

        private readonly object sync = new object();
        private readonly Dictionary<string, List<DrawItem>> layers = new Dictionary<string, List<DrawItem>>();
        private XYZ center = XYZ.Zero;
        private double radius = 60.0;

        public static void Register()
        {
            if (Instance != null) return;
            LaserDirectServer server = new LaserDirectServer();
            ExternalService service = ExternalServiceRegistry.GetService(
                ExternalServices.BuiltInExternalServices.DirectContext3DService);
            service.AddServer(server);

            MultiServerService multi = service as MultiServerService;
            if (multi != null)
            {
                IList<Guid> ids = multi.GetActiveServerIds();
                ids.Add(server.GetServerId());
                multi.SetActiveServers(ids);
            }
            Instance = server;
        }

        public static void Unregister()
        {
            if (Instance == null) return;
            ExternalService service = ExternalServiceRegistry.GetService(
                ExternalServices.BuiltInExternalServices.DirectContext3DService);
            service.RemoveServer(Instance.GetServerId());
            Instance = null;
        }

        public void SetLayer(string name, IList<DrawItem> items)
        {
            lock (sync)
            {
                if (items == null || items.Count == 0) layers.Remove(name);
                else layers[name] = new List<DrawItem>(items);
            }
        }

        public void ClearLayer(string name)
        {
            lock (sync) { layers.Remove(name); }
        }

        public void ClearAll()
        {
            lock (sync) { layers.Clear(); }
        }

        public void SetBounds(XYZ c, double r)
        {
            lock (sync)
            {
                center = c;
                radius = r;
            }
        }

        // ---------------- IDirectContext3DServer ----------------

        public Guid GetServerId() { return ServerGuid; }
        public string GetVendorId() { return "LASERPZL"; }
        public ExternalServiceId GetServiceId() { return ExternalServices.BuiltInExternalServices.DirectContext3DService; }
        public string GetName() { return "Laser Puzzle DirectContext3D Server"; }
        public string GetDescription() { return "Laser puzzle floor, walls, mirrors, targets and beams."; }
        public string GetApplicationId() { return ""; }
        public string GetSourceId() { return ""; }
        public bool UsesHandles() { return false; }
        public bool CanExecute(View dBView) { return true; }

        public Outline GetBoundingBox(View dBView)
        {
            lock (sync)
            {
                XYZ r = new XYZ(radius, radius, radius);
                return new Outline(center - r, center + r);
            }
        }

        public bool UseInTransparentPass(View dBView) { return true; }

        public void RenderScene(View dBView, DisplayStyle displayStyle)
        {
            List<DrawItem> items;
            lock (sync)
            {
                items = layers.Values.SelectMany(l => l).ToList();
            }
            if (items.Count == 0) return;

            RenderCount++;

            bool transparentPass = false;
            try { transparentPass = DrawContext.IsTransparentPass(); }
            catch (Exception) { }

            bool plan = dBView is ViewPlan;
            int af = ActiveFloor;

            try
            {
                foreach (DrawItem it in items)
                {
                    if (it.Mesh == null || it.Mesh.Triangles.Count == 0) continue;
                    if (plan && it.Floor >= 0 && it.Floor != af) continue;

                    double tr = it.Transparency;
                    if (!plan && it.Transparency3D >= 0.0) tr = it.Transparency3D;
                    if ((tr > 0.001) != transparentPass) continue;

                    BufferStorage storage = it.Mesh.GpuCache as BufferStorage;
                    if (storage == null)
                    {
                        storage = BufferStorage.Build(it.Mesh);
                        it.Mesh.GpuCache = storage;
                    }

                    EffectInstance effect = plan ? it.EffectPlan : it.Effect3D;
                    if (effect == null)
                    {
                        effect = new EffectInstance(VertexFormatBits.PositionNormal);
                        effect.SetColor(it.Color);
                        effect.SetEmissiveColor(it.Emissive);
                        effect.SetTransparency(tr);
                        if (plan) it.EffectPlan = effect;
                        else it.Effect3D = effect;
                    }

                    DrawContext.SetWorldTransform(it.Transform ?? Transform.Identity);
                    DrawContext.FlushBuffer(
                        storage.VertexBuffer, storage.VertexCount,
                        storage.IndexBuffer, storage.IndexCount,
                        storage.Format, effect,
                        PrimitiveType.TriangleList, 0, storage.TriangleCount);
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
            finally
            {
                try { DrawContext.SetWorldTransform(Transform.Identity); }
                catch (Exception) { }
            }
        }

        private sealed class BufferStorage
        {
            public VertexBuffer VertexBuffer;
            public IndexBuffer IndexBuffer;
            public VertexFormat Format;
            public int VertexCount;
            public int IndexCount;
            public int TriangleCount;

            public static BufferStorage Build(MeshData m)
            {
                BufferStorage s = new BufferStorage();
                s.VertexCount = m.Positions.Count;
                s.TriangleCount = m.Triangles.Count / 3;
                s.IndexCount = s.TriangleCount * IndexTriangle.GetSizeInShortInts();

                int vertexFloats = VertexPositionNormal.GetSizeInFloats() * s.VertexCount;
                s.VertexBuffer = new VertexBuffer(vertexFloats);
                s.VertexBuffer.Map(vertexFloats);
                VertexStreamPositionNormal vs = s.VertexBuffer.GetVertexStreamPositionNormal();
                for (int i = 0; i < s.VertexCount; i++)
                {
                    vs.AddVertex(new VertexPositionNormal(m.Positions[i], m.Normals[i]));
                }
                s.VertexBuffer.Unmap();

                s.IndexBuffer = new IndexBuffer(s.IndexCount);
                s.IndexBuffer.Map(s.IndexCount);
                IndexStreamTriangle ist = s.IndexBuffer.GetIndexStreamTriangle();
                for (int t = 0; t < s.TriangleCount; t++)
                {
                    ist.AddTriangle(new IndexTriangle(m.Triangles[t * 3], m.Triangles[t * 3 + 1], m.Triangles[t * 3 + 2]));
                }
                s.IndexBuffer.Unmap();

                s.Format = new VertexFormat(VertexFormatBits.PositionNormal);
                return s;
            }
        }
    }

    // =====================================================================
    // 씬 생성기: 게임 상태 -> DrawItem 레이어
    // =====================================================================

    internal static class LaserScene
    {
        private static readonly double C = GameHost.CellFt;

        private static Color Col(int r, int g, int b)
        {
            return new Color((byte)r, (byte)g, (byte)b);
        }

        private static XYZ CellCenter(Int3 p)
        {
            return new XYZ((p.X + 0.5) * C, (p.Y + 0.5) * C, (p.Z + 0.5) * C);
        }

        private static bool Usable(LGrid g, Int3 p)
        {
            return g.InBounds(p) && g.Get(p).Type != CellType.Void;
        }

        public static void SetActiveFloor(int floor)
        {
            LaserDirectServer.ActiveFloor = floor;
        }

        public static void ClearAll()
        {
            LaserDirectServer s = LaserDirectServer.Instance;
            if (s != null) s.ClearAll();
        }

        public static void ClearBeam()
        {
            LaserDirectServer s = LaserDirectServer.Instance;
            if (s != null) s.ClearLayer("beam");
        }

        // ---------------- 바닥 (스테이지 시작 시 1회) ----------------

        public static void BuildStage(LGrid g)
        {
            LaserDirectServer s = LaserDirectServer.Instance;
            if (s == null) return;

            s.SetBounds(new XYZ(g.SizeX * C * 0.5, g.SizeY * C * 0.5, g.SizeZ * C * 0.5),
                (Math.Max(g.SizeX, g.SizeY) + g.SizeZ) * C);

            ItemBag bag = new ItemBag();
            Color dark = Col(8, 12, 26);
            Color tileA = Col(20, 52, 96);
            Color tileB = Col(14, 40, 78);
            Color tileEm = Col(0, 18, 40);
            Color none = Col(0, 0, 0);
            Color edge = Col(0, 255, 255);

            for (int z = 0; z < g.SizeZ; z++)
            {
                double t3 = z == 0 ? -1.0 : 0.5;
                for (int x = 0; x < g.SizeX; x++)
                {
                    for (int y = 0; y < g.SizeY; y++)
                    {
                        Int3 p = new Int3(x, y, z);
                        if (!Usable(g, p)) continue;

                        double x0 = x * C, y0 = y * C, z0 = z * C;
                        MeshFactory.AppendAabb(bag.Mesh(z, dark, none, 0.0, t3),
                            x0, y0, z0, x0 + C, y0 + C, z0 + 0.025 * C);
                        MeshFactory.AppendAabb(bag.Mesh(z, ((x + y) & 1) == 0 ? tileA : tileB, tileEm, 0.0, t3),
                            x0 + 0.04 * C, y0 + 0.04 * C, z0 + 0.025 * C, x0 + 0.96 * C, y0 + 0.96 * C, z0 + 0.04 * C);

                        // 윤곽선: 이웃이 사용 불가인 쪽에 네온 막대
                        MeshData em = bag.Mesh(z, edge, edge, 0.0, t3);
                        double w = 0.035 * C, zt = z0 + 0.075 * C;
                        if (!Usable(g, new Int3(x - 1, y, z))) MeshFactory.AppendAabb(em, x0, y0, z0, x0 + w, y0 + C, zt);
                        if (!Usable(g, new Int3(x + 1, y, z))) MeshFactory.AppendAabb(em, x0 + C - w, y0, z0, x0 + C, y0 + C, zt);
                        if (!Usable(g, new Int3(x, y - 1, z))) MeshFactory.AppendAabb(em, x0, y0, z0, x0 + C, y0 + w, zt);
                        if (!Usable(g, new Int3(x, y + 1, z))) MeshFactory.AppendAabb(em, x0, y0 + C - w, z0, x0 + C, y0 + C, zt);
                    }
                }
            }
            s.SetLayer("floor", bag.Items());
        }

        // ---------------- 오브젝트 (벽, 거울, 분광기, 목표, 발사점) ----------------

        public static void BuildObjects(LGrid g, LaserResult hits)
        {
            LaserDirectServer s = LaserDirectServer.Instance;
            if (s == null) return;

            ItemBag bag = new ItemBag();
            Color none = Col(0, 0, 0);

            foreach (Int3 p in g.AllPositions())
            {
                LCell cell = g.Get(p);
                double x0 = p.X * C, y0 = p.Y * C, z0 = p.Z * C;
                XYZ cc = CellCenter(p);
                int f = p.Z;

                switch (cell.Type)
                {
                    case CellType.Wall:
                        MeshFactory.AppendAabb(bag.Mesh(f, Col(70, 110, 160), Col(10, 30, 55), 0.4, 0.4),
                            x0 + 0.05 * C, y0 + 0.05 * C, z0 + 0.04 * C, x0 + 0.95 * C, y0 + 0.95 * C, z0 + 0.94 * C);
                        MeshFactory.AppendAabb(bag.Mesh(f, Col(30, 90, 130), Col(0, 120, 170), 0.0, 0.0),
                            x0 + 0.05 * C, y0 + 0.05 * C, z0 + 0.94 * C, x0 + 0.95 * C, y0 + 0.95 * C, z0 + 0.97 * C);
                        break;

                    case CellType.UnbreakableWall:
                        MeshFactory.AppendAabb(bag.Mesh(f, Col(40, 40, 58), Col(60, 0, 30), 0.0, 0.0),
                            x0 + 0.05 * C, y0 + 0.05 * C, z0 + 0.04 * C, x0 + 0.95 * C, y0 + 0.95 * C, z0 + 0.94 * C);
                        MeshFactory.AppendAabb(bag.Mesh(f, Col(255, 40, 120), Col(255, 20, 100), 0.0, 0.0),
                            x0 + 0.05 * C, y0 + 0.05 * C, z0 + 0.94 * C, x0 + 0.95 * C, y0 + 0.95 * C, z0 + 0.97 * C);
                        break;

                    case CellType.Mirror:
                    case CellType.Splitter:
                        {
                            Color front, frontEm;
                            if (cell.Type == CellType.Splitter) { front = Col(190, 90, 255); frontEm = Col(150, 40, 230); }
                            else if (cell.IsWaypoint) { front = Col(255, 210, 60); frontEm = Col(230, 160, 0); }
                            else if (cell.IsFixed) { front = Col(120, 150, 230); frontEm = Col(40, 70, 170); }
                            else { front = Col(0, 230, 255); frontEm = Col(0, 190, 230); }
                            AppendMirror(bag, f, cc, cell.Orientation, front, frontEm, Col(40, 52, 78), none, 0.25, 0.25, 0.0);
                            break;
                        }

                    case CellType.Target:
                        {
                            bool hit = hits != null && hits.TargetsHit.Contains(p);
                            Color col = hit ? Col(90, 255, 130) : Col(255, 170, 0);
                            Color em = hit ? Col(0, 210, 70) : Col(130, 60, 0);
                            MeshFactory.AppendOctahedron(bag.Mesh(f, col, em, 0.0, 0.0), cc, 0.30 * C, 0.30 * C, 0.42 * C);
                            // 받침
                            MeshFactory.AppendAabb(bag.Mesh(f, Col(30, 36, 60), none, 0.0, 0.0),
                                x0 + 0.3 * C, y0 + 0.3 * C, z0 + 0.04 * C, x0 + 0.7 * C, y0 + 0.7 * C, z0 + 0.12 * C);
                            break;
                        }

                    case CellType.Emitter:
                        {
                            Color col = Col(255, 50, 130);
                            Color em = Col(200, 20, 90);
                            MeshFactory.AppendAabb(bag.Mesh(f, col, em, 0.0, 0.0),
                                x0 + 0.22 * C, y0 + 0.22 * C, z0 + 0.2 * C, x0 + 0.78 * C, y0 + 0.78 * C, z0 + 0.8 * C);
                            Int3 d = LaserCore.Orient.HorizontalDirs[((cell.Orientation % 4) + 4) % 4];
                            double nx0 = cc.X, ny0 = cc.Y, nx1 = cc.X + d.X * 0.5 * C, ny1 = cc.Y + d.Y * 0.5 * C;
                            double h = 0.09 * C;
                            MeshFactory.AppendAabb(bag.Mesh(f, Col(255, 220, 240), Col(255, 120, 200), 0.0, 0.0),
                                Math.Min(nx0, nx1) - h, Math.Min(ny0, ny1) - h, cc.Z - h,
                                Math.Max(nx0, nx1) + h, Math.Max(ny0, ny1) + h, cc.Z + h);
                            break;
                        }
                }
            }
            s.SetLayer("objects", bag.Items());
        }

        // 거울 형상 (앞면 얇은 유리판 + 뒷면 두꺼운 판). 앞면 법선 = MirrorNormals[ori]
        private static void AppendMirror(ItemBag bag, int floor, XYZ c, int ori,
            Color front, Color frontEm, Color back, Color backEm, double frontTr, double frontTr3, double backTr)
        {
            Int3 ni = LaserCore.Orient.MirrorNormals[((ori % 12) + 12) % 12];
            XYZ n = new XYZ(ni.X, ni.Y, ni.Z).Normalize();
            XYZ u = new XYZ(-n.Y, n.X, 0).Normalize();
            XYZ v = n.CrossProduct(u);

            double hu, hv;
            if (ni.Z == 0) { hu = 0.62 * C; hv = 0.40 * C; }
            else { hu = 0.45 * C; hv = 0.60 * C; }

            MeshFactory.AppendOrientedBox(bag.Mesh(floor, back, backEm, backTr, backTr),
                c - n * (0.035 * C), u, v, n, hu, hv, 0.035 * C);
            MeshFactory.AppendOrientedBox(bag.Mesh(floor, front, frontEm, frontTr, frontTr3),
                c + n * (0.015 * C), u, v, n, hu * 0.96, hv * 0.96, 0.015 * C);
        }

        // ---------------- 커서 / 고스트 ----------------

        private static MeshData frameMesh;
        private static MeshData columnMesh;
        private static MeshData wallGhostMesh;
        private static readonly MeshData[] mirrorGhost = new MeshData[12];

        private static void EnsureCursorMeshes()
        {
            if (frameMesh != null) return;

            frameMesh = new MeshData();
            double w = 0.06 * C, z0 = 0.045 * C, z1 = 0.09 * C;
            MeshFactory.AppendAabb(frameMesh, 0, 0, z0, C, w, z1);
            MeshFactory.AppendAabb(frameMesh, 0, C - w, z0, C, C, z1);
            MeshFactory.AppendAabb(frameMesh, 0, w, z0, w, C - w, z1);
            MeshFactory.AppendAabb(frameMesh, C - w, w, z0, C, C - w, z1);

            columnMesh = new MeshData();
            MeshFactory.AppendAabb(columnMesh, 0.1 * C, 0.1 * C, 0.1 * C, 0.9 * C, 0.9 * C, 0.95 * C);

            wallGhostMesh = new MeshData();
            MeshFactory.AppendAabb(wallGhostMesh, 0.05 * C, 0.05 * C, 0.04 * C, 0.95 * C, 0.95 * C, 0.97 * C);

            for (int i = 0; i < 12; i++)
            {
                ItemBag b = new ItemBag();
                Color one = Col(0, 255, 255);
                AppendMirror(b, -1, new XYZ(0.5 * C, 0.5 * C, 0.5 * C), i, one, one, one, one, 0.0, 0.0, 0.0);
                MeshData m = new MeshData();
                foreach (DrawItem it in b.Items())
                {
                    m.Positions.AddRange(it.Mesh.Positions);
                    m.Normals.AddRange(it.Mesh.Normals);
                    int baseIdx = m.Positions.Count - it.Mesh.Positions.Count;
                    foreach (int t in it.Mesh.Triangles) m.Triangles.Add(t + baseIdx);
                }
                mirrorGhost[i] = m;
            }
        }

        // tool: 0 거울, 1 벽 배치, 2 벽 제거
        public static void BuildCursor(LGrid g, Int3 cursor, int tool, int mirrorOri)
        {
            LaserDirectServer s = LaserDirectServer.Instance;
            if (s == null) return;
            EnsureCursorMeshes();

            Transform tf = Transform.CreateTranslation(new XYZ(cursor.X * C, cursor.Y * C, cursor.Z * C));
            Color main = tool == 2 ? Col(255, 70, 70) : Col(255, 230, 60);
            List<DrawItem> list = new List<DrawItem>();

            DrawItem frame = new DrawItem();
            frame.Mesh = frameMesh; frame.Transform = tf; frame.Color = main; frame.Emissive = main;
            frame.Floor = cursor.Z;
            list.Add(frame);

            DrawItem col = new DrawItem();
            col.Mesh = columnMesh; col.Transform = tf; col.Color = main; col.Emissive = main;
            col.Transparency = 0.85; col.Floor = cursor.Z;
            list.Add(col);

            if (tool == 0)
            {
                DrawItem gh = new DrawItem();
                gh.Mesh = mirrorGhost[((mirrorOri % 12) + 12) % 12];
                gh.Transform = tf;
                gh.Color = Col(0, 255, 255); gh.Emissive = Col(0, 200, 255);
                gh.Transparency = 0.55; gh.Floor = cursor.Z;
                list.Add(gh);
            }
            else if (tool == 1)
            {
                DrawItem gh = new DrawItem();
                gh.Mesh = wallGhostMesh;
                gh.Transform = tf;
                gh.Color = Col(120, 190, 255); gh.Emissive = Col(40, 100, 200);
                gh.Transparency = 0.65; gh.Floor = cursor.Z;
                list.Add(gh);
            }

            s.SetLayer("cursor", list);
        }

        // ---------------- 레이저 ----------------

        // frac: 0~1 (경로 길이 기준으로 앞에서부터 드러나는 비율)
        public static void BuildBeam(LGrid g, LaserResult beam, double frac)
        {
            LaserDirectServer s = LaserDirectServer.Instance;
            if (s == null) return;
            if (beam == null || beam.Segments.Count == 0) { s.ClearLayer("beam"); return; }

            // 각 선분의 시작/끝 점 계산
            List<XYZ> starts = new List<XYZ>();
            List<XYZ> ends = new List<XYZ>();
            double total = 0.0;
            foreach (BeamSegment seg in beam.Segments)
            {
                XYZ d = new XYZ(seg.Dir.X, seg.Dir.Y, seg.Dir.Z);
                XYZ a = CellCenter(seg.From);
                XYZ b = CellCenter(seg.To);
                if (g.InBounds(seg.From) && g.Get(seg.From).Type == CellType.Emitter) a = a + d * (0.5 * C);
                if (seg.End == EndKind.Wall || seg.End == EndKind.MirrorBack) b = b - d * (0.5 * C);
                starts.Add(a);
                ends.Add(b);
                total += Math.Max(0.0, (b - a).DotProduct(d));
            }

            ItemBag bag = new ItemBag();
            double budget = Math.Max(0.0, Math.Min(1.0, frac)) * total;

            for (int i = 0; i < beam.Segments.Count; i++)
            {
                BeamSegment seg = beam.Segments[i];
                XYZ d = new XYZ(seg.Dir.X, seg.Dir.Y, seg.Dir.Z);
                XYZ a = starts[i];
                XYZ b = ends[i];
                double len = Math.Max(0.0, (b - a).DotProduct(d));
                if (len <= 1e-9) continue;

                double use = Math.Min(len, budget);
                budget -= use;
                if (use <= 1e-9) break;
                XYZ e = a + d * use;

                bool first = seg.ReflectionsBefore == 0;
                Color core = first ? Col(210, 255, 255) : Col(255, 210, 255);
                Color coreEm = first ? Col(140, 255, 255) : Col(255, 140, 255);
                Color glow = first ? Col(0, 220, 255) : Col(255, 0, 210);
                Color glowEm = first ? Col(0, 210, 255) : Col(255, 0, 200);

                AppendBeamBox(bag, a, e, 0.045 * C, core, coreEm, 0.0);
                AppendBeamBox(bag, a, e, 0.13 * C, glow, glowEm, 0.65);

                if (budget <= 1e-9) break;
            }
            s.SetLayer("beam", bag.Items());
        }

        // a~e 선분(축 정렬)을 두께 h 로 감싸는 상자. 층 경계마다 나누어 Floor 태그를 붙인다.
        private static void AppendBeamBox(ItemBag bag, XYZ a, XYZ e, double h, Color col, Color em, double tr)
        {
            double minX = Math.Min(a.X, e.X) - h, maxX = Math.Max(a.X, e.X) + h;
            double minY = Math.Min(a.Y, e.Y) - h, maxY = Math.Max(a.Y, e.Y) + h;
            double zLo = Math.Min(a.Z, e.Z), zHi = Math.Max(a.Z, e.Z);

            int fLo = (int)Math.Floor(zLo / C + 1e-6);
            int fHi = (int)Math.Floor((zHi - 1e-9) / C + 1e-6);
            if (fHi < fLo) fHi = fLo;

            for (int f = fLo; f <= fHi; f++)
            {
                double pz0 = Math.Max(zLo - h, f * C);
                double pz1 = Math.Min(zHi + h, (f + 1) * C);
                if (fLo == fHi) { pz0 = zLo - h; pz1 = zHi + h; }
                MeshFactory.AppendAabb(bag.Mesh(f, col, em, tr, tr), minX, minY, pz0, maxX, maxY, pz1);
            }
        }
    }
}
