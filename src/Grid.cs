using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NetScope
{
    class GridColumn
    {
        public string Title;
        public int Width;
        public bool Right, Fill, AscFirst;
        public Func<object, string> Text;
        public Func<object, IComparable> Key;
        public Func<object, Color?> Color;
        public Action<Graphics, Rectangle, object> Paint; // custom cell painter
        public GridColumn(string title, int width, Func<object, string> text, Func<object, IComparable> key)
        {
            Title = title; Width = Theme.S(width); Text = text; Key = key;
        }
    }

    /// <summary>Lightweight virtual, sortable, owner-drawn table.</summary>
    class Grid : Control
    {
        public readonly List<GridColumn> Columns = new List<GridColumn>();
        List<object> rows = new List<object>();
        public object Selected;
        int top, hoverRow = -1;
        public int SortCol = -1;
        public bool SortDesc = true;
        int rowH, headH, sbW;
        int resizeCol = -1, resizeX, resizeW;
        bool dragThumb; int dragY, dragTop;
        public string EmptyText = "Nothing captured yet";
        public event Action<object> RowActivated;
        public event Action<object> SelectionChanged;

        public Grid()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Panel;
            Font = Theme.UI;
            rowH = Theme.S(23); headH = Theme.S(27); sbW = Theme.S(9);
        }

        public List<object> Rows { get { return rows; } }

        public void SetRows(List<object> r)
        {
            rows = r;
            ApplySort();
            Clamp();
            Invalidate();
        }

        void ApplySort()
        {
            if (SortCol < 0 || SortCol >= Columns.Count || Columns[SortCol].Key == null) return;
            var key = Columns[SortCol].Key;
            var keyed = new List<KeyValuePair<IComparable, object>>(rows.Count);
            foreach (var r in rows) keyed.Add(new KeyValuePair<IComparable, object>(key(r), r));
            int dir = SortDesc ? -1 : 1;
            keyed.Sort((a, b) =>
            {
                if (a.Key == null) return b.Key == null ? 0 : 1;
                if (b.Key == null) return -1;
                int c = a.Key.CompareTo(b.Key);
                if (a.Key is string) c = string.Compare((string)a.Key, (string)b.Key, StringComparison.OrdinalIgnoreCase);
                return c * dir;
            });
            for (int i = 0; i < keyed.Count; i++) rows[i] = keyed[i].Value;
        }

        int Visible { get { return Math.Max(1, (Height - headH) / rowH); } }
        void Clamp() { top = Math.Max(0, Math.Min(top, rows.Count - Visible)); }
        bool HasScroll { get { return rows.Count > Visible; } }

        int[] Layout(out int[] widths)
        {
            int avail = Width - (HasScroll ? sbW : 0);
            widths = new int[Columns.Count];
            int fixedW = 0, fillIdx = -1;
            for (int i = 0; i < Columns.Count; i++) { if (Columns[i].Fill && fillIdx < 0) fillIdx = i; else fixedW += Columns[i].Width; }
            for (int i = 0; i < Columns.Count; i++) widths[i] = Columns[i].Width;
            if (fillIdx >= 0) widths[fillIdx] = Math.Max(Columns[fillIdx].Width, avail - fixedW);
            var xs = new int[Columns.Count + 1];
            for (int i = 0; i < Columns.Count; i++) xs[i + 1] = xs[i] + widths[i];
            return xs;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int[] widths;
            var xs = Layout(out widths);
            int pad = Theme.S(8);

            using (var hb = new SolidBrush(Theme.Header)) g.FillRectangle(hb, 0, 0, Width, headH);
            using (var lp = new Pen(Theme.Line))
            {
                g.DrawLine(lp, 0, headH - 1, Width, headH - 1);
                for (int i = 0; i < Columns.Count; i++)
                {
                    var c = Columns[i];
                    var r = new Rectangle(xs[i] + pad, 0, widths[i] - pad * 2, headH);
                    string t = c.Title;
                    var flags = Theme.Cell | (c.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                    TextRenderer.DrawText(g, t, Theme.Small, r, i == SortCol ? Theme.Text : Theme.Dim, flags);
                    if (i == SortCol)
                    {
                        int tw = TextRenderer.MeasureText(t, Theme.Small).Width;
                        int ax = c.Right ? r.Right - tw - Theme.S(9) : r.Left + tw + Theme.S(4);
                        int ay = headH / 2;
                        using (var ab = new SolidBrush(Theme.Dim))
                        {
                            float s = Theme.S(3f);
                            var pts = SortDesc
                                ? new[] { new PointF(ax, ay - s / 2), new PointF(ax + s * 2, ay - s / 2), new PointF(ax + s, ay + s / 2 + 1) }
                                : new[] { new PointF(ax, ay + s / 2), new PointF(ax + s * 2, ay + s / 2), new PointF(ax + s, ay - s / 2 - 1) };
                            g.FillPolygon(ab, pts);
                        }
                    }
                    if (i < Columns.Count - 1) g.DrawLine(lp, xs[i + 1] - 1, Theme.S(7), xs[i + 1] - 1, headH - Theme.S(7));
                }
            }

            if (rows.Count == 0)
            {
                TextRenderer.DrawText(g, EmptyText, Theme.UI, new Rectangle(0, headH, Width, Math.Min(Height - headH, Theme.S(120))), Theme.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            int vis = Visible + 1;
            g.SetClip(new Rectangle(0, headH, Width, Height - headH));
            for (int i = 0; i < vis && top + i < rows.Count; i++)
            {
                int ri = top + i;
                object row = rows[ri];
                int y = headH + i * rowH;
                if (row == Selected) using (var sb = new SolidBrush(Theme.Sel)) g.FillRectangle(sb, 0, y, Width, rowH);
                else if (ri == hoverRow) using (var hb = new SolidBrush(Theme.Hover)) g.FillRectangle(hb, 0, y, Width, rowH);
                for (int c = 0; c < Columns.Count; c++)
                {
                    var col = Columns[c];
                    var r = new Rectangle(xs[c] + pad, y, widths[c] - pad * 2, rowH);
                    if (r.Width <= 2) continue;
                    if (col.Paint != null) { col.Paint(g, r, row); continue; }
                    string t = col.Text != null ? col.Text(row) : "";
                    Color fc = Theme.Text;
                    if (col.Color != null) { var cc = col.Color(row); if (cc.HasValue) fc = cc.Value; }
                    TextRenderer.DrawText(g, t, Font, r, fc, Theme.Cell | (col.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
                }
            }
            g.ResetClip();

            if (HasScroll)
            {
                var track = new Rectangle(Width - sbW, headH, sbW, Height - headH);
                var th = Thumb();
                using (var tb = new SolidBrush(Theme.Panel)) g.FillRectangle(tb, track);
                using (var b = new SolidBrush(dragThumb ? Theme.Dim : Theme.Faint)) g.FillRectangle(b, th.X + Theme.S(2), th.Y, th.Width - Theme.S(4), th.Height);
            }
        }

        Rectangle Thumb()
        {
            int trackH = Height - headH;
            int vis = Visible;
            int h = Math.Max(Theme.S(24), trackH * vis / Math.Max(1, rows.Count));
            int maxTop = Math.Max(1, rows.Count - vis);
            int y = headH + (int)((long)(trackH - h) * top / maxTop);
            return new Rectangle(Width - sbW, y, sbW, h);
        }

        int ColumnEdgeAt(int x)
        {
            int[] widths;
            var xs = Layout(out widths);
            for (int i = 0; i < Columns.Count; i++)
                if (!Columns[i].Fill && Math.Abs(x - xs[i + 1]) <= Theme.S(4)) return i;
            return -1;
        }

        int ColumnAt(int x)
        {
            int[] widths;
            var xs = Layout(out widths);
            for (int i = 0; i < Columns.Count; i++) if (x >= xs[i] && x < xs[i + 1]) return i;
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }
            if (HasScroll && e.X >= Width - sbW && e.Y > headH)
            {
                var th = Thumb();
                if (th.Contains(e.Location)) { dragThumb = true; dragY = e.Y; dragTop = top; }
                else { top += e.Y < th.Y ? -Visible : Visible; Clamp(); }
                Invalidate();
                return;
            }
            if (e.Y < headH)
            {
                int edge = ColumnEdgeAt(e.X);
                if (edge >= 0) { resizeCol = edge; resizeX = e.X; resizeW = Columns[edge].Width; return; }
                int c = ColumnAt(e.X);
                if (c >= 0 && Columns[c].Key != null)
                {
                    if (SortCol == c) SortDesc = !SortDesc;
                    else { SortCol = c; SortDesc = !Columns[c].AscFirst; }
                    ApplySort();
                    Invalidate();
                }
                return;
            }
            int ri = top + (e.Y - headH) / rowH;
            if (ri >= 0 && ri < rows.Count) Select(rows[ri]);
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Y > headH && Selected != null && RowActivated != null) RowActivated(Selected);
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { resizeCol = -1; dragThumb = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (resizeCol >= 0)
            {
                Columns[resizeCol].Width = Math.Max(Theme.S(30), resizeW + e.X - resizeX);
                Invalidate();
                return;
            }
            if (dragThumb)
            {
                int trackH = Height - headH, h = Thumb().Height;
                int maxTop = Math.Max(1, rows.Count - Visible);
                top = dragTop + (int)((long)(e.Y - dragY) * maxTop / Math.Max(1, trackH - h));
                Clamp(); Invalidate();
                return;
            }
            Cursor = e.Y < headH && ColumnEdgeAt(e.X) >= 0 ? Cursors.VSplit : Cursors.Default;
            int hr = e.Y > headH ? top + (e.Y - headH) / rowH : -1;
            if (hr != hoverRow) { hoverRow = hr; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverRow = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            top -= e.Delta / 120 * 3;
            Clamp(); Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnResize(EventArgs e) { Clamp(); base.OnResize(e); }

        protected override bool IsInputKey(Keys k)
        {
            switch (k) { case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: return true; }
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (rows.Count == 0) return;
            int i = Selected != null ? rows.IndexOf(Selected) : -1;
            switch (e.KeyCode)
            {
                case Keys.Up: i--; break;
                case Keys.Down: i++; break;
                case Keys.PageUp: i -= Visible; break;
                case Keys.PageDown: i += Visible; break;
                case Keys.Home: i = 0; break;
                case Keys.End: i = rows.Count - 1; break;
                case Keys.Enter: if (Selected != null && RowActivated != null) RowActivated(Selected); return;
                default: base.OnKeyDown(e); return;
            }
            i = Math.Max(0, Math.Min(rows.Count - 1, i));
            Select(rows[i]);
            if (i < top) top = i;
            if (i >= top + Visible) top = i - Visible + 1;
            Clamp(); Invalidate();
        }

        void Select(object row)
        {
            if (Selected == row) return;
            Selected = row;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(row);
        }

        // ---- shared cell painters

        public static void PaintIconText(Graphics g, Rectangle r, Image icon, string text, Color color, Font font)
        {
            int isz = Theme.S(16);
            if (icon != null) g.DrawImage(icon, r.Left, r.Top + (r.Height - isz) / 2, isz, isz);
            else using (var b = new SolidBrush(Theme.Line)) g.FillRectangle(b, r.Left + Theme.S(3), r.Top + (r.Height - Theme.S(10)) / 2, Theme.S(10), Theme.S(10));
            var tr = new Rectangle(r.Left + isz + Theme.S(6), r.Top, r.Width - isz - Theme.S(6), r.Height);
            TextRenderer.DrawText(g, text, font, tr, color, Theme.Cell);
        }

        public static void PaintShare(Graphics g, Rectangle r, long inB, long outB, long max)
        {
            if (max <= 0) return;
            int bh = Theme.S(6);
            int y = r.Top + (r.Height - bh) / 2;
            int w = (int)((r.Width - Theme.S(44)) * (double)(inB + outB) / max);
            int wi = (int)(w * (double)inB / Math.Max(1, inB + outB));
            using (var bi = new SolidBrush(Theme.In)) g.FillRectangle(bi, r.Left, y, wi, bh);
            using (var bo = new SolidBrush(Theme.Out)) g.FillRectangle(bo, r.Left + wi, y, w - wi, bh);
        }
    }
}
