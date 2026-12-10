using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace NetScope
{
    /// <summary>One map marker: all remote endpoints that geolocate to the same place.</summary>
    class Spot
    {
        public string Key;
        public double Lat, Lon;
        public string Place, CountryCode, CountryName;
        public long BytesIn, BytesOut, PktsIn, PktsOut;
        public double RateIn, RateOut;
        public DateTime Last;
        public HashSet<string> Ips = new HashSet<string>();
        public Dictionary<string, long> Hosts = new Dictionary<string, long>(), Apps = new Dictionary<string, long>(), Orgs = new Dictionary<string, long>();
        public int Flows;
        // cached arc geometry (projected units)
        public PointF[] Arc;
        public bool[] ArcBreak;
        public double ArcHomeLat = double.NaN, ArcHomeLon = double.NaN;
        public float Phase;
        public long Bytes { get { return BytesIn + BytesOut; } }
    }

    class MapView : Control
    {
        class Country
        {
            public string Code, Name;
            public GraphicsPath Path;
            public double CLat, CLon;
        }

        readonly List<Country> countries = new List<Country>();
        readonly Dictionary<string, Country> byCode = new Dictionary<string, Country>();
        public double HomeLat = 50, HomeLon = 10;
        List<Spot> spots = new List<Spot>();
        Dictionary<string, long> countryBytes = new Dictionary<string, long>();
        long maxCountry = 1;
        float zoom = 1f, panX, panY;
        Bitmap baseBmp;
        bool baseDirty = true;
        readonly Timer anim;
        Spot hover;
        Point mouse;
        bool dragging; Point dragStart; float dragPanX, dragPanY;
        readonly ContextMenuStrip menu;
        public event Action<Spot> SpotActivated;
        public event Action<double, double> HomeChanged;
        public string SelectedCountry;
        public bool ShowAllArcs;
        public bool PickMode; // setup: left-click places "This PC"

        static readonly double[] RX = { 1.0000, 0.9986, 0.9954, 0.9900, 0.9822, 0.9730, 0.9600, 0.9427, 0.9216, 0.8962, 0.8679, 0.8350, 0.7986, 0.7597, 0.7186, 0.6732, 0.6213, 0.5722, 0.5322 };
        static readonly double[] RY = { 0.0000, 0.0620, 0.1240, 0.1860, 0.2480, 0.3100, 0.3720, 0.4340, 0.4958, 0.5571, 0.6176, 0.6769, 0.7346, 0.7903, 0.8435, 0.8936, 0.9394, 0.9761, 1.0000 };

        public MapView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Ocean;
            LoadCountries();
            anim = new Timer { Interval = 50 };
            anim.Tick += (s, e) => { if (Visible && spots.Any(x => x.RateIn > 0 || x.RateOut > 0)) Invalidate(); };
            anim.Start();
            menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, Font = Theme.UI };
            menu.Items.Add("Set my location here", null, (s, e) =>
            {
                double lat, lon;
                if (Unproject(menuPoint, out lat, out lon)) { SetHome(lat, lon); if (HomeChanged != null) HomeChanged(lat, lon); }
            });
            menu.Items.Add("Reset zoom", null, (s, e) => { zoom = 1; panX = panY = 0; baseDirty = true; Invalidate(); });
        }
        Point menuPoint;

        // ------------------------------------------------------------------ projection (Robinson)

        public static void Project(double lon, double lat, out float x, out float y)
        {
            double a = Math.Min(90, Math.Abs(lat));
            int i = Math.Min(17, (int)(a / 5));
            double t = (a - i * 5) / 5;
            double X = RX[i] + (RX[i + 1] - RX[i]) * t;
            double Y = RY[i] + (RY[i + 1] - RY[i]) * t;
            x = (float)(0.8487 * X * lon * Math.PI / 180);
            y = (float)(-1.3523 * Y * Math.Sign(lat)); // screen y grows downward
        }

        static bool InverseProject(float x, float y, out double lon, out double lat)
        {
            double Y = Math.Abs(y) / 1.3523;
            lon = lat = 0;
            if (Y > 1) return false;
            int i = 0;
            while (i < 17 && RY[i + 1] < Y) i++;
            double t = (Y - RY[i]) / (RY[i + 1] - RY[i]);
            double a = (i + t) * 5;
            double X = RX[i] + (RX[i + 1] - RX[i]) * t;
            lat = y > 0 ? -a : a;
            lon = x / (0.8487 * X) * 180 / Math.PI;
            return Math.Abs(lon) <= 180;
        }

        // world extent we fit to the view (Antarctica omitted)
        const float WX = 2.6662f;
        static readonly float YTop, YBot;
        static MapView()
        {
            float x;
            Project(0, 84, out x, out YTop);
            Project(0, -57, out x, out YBot);
        }

        Matrix ViewMatrix()
        {
            float pad = Theme.S(16f);
            float w = Width - pad * 2, h = Height - pad * 2;
            float s = Math.Min(w / (WX * 2), h / (YBot - YTop)) * zoom;
            float cx = Width / 2f, cy = Height / 2f;
            var m = new Matrix();
            m.Translate(cx, cy);
            m.Scale(s, s);
            m.Translate(-(panX), -((YTop + YBot) / 2 + panY));
            return m;
        }

        float ViewScale()
        {
            float pad = Theme.S(16f);
            return Math.Min((Width - pad * 2) / (WX * 2), (Height - pad * 2) / (YBot - YTop)) * zoom;
        }

        PointF ToScreen(float x, float y)
        {
            using (var m = ViewMatrix())
            {
                var p = new[] { new PointF(x, y) };
                m.TransformPoints(p);
                return p[0];
            }
        }

        bool Unproject(Point pt, out double lat, out double lon)
        {
            using (var m = ViewMatrix())
            {
                m.Invert();
                var p = new[] { new PointF(pt.X, pt.Y) };
                m.TransformPoints(p);
                return InverseProject(p[0].X, p[0].Y, out lon, out lat);
            }
        }

        // ------------------------------------------------------------------ data

        void LoadCountries()
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream("NetScope.countries.dat"))
            using (var r = new StreamReader(s, Encoding.UTF8))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    var parts = line.Split('|');
                    if (parts.Length < 3 || parts[0] == "AQ") continue;
                    var c = new Country { Code = parts[0], Name = parts[1], Path = new GraphicsPath(FillMode.Alternate) };
                    double bestArea = -1;
                    foreach (var ring in parts[2].Split(';'))
                    {
                        var pts = ring.Split(' ');
                        var poly = new PointF[pts.Length];
                        double minX = 999, maxX = -999, minY = 999, maxY = -999, area = 0;
                        double plon = 0, plat = 0;
                        for (int i = 0; i < pts.Length; i++)
                        {
                            int comma = pts[i].IndexOf(',');
                            double lon = double.Parse(pts[i].Substring(0, comma), CultureInfo.InvariantCulture);
                            double lat = double.Parse(pts[i].Substring(comma + 1), CultureInfo.InvariantCulture);
                            float px, py; Project(lon, lat, out px, out py); poly[i] = new PointF(px, py);
                            minX = Math.Min(minX, lon); maxX = Math.Max(maxX, lon); minY = Math.Min(minY, lat); maxY = Math.Max(maxY, lat);
                            if (i > 0) area += (plon * lat - lon * plat);
                            plon = lon; plat = lat;
                        }
                        c.Path.AddPolygon(poly);
                        area = Math.Abs(area);
                        if (area > bestArea) { bestArea = area; c.CLat = (minY + maxY) / 2; c.CLon = (minX + maxX) / 2; }
                    }
                    countries.Add(c);
                    byCode[c.Code] = c;
                }
            }
        }

        public bool CountryCenter(string code, out double lat, out double lon)
        {
            Country c;
            lat = lon = 0;
            if (code == null || !byCode.TryGetValue(code, out c)) return false;
            lat = c.CLat; lon = c.CLon;
            return true;
        }

        public void SetHome(double lat, double lon)
        {
            HomeLat = lat; HomeLon = lon;
            foreach (var s in spots) s.Arc = null;
            Invalidate();
        }

        public void SetData(List<Spot> newSpots, Dictionary<string, long> perCountry)
        {
            // keep animation phase / cached arcs for spots that persist
            var old = spots.ToDictionary(s => s.Key);
            foreach (var s in newSpots)
            {
                Spot o;
                if (old.TryGetValue(s.Key, out o)) { s.Arc = o.Arc; s.ArcBreak = o.ArcBreak; s.ArcHomeLat = o.ArcHomeLat; s.ArcHomeLon = o.ArcHomeLon; s.Phase = o.Phase; }
                else s.Phase = (float)new Random(s.Key.GetHashCode()).NextDouble();
            }
            spots = newSpots;
            countryBytes = perCountry;
            maxCountry = Math.Max(1, perCountry.Count > 0 ? perCountry.Values.Max() : 1);
            if (hover != null) hover = spots.FirstOrDefault(s => s.Key == hover.Key);
            baseDirty = true;
            Invalidate();
        }

        // ------------------------------------------------------------------ rendering

        protected override void OnResize(EventArgs e) { baseDirty = true; base.OnResize(e); }

        void RenderBase()
        {
            if (Width <= 0 || Height <= 0) return;
            if (baseBmp == null || baseBmp.Width != Width || baseBmp.Height != Height)
            {
                if (baseBmp != null) baseBmp.Dispose();
                baseBmp = new Bitmap(Width, Height);
            }
            using (var g = Graphics.FromImage(baseBmp))
            using (var m = ViewMatrix())
            {
                g.Clear(Theme.Ocean);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float sc = ViewScale();

                // graticule
                using (var gp = new Pen(Color.FromArgb(0x1c, 0x1f, 0x23), 1f))
                {
                    for (int lat = -60; lat <= 80; lat += 20)
                    {
                        float x1, y1, x2, y2;
                        Project(-180, lat, out x1, out y1); Project(180, lat, out x2, out y2);
                        var p = new[] { new PointF(x1, y1), new PointF(x2, y2) };
                        m.TransformPoints(p);
                        g.DrawLine(gp, p[0], p[1]);
                    }
                    for (int lon = -180; lon <= 180; lon += 30)
                    {
                        var p = new List<PointF>();
                        for (int lat = -57; lat <= 84; lat += 3) { float x, y; Project(lon, lat, out x, out y); p.Add(new PointF(x, y)); }
                        var arr = p.ToArray();
                        m.TransformPoints(arr);
                        g.DrawLines(gp, arr);
                    }
                }

                g.Transform = m;
                using (var edge = new Pen(Theme.LandEdge, 0.8f / sc))
                using (var selEdge = new Pen(Theme.Text, 1.4f / sc))
                {
                    double logMax = Math.Log(1 + maxCountry);
                    foreach (var c in countries)
                    {
                        long b;
                        Color fill = Theme.Land;
                        if (countryBytes.TryGetValue(c.Code, out b) && b > 0)
                            fill = Theme.Mix(Theme.Mix(Theme.Land, Theme.LandHot, 0.25), Theme.LandHot, Math.Log(1 + b) / logMax);
                        using (var br = new SolidBrush(fill)) g.FillPath(br, c.Path);
                        g.DrawPath(c.Code == SelectedCountry ? selEdge : edge, c.Path);
                    }
                }
                g.ResetTransform();
            }
            baseDirty = false;
        }

        void EnsureArc(Spot s)
        {
            if (s.Arc != null && s.ArcHomeLat == HomeLat && s.ArcHomeLon == HomeLon) return;
            const int N = 64;
            double d2r = Math.PI / 180;
            double la1 = HomeLat * d2r, lo1 = HomeLon * d2r, la2 = s.Lat * d2r, lo2 = s.Lon * d2r;
            double x1 = Math.Cos(la1) * Math.Cos(lo1), y1 = Math.Cos(la1) * Math.Sin(lo1), z1 = Math.Sin(la1);
            double x2 = Math.Cos(la2) * Math.Cos(lo2), y2 = Math.Cos(la2) * Math.Sin(lo2), z2 = Math.Sin(la2);
            double dot = Math.Max(-1, Math.Min(1, x1 * x2 + y1 * y2 + z1 * z2));
            double om = Math.Acos(dot);
            var pts = new PointF[N + 1];
            var brk = new bool[N + 1];
            double prevLon = HomeLon;
            for (int i = 0; i <= N; i++)
            {
                double t = (double)i / N, a, b;
                if (om < 1e-6) { a = 1 - t; b = t; }
                else { a = Math.Sin((1 - t) * om) / Math.Sin(om); b = Math.Sin(t * om) / Math.Sin(om); }
                double x = a * x1 + b * x2, y = a * y1 + b * y2, z = a * z1 + b * z2;
                double lat = Math.Atan2(z, Math.Sqrt(x * x + y * y)) / d2r;
                double lon = Math.Atan2(y, x) / d2r;
                // Lift the arc a little so short hops are still visible as curves.
                float qx, qy; Project(lon, lat, out qx, out qy); pts[i] = new PointF(qx, qy);
                brk[i] = i > 0 && Math.Abs(lon - prevLon) > 180;
                prevLon = lon;
            }
            // add a gentle bow perpendicular to the chord
            var p0 = pts[0]; var p1 = pts[N];
            float dx = p1.X - p0.X, dy = p1.Y - p0.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len > 1e-4 && !brk.Any(v => v))
            {
                float nx = -dy / len, ny = dx / len;
                if (ny > 0) { nx = -nx; ny = -ny; } // bow upward
                float bow = Math.Min(0.35f, len * 0.18f);
                for (int i = 0; i <= N; i++)
                {
                    float t = (float)i / N;
                    float k = 4 * t * (1 - t) * bow;
                    pts[i].X += nx * k; pts[i].Y += ny * k;
                }
            }
            s.Arc = pts; s.ArcBreak = brk; s.ArcHomeLat = HomeLat; s.ArcHomeLon = HomeLon;
        }

        static float Radius(long bytes)
        {
            double kb = bytes / 1024.0;
            return Theme.S((float)Math.Min(13, 2.5 + 1.9 * Math.Log10(1 + kb)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (baseDirty || baseBmp == null) RenderBase();
            var g = e.Graphics;
            if (baseBmp != null) g.DrawImageUnscaled(baseBmp, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var now = DateTime.Now;
            double ms = Environment.TickCount;
            using (var m = ViewMatrix())
            {
                float hx, hy;
                Project(HomeLon, HomeLat, out hx, out hy);
                var home = new[] { new PointF(hx, hy) };
                m.TransformPoints(home);

                // arcs
                foreach (var s in spots.OrderBy(x => x.Last))
                {
                    double age = (now - s.Last).TotalSeconds;
                    bool active = s.RateIn > 0 || s.RateOut > 0;
                    if (!ShowAllArcs && age > 90 && hover != s) continue;
                    EnsureArc(s);
                    var pts = (PointF[])s.Arc.Clone();
                    m.TransformPoints(pts);
                    int alpha = active ? 150 : (int)Math.Max(28, 110 - age);
                    if (hover == s) alpha = 230;
                    Color lc = Theme.Mix(Theme.In, Theme.Out, s.BytesOut / (double)Math.Max(1, s.Bytes));
                    using (var pen = new Pen(Color.FromArgb(alpha, lc), hover == s ? Theme.S(1.8f) : Theme.S(1.1f)))
                        DrawPolyline(g, pen, pts, s.ArcBreak);

                    if (active)
                    {
                        // moving packets: blue travels toward you (download), amber away from you (upload)
                        DrawPackets(g, pts, s.ArcBreak, s.RateIn, Theme.In, true, ms, s.Phase);
                        DrawPackets(g, pts, s.ArcBreak, s.RateOut, Theme.Out, false, ms, s.Phase + 0.5f);
                    }
                }

                // markers
                foreach (var s in spots.OrderBy(x => x.Bytes))
                {
                    float x, y;
                    Project(s.Lon, s.Lat, out x, out y);
                    var p = new[] { new PointF(x, y) };
                    m.TransformPoints(p);
                    float r = Radius(s.Bytes);
                    double age = (now - s.Last).TotalSeconds;
                    bool active = s.RateIn > 0 || s.RateOut > 0;
                    int a = active ? 235 : age < 120 ? 170 : 110;
                    using (var b = new SolidBrush(Color.FromArgb(a, Theme.Mix(Theme.In, Theme.Out, s.BytesOut / (double)Math.Max(1, s.Bytes)))))
                        g.FillEllipse(b, p[0].X - r, p[0].Y - r, r * 2, r * 2);
                    using (var pen = new Pen(Color.FromArgb(hover == s ? 255 : 90, Theme.Text), hover == s ? Theme.S(1.5f) : 1f))
                        g.DrawEllipse(pen, p[0].X - r, p[0].Y - r, r * 2, r * 2);
                }

                // home marker
                float hr = Theme.S(5f);
                using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, home[0].X - hr / 2, home[0].Y - hr / 2, hr, hr);
                using (var pen = new Pen(Theme.Text, Theme.S(1.3f))) g.DrawEllipse(pen, home[0].X - hr * 1.6f, home[0].Y - hr * 1.6f, hr * 3.2f, hr * 3.2f);
                TextRenderer.DrawText(g, "This PC", Theme.Small, new Point((int)(home[0].X + hr * 2), (int)(home[0].Y - Theme.S(8))), Theme.Dim);
            }

            if (PickMode)
            {
                TextRenderer.DrawText(g, "Click the map to place this PC  ·  scroll to zoom", Theme.Small, new Point(Theme.S(12), Height - Theme.S(26)), Theme.Dim);
                return;
            }
            DrawLegend(g);
            if (spots.Count == 0)
                TextRenderer.DrawText(g, "Waiting for internet traffic…", Theme.UI, new Rectangle(0, Height - Theme.S(80), Width, Theme.S(24)), Theme.Dim, TextFormatFlags.HorizontalCenter);
            if (hover != null && !dragging) DrawTooltip(g, hover);
        }

        static void DrawPolyline(Graphics g, Pen pen, PointF[] pts, bool[] brk)
        {
            int start = 0;
            for (int i = 1; i <= pts.Length; i++)
            {
                if (i == pts.Length || brk[i])
                {
                    if (i - start >= 2)
                    {
                        var seg = new PointF[i - start];
                        Array.Copy(pts, start, seg, 0, seg.Length);
                        g.DrawLines(pen, seg);
                    }
                    start = i;
                }
            }
        }

        static void DrawPackets(Graphics g, PointF[] pts, bool[] brk, double rate, Color c, bool towardHome, double ms, float phase)
        {
            if (rate <= 0) return;
            int count = rate > 1e6 ? 3 : rate > 5e4 ? 2 : 1;
            float r = Theme.S(rate > 1e6 ? 2.6f : 2.1f);
            using (var b = new SolidBrush(c))
                for (int k = 0; k < count; k++)
                {
                    double t = (ms / 1600.0 + phase + (double)k / count) % 1.0;
                    if (towardHome) t = 1 - t;
                    double fi = t * (pts.Length - 1);
                    int i = (int)fi;
                    if (i >= pts.Length - 1) i = pts.Length - 2;
                    float f = (float)(fi - i);
                    if (brk[i + 1]) f = 0;
                    float x = pts[i].X + (pts[i + 1].X - pts[i].X) * f, y = pts[i].Y + (pts[i + 1].Y - pts[i].Y) * f;
                    g.FillEllipse(b, x - r, y - r, r * 2, r * 2);
                }
        }

        void DrawLegend(Graphics g)
        {
            int x = Theme.S(14), y = Height - Theme.S(52);
            int d = Theme.S(8);
            using (var bi = new SolidBrush(Theme.In)) g.FillEllipse(bi, x, y + Theme.S(4), d, d);
            TextRenderer.DrawText(g, "Received (toward you)", Theme.Small, new Point(x + Theme.S(13), y), Theme.Dim);
            y += Theme.S(17);
            using (var bo = new SolidBrush(Theme.Out)) g.FillEllipse(bo, x, y + Theme.S(4), d, d);
            TextRenderer.DrawText(g, "Sent (away from you)", Theme.Small, new Point(x + Theme.S(13), y), Theme.Dim);

            // country shading scale
            int lx = x + Theme.S(170), ly = Height - Theme.S(34), lw = Theme.S(110), lh = Theme.S(6);
            using (var lg = new LinearGradientBrush(new Rectangle(lx, ly, lw, lh), Theme.Mix(Theme.Land, Theme.LandHot, 0.25), Theme.LandHot, 0f))
                g.FillRectangle(lg, lx, ly, lw, lh);
            TextRenderer.DrawText(g, "Country traffic (log scale)", Theme.Small, new Point(lx - Theme.S(2), ly - Theme.S(18)), Theme.Dim);
        }

        void DrawTooltip(Graphics g, Spot s)
        {
            var lines = new List<KeyValuePair<string, Color>>();
            lines.Add(new KeyValuePair<string, Color>(string.IsNullOrEmpty(s.Place) ? s.CountryName : s.Place + " · " + s.CountryName, Theme.Text));
            if (s.Orgs.Count > 0) lines.Add(new KeyValuePair<string, Color>(Top(s.Orgs, 2), Theme.Dim));
            lines.Add(new KeyValuePair<string, Color>("Received " + Theme.Bytes(s.BytesIn) + " in " + Theme.Num(s.PktsIn) + " packets", Theme.In));
            lines.Add(new KeyValuePair<string, Color>("Sent " + Theme.Bytes(s.BytesOut) + " in " + Theme.Num(s.PktsOut) + " packets", Theme.Out));
            if (s.RateIn > 0 || s.RateOut > 0) lines.Add(new KeyValuePair<string, Color>("Now  ↓ " + Theme.Rate(s.RateIn) + "   ↑ " + Theme.Rate(s.RateOut), Theme.Text));
            if (s.Hosts.Count > 0) lines.Add(new KeyValuePair<string, Color>("Hosts: " + Top(s.Hosts, 3), Theme.Text));
            if (s.Apps.Count > 0) lines.Add(new KeyValuePair<string, Color>("Apps: " + Top(s.Apps, 3), Theme.Text));
            lines.Add(new KeyValuePair<string, Color>(s.Ips.Count + (s.Ips.Count == 1 ? " address · " : " addresses · ") + s.Flows + (s.Flows == 1 ? " connection" : " connections") + " · last " + Theme.Ago(s.Last), Theme.Dim));
            lines.Add(new KeyValuePair<string, Color>("Double-click to list connections", Theme.Faint));

            int pad = Theme.S(9), lh = Theme.S(18);
            int w = 0;
            foreach (var l in lines) w = Math.Max(w, TextRenderer.MeasureText(l.Key, Theme.UI).Width);
            w = Math.Min(w, Theme.S(420)) + pad * 2;
            int h = lines.Count * lh + pad * 2;
            int x = mouse.X + Theme.S(16), y = mouse.Y + Theme.S(12);
            if (x + w > Width - 4) x = mouse.X - w - Theme.S(12);
            if (y + h > Height - 4) y = Height - h - 4;
            g.SmoothingMode = SmoothingMode.None;
            using (var b = new SolidBrush(Color.FromArgb(245, Theme.Header))) g.FillRectangle(b, x, y, w, h);
            using (var p = new Pen(Theme.Line)) g.DrawRectangle(p, x, y, w - 1, h - 1);
            for (int i = 0; i < lines.Count; i++)
                TextRenderer.DrawText(g, lines[i].Key, i == 0 ? Theme.UIBold : Theme.UI, new Rectangle(x + pad, y + pad + i * lh, w - pad * 2, lh), lines[i].Value, Theme.Cell);
        }

        static string Top(Dictionary<string, long> d, int n)
        {
            var top = d.OrderByDescending(kv => kv.Value).Take(n).Select(kv => kv.Key).ToList();
            return string.Join(", ", top) + (d.Count > n ? " +" + (d.Count - n) : "");
        }

        // ------------------------------------------------------------------ interaction

        Spot HitTest(Point pt)
        {
            Spot best = null;
            double bestD = double.MaxValue;
            using (var m = ViewMatrix())
                foreach (var s in spots)
                {
                    float x, y;
                    Project(s.Lon, s.Lat, out x, out y);
                    var p = new[] { new PointF(x, y) };
                    m.TransformPoints(p);
                    double d = Math.Sqrt((p[0].X - pt.X) * (p[0].X - pt.X) + (p[0].Y - pt.Y) * (p[0].Y - pt.Y));
                    if (d <= Radius(s.Bytes) + Theme.S(5) && d < bestD) { bestD = d; best = s; }
                }
            return best;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            mouse = e.Location;
            if (dragging)
            {
                float s = ViewScale();
                panX = dragPanX - (e.X - dragStart.X) / s;
                panY = dragPanY - (e.Y - dragStart.Y) / s;
                ClampPan();
                baseDirty = true;
                Invalidate();
                return;
            }
            var h = HitTest(e.Location);
            if (h != hover || h != null) { hover = h; Invalidate(); }
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; dragPanX = panX; dragPanY = panY; }
            if (e.Button == MouseButtons.Right) { menuPoint = e.Location; menu.Show(this, e.Location); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (PickMode && dragging && Math.Abs(e.X - dragStart.X) + Math.Abs(e.Y - dragStart.Y) < 5)
            {
                double lat, lon;
                if (Unproject(e.Location, out lat, out lon)) { SetHome(lat, lon); if (HomeChanged != null) HomeChanged(lat, lon); }
            }
            dragging = false; Cursor = Cursors.Default; base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            var h = HitTest(e.Location);
            if (h != null && SpotActivated != null) SpotActivated(h);
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            float before = ViewScale();
            float nz = Math.Max(1f, Math.Min(12f, zoom * (e.Delta > 0 ? 1.25f : 0.8f)));
            if (nz == zoom) return;
            // zoom around the cursor
            float cx = Width / 2f, cy = Height / 2f;
            float wx = (e.X - cx) / before + panX, wy = (e.Y - cy) / before + panY;
            zoom = nz;
            float after = ViewScale();
            panX = wx - (e.X - cx) / after;
            panY = wy - (e.Y - cy) / after;
            ClampPan();
            baseDirty = true;
            Invalidate();
            base.OnMouseWheel(e);
        }

        void ClampPan()
        {
            float lim = (1 - 1 / zoom);
            panX = Math.Max(-WX * lim, Math.Min(WX * lim, panX));
            float hy = (YBot - YTop) / 2 * lim;
            panY = Math.Max(-hy, Math.Min(hy, panY));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); if (baseBmp != null) baseBmp.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
