using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

namespace RevitGomokuAddin
{
    // ======================================================================
    // 메시 데이터 (CPU 쪽). 같은 MeshData를 여러 DrawItem이 공유하며, GPU 버퍼는 렌더 스레드에서 한 번만 생성.
    // ======================================================================
    public sealed class MeshData
    {
        public readonly List<XYZ> Positions = new List<XYZ>();
        public readonly List<XYZ> Normals = new List<XYZ>();
        public readonly List<int> Triangles = new List<int>();

        internal object GpuCache;   // 렌더 스레드 전용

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

        /// <summary>바깥에서 볼 때 반시계 방향(a,b,c,d)인 사각형.</summary>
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
    }

    public static class MeshFactory
    {
        /// <summary>XY 중심 (cx,cy), 반폭 hx/hy, Z축 회전 ang, 높이 z0~z1 인 직육면체.</summary>
        public static MeshData Box(double cx, double cy, double hx, double hy, double ang, double z0, double z1)
        {
            var m = new MeshData();
            AppendBox(m, cx, cy, hx, hy, ang, z0, z1);
            return m;
        }

        public static void AppendBox(MeshData m, double cx, double cy, double hx, double hy, double ang,
                                     double z0, double z1)
        {
            double ca = Math.Cos(ang);
            double sa = Math.Sin(ang);
            Func<double, double, double, XYZ> P = (x, y, z) =>
                new XYZ(cx + x * ca - y * sa, cy + x * sa + y * ca, z);

            XYZ b0 = P(-hx, -hy, z0);
            XYZ b1 = P(hx, -hy, z0);
            XYZ b2 = P(hx, hy, z0);
            XYZ b3 = P(-hx, hy, z0);
            XYZ t0 = P(-hx, -hy, z1);
            XYZ t1 = P(hx, -hy, z1);
            XYZ t2 = P(hx, hy, z1);
            XYZ t3 = P(-hx, hy, z1);

            m.AddQuad(b0, b3, b2, b1);   // 아래
            m.AddQuad(t0, t1, t2, t3);   // 위
            m.AddQuad(b0, b1, t1, t0);   // -Y
            m.AddQuad(b1, b2, t2, t1);   // +X
            m.AddQuad(b2, b3, t3, t2);   // +Y
            m.AddQuad(b3, b0, t0, t3);   // -X
        }

        /// <summary>원기둥 (중심 원점, 높이 z0~z1).</summary>
        public static MeshData Cylinder(double r, double z0, double z1, int seg)
        {
            var m = new MeshData();
            for (int j = 0; j < seg; j++)
            {
                int j2 = (j + 1) % seg;
                double a0 = 2 * Math.PI * j / seg;
                double a1 = 2 * Math.PI * j2 / seg;
                XYZ p0 = new XYZ(r * Math.Cos(a0), r * Math.Sin(a0), z0);
                XYZ p1 = new XYZ(r * Math.Cos(a1), r * Math.Sin(a1), z0);
                XYZ q1 = new XYZ(r * Math.Cos(a1), r * Math.Sin(a1), z1);
                XYZ q0 = new XYZ(r * Math.Cos(a0), r * Math.Sin(a0), z1);

                // 옆면 (법선 = 바깥 방향)
                XYZ n0 = new XYZ(Math.Cos(a0), Math.Sin(a0), 0);
                XYZ n1 = new XYZ(Math.Cos(a1), Math.Sin(a1), 0);
                int i0 = m.AddVertex(p0, n0);
                int i1 = m.AddVertex(p1, n1);
                int i2 = m.AddVertex(q1, n1);
                int i3 = m.AddVertex(q0, n0);
                m.AddTri(i0, i1, i2);
                m.AddTri(i0, i2, i3);

                // 윗면, 아랫면 부채꼴
                int tc = m.AddVertex(new XYZ(0, 0, z1), XYZ.BasisZ);
                int t0 = m.AddVertex(q0, XYZ.BasisZ);
                int t1 = m.AddVertex(q1, XYZ.BasisZ);
                m.AddTri(tc, t0, t1);

                int bc = m.AddVertex(new XYZ(0, 0, z0), XYZ.BasisZ.Negate());
                int bb0 = m.AddVertex(p0, XYZ.BasisZ.Negate());
                int bb1 = m.AddVertex(p1, XYZ.BasisZ.Negate());
                m.AddTri(bc, bb1, bb0);
            }
            return m;
        }

        /// <summary>돌 모양: 위아래 대칭인 양면 볼록 렌즈. 아래 꼭짓점 z=0, 전체 두께 h, 반지름 r.</summary>
        public static MeshData StoneCap(double r, double h, int seg, int rings)
        {
            var m = new MeshData();

            double H = h / 2.0;
            double c = (H * H - r * r) / (2.0 * H);
            double R = Math.Sqrt(r * r + c * c);
            double phi1 = Math.Atan2(0.0 - c, r);
            double phi2 = Math.PI / 2.0;

            var top = new int[rings + 1][];
            var bot = new int[rings + 1][];
            for (int i = 0; i <= rings; i++)
            {
                double th = phi1 + (phi2 - phi1) * i / rings;
                double rho = R * Math.Cos(th);
                double zt = H + c + R * Math.Sin(th);
                top[i] = new int[seg];
                bot[i] = new int[seg];
                for (int j = 0; j < seg; j++)
                {
                    double a = 2 * Math.PI * j / seg;
                    double cosA = Math.Cos(a);
                    double sinA = Math.Sin(a);
                    top[i][j] = m.AddVertex(
                        new XYZ(rho * cosA, rho * sinA, zt),
                        new XYZ(Math.Cos(th) * cosA, Math.Cos(th) * sinA, Math.Sin(th)));
                    bot[i][j] = m.AddVertex(
                        new XYZ(rho * cosA, rho * sinA, h - zt),
                        new XYZ(Math.Cos(th) * cosA, Math.Cos(th) * sinA, -Math.Sin(th)));
                }
            }

            for (int i = 0; i < rings; i++)
            {
                for (int j = 0; j < seg; j++)
                {
                    int j2 = (j + 1) % seg;
                    m.AddTri(top[i][j], top[i][j2], top[i + 1][j2]);
                    m.AddTri(top[i][j], top[i + 1][j2], top[i + 1][j]);
                    m.AddTri(bot[i][j], bot[i + 1][j2], bot[i][j2]);
                    m.AddTri(bot[i][j], bot[i + 1][j], bot[i + 1][j2]);
                }
            }
            return m;
        }

        /// <summary>X 표시 (금수/불가 위치). size=전체 길이, thick=선 굵기, height=높이.</summary>
        public static MeshData XMark(double size, double thick, double height)
        {
            var m = new MeshData();
            AppendBox(m, 0, 0, size / 2, thick / 2, Math.PI / 4, 0, height);
            AppendBox(m, 0, 0, size / 2, thick / 2, -Math.PI / 4, 0, height);
            return m;
        }
    }

    /// <summary>화면에 그릴 메시 1개. Transform/Color 등은 메인 스레드에서 갱신 (참조 교체는 원자적).</summary>
    public sealed class DrawItem
    {
        public MeshData Mesh;
        public Transform Transform = Transform.Identity;
        public Color Color = new Color(255, 255, 255);
        public Color Emissive = new Color(0, 0, 0);
        public double Transparency;             // 0 불투명 ~ 1 투명

        internal EffectInstance Effect;         // 렌더 스레드 전용 캐시
    }

    // ======================================================================
    // IDirectContext3DServer: 레이어(이름별 DrawItem 목록)를 GPU로 그린다. 트랜잭션/요소 생성 없음.
    // ======================================================================
    public sealed class GomokuDirectServer : IDirectContext3DServer
    {
        public static readonly Guid ServerGuid = new Guid("0f6c1c2a-6b0f-4a56-9d0e-6a3f7f0a9b11");
        public static GomokuDirectServer Instance { get; private set; }

        private readonly object _lock = new object();
        private readonly Dictionary<string, List<DrawItem>> _layers = new Dictionary<string, List<DrawItem>>();
        private XYZ _center = XYZ.Zero;
        private double _radius = 60.0;

        // ---------------- 등록 ----------------

        public static void Register()
        {
            if (Instance != null) return;

            var server = new GomokuDirectServer();
            try
            {
                ExternalService service = ExternalServiceRegistry.GetService(
                    ExternalServices.BuiltInExternalServices.DirectContext3DService);
                service.AddServer(server);

                var multi = service as MultiServerService;
                if (multi != null)
                {
                    IList<Guid> ids = multi.GetActiveServerIds();
                    ids.Add(server.GetServerId());
                    multi.SetActiveServers(ids);
                }

                Instance = server;
                GomokuLog.Write("DirectContext3D 서버 등록 완료");
            }
            catch (Exception ex)
            {
                GomokuLog.Write("DirectContext3D 서버 등록 실패: " + ex);
                throw;
            }
        }

        public static void Unregister()
        {
            if (Instance == null) return;

            ExternalService service = ExternalServiceRegistry.GetService(
                ExternalServices.BuiltInExternalServices.DirectContext3DService);
            service.RemoveServer(Instance.GetServerId());
            Instance = null;
        }

        // ---------------- 레이어 API (메인 스레드에서 호출) ----------------

        public void SetLayer(string name, IList<DrawItem> items)
        {
            lock (_lock)
            {
                if (items == null || items.Count == 0) _layers.Remove(name);
                else _layers[name] = new List<DrawItem>(items);
            }
        }

        public void ClearLayer(string name)
        {
            lock (_lock)
            {
                _layers.Remove(name);
            }
        }

        public void ClearAll()
        {
            lock (_lock)
            {
                _layers.Clear();
            }
        }

        /// <summary>렌더링 영역(컬링용 경계 상자). 판 중심과 반경(ft).</summary>
        public void SetBounds(XYZ center, double radiusFt)
        {
            lock (_lock)
            {
                _center = center;
                _radius = radiusFt;
            }
        }

        // ---------------- IDirectContext3DServer ----------------

        public Guid GetServerId()
        {
            return ServerGuid;
        }

        public string GetVendorId()
        {
            return "GOMK";
        }

        public ExternalServiceId GetServiceId()
        {
            return ExternalServices.BuiltInExternalServices.DirectContext3DService;
        }

        public string GetName()
        {
            return "Gomoku DirectContext3D Server";
        }

        public string GetDescription()
        {
            return "Gomoku hover preview, forbidden markers and table flip meshes.";
        }

        public string GetApplicationId()
        {
            return "";
        }

        public string GetSourceId()
        {
            return "";
        }

        public bool UsesHandles()
        {
            return false;
        }

        public bool CanExecute(View dBView)
        {
            return true;
        }

        public Outline GetBoundingBox(View dBView)
        {
            lock (_lock)
            {
                XYZ r = new XYZ(_radius, _radius, _radius);
                return new Outline(_center - r, _center + r);
            }
        }

        public bool UseInTransparentPass(View dBView)
        {
            return true;
        }

        /// <summary>항목이 있는 상태로 RenderScene 이 호출된 횟수 (진단용).</summary>
        public int RenderCount;

        private int _logCount;
        private int _errorLogCount;

        public void RenderScene(View dBView, DisplayStyle displayStyle)
        {
            List<DrawItem> items;
            lock (_lock)
            {
                items = _layers.Values.SelectMany(l => l).ToList();
            }
            if (items.Count == 0) return;

            RenderCount++;

            bool transparentPass = false;
            try
            {
                transparentPass = DrawContext.IsTransparentPass();
            }
            catch (Exception)
            {
            }

            if (_logCount < 4)
            {
                _logCount++;
                GomokuLog.Write("RenderScene: view=" + dBView.Name + " transparentPass=" + transparentPass
                    + " items=" + items.Count);
            }

            try
            {
                foreach (DrawItem it in items)
                {
                    if (it.Mesh == null || it.Mesh.Triangles.Count == 0) continue;
                    bool isTransparent = it.Transparency > 0.001;
                    if (isTransparent != transparentPass) continue;

                    var storage = it.Mesh.GpuCache as BufferStorage;
                    if (storage == null)
                    {
                        storage = BufferStorage.Build(it.Mesh);
                        it.Mesh.GpuCache = storage;
                    }

                    EffectInstance effect = it.Effect;
                    if (effect == null)
                    {
                        effect = new EffectInstance(VertexFormatBits.PositionNormal);
                        effect.SetColor(it.Color);
                        effect.SetEmissiveColor(it.Emissive);
                        effect.SetTransparency(it.Transparency);
                        it.Effect = effect;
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
                if (_errorLogCount < 3)
                {
                    _errorLogCount++;
                    GomokuLog.Write("RenderScene 오류: " + ex);
                }
            }
            finally
            {
                try
                {
                    DrawContext.SetWorldTransform(Transform.Identity);
                }
                catch (Exception)
                {
                }
            }
        }

        // ---------------- GPU 버퍼 ----------------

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
                var s = new BufferStorage();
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
}
