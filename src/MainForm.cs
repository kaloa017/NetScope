using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace NetScope
{
    class MainForm : Form
    {
        readonly GeoService geo;
        readonly Aggregator agg;
        readonly RawCapture cap;
        readonly Enricher enr;
        readonly EtwNetwork etw;

        Panel top, banner, status, content;
        TextBox filterBox;
        FlatButton freezeBtn, exportBtn, menuBtn, bannerBtn;
        Label bannerText;
        readonly List<FlatButton> tabs = new List<FlatButton>();
        readonly List<Control> pages = new List<Control>();
        int page;

        MapView map;
        Grid mapCountries, connGrid, countryGrid, appGrid, catGrid;
        Panel detail;
        Flow detailFlow;
        System.Windows.Forms.Timer tick;
        bool frozen;
        List<Flow> lastFlows = new List<Flow>();
        Action bannerAction;
        string bannerKind;
        bool showLocal = true;
        string settingsPath;
        bool downloading;

        static readonly Dictionary<string, Color> CatColors = new Dictionary<string, Color>
        {
            {Classifier.Web, Color.FromArgb(0x5f,0x9e,0xd6)}, {Classifier.Streaming, Color.FromArgb(0xc8,0x6b,0x9e)},
            {Classifier.Gaming, Color.FromArgb(0x8a,0xbb,0x5a)}, {Classifier.Comms, Color.FromArgb(0x4f,0xb8,0xae)},
            {Classifier.System, Color.FromArgb(0x8f,0x98,0xa3)}, {Classifier.Telemetry, Color.FromArgb(0xd0,0x6a,0x5a)},
            {Classifier.Cloud, Color.FromArgb(0x7a,0x8c,0xd8)}, {Classifier.Social, Color.FromArgb(0xb0,0x82,0xd0)},
            {Classifier.AI, Color.FromArgb(0xd9,0x93,0x6a)}, {Classifier.Email, Color.FromArgb(0xc9,0xb2,0x5c)},
            {Classifier.Dns, Color.FromArgb(0x6f,0x7f,0x8f)}, {Classifier.Remote, Color.FromArgb(0xd4,0x84,0x4b)},
            {Classifier.Vpn, Color.FromArgb(0x5c,0xa0,0x7a)}, {Classifier.Files, Color.FromArgb(0xa8,0x9a,0x6b)},
            {Classifier.Local, Color.FromArgb(0x5d,0x66,0x70)}, {Classifier.Dev, Color.FromArgb(0x9b,0xb0,0x4f)},
            {Classifier.Security, Color.FromArgb(0x6a,0xa8,0xc0)}, {Classifier.Other, Color.FromArgb(0x55,0x5d,0x66)},
        };

        readonly bool justUpdated;
        bool restartAfterClose, updateBusy;
        DateTime lastUpdateCheck = DateTime.MinValue;

        public MainForm(bool justUpdated)
        {
            this.justUpdated = justUpdated;
            Theme.Init(this);
            Text = "NetScope";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Theme.S(1320), Theme.S(820));
            MinimumSize = new Size(Theme.S(900), Theme.S(560));
            DoubleBuffered = true;
            Icon = MakeIcon();

            geo = new GeoService(Program.DataDir);
            agg = new Aggregator(geo);
            cap = new RawCapture(agg);
            etw = new EtwNetwork(cap.IsLocal);
            enr = new Enricher(agg, etw);

            BuildUi();
            LoadSettings();

            cap.Start();
            etw.Start();
            AppDomain.CurrentDomain.ProcessExit += (s, e) => etw.Stop();
            enr.Start();

            tick = new System.Windows.Forms.Timer { Interval = 1000 };
            tick.Tick += (s, e) => OnTick();
            tick.Start();
            ShowPage(0);
            CheckBanners();
            Shown += (s, e) =>
            {
                if (!setupDone) BeginInvoke((Action)RunSetup);
                else if (justUpdated)
                    ShowBanner("updated", "NetScope was updated to " + Updater.CurrentText + ".", "What's new",
                        () => OpenUrl("https://github.com/" + Updater.Repo + "/releases/tag/v" + Updater.CurrentText));
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.UseDarkTitleBar(Handle);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            tick.Stop();
            cap.StopAll();
            enr.Stop();
            etw.Stop();
            // A downloaded update is swapped in on exit, so the next start runs the new version.
            if (Updater.Staged != null && Updater.Apply() && restartAfterClose) Updater.Relaunch("--updated");
            base.OnFormClosing(e);
        }

        static Icon MakeIcon()
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(Theme.Bg)) g.FillEllipse(b, 1, 1, 30, 30);
                using (var p = new Pen(Theme.In, 2.4f)) g.DrawEllipse(p, 3, 3, 26, 26);
                using (var p = new Pen(Theme.Out, 2.4f)) g.DrawArc(p, 9, 9, 14, 14, 200, 230);
                using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, 13.5f, 13.5f, 5, 5);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        // =================================================================== layout

        void BuildUi()
        {
            SuspendLayout();
            content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            status = new DoubleBufferedPanel { Dock = DockStyle.Bottom, Height = Theme.S(30), BackColor = Theme.Header };
            status.Paint += PaintStatus;
            banner = new Panel { Dock = DockStyle.Top, Height = Theme.S(34), BackColor = Color.FromArgb(0x2a, 0x26, 0x1c), Visible = false };
            bannerText = new Label { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Theme.Warn, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Theme.S(12), 0, 0, 0), Font = Theme.UI };
            bannerBtn = new FlatButton("Fix") { Dock = DockStyle.Right, Width = Theme.S(180), ForeColor = Theme.Warn };
            bannerBtn.Click += (s, e) => { if (bannerAction != null) bannerAction(); };
            var bannerClose = new FlatButton("Dismiss") { Dock = DockStyle.Right, Width = Theme.S(80), ForeColor = Theme.Dim };
            bannerClose.Click += (s, e) => { banner.Visible = false; bannerKind = "dismissed:" + bannerKind; };
            banner.Controls.Add(bannerText);
            banner.Controls.Add(bannerBtn);
            banner.Controls.Add(bannerClose);

            top = new DoubleBufferedPanel { Dock = DockStyle.Top, Height = Theme.S(46), BackColor = Theme.Header };
            top.Paint += (s, e) =>
            {
                TextRenderer.DrawText(e.Graphics, "NetScope", Theme.Title, new Rectangle(Theme.S(16), 0, Theme.S(110), top.Height), Theme.Text, TextFormatFlags.VerticalCenter);
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, 0, top.Height - 1, top.Width, top.Height - 1);
            };
            int x = Theme.S(118);
            string[] names = { "Map", "Connections", "Countries", "Apps", "Categories" };
            for (int i = 0; i < names.Length; i++)
            {
                var b = new FlatButton(names[i]) { Underline = true, Height = top.Height - 1, Top = 0, Left = x };
                b.FitWidth(12);
                int idx = i;
                b.Click += (s, e) => ShowPage(idx);
                top.Controls.Add(b);
                tabs.Add(b);
                x += b.Width;
            }

            menuBtn = new FlatButton("Options") { Anchor = AnchorStyles.Top | AnchorStyles.Right, Height = Theme.S(28), Top = Theme.S(9) };
            menuBtn.FitWidth(12);
            exportBtn = new FlatButton("Export CSV") { Anchor = AnchorStyles.Top | AnchorStyles.Right, Height = Theme.S(28), Top = Theme.S(9) };
            exportBtn.FitWidth(12);
            freezeBtn = new FlatButton("Freeze view") { Anchor = AnchorStyles.Top | AnchorStyles.Right, Height = Theme.S(28), Top = Theme.S(9) };
            freezeBtn.FitWidth(12);
            filterBox = new TextBox
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Right, Width = Theme.S(300), BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Panel, ForeColor = Theme.Text, Font = Theme.UI, Top = Theme.S(11)
            };
            var rightSide = new Control[] { menuBtn, exportBtn, freezeBtn, filterBox };
            foreach (var c in rightSide) { c.Anchor = AnchorStyles.Top | AnchorStyles.Left; top.Controls.Add(c); }
            top.Resize += (s, e) =>
            {
                int rx = top.ClientSize.Width - Theme.S(14);
                foreach (var c in rightSide) { rx -= c.Width; c.Left = rx; rx -= Theme.S(8); }
            };
            filterBox.HandleCreated += (s, e) => Native.SendMessage(filterBox.Handle, 0x1501, (IntPtr)1, "Filter: text, or app: country: cat: proto: host:");
            filterBox.TextChanged += (s, e) => { if (!frozen) RefreshViews(lastFlows); };
            filterBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) filterBox.Text = ""; };
            freezeBtn.Click += (s, e) =>
            {
                frozen = !frozen;
                freezeBtn.Active = frozen;
                freezeBtn.Text = frozen ? "Frozen" : "Freeze view";
                freezeBtn.Invalidate();
            };
            exportBtn.Click += (s, e) => ExportCsv();
            var menu = BuildMenu();
            menuBtn.Click += (s, e) => menu.Show(menuBtn, new Point(menuBtn.Width - menu.Width, menuBtn.Height));

            // ---- Map page
            var mapPage = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            map = new MapView { Dock = DockStyle.Fill };
            map.SpotActivated += s => { filterBox.Text = "loc:" + s.Key; ShowPage(1); };
            map.HomeChanged += (lat, lon) => SaveSettings();
            var side = new Panel { Dock = DockStyle.Right, Width = Theme.S(340), BackColor = Theme.Panel };
            var sideHead = new Label { Dock = DockStyle.Top, Height = Theme.S(30), Text = "Countries", ForeColor = Theme.Dim, Font = Theme.UIBold, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Theme.S(8), 0, 0, 0), BackColor = Theme.Panel };
            mapCountries = new Grid { Dock = DockStyle.Fill, EmptyText = "No countries yet" };
            mapCountries.Columns.Add(new GridColumn("Country", 120, null, r => ((Totals)r).Label) { Fill = true, AscFirst = true, Paint = PaintCountryCell });
            mapCountries.Columns.Add(new GridColumn("Received", 74, r => Theme.Bytes(((Totals)r).BytesIn), r => ((Totals)r).BytesIn) { Right = true, Color = r => Theme.In });
            mapCountries.Columns.Add(new GridColumn("Sent", 70, r => Theme.Bytes(((Totals)r).BytesOut), r => ((Totals)r).BytesOut) { Right = true, Color = r => Theme.Out });
            mapCountries.SortCol = 1;
            mapCountries.SelectionChanged += r => { map.SelectedCountry = r != null ? ((Totals)r).Key : null; map.SetData(lastSpots, lastCountryBytes); };
            mapCountries.RowActivated += r => { filterBox.Text = "country:" + ((Totals)r).Key; ShowPage(1); };
            var divider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Line };
            side.Controls.Add(mapCountries);
            side.Controls.Add(sideHead);
            side.Controls.Add(divider);
            mapPage.Controls.Add(map);
            mapPage.Controls.Add(side);
            pages.Add(mapPage);

            // ---- Connections page
            var connPage = new Panel { Dock = DockStyle.Fill };
            connGrid = new Grid { Dock = DockStyle.Fill, EmptyText = "No connections match" };
            BuildConnColumns();
            detail = new DoubleBufferedPanel { Dock = DockStyle.Bottom, Height = Theme.S(84), BackColor = Theme.Header };
            detail.Paint += PaintDetail;
            connGrid.SelectionChanged += r => { detailFlow = r as Flow; detail.Invalidate(); };
            connPage.Controls.Add(connGrid);
            connPage.Controls.Add(detail);
            pages.Add(connPage);

            // ---- Countries page
            countryGrid = new Grid { Dock = DockStyle.Fill };
            countryGrid.Columns.Add(new GridColumn("Country", 200, null, r => ((Totals)r).Label) { AscFirst = true, Paint = PaintCountryCell });
            AddTotalsColumns(countryGrid, "Addresses");
            countryGrid.Columns.Add(new GridColumn("Top apps", 220, r => ((Totals)r).TopSub(3), null) { Fill = true, Color = r => Theme.Dim });
            countryGrid.RowActivated += r => { filterBox.Text = "country:" + ((Totals)r).Key; ShowPage(1); };
            pages.Add(countryGrid);

            // ---- Apps page
            appGrid = new Grid { Dock = DockStyle.Fill };
            appGrid.Columns.Add(new GridColumn("Application", 230, null, r => ((Totals)r).Label) { AscFirst = true, Paint = (g, rc, r) => Grid.PaintIconText(g, rc, ((Totals)r).Icon, ((Totals)r).Label, Theme.Text, Theme.UI) });
            AddTotalsColumns(appGrid, "Countries");
            appGrid.Columns.Add(new GridColumn("Mostly", 220, r => ((Totals)r).TopSub(2), null) { Fill = true, Color = r => Theme.Dim });
            appGrid.RowActivated += r => { filterBox.Text = "app:" + Quote(((Totals)r).Key); ShowPage(1); };
            pages.Add(appGrid);

            // ---- Categories page
            catGrid = new Grid { Dock = DockStyle.Fill };
            catGrid.Columns.Add(new GridColumn("Category", 200, null, r => ((Totals)r).Label) { AscFirst = true, Paint = (g, rc, r) => PaintCategory(g, rc, ((Totals)r).Label) });
            AddTotalsColumns(catGrid, "Addresses");
            catGrid.Columns.Add(new GridColumn("Top apps", 220, r => ((Totals)r).TopSub(3), null) { Fill = true, Color = r => Theme.Dim });
            catGrid.RowActivated += r => { filterBox.Text = "cat:" + Quote(((Totals)r).Key); ShowPage(1); };
            pages.Add(catGrid);

            foreach (var p in pages) { p.Visible = false; content.Controls.Add(p); }

            Controls.Add(content);
            Controls.Add(banner);
            Controls.Add(top);
            Controls.Add(status);
            ResumeLayout();
        }

        static string Quote(string s) { return s.Contains(" ") ? "\"" + s + "\"" : s; }

        void BuildConnColumns()
        {
            var g = connGrid;
            g.Columns.Add(new GridColumn("", 26, null, r => (int)((Flow)r).Initiator) { Paint = PaintDirection });
            g.Columns.Add(new GridColumn("App", 170, null, r => ((Flow)r).AppName) { AscFirst = true, Paint = (gr, rc, r) => { var f = (Flow)r; Grid.PaintIconText(gr, rc, f.Proc != null ? f.Proc.Icon : null, f.Proc != null ? f.Proc.Display : f.AppName, f.Proc != null ? Theme.Text : Theme.Faint, Theme.UI); } });
            g.Columns.Add(new GridColumn("Host", 220, r => ((Flow)r).Host ?? "—", r => ((Flow)r).HostOrIp) { Fill = true, AscFirst = true, Color = r => ((Flow)r).Host == null ? Theme.Faint : (Color?)null });
            g.Columns.Add(new GridColumn("Remote address", 190, r => ((Flow)r).RemoteEndpoint, r => ((Flow)r).RemoteEndpoint) { AscFirst = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Protocol", 86, r => ((Flow)r).Service, r => ((Flow)r).Service) { AscFirst = true });
            g.Columns.Add(new GridColumn("Category", 150, null, r => ((Flow)r).Category ?? "") { AscFirst = true, Paint = (gr, rc, r) => PaintCategory(gr, rc, ((Flow)r).Category) });
            g.Columns.Add(new GridColumn("Country", 140, null, r => ((Flow)r).Geo.CountryName) { AscFirst = true, Paint = (gr, rc, r) => PaintCountry(gr, rc, ((Flow)r).Geo.CountryCode, ((Flow)r).Geo.CountryName) });
            g.Columns.Add(new GridColumn("City", 120, r => ((Flow)r).Geo.City, r => ((Flow)r).Geo.City) { AscFirst = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Network", 160, r => ((Flow)r).Asn != null ? ((Flow)r).Asn.Org : "", r => ((Flow)r).Asn != null ? ((Flow)r).Asn.Org : "") { AscFirst = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Received", 78, r => Theme.Bytes(((Flow)r).BytesIn), r => ((Flow)r).BytesIn) { Right = true });
            g.Columns.Add(new GridColumn("Sent", 78, r => Theme.Bytes(((Flow)r).BytesOut), r => ((Flow)r).BytesOut) { Right = true });
            g.Columns.Add(new GridColumn("Packets in/out", 104, r => Theme.Num(((Flow)r).PktsIn) + " / " + Theme.Num(((Flow)r).PktsOut), r => ((Flow)r).Packets) { Right = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Rate", 80, r => { var f = (Flow)r; double t = f.RateIn + f.RateOut; return t > 0 ? Theme.Rate(t) : ""; }, r => ((Flow)r).RateIn + ((Flow)r).RateOut) { Right = true, Color = r => Theme.Ok });
            g.Columns.Add(new GridColumn("Last", 54, r => Theme.Ago(((Flow)r).Last), r => ((Flow)r).Last) { Right = true, Color = r => Theme.Dim });
            g.SortCol = g.Columns.Count - 1;
            g.SortDesc = true;
        }

        void AddTotalsColumns(Grid g, string distinctTitle)
        {
            g.Columns.Add(new GridColumn("Connections", 96, r => Theme.Num(((Totals)r).Flows), r => ((Totals)r).Flows) { Right = true });
            g.Columns.Add(new GridColumn(distinctTitle, 84, r => Theme.Num(((Totals)r).Distinct.Count), r => ((Totals)r).Distinct.Count) { Right = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Received", 90, r => Theme.Bytes(((Totals)r).BytesIn), r => ((Totals)r).BytesIn) { Right = true, Color = r => Theme.In });
            g.Columns.Add(new GridColumn("Sent", 90, r => Theme.Bytes(((Totals)r).BytesOut), r => ((Totals)r).BytesOut) { Right = true, Color = r => Theme.Out });
            g.Columns.Add(new GridColumn("Packets in", 92, r => Theme.Num(((Totals)r).PktsIn), r => ((Totals)r).PktsIn) { Right = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Packets out", 92, r => Theme.Num(((Totals)r).PktsOut), r => ((Totals)r).PktsOut) { Right = true, Color = r => Theme.Dim });
            g.Columns.Add(new GridColumn("Share of traffic", 190, null, r => ((Totals)r).Bytes) { Paint = PaintShareCell });
            g.SortCol = 3;
        }

        long shareMax = 1, shareTotal = 1;
        void PaintShareCell(Graphics g, Rectangle r, object row)
        {
            var t = (Totals)row;
            Grid.PaintShare(g, r, t.BytesIn, t.BytesOut, shareMax);
            double pct = 100.0 * t.Bytes / Math.Max(1, shareTotal);
            TextRenderer.DrawText(g, pct < 0.1 ? "<0.1%" : pct.ToString("0.0") + "%", Theme.Small, r, Theme.Dim, Theme.Cell | TextFormatFlags.Right);
        }

        void PaintDirection(Graphics g, Rectangle r, object row)
        {
            var f = (Flow)row;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.Left + Theme.S(5), cy = r.Top + r.Height / 2f, s = Theme.S(4f);
            bool active = f.RateIn + f.RateOut > 0;
            Color c = f.Initiator == 'I' ? Theme.In : f.Initiator == 'O' ? Theme.Out : Theme.Faint;
            if (!active) c = Color.FromArgb(f.Closed ? 70 : 150, c);
            using (var b = new SolidBrush(c))
            {
                if (f.Initiator == 'I') g.FillPolygon(b, new[] { new PointF(cx + s, cy - s), new PointF(cx + s, cy + s), new PointF(cx - s, cy) });
                else if (f.Initiator == 'O') g.FillPolygon(b, new[] { new PointF(cx - s, cy - s), new PointF(cx - s, cy + s), new PointF(cx + s, cy) });
                else g.FillEllipse(b, cx - s / 2, cy - s / 2, s, s);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        void PaintCategory(Graphics g, Rectangle r, string cat)
        {
            if (cat == null) { TextRenderer.DrawText(g, "…", Theme.UI, r, Theme.Faint, Theme.Cell); return; }
            Color c;
            if (!CatColors.TryGetValue(cat, out c)) c = Theme.Faint;
            int d = Theme.S(8);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r.Left, r.Top + (r.Height - d) / 2, d, d);
            TextRenderer.DrawText(g, cat, Theme.UI, new Rectangle(r.Left + d + Theme.S(7), r.Top, r.Width - d - Theme.S(7), r.Height), Theme.Text, Theme.Cell);
        }

        void PaintCountryCell(Graphics g, Rectangle r, object row)
        {
            var t = (Totals)row;
            PaintCountry(g, r, t.Key, t.Label);
        }

        static void PaintCountry(Graphics g, Rectangle r, string code, string name)
        {
            int cw = Theme.S(30);
            TextRenderer.DrawText(g, code, Theme.Mono, new Rectangle(r.Left, r.Top, cw, r.Height), Theme.Dim, Theme.Cell);
            TextRenderer.DrawText(g, name, Theme.UI, new Rectangle(r.Left + cw, r.Top, r.Width - cw, r.Height), Theme.Text, Theme.Cell);
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), Font = Theme.UI };
            var rdns = new ToolStripMenuItem("Reverse-DNS addresses with no known hostname") { CheckOnClick = true };
            rdns.CheckedChanged += (s, e) => { enr.ReverseDns = rdns.Checked; SaveSettings(); };
            var local = new ToolStripMenuItem("Include local network traffic") { CheckOnClick = true, Checked = true };
            local.CheckedChanged += (s, e) => { showLocal = local.Checked; RefreshViews(lastFlows); SaveSettings(); };
            var arcs = new ToolStripMenuItem("Keep lines to every destination on the map") { CheckOnClick = true };
            arcs.CheckedChanged += (s, e) => { map.ShowAllArcs = arcs.Checked; map.Invalidate(); SaveSettings(); };
            m.Items.Add(rdns);
            m.Items.Add(local);
            m.Items.Add(arcs);
            var auto = new ToolStripMenuItem("Install updates automatically") { CheckOnClick = true, Checked = true };
            auto.CheckedChanged += (s, e) => SaveSettings();
            m.Items.Add(auto);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Reset all counters", null, (s, e) => { agg.Reset(); detailFlow = null; OnTick(); });
            m.Items.Add("Setup…", null, (s, e) => RunSetup());
            m.Items.Add("Update location database", null, (s, e) => StartGeoDownload());
            m.Items.Add("Check for updates…", null, (s, e) => StartUpdateCheck(true));
            m.Items.Add("Open data folder", null, (s, e) => { Directory.CreateDirectory(Program.DataDir); Process.Start("explorer.exe", "\"" + Program.DataDir + "\""); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("About NetScope", null, (s, e) => MessageBox.Show(this,
                "NetScope " + Updater.CurrentText + " — live view of every packet entering and leaving this PC.\n\n" +
                "Capture: Windows raw sockets (SIO_RCVALL), all interfaces, IPv4 + IPv6.\n" +
                "Process attribution: kernel network events (ETW), TCP/UDP owner tables as fallback.\n" +
                "Hostnames: sniffed DNS answers, TLS SNI, QUIC Initial SNI, HTTP Host.\n\n" +
                "IP geolocation by DB-IP.com (CC BY 4.0) — " + geo.Status + "\n" +
                "Map data: Natural Earth (public domain).\n\nhttps://github.com/" + Updater.Repo,
                "About NetScope", MessageBoxButtons.OK, MessageBoxIcon.Information));
            m.Tag = new[] { rdns, local, arcs, auto };
            menuItems = new[] { rdns, local, arcs, auto };
            return m;
        }
        ToolStripMenuItem[] menuItems;

        void ShowPage(int i)
        {
            page = i;
            for (int k = 0; k < pages.Count; k++)
            {
                pages[k].Visible = k == i;
                tabs[k].Active = k == i;
                tabs[k].Invalidate();
            }
            RefreshViews(lastFlows);
            if (i == 1) connGrid.Focus();
        }

        // =================================================================== data refresh

        void OnTick()
        {
            agg.Tick();
            status.Invalidate();
            if (!frozen)
            {
                lastFlows = agg.Snapshot();
                RefreshViews(lastFlows);
            }
            if (detailFlow != null) detail.Invalidate();
            CheckBanners();
            if (setupDone && (DateTime.Now - started).TotalSeconds > 20 && (DateTime.Now - lastUpdateCheck).TotalHours >= 6)
                StartUpdateCheck(false);
        }

        // =================================================================== updates

        void StartUpdateCheck(bool manual)
        {
            if (updateBusy) return;
            if (Updater.Staged != null) { if (manual) ShowUpdateReady(); return; }
            updateBusy = true;
            lastUpdateCheck = DateTime.Now;
            bool install = manual || menuItems[3].Checked;
            new Thread(() =>
            {
                Updater.Release r = null;
                string err = null;
                try
                {
                    r = Updater.Check();
                    if (r != null && install) Updater.Stage(r, null);
                }
                catch (Exception ex) { err = ex.Message; Program.LogError("update", ex); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        updateBusy = false;
                        if (err != null)
                        {
                            if (manual) MessageBox.Show(this, "Could not update NetScope:\n\n" + err, "NetScope", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        else if (r == null)
                        {
                            if (manual) MessageBox.Show(this, "NetScope " + Updater.CurrentText + " is the latest version.", "NetScope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                        else if (Updater.Staged != null) ShowUpdateReady();
                        else
                        {
                            var rel = r;
                            ShowBanner("update", "NetScope " + rel.Version.ToString(3) + " is available (you have " + Updater.CurrentText + ").", "Update now",
                                () => { HideBanner(); StartUpdateCheck(true); });
                        }
                    }));
                }
                catch (InvalidOperationException) { } // window already closed
            }) { IsBackground = true, Name = "update" }.Start();
        }

        void ShowUpdateReady()
        {
            ShowBanner("update", "NetScope " + Updater.Staged.Version.ToString(3) + " is downloaded and installs when you close NetScope.", "Restart now",
                () => { restartAfterClose = true; Close(); });
        }

        static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        class Filter
        {
            public List<KeyValuePair<string, string>> Terms = new List<KeyValuePair<string, string>>();
        }

        Filter ParseFilter(string text)
        {
            var f = new Filter();
            var tokens = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            foreach (char c in text)
            {
                if (c == '"') { q = !q; continue; }
                if (c == ' ' && !q) { if (sb.Length > 0) tokens.Add(sb.ToString()); sb.Clear(); continue; }
                sb.Append(c);
            }
            if (sb.Length > 0) tokens.Add(sb.ToString());
            foreach (var t in tokens)
            {
                int c = t.IndexOf(':');
                string key = c > 0 ? t.Substring(0, c).ToLowerInvariant() : "";
                if (key == "app" || key == "country" || key == "cat" || key == "proto" || key == "host" || key == "loc" || key == "ip" || key == "port")
                    f.Terms.Add(new KeyValuePair<string, string>(key, t.Substring(c + 1).ToLowerInvariant()));
                else f.Terms.Add(new KeyValuePair<string, string>("", t.ToLowerInvariant()));
            }
            return f;
        }

        static bool Has(string s, string v) { return s != null && s.ToLowerInvariant().Contains(v); }

        bool Match(Flow fl, Filter f)
        {
            if (!showLocal && fl.Geo.IsLocal) return false;
            foreach (var t in f.Terms)
            {
                string v = t.Value;
                if (v.Length == 0) continue;
                bool ok;
                switch (t.Key)
                {
                    case "app": ok = Has(fl.AppKey, v) || (fl.Proc != null && Has(fl.Proc.Service, v)); break;
                    case "country": ok = fl.Geo.CountryCode.ToLowerInvariant() == v || Has(fl.Geo.CountryName, v); break;
                    case "cat": ok = Has(fl.Category, v); break;
                    case "proto": ok = Has(fl.Service, v) || fl.ProtoName.ToLowerInvariant() == v; break;
                    case "host": ok = Has(fl.Host, v); break;
                    case "ip": ok = fl.RemoteIP.ToString().StartsWith(v); break;
                    case "port": ok = fl.RemotePort.ToString() == v || fl.LocalPort.ToString() == v; break;
                    case "loc": ok = fl.Geo.HasLocation && SpotKey(fl.Geo) == v; break;
                    default:
                        ok = Has(fl.AppKey, v) || Has(fl.Host, v) || fl.RemoteIP.ToString().Contains(v) || Has(fl.Geo.CountryName, v)
                            || fl.Geo.CountryCode.ToLowerInvariant() == v || Has(fl.Geo.City, v) || Has(fl.Category, v) || Has(fl.Service, v)
                            || (fl.Asn != null && Has(fl.Asn.Org, v)) || (fl.Proc != null && Has(fl.Proc.Service, v));
                        break;
                }
                if (!ok) return false;
            }
            return true;
        }

        static string SpotKey(GeoInfo g) { return g.Lat.ToString("0.00", CultureInfo.InvariantCulture) + "," + g.Lon.ToString("0.00", CultureInfo.InvariantCulture); }

        List<Spot> lastSpots = new List<Spot>();
        Dictionary<string, long> lastCountryBytes = new Dictionary<string, long>();

        void RefreshViews(List<Flow> all)
        {
            var filter = ParseFilter(filterBox.Text);
            var flows = all.Where(f => Match(f, filter)).ToList();
            bool unfiltered = filter.Terms.Count == 0 && showLocal;

            switch (page)
            {
                case 0:
                    {
                        var spots = new Dictionary<string, Spot>();
                        foreach (var f in flows)
                        {
                            if (!f.Geo.HasLocation) continue;
                            string k = SpotKey(f.Geo);
                            Spot s;
                            if (!spots.TryGetValue(k, out s))
                            {
                                s = new Spot { Key = k, Lat = f.Geo.Lat, Lon = f.Geo.Lon, Place = f.Geo.Place, CountryCode = f.Geo.CountryCode, CountryName = f.Geo.CountryName };
                                spots[k] = s;
                            }
                            s.BytesIn += f.BytesIn; s.BytesOut += f.BytesOut; s.PktsIn += f.PktsIn; s.PktsOut += f.PktsOut;
                            s.RateIn += f.RateIn; s.RateOut += f.RateOut; s.Flows++;
                            if (f.Last > s.Last) s.Last = f.Last;
                            s.Ips.Add(f.RemoteIP.ToString());
                            Bump(s.Hosts, f.HostOrIp, f.Bytes);
                            Bump(s.Apps, f.AppKey, f.Bytes);
                            if (f.Asn != null && f.Asn.Org.Length > 0) Bump(s.Orgs, f.Asn.Org, f.Bytes);
                        }
                        var countries = Totalize(flows, f => f.Geo.CountryCode, f => f.Geo.CountryName, f => f.RemoteIP.ToString(), f => f.AppKey, unfiltered ? agg.RetiredCountry : null);
                        lastSpots = spots.Values.ToList();
                        lastCountryBytes = countries.Where(t => t.Key != "LAN").ToDictionary(t => t.Key, t => t.Bytes);
                        map.SetData(lastSpots, lastCountryBytes);
                        mapCountries.SetRows(countries.Cast<object>().ToList());
                        break;
                    }
                case 1:
                    connGrid.SetRows(flows.Cast<object>().ToList());
                    break;
                case 2:
                    SetTotals(countryGrid, Totalize(flows, f => f.Geo.CountryCode, f => f.Geo.CountryName, f => f.RemoteIP.ToString(), f => f.AppKey, unfiltered ? agg.RetiredCountry : null));
                    break;
                case 3:
                    {
                        var apps = Totalize(flows, f => f.AppKey, f => f.Proc != null ? f.Proc.Display : f.AppKey, f => f.Geo.CountryCode, f => f.Category, unfiltered ? agg.RetiredApp : null);
                        foreach (var t in apps)
                        {
                            var fl = flows.FirstOrDefault(f => f.AppKey == t.Key && f.Proc != null && f.Proc.Icon != null);
                            if (fl != null) t.Icon = fl.Proc.Icon;
                        }
                        SetTotals(appGrid, apps);
                        break;
                    }
                case 4:
                    SetTotals(catGrid, Totalize(flows, f => f.Category ?? Classifier.Other, f => f.Category ?? Classifier.Other, f => f.RemoteIP.ToString(), f => f.AppKey, unfiltered ? agg.RetiredCat : null));
                    break;
            }
        }

        void SetTotals(Grid g, List<Totals> t)
        {
            shareTotal = Math.Max(1, t.Sum(x => x.Bytes));
            shareMax = Math.Max(1, t.Count > 0 ? t.Max(x => x.Bytes) : 1);
            g.SetRows(t.Cast<object>().ToList());
        }

        static void Bump(Dictionary<string, long> d, string k, long v) { long o; d.TryGetValue(k, out o); d[k] = o + v; }

        static List<Totals> Totalize(List<Flow> flows, Func<Flow, string> key, Func<Flow, string> label, Func<Flow, string> distinct, Func<Flow, string> sub, Dictionary<string, Totals> retired)
        {
            var d = new Dictionary<string, Totals>();
            foreach (var f in flows)
            {
                string k = key(f);
                Totals t;
                if (!d.TryGetValue(k, out t)) { t = new Totals { Key = k, Label = label(f) }; d[k] = t; }
                t.Add(f, distinct(f), sub(f));
            }
            if (retired != null)
                foreach (var r in retired.Values)
                {
                    Totals t;
                    if (!d.TryGetValue(r.Key, out t)) { t = new Totals { Key = r.Key, Label = r.Label }; d[r.Key] = t; }
                    t.AddTotals(r);
                }
            return d.Values.ToList();
        }

        // =================================================================== painting: status + detail

        void PaintStatus(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            int h = status.Height;
            using (var p = new Pen(Theme.Line)) g.DrawLine(p, 0, 0, status.Width, 0);
            int x = Theme.S(14);
            int d = Theme.S(7);
            x = Dot(g, x, h, Theme.In, "In " + Theme.Rate(agg.RateIn), Theme.Text);
            x = Dot(g, x + Theme.S(14), h, Theme.Out, "Out " + Theme.Rate(agg.RateOut), Theme.Text);

            // sparkline (last 3 minutes)
            int sw = Theme.S(180), sh = h - Theme.S(10), sx = x + Theme.S(16), sy = Theme.S(5);
            double max = 1;
            for (int i = 0; i < Aggregator.HistLen; i++) max = Math.Max(max, Math.Max(agg.HistIn[i], agg.HistOut[i]));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Spark(g, agg.HistIn, agg.HistPos, Theme.In, sx, sy, sw, sh, max);
            Spark(g, agg.HistOut, agg.HistPos, Theme.Out, sx, sy, sw, sh, max);
            g.SmoothingMode = SmoothingMode.None;
            x = sx + sw + Theme.S(16);

            string totals = "Received " + Theme.Bytes(agg.TotalIn) + "  ·  Sent " + Theme.Bytes(agg.TotalOut) +
                            "  ·  Packets " + Theme.Num(agg.PktIn) + " in / " + Theme.Num(agg.PktOut) + " out  ·  " + Theme.Num(lastFlows.Count) + " connections";
            TextRenderer.DrawText(g, totals, Theme.UI, new Rectangle(x, 0, status.Width - x, h), Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            int ifs = cap.ActiveInterfaces;
            string right = (ifs > 0 ? "Capturing on " + string.Join(", ", cap.InterfaceNames) : "Not capturing") + "   ·   Apps: " + (etw.Running ? "live (kernel events)" : "socket polling") + "   ·   Locations: " + geo.Status;
            var rs = TextRenderer.MeasureText(right, Theme.Small);
            int rx = status.Width - rs.Width - Theme.S(14);
            if (rx > x + TextRenderer.MeasureText(totals, Theme.UI).Width + Theme.S(20))
            {
                using (var b = new SolidBrush(ifs > 0 ? Theme.Ok : Theme.Warn)) g.FillEllipse(b, rx - Theme.S(12), (h - d) / 2, d, d);
                TextRenderer.DrawText(g, right, Theme.Small, new Rectangle(rx, 0, rs.Width + 2, h), Theme.Dim, TextFormatFlags.VerticalCenter);
            }
        }

        static int Dot(Graphics g, int x, int h, Color c, string text, Color tc)
        {
            int d = Theme.S(7);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, x, (h - d) / 2, d, d);
            g.SmoothingMode = SmoothingMode.None;
            x += d + Theme.S(6);
            int w = Math.Max(TextRenderer.MeasureText(text, Theme.UI).Width, Theme.S(96));
            TextRenderer.DrawText(g, text, Theme.UI, new Rectangle(x, 0, w, h), tc, TextFormatFlags.VerticalCenter);
            return x + w;
        }

        static void Spark(Graphics g, double[] hist, int newest, Color c, int x, int y, int w, int h, double max)
        {
            int n = hist.Length;
            var pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                double v = hist[(newest + 1 + i) % n]; // oldest → newest
                pts[i] = new PointF(x + (float)w * i / (n - 1), (float)(y + h - h * Math.Sqrt(v / max)));
            }
            using (var p = new Pen(Color.FromArgb(200, c), Theme.S(1.2f))) g.DrawLines(p, pts);
        }
        void PaintDetail(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var p = new Pen(Theme.Line)) g.DrawLine(p, 0, 0, detail.Width, 0);
            var f = detailFlow;
            int x = Theme.S(16), y = Theme.S(10), lh = Theme.S(21);
            if (f == null)
            {
                TextRenderer.DrawText(g, "Select a connection to see its details. Double-click a country, app or category elsewhere to filter this list.",
                    Theme.UI, new Point(x, y), Theme.Faint);
                return;
            }
            string app = f.Proc != null ? f.Proc.Display + "   PID " + f.Proc.Pid + (f.Proc.Path != null ? "   " + f.Proc.Path : "") : f.AppName;
            TextRenderer.DrawText(g, app, Theme.UIBold, new Rectangle(x, y, detail.Width - x * 2, lh), Theme.Text, Theme.Cell);
            y += lh;
            string who = f.Initiator == 'O' ? "opened by this PC" : f.Initiator == 'I' ? "opened by the remote side (inbound)" : "direction unknown";
            string line2 = f.ProtoName + " " + Endpoint(f.LocalIP, f.LocalPort) + "  →  " + f.RemoteEndpoint + "   ·   " + f.Service + "   ·   " + who +
                           "   ·   first seen " + f.First.ToString("HH:mm:ss") + ", active " + Theme.Duration(f.Last - f.First) +
                           (f.Proto == 6 ? (f.Closed ? "   ·   closed" : "   ·   open") : "");
            TextRenderer.DrawText(g, line2, Theme.UI, new Rectangle(x, y, detail.Width - x * 2, lh), Theme.Dim, Theme.Cell);
            y += lh;
            string loc = f.Geo.IsLocal ? f.Geo.CountryName + (f.Geo.City.Length > 0 ? " (" + f.Geo.City + ")" : "")
                : (f.Geo.Place.Length > 0 ? f.Geo.Place + ", " : "") + f.Geo.CountryName + (f.Geo.HasLocation ? string.Format(CultureInfo.InvariantCulture, " ({0:0.00}, {1:0.00})", f.Geo.Lat, f.Geo.Lon) : "");
            string line3 = (f.Host != null ? "Host " + f.Host + " (from " + f.HostSource + ")" : "No hostname seen") + "   ·   " + loc +
                           (f.Asn != null && f.Asn.Number > 0 ? "   ·   " + f.Asn : "") + "   ·   " + (f.Category ?? "") +
                           "   ·   ↓ " + Theme.Bytes(f.BytesIn) + " / " + Theme.Num(f.PktsIn) + " pkts   ↑ " + Theme.Bytes(f.BytesOut) + " / " + Theme.Num(f.PktsOut) + " pkts";
            TextRenderer.DrawText(g, line3, Theme.UI, new Rectangle(x, y, detail.Width - x * 2, lh), Theme.Dim, Theme.Cell);
        }

        static string Endpoint(IPAddress ip, int port)
        {
            string s = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + ip + "]" : ip.ToString();
            return port > 0 ? s + ":" + port : s;
        }

        // =================================================================== banners

        DateTime started = DateTime.Now;

        void CheckBanners()
        {
            if (downloading) return;
            if (cap.ActiveInterfaces == 0 && (DateTime.Now - started).TotalSeconds > 2)
            {
                ShowBanner("nocap", "No network interface could be opened for capture. " + (cap.LastError ?? ""), "Retry", () => cap.Rebind());
                return;
            }
            if (!geo.HasCity)
            {
                ShowBanner("nogeo", "The IP location database is missing, so the map and countries are empty.", "Download it (≈70 MB)", StartGeoDownload);
                return;
            }
            if ((DateTime.Now - started).TotalSeconds > 10 && agg.TcpOut > 40 && agg.TcpIn == 0)
            {
                ShowBanner("fw", "Incoming TCP packets are not reaching NetScope — Windows Firewall filters them for packet capture.", "Allow in Windows Firewall", AllowFirewall);
                return;
            }
            if (bannerKind == "nocap" || bannerKind == "nogeo" || bannerKind == "fw") HideBanner();
        }

        void ShowBanner(string kind, string text, string action, Action a)
        {
            if (bannerKind == "dismissed:" + kind) return;
            bannerKind = kind;
            bannerText.Text = text;
            bannerBtn.Text = action;
            bannerBtn.FitWidth(14);
            bannerBtn.Visible = a != null;
            bannerAction = a;
            banner.Visible = true;
        }

        void HideBanner() { banner.Visible = false; bannerKind = null; }

        void AllowFirewall()
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", "advfirewall firewall add rule name=\"" + FirewallRule + "\" dir=in action=allow program=\"" + Application.ExecutablePath + "\" enable=yes")
                { CreateNoWindow = true, UseShellExecute = false };
                using (var p = Process.Start(psi)) p.WaitForExit(10000);
                cap.StopAll();
                cap.Rebind();
                started = DateTime.Now;
                HideBanner();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "NetScope"); }
        }

        void StartGeoDownload()
        {
            if (downloading) return;
            downloading = true;
            ShowBanner("dl", "Downloading DB-IP Lite location databases…", null, null);
            var t = new Thread(() =>
            {
                string err = null;
                try
                {
                    Directory.CreateDirectory(Program.DataDir);
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var now = DateTime.UtcNow;
                    string month = null;
                    foreach (var m in new[] { now, now.AddMonths(-1) })
                    {
                        string mm = m.ToString("yyyy-MM");
                        if (TryDownload("https://download.db-ip.com/free/dbip-city-lite-" + mm + ".mmdb.gz", Path.Combine(Program.DataDir, "dbip-city-lite-" + mm + ".mmdb"), "city"))
                        { month = mm; break; }
                    }
                    if (month == null) throw new Exception("could not reach download.db-ip.com");
                    TryDownload("https://download.db-ip.com/free/dbip-asn-lite-" + month + ".mmdb.gz", Path.Combine(Program.DataDir, "dbip-asn-lite-" + month + ".mmdb"), "network owner");
                }
                catch (Exception ex) { err = ex.Message; }
                BeginInvoke((Action)(() =>
                {
                    downloading = false;
                    geo.Load();
                    CleanupOldDbs();
                    HideBanner();
                    if (err != null) ShowBanner("dlerr", "Download failed: " + err, "Retry", StartGeoDownload);
                }));
            }) { IsBackground = true };
            t.Start();
        }

        bool TryDownload(string url, string dest, string what)
        {
            string tmp = dest + ".part";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "NetScope/1.0";
                req.Timeout = 30000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var gz = new GZipStream(s, CompressionMode.Decompress))
                using (var o = File.Create(tmp))
                {
                    var buf = new byte[1 << 16];
                    long total = 0;
                    int n;
                    DateTime last = DateTime.MinValue;
                    while ((n = gz.Read(buf, 0, buf.Length)) > 0)
                    {
                        o.Write(buf, 0, n);
                        total += n;
                        if ((DateTime.Now - last).TotalMilliseconds > 300)
                        {
                            last = DateTime.Now;
                            long tt = total;
                            BeginInvoke((Action)(() => bannerText.Text = "Downloading " + what + " database… " + Theme.Bytes(tt)));
                        }
                    }
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
                return true;
            }
            catch (WebException)
            {
                try { File.Delete(tmp); } catch { }
                return false;
            }
        }

        void CleanupOldDbs()
        {
            foreach (var kind in new[] { "city", "asn" })
            {
                var files = Directory.GetFiles(Program.DataDir, "*" + kind + "*.mmdb").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var f in files.Skip(1)) try { File.Delete(f); } catch { }
            }
        }

        // =================================================================== export + settings

        void ExportCsv()
        {
            using (var d = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "netscope-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var filter = ParseFilter(filterBox.Text);
                var sb = new StringBuilder();
                sb.AppendLine("first_seen,last_seen,direction,app,pid,service_host,protocol,service,category,local,remote,host,host_source,country_code,country,city,asn,network,bytes_in,bytes_out,packets_in,packets_out");
                foreach (var f in agg.Snapshot().Where(x => Match(x, filter)))
                {
                    sb.AppendLine(string.Join(",", new[]
                    {
                        f.First.ToString("s"), f.Last.ToString("s"), f.Initiator == 'O' ? "outbound" : f.Initiator == 'I' ? "inbound" : "",
                        Csv(f.AppKey), f.Proc != null ? f.Proc.Pid.ToString() : "", Csv(f.Proc != null ? f.Proc.Service : ""), f.ProtoName, Csv(f.Service), Csv(f.Category),
                        Csv(Endpoint(f.LocalIP, f.LocalPort)), Csv(f.RemoteEndpoint), Csv(f.Host), Csv(f.HostSource), f.Geo.CountryCode, Csv(f.Geo.CountryName), Csv(f.Geo.City),
                        f.Asn != null ? f.Asn.Number.ToString() : "", Csv(f.Asn != null ? f.Asn.Org : ""),
                        f.BytesIn.ToString(), f.BytesOut.ToString(), f.PktsIn.ToString(), f.PktsOut.ToString()
                    }));
                }
                File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true));
            }
        }

        static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        // Representative location for common Windows time zones (used only as the initial "This PC" position).
        static readonly Dictionary<string, double[]> TimeZoneHomes = new Dictionary<string, double[]>
        {
            {"W. Europe Standard Time", new[]{52.5, 13.4}}, {"Romance Standard Time", new[]{48.86, 2.35}},
            {"Central Europe Standard Time", new[]{50.08, 14.43}}, {"Central European Standard Time", new[]{52.23, 21.01}},
            {"GMT Standard Time", new[]{51.5, -0.12}}, {"Greenwich Standard Time", new[]{64.15, -21.94}},
            {"FLE Standard Time", new[]{60.17, 24.94}}, {"GTB Standard Time", new[]{37.98, 23.73}},
            {"E. Europe Standard Time", new[]{47.0, 28.86}}, {"Russian Standard Time", new[]{55.75, 37.62}},
            {"Turkey Standard Time", new[]{41.0, 28.98}}, {"Israel Standard Time", new[]{31.77, 35.21}},
            {"Arabian Standard Time", new[]{25.2, 55.27}}, {"India Standard Time", new[]{28.61, 77.21}},
            {"China Standard Time", new[]{31.23, 121.47}}, {"Tokyo Standard Time", new[]{35.68, 139.69}},
            {"Korea Standard Time", new[]{37.57, 126.98}}, {"Singapore Standard Time", new[]{1.35, 103.82}},
            {"AUS Eastern Standard Time", new[]{-33.87, 151.21}}, {"New Zealand Standard Time", new[]{-36.85, 174.76}},
            {"Eastern Standard Time", new[]{40.71, -74.0}}, {"Central Standard Time", new[]{41.88, -87.63}},
            {"Mountain Standard Time", new[]{39.74, -104.99}}, {"Pacific Standard Time", new[]{37.77, -122.42}},
            {"E. South America Standard Time", new[]{-23.55, -46.63}}, {"Argentina Standard Time", new[]{-34.6, -58.38}},
            {"South Africa Standard Time", new[]{-26.2, 28.05}}, {"Egypt Standard Time", new[]{30.04, 31.24}},
        };

        bool setupDone, homeSaved;
        const string FirewallRule = "NetScope packet capture", TaskName = "NetScope";

        static int RunHidden(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(15000); return p.ExitCode; }
            }
            catch { return -1; }
        }

        void RunSetup()
        {
            bool fw = RunHidden("netsh", "advfirewall firewall show rule name=\"" + FirewallRule + "\"") == 0;
            bool auto = RunHidden("schtasks", "/Query /TN \"" + TaskName + "\"") == 0;
            using (var f = new SetupForm(geo, map.HomeLat, map.HomeLon, homeSaved, fw, auto, menuItems[0].Checked, menuItems[1].Checked))
            {
                var r = f.ShowDialog(this);
                setupDone = true;
                if (r != DialogResult.OK) { SaveSettings(); return; }
                map.SetHome(f.Lat, f.Lon);
                homeSaved = true;
                menuItems[0].Checked = f.ReverseDns;
                menuItems[1].Checked = f.IncludeLocal;
                if (f.Firewall) AllowFirewall();
                if (f.Autostart != auto)
                {
                    if (f.Autostart)
                        RunHidden("schtasks", "/Create /TN \"" + TaskName + "\" /TR \"\\\"" + Application.ExecutablePath + "\\\"\" /SC ONLOGON /RL HIGHEST /F");
                    else
                        RunHidden("schtasks", "/Delete /TN \"" + TaskName + "\" /F");
                }
                SaveSettings();
                if (f.DownloadDb) StartGeoDownload();
            }
        }

        void LoadSettings()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetScope");
            settingsPath = Path.Combine(dir, "settings.ini");
            var s = new Dictionary<string, string>();
            try
            {
                if (File.Exists(settingsPath))
                    foreach (var line in File.ReadAllLines(settingsPath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) s[line.Substring(0, i)] = line.Substring(i + 1);
                    }
            }
            catch { }
            string v;
            double lat, lon;
            if (s.TryGetValue("home", out v) && v.Split(',').Length == 2
                && double.TryParse(v.Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out lat)
                && double.TryParse(v.Split(',')[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                map.SetHome(lat, lon);
            else
            {
                // Best guess until the user right-clicks the map: the time zone, then the Windows region setting.
                double[] tz;
                if (TimeZoneHomes.TryGetValue(TimeZoneInfo.Local.Id, out tz)) map.SetHome(tz[0], tz[1]);
                else
                    try
                    {
                        string cc = RegionInfo.CurrentRegion.TwoLetterISORegionName;
                        if (map.CountryCenter(cc, out lat, out lon)) map.SetHome(lat, lon);
                    }
                    catch { }
            }
            setupDone = s.TryGetValue("setup", out v) && v == "1";
            homeSaved = s.ContainsKey("home");
            if (s.TryGetValue("rdns", out v)) menuItems[0].Checked = v == "1";
            if (s.TryGetValue("local", out v)) menuItems[1].Checked = v != "0";
            if (s.TryGetValue("allarcs", out v)) menuItems[2].Checked = v == "1";
            if (s.TryGetValue("autoupdate", out v)) menuItems[3].Checked = v != "0";
        }

        void SaveSettings()
        {
            if (settingsPath == null || map == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                File.WriteAllLines(settingsPath, new[]
                {
                    "home=" + map.HomeLat.ToString("0.####", CultureInfo.InvariantCulture) + "," + map.HomeLon.ToString("0.####", CultureInfo.InvariantCulture),
                    "rdns=" + (menuItems[0].Checked ? "1" : "0"),
                    "local=" + (menuItems[1].Checked ? "1" : "0"),
                    "allarcs=" + (menuItems[2].Checked ? "1" : "0"),
                    "autoupdate=" + (menuItems[3].Checked ? "1" : "0"),
                    "setup=" + (setupDone ? "1" : "0"),
                });
            }
            catch { }
        }
    }

    class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }
    }
}
