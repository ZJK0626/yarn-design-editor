using System;
using Eto.Drawing;
using Eto.Forms;

namespace YarnDesignEditor
{
    // A button of the Yarn Editor's toolbar (Junke, 2026-11-10: the toolbar should look like a modern design tool, and a
    // first-time user should still see what each control does). It is drawn here: a line icon and its label side by
    // side, flat, with a soft background under the mouse. The label stays, since an icon alone does not say enough to a
    // new user. A primary button is filled with the accent colour: the main action of its group. A toggle stays tinted
    // while it is on; it takes the place of a check box.
    public sealed class ToolButton : Drawable
    {
        const float ButtonHeight = 26, IconSize = 18, Side = 9, IconGap = 6;

        static readonly Color Accent = Color.FromArgb(0, 120, 215, 255);
        static readonly Color AccentDark = Color.FromArgb(0, 96, 180, 255);
        static readonly Color Ink = Color.FromArgb(40, 46, 56, 255);

        readonly string text;
        readonly Action<Graphics, float, float, Pen> icon;
        readonly bool primary, toggle;
        bool over, down, isChecked;

        public event Action? Click;
        public event Action? CheckedChanged;

        // Whether a toggle is on.
        public bool Checked
        {
            get => isChecked;
            set
            {
                if (isChecked == value)
                    return;
                isChecked = value;
                Invalidate();
                CheckedChanged?.Invoke();
            }
        }

        // `icon` draws the icon in a box of 18 by 18 pixels whose top left corner is given, with the pen given.
        public ToolButton(string text, Action<Graphics, float, float, Pen> icon, string toolTip, bool primary = false, bool toggle = false)
        {
            this.text = text;
            this.icon = icon;
            this.primary = primary;
            this.toggle = toggle;
            ToolTip = toolTip;
            Size = new Size((int)Math.Ceiling(Side + IconSize + IconGap + SystemFonts.Default().MeasureString(text).Width + Side + 1), (int)ButtonHeight);
            EnabledChanged += (sender, e) => Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.AntiAlias = true;
            IGraphicsPath shape = GraphicsPath.GetRoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 6);
            bool on = toggle && isChecked;
            Color content;
            if (primary)
            {
                g.FillPath(!Enabled ? Color.FromArgb(170, 190, 215, 255) : down ? AccentDark : over ? Color.FromArgb(20, 135, 228, 255) : Accent, shape);
                content = Colors.White;
            }
            else
            {
                if (on)
                {
                    g.FillPath(Color.FromArgb(222, 237, 252, 255), shape);
                    g.DrawPath(Color.FromArgb(120, 180, 235, 255), shape);
                }
                else if (Enabled && (over || down))
                {
                    // Under the mouse: a grey that can be seen at once, with an edge (Junke, 2026-11-10: the lighter one
                    // could hardly be told from no change).
                    g.FillPath(down ? Color.FromArgb(200, 208, 220, 255) : Color.FromArgb(218, 225, 235, 255), shape);
                    g.DrawPath(Color.FromArgb(176, 186, 200, 255), shape);
                }
                content = on ? AccentDark : Ink;
                if (!Enabled)
                    content = Color.FromArgb(content.Rb, content.Gb, content.Bb, 95);
            }
            using var pen = new Pen(content, 1.5f) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            icon(g, Side, (Height - IconSize) / 2, pen);
            Font font = SystemFonts.Default();
            g.DrawText(font, content, new PointF(Side + IconSize + IconGap, (Height - font.LineHeight) / 2 - 0.5f), text);
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            over = true;
            Invalidate();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            over = down = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Buttons != MouseButtons.Primary || !Enabled)
                return;
            down = true;
            Invalidate();
        }

        // A press and a release on the button is a click. A toggle changes first, so a handler reads its new state.
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!down)
                return;
            down = false;
            Invalidate();
            if (toggle)
                Checked = !isChecked;
            Click?.Invoke();
        }

        // The icons: line drawings in a box of 18 by 18 pixels at (x, y).
        static void Lines(Graphics g, Pen pen, float x, float y, params float[] xy)
        {
            var points = new PointF[xy.Length / 2];
            for (int i = 0; i < points.Length; i++)
                points[i] = new PointF(x + xy[2 * i], y + xy[2 * i + 1]);
            g.DrawLines(pen, points);
        }

        // An arrow down into a tray: get the garment from CLO.
        public static void GetIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 9, 2, 9, 11);
            Lines(g, pen, x, y, 5.5f, 7.5f, 9, 11, 12.5f, 7.5f);
            Lines(g, pen, x, y, 3, 12, 3, 15, 15, 15, 15, 12);
        }

        // A T-shirt: import a garment.
        public static void GarmentIcon(Graphics g, float x, float y, Pen pen) =>
            Lines(g, pen, x, y, 6, 2, 3, 3.5f, 1, 7, 3.5f, 8.5f, 4.5f, 7.5f, 4.5f, 16, 13.5f, 16, 13.5f, 7.5f, 14.5f, 8.5f, 17, 7, 15, 3.5f, 12, 2, 10.5f, 4, 7.5f, 4, 6, 2);

        // A figure running, with bent arms and legs: a pose of the body other than standing (Junke, 2026-11-12: the first
        // one, a stiff figure with straight limbs, looked dull).
        public static void PoseIcon(Graphics g, float x, float y, Pen pen)
        {
            g.DrawEllipse(pen, x + 9.5f, y + 1.3f, 3.6f, 3.6f);
            Lines(g, pen, x, y, 10.2f, 6, 8.2f, 11);
            Lines(g, pen, x, y, 15.1f, 6.5f, 13.2f, 8.3f, 10, 6.6f, 6.5f, 7.2f, 4.6f, 9.6f);
            Lines(g, pen, x, y, 10.9f, 16.4f, 11.5f, 12.6f, 8.2f, 11, 6, 13.7f, 2.8f, 14.6f);
        }

        // A disk: save.
        public static void SaveIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 3, 3, 13, 3, 15, 5, 15, 15, 3, 15, 3, 3);
            Lines(g, pen, x, y, 6, 3, 6, 7, 11, 7, 11, 3);
            Lines(g, pen, x, y, 5.5f, 15, 5.5f, 10.5f, 12.5f, 10.5f, 12.5f, 15);
        }

        // An open folder: load.
        public static void LoadIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 14, 8.5f, 14, 6.8f, 8.5f, 6.8f, 7, 5, 2, 5, 2, 14.5f);
            Lines(g, pen, x, y, 2, 14.5f, 4.8f, 8.5f, 16.5f, 8.5f, 14, 14.5f, 2, 14.5f);
        }

        // A bin: delete.
        public static void DeleteIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 3, 5, 15, 5);
            Lines(g, pen, x, y, 7, 5, 7, 3, 11, 3, 11, 5);
            Lines(g, pen, x, y, 4.5f, 5, 5.5f, 16, 12.5f, 16, 13.5f, 5);
            Lines(g, pen, x, y, 7.5f, 8, 7.5f, 13);
            Lines(g, pen, x, y, 10.5f, 8, 10.5f, 13);
        }

        // A circuit with an arrow out of each end: move the circuit along its yarn.
        public static void FitCircuitIcon(Graphics g, float x, float y, Pen pen)
        {
            g.DrawRectangle(pen, x + 5.5f, y + 6.5f, 7, 5);
            Lines(g, pen, x, y, 1, 9, 3.5f, 9);
            Lines(g, pen, x, y, 2.8f, 7.2f, 1, 9, 2.8f, 10.8f);
            Lines(g, pen, x, y, 14.5f, 9, 17, 9);
            Lines(g, pen, x, y, 15.2f, 7.2f, 17, 9, 15.2f, 10.8f);
        }

        // A circle with a bar across: a region to keep free.
        public static void KeepOutIcon(Graphics g, float x, float y, Pen pen)
        {
            g.DrawEllipse(pen, x + 2.5f, y + 2.5f, 13, 13);
            Lines(g, pen, x, y, 4.4f, 13.6f, 13.6f, 4.4f);
        }

        // A dashed frame with four dots in it: a region filled with yarns.
        public static void FillIcon(Graphics g, float x, float y, Pen pen)
        {
            // Each side of the frame in three dashes.
            foreach ((float a, float b) in new[] { (3f, 5.5f), (8f, 10f), (12.5f, 15f) })
            {
                Lines(g, pen, x, y, a, 3, b, 3);
                Lines(g, pen, x, y, a, 15, b, 15);
                Lines(g, pen, x, y, 3, a, 3, b);
                Lines(g, pen, x, y, 15, a, 15, b);
            }
            foreach ((float cx, float cy) in new[] { (6.8f, 6.8f), (11.2f, 6.8f), (6.8f, 11.2f), (11.2f, 11.2f) })
                g.FillEllipse(pen.Brush, x + cx - 1.3f, y + cy - 1.3f, 2.6f, 2.6f);
        }

        // Three rows of three short bars: yarns in rows and columns.
        public static void ArrayIcon(Graphics g, float x, float y, Pen pen)
        {
            foreach (float cy in new[] { 4.5f, 9f, 13.5f })
                foreach (float cx in new[] { 2.5f, 7.5f, 12.5f })
                    Lines(g, pen, x, y, cx, cy, cx + 3, cy);
        }

        // Two ends joined by a curved line: route the wires.
        public static void WiresIcon(Graphics g, float x, float y, Pen pen)
        {
            var path = new GraphicsPath();
            path.AddBezier(new PointF(x + 5.8f, y + 13), new PointF(x + 11, y + 13), new PointF(x + 7, y + 5), new PointF(x + 12.2f, y + 5));
            g.DrawPath(pen, path);
            g.DrawEllipse(pen, x + 1.8f, y + 11, 4, 4);
            g.DrawEllipse(pen, x + 12.2f, y + 3, 4, 4);
        }

        // Two ends joined by a dashed line: which ends the bus joins.
        public static void ConnectionsIcon(Graphics g, float x, float y, Pen pen)
        {
            g.DrawEllipse(pen, x + 1.5f, y + 7, 4, 4);
            g.DrawEllipse(pen, x + 12.5f, y + 7, 4, 4);
            Lines(g, pen, x, y, 7, 9, 8.2f, 9);
            Lines(g, pen, x, y, 9.8f, 9, 11, 9);
        }

        // The four corners of a frame: show everything.
        public static void FitViewIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 2.5f, 6.5f, 2.5f, 2.5f, 6.5f, 2.5f);
            Lines(g, pen, x, y, 11.5f, 2.5f, 15.5f, 2.5f, 15.5f, 6.5f);
            Lines(g, pen, x, y, 15.5f, 11.5f, 15.5f, 15.5f, 11.5f, 15.5f);
            Lines(g, pen, x, y, 6.5f, 15.5f, 2.5f, 15.5f, 2.5f, 11.5f);
        }

        // Two edges with stitches between them: seams.
        public static void SeamsIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 4.5f, 2.5f, 4.5f, 15.5f);
            Lines(g, pen, x, y, 13.5f, 2.5f, 13.5f, 15.5f);
            foreach (float row in new[] { 5.5f, 9f, 12.5f })
                Lines(g, pen, x, y, 6.8f, row, 11.2f, row);
        }

        // A compass needle in a circle: the design assistant.
        public static void GuideIcon(Graphics g, float x, float y, Pen pen)
        {
            g.DrawEllipse(pen, x + 2, y + 2, 14, 14);
            Lines(g, pen, x, y, 11.8f, 6.2f, 10.2f, 10.2f, 6.2f, 11.8f, 7.8f, 7.8f, 11.8f, 6.2f);
        }

        // An arrow pulling both ways: stretch.
        public static void StretchIcon(Graphics g, float x, float y, Pen pen)
        {
            Lines(g, pen, x, y, 2, 9, 16, 9);
            Lines(g, pen, x, y, 4.8f, 6.2f, 2, 9, 4.8f, 11.8f);
            Lines(g, pen, x, y, 13.2f, 6.2f, 16, 9, 13.2f, 11.8f);
            Lines(g, pen, x, y, 9, 4.5f, 9, 6.5f);
            Lines(g, pen, x, y, 9, 11.5f, 9, 13.5f);
        }
    }
}
