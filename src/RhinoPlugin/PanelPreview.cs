using System.Collections.Generic;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using YarnDesignEditor.Core;

namespace YarnDesignEditor
{
    // A small picture of one flat panel with yarns on it, for the dialog that loads a design onto another garment.
    // Two pictures side by side show a panel of the design and the panel its yarns go to. Both are drawn at the same
    // scale, so a shorter sleeve looks shorter.
    public class PanelPreview : Drawable
    {
        // The panel outline, or null when no panel is chosen.
        public IReadOnlyList<Point2>? Outline { get; set; }

        // Each yarn as its path, its type colour, and whether its check found a problem.
        public List<(List<Point2> Path, Color Color, bool Problem)> Yarns { get; set; } = new List<(List<Point2>, Color, bool)>();

        // Millimetres that fit across the shorter side of the picture.
        public double Span { get; set; } = 1;

        public PanelPreview()
        {
            Size = new Size(200, 150);
            BackgroundColor = Color.FromArgb(245, 245, 245, 255);
        }

        // The size of the panel and its yarns in millimetres: the larger of width and height.
        public double Extent()
        {
            List<Point2> all = (Outline ?? new List<Point2>()).Concat(Yarns.SelectMany(y => y.Path)).ToList();
            return all.Count == 0 ? 0 : System.Math.Max(all.Max(p => p.X) - all.Min(p => p.X), all.Max(p => p.Y) - all.Min(p => p.Y));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.AntiAlias = true;
            if (Outline == null)
            {
                Font font = SystemFonts.Default();
                SizeF size = g.MeasureString(font, "Not loaded");
                g.DrawText(font, Colors.Gray, new PointF((Width - size.Width) / 2, (Height - size.Height) / 2), "Not loaded");
                return;
            }

            // Centre the panel and its yarns, Span millimetres across the larger side, with a margin of 10 pixels.
            List<Point2> all = Outline.Concat(Yarns.SelectMany(y => y.Path)).ToList();
            double cx = (all.Min(p => p.X) + all.Max(p => p.X)) / 2, cy = (all.Min(p => p.Y) + all.Max(p => p.Y)) / 2;
            double scale = (System.Math.Min(Width, Height) - 20) / Span;
            PointF ToScreen(Point2 p) => new PointF((float)(Width / 2 + (p.X - cx) * scale), (float)(Height / 2 - (p.Y - cy) * scale));

            PointF[] outline = Outline.Select(ToScreen).ToArray();
            g.FillPolygon(Colors.White, outline);
            g.DrawPolygon(Color.FromArgb(90, 90, 90, 255), outline);
            foreach ((List<Point2> path, Color color, bool problem) in Yarns)
            {
                PointF[] line = path.Select(ToScreen).ToArray();
                if (problem)
                {
                    using var outlinePen = new Pen(Color.FromArgb(200, 0, 0, 255), 5);
                    g.DrawLines(outlinePen, line);
                }
                using var pen = new Pen(color, 2);
                g.DrawLines(pen, line);
            }
        }
    }
}
