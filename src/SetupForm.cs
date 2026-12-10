using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace NetScope
{
    /// <summary>First-run setup: where this PC is, location database, firewall, startup and capture options.</summary>
    class SetupForm : Form
    {
        public double Lat, Lon;
        public string Place = "";
        public bool DownloadDb, Firewall, Autostart, ReverseDns, IncludeLocal;

        readonly GeoService geo;
        readonly MapView map;
        readonly ComboBox city;
        readonly Label locText, detectNote;
        readonly CheckBox cbDb, cbFw, cbAuto, cbRdns, cbLocal;
        bool settingCity, fwDone;

        public SetupForm(GeoService geo, double lat, double lon, bool locationKnown, bool firewallDone, bool autostartOn, bool rdns, bool local)
        {
            this.geo = geo;
            Text = "Set up NetScope";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.S(1040), Theme.S(620));
            ShowInTaskbar = false;

            int pad = Theme.S(24), colW = Theme.S(400), y = pad;

            Controls.Add(Lbl("Set up NetScope", Theme.Title, Theme.Text, pad, y, colW));
            y += Theme.S(30);
            Controls.Add(Lbl("You can change all of this later from Options → Setup.", Theme.UI, Theme.Dim, pad, y, colW));
            y += Theme.S(40);

            // ---- Location
            Controls.Add(Lbl("Where is this PC?", Theme.UIBold, Theme.Text, pad, y, colW));
            y += Theme.S(22);
            Controls.Add(Lbl("The map draws every connection from here. Type a city, or click the map.", Theme.Small, Theme.Dim, pad, y, colW));
            y += Theme.S(24);
            city = new ComboBox
            {
                Left = pad, Top = y, Width = colW, DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Panel, ForeColor = Theme.Text, Font = Theme.UI, MaxDropDownItems = 14,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems
            };
            foreach (var c in Cities.All.OrderBy(c => c.Name)) city.Items.Add(c);
            city.SelectedIndexChanged += (s, e) =>
            {
                var c = city.SelectedItem as Cities.City;
                if (c != null && !settingCity) SetLocation(c.Lat, c.Lon, c.ToString());
            };
            Controls.Add(city);
            y += Theme.S(32);
            var detect = new FlatButton("Detect from my internet address") { Left = pad, Top = y, Height = Theme.S(28) };
            detect.FitWidth(12);
            detect.Click += (s, e) => Detect();
            Controls.Add(detect);
            detectNote = Lbl("Asks api.ipify.org once for your public IP, then looks it up locally.", Theme.Small, Theme.Faint, pad + detect.Width + Theme.S(10), y + Theme.S(6), colW - detect.Width - Theme.S(10));
            Controls.Add(detectNote);
            y += Theme.S(36);
            locText = Lbl("", Theme.UI, Theme.Ok, pad, y, colW);
            locText.Height = Theme.S(22);
            Controls.Add(locText);
            y += Theme.S(40);

            // ---- Options
            Controls.Add(Lbl("Setup", Theme.UIBold, Theme.Text, pad, y, colW));
            y += Theme.S(26);
            cbDb = Check(geo.HasCity ? "Re-download the location database (installed: " + geo.Status + ")" : "Download the location database now (≈70 MB, DB-IP Lite, free)", !geo.HasCity, pad, ref y, colW);
            cbFw = Check(firewallDone ? "Windows Firewall already allows NetScope" : "Allow NetScope in Windows Firewall (needed to see incoming packets)", true, pad, ref y, colW);
            if (firewallDone) { cbFw.AutoCheck = false; cbFw.ForeColor = Theme.Dim; cbFw.Cursor = Cursors.Default; }
            fwDone = firewallDone;
            cbAuto = Check("Start NetScope when I sign in (no UAC prompt each time)", autostartOn, pad, ref y, colW);
            cbRdns = Check("Reverse-DNS addresses that have no known hostname", rdns, pad, ref y, colW);
            cbLocal = Check("Include local network traffic (printers, casting, discovery)", local, pad, ref y, colW);

            var ok = new FlatButton("Start NetScope") { Height = Theme.S(32), Top = ClientSize.Height - pad - Theme.S(32), ForeColor = Theme.Text, Active = true };
            ok.FitWidth(18);
            ok.Left = pad;
            ok.Click += (s, e) => Finish();
            Controls.Add(ok);
            var skip = new FlatButton("Skip") { Height = Theme.S(32), Top = ok.Top, ForeColor = Theme.Dim };
            skip.FitWidth(18);
            skip.Left = ok.Right + Theme.S(10);
            skip.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(skip);

            // ---- Map
            int mx = pad + colW + pad;
            map = new MapView { Left = mx, Top = pad, Width = ClientSize.Width - mx - pad, Height = ClientSize.Height - pad * 2, PickMode = true };
            map.HomeChanged += (la, lo) =>
            {
                var near = Nearest(la, lo);
                SetLocation(la, lo, near != null ? "near " + near : "");
            };
            Controls.Add(map);

            var startNear = Nearest(lat, lon);
            SetLocation(lat, lon, locationKnown ? (startNear != null ? "near " + startNear : "") : "best guess from your time zone");
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.UseDarkTitleBar(Handle); }

        static Label Lbl(string text, Font f, Color c, int x, int y, int w)
        {
            return new Label { Text = text, Font = f, ForeColor = c, Left = x, Top = y, Width = w, AutoSize = false, Height = TextRenderer.MeasureText(text, f, new Size(w, 999), TextFormatFlags.WordBreak).Height + 2 };
        }

        CheckBox Check(string text, bool on, int x, ref int y, int w)
        {
            var cb = new CheckBox
            {
                Text = text, Checked = on, Left = x, Top = y, Width = w, Height = Theme.S(24), ForeColor = Theme.Text,
                FlatStyle = FlatStyle.Flat, Font = Theme.UI, Cursor = Cursors.Hand
            };
            cb.FlatAppearance.BorderColor = Theme.Faint;
            cb.FlatAppearance.CheckedBackColor = Theme.Sel;
            Controls.Add(cb);
            y += Theme.S(28);
            return cb;
        }

        static Cities.City Nearest(double lat, double lon)
        {
            Cities.City best = null;
            double bd = double.MaxValue;
            foreach (var c in Cities.All)
            {
                double dLat = (c.Lat - lat) * Math.PI / 180, dLon = (c.Lon - lon) * Math.PI / 180;
                double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat * Math.PI / 180) * Math.Cos(c.Lat * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
                double km = 6371 * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
                if (km < bd) { bd = km; best = c; }
            }
            return bd < 150 ? best : null;
        }

        void SetLocation(double lat, double lon, string place)
        {
            Lat = lat; Lon = lon; Place = place;
            map.SetHome(lat, lon);
            locText.Text = "This PC: " + lat.ToString("0.000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.000", CultureInfo.InvariantCulture) + (place.Length > 0 ? "  —  " + place : "");
        }

        void Detect()
        {
            if (!geo.HasCity)
            {
                detectNote.Text = "Needs the location database. Pick a city for now. Detection works once it's downloaded.";
                detectNote.ForeColor = Theme.Warn;
                return;
            }
            detectNote.Text = "Detecting…";
            var t = new Thread(() =>
            {
                string msg; double la = 0, lo = 0; string place = null;
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    string ip;
                    using (var wc = new WebClient()) ip = wc.DownloadString("https://api.ipify.org").Trim();
                    var g = geo.Lookup(Addr.FromIP(IPAddress.Parse(ip)));
                    if (g.HasLocation) { la = g.Lat; lo = g.Lon; place = (g.Place.Length > 0 ? g.Place + ", " : "") + g.CountryName; msg = "Found via your ISP. Adjust on the map if it's off."; }
                    else msg = "Your address has no location in the database. Pick a city instead.";
                }
                catch (Exception ex) { msg = "Could not detect: " + ex.Message; }
                BeginInvoke((Action)(() =>
                {
                    detectNote.Text = msg;
                    detectNote.ForeColor = place != null ? Theme.Dim : Theme.Warn;
                    if (place != null) SetLocation(la, lo, place);
                }));
            }) { IsBackground = true };
            t.Start();
        }

        void Finish()
        {
            DownloadDb = cbDb.Checked;
            Firewall = !fwDone && cbFw.Checked;
            Autostart = cbAuto.Checked;
            ReverseDns = cbRdns.Checked;
            IncludeLocal = cbLocal.Checked;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
