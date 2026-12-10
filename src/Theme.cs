using System;
using System.Drawing;
using System.Windows.Forms;

namespace NetScope
{
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0x16, 0x18, 0x1b);
        public static readonly Color Panel = Color.FromArgb(0x1c, 0x1f, 0x23);
        public static readonly Color Header = Color.FromArgb(0x21, 0x25, 0x2a);
        public static readonly Color Line = Color.FromArgb(0x2c, 0x31, 0x37);
        public static readonly Color Hover = Color.FromArgb(0x23, 0x28, 0x2e);
        public static readonly Color Sel = Color.FromArgb(0x26, 0x36, 0x46);
        public static readonly Color Text = Color.FromArgb(0xd4, 0xd8, 0xdd);
        public static readonly Color Dim = Color.FromArgb(0x8b, 0x93, 0x9c);
        public static readonly Color Faint = Color.FromArgb(0x5b, 0x63, 0x6c);
        public static readonly Color In = Color.FromArgb(0x4f, 0xa3, 0xe0);   // received
        public static readonly Color Out = Color.FromArgb(0xe3, 0x9b, 0x3a);  // sent
        public static readonly Color Ok = Color.FromArgb(0x6c, 0xbf, 0x84);
        public static readonly Color Warn = Color.FromArgb(0xe0, 0xb0, 0x4c);
        public static readonly Color Ocean = Color.FromArgb(0x13, 0x15, 0x18);
        public static readonly Color Land = Color.FromArgb(0x27, 0x2b, 0x31);
        public static readonly Color LandEdge = Color.FromArgb(0x36, 0x3c, 0x43);
        public static readonly Color LandHot = Color.FromArgb(0x2c, 0x5a, 0x80);

        public static float Scale = 1f;
        public static Font UI, UIBold, Small, Mono, Title;

        public static void Init(Control c)
        {
            using (var g = c.CreateGraphics()) Scale = g.DpiX / 96f;
            UI = new Font("Segoe UI", 9f);
            UIBold = new Font("Segoe UI Semibold", 9f);
            Small = new Font("Segoe UI", 8f);
            Mono = new Font("Consolas", 9f);
            Title = new Font("Segoe UI Semibold", 10.5f);
        }

        public static int S(int px) { return (int)Math.Round(px * Scale); }
        public static float S(float px) { return px * Scale; }

        public static string Bytes(long b)
        {
            if (b < 1024) return b + " B";
            double v = b / 1024.0;
            if (v < 1024) return v.ToString(v < 10 ? "0.0" : "0") + " KB";
            v /= 1024;
            if (v < 1024) return v.ToString(v < 10 ? "0.00" : v < 100 ? "0.0" : "0") + " MB";
            v /= 1024;
            return v.ToString(v < 10 ? "0.00" : "0.0") + " GB";
        }

        public static string Rate(double bps)
        {
            if (bps < 1) return "0 B/s";
            return Bytes((long)bps) + "/s";
        }

        public static string Num(long n) { return n.ToString("#,0"); }

        public static string Ago(DateTime t)
        {
            var s = (DateTime.Now - t).TotalSeconds;
            if (s < 2) return "now";
            if (s < 60) return ((int)s) + "s";
            if (s < 3600) return ((int)(s / 60)) + "m";
            if (s < 86400) return ((int)(s / 3600)) + "h";
            return ((int)(s / 86400)) + "d";
        }

        public static string Duration(TimeSpan d)
        {
            if (d.TotalSeconds < 60) return ((int)d.TotalSeconds) + "s";
            if (d.TotalMinutes < 60) return ((int)d.TotalMinutes) + "m " + d.Seconds + "s";
            return ((int)d.TotalHours) + "h " + d.Minutes + "m";
        }

        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static readonly TextFormatFlags Cell = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
    }

    /// <summary>Flat text button that matches the theme.</summary>
    class FlatButton : Control
    {
        bool hover, down;
        public bool Active;
        public bool Underline; // tab style

        public FlatButton(string text)
        {
            Text = text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = Theme.UI;
            ForeColor = Theme.Text;
            BackColor = Color.Transparent;
        }

        public void FitWidth(int pad)
        {
            Width = TextRenderer.MeasureText(Text, Font).Width + Theme.S(pad) * 2;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            if (Underline)
            {
                var c = Active ? Theme.Text : hover ? Theme.Text : Theme.Dim;
                TextRenderer.DrawText(g, Text, Font, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (Active)
                    using (var b = new SolidBrush(Theme.In)) g.FillRectangle(b, Theme.S(6), r.Bottom - Theme.S(2), r.Width - Theme.S(12), Theme.S(2));
                return;
            }
            if (hover || Active || down)
                using (var b = new SolidBrush(down ? Theme.Sel : Active ? Theme.Sel : Theme.Hover)) g.FillRectangle(b, r);
            using (var p = new Pen(Theme.Line)) g.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
            TextRenderer.DrawText(g, Text, Font, r, Enabled ? ForeColor : Theme.Faint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Header; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Header; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Header; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Header; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Theme.Sel; } }
        public override Color MenuItemSelected { get { return Theme.Sel; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Line; } }
        public override Color CheckBackground { get { return Theme.Sel; } }
        public override Color CheckSelectedBackground { get { return Theme.Sel; } }
        public override Color CheckPressedBackground { get { return Theme.Sel; } }
    }

    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Faint;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using (var p = new Pen(Theme.In, Theme.S(1.6f)))
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.DrawLines(p, new[] { new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f), new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f), new PointF(r.Left + r.Width * 0.78f, r.Top + r.Height * 0.3f) });
            }
        }
    }
}
