using System;
using System.Collections.Generic;
using Eto.Drawing;
using Eto.Forms;
using YarnDesignEditor.Core;

namespace YarnDesignEditor
{
    // Electronic yarn library (Figma panel 05), drawn as a grid of cards.
    // Each card shows a picture of the yarn with its component, its number and name, and the length of its circuit.
    // Click a yarn to place it on the canvas, or drag it onto the canvas.
    //
    // The pictures are SVG files, one per yarn type ID, in the Icons folder, embedded in the plugin (Junke, 2026-11-10:
    // flat pictures close to the real parts, not cartoons). Each shows the part from above on its short flexible circuit
    // (FPC), with the four pads of the bus at each end: a quad flat package for the microcontroller, a surface-mount LED,
    // a coin motor, a pouch cell, and so on. They do not claim real sizes. Rhino renders them
    // (Rhino.UI.DrawingUtilities.BitmapFromSvg). The yarn itself is part of the picture (Junke, 2026-11-10): a strand
    // leaves each pad, the four strands come together, and they are twisted into one yarn that runs to the edge of the
    // picture. The text {c} in the SVG is the colour of the yarn's type (YarnPreviewConduit.TypeColors), so the library
    // is the key to the yarn colours in the canvas and the 3D view. Before, the yarn was a plain line drawn here, behind
    // the picture. tools/icons/yarn_strands.py adds the strands to an SVG from the places of its pads.
    //
    // In three pictures a light can change: the text {a} in the SVG is the opacity of the light, and {g} that of its
    // glow. While the mouse is over the card, the LED breathes, slowly brighter and dimmer; the status light of the
    // microcontroller and the green light of the pulse sensor do the same, more faintly. A timer runs only then. The
    // other pictures are still.
    public class YarnLibraryView : Drawable
    {
        const float TileWidth = 180, TileHeight = 92, Gap = 8;

        // A press that moves at least this many pixels starts a drag instead of a click.
        const float DragDistance = 4;

        static readonly Color CardEdge = Color.FromArgb(222, 226, 232, 255);
        static readonly Color NameColor = Color.FromArgb(32, 36, 42, 255);
        static readonly Color QuietColor = Color.FromArgb(128, 136, 148, 255);

        readonly IReadOnlyList<YarnType> types;
        readonly PatternCanvas canvas;
        int hovered = -1;
        int pressed = -1;
        PointF pressLocation;

        // The light of the card under the mouse changes: the seconds since the mouse came onto it give the phase.
        readonly UITimer animation = new UITimer { Interval = 1.0 / 30 };
        readonly System.Diagnostics.Stopwatch hoverClock = new System.Diagnostics.Stopwatch();

        // A picture is PictureWidth by PictureHeight on the card, in the proportion of the SVG's view box, and is rendered three
        // times as large, so it stays sharp on a screen with scaling. A light has LightSteps levels of brightness; each
        // level of each picture is rendered once, when it is first shown.
        const int PictureWidth = 165, PictureHeight = 64, PictureScale = 3, LightSteps = 24;
        static readonly Dictionary<string, string> Svgs = new Dictionary<string, string>();
        static readonly Dictionary<(string TypeId, int Level), Bitmap> Pictures = new Dictionary<(string, int), Bitmap>();

        public YarnLibraryView(IReadOnlyList<YarnType> types, PatternCanvas canvas)
        {
            this.types = types;
            this.canvas = canvas;
            BackgroundColor = Color.FromArgb(245, 246, 248, 255);
            // Grow to fit all rows of tiles at the current width. The parent Scrollable scrolls if they do not fit.
            SizeChanged += (sender, e) =>
            {
                int columns = Math.Max(1, (int)((Width - Gap) / (TileWidth + Gap)));
                int rows = (types.Count + columns - 1) / columns;
                int needed = (int)(Gap + rows * (TileHeight + Gap));
                if (Height != needed)
                    Height = needed;
                Invalidate();
            };
            animation.Elapsed += (sender, e) => Invalidate();
        }

        // The picture of a yarn type with its light at `light`, from 0, off, to 1, full. The design assistant shows the
        // same pictures (AssistantView). A type without its SVG in the plugin stops with a message.
        public static Bitmap Picture(string typeId, double light)
        {
            if (!Svgs.TryGetValue(typeId, out string? svg))
            {
                string name = $"YarnIcons.{typeId}.svg";
                using System.IO.Stream stream = typeof(YarnLibraryView).Assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException($"The picture {name} is not in the plugin.");
                using var reader = new System.IO.StreamReader(stream);
                Svgs[typeId] = svg = reader.ReadToEnd();
            }
            int level = svg.Contains("{a}") ? (int)Math.Round(light * LightSteps) : 0;
            if (!Pictures.TryGetValue((typeId, level), out Bitmap? picture))
            {
                double a = (double)level / LightSteps;
                System.Drawing.Color colour = YarnPreviewConduit.TypeColors[typeId];
                string lit = svg.Replace("{a}", a.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
                    .Replace("{g}", (0.75 * a).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
                    .Replace("{c}", $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}");
                using System.Drawing.Bitmap rendered = Rhino.UI.DrawingUtilities.BitmapFromSvg(lit, PictureWidth * PictureScale, PictureHeight * PictureScale)
                    ?? throw new InvalidOperationException($"Rhino could not render the picture of the yarn type {typeId}.");
                Pictures[(typeId, level)] = picture = Rhino.UI.EtoExtensions.ToEto(rendered);
            }
            return picture;
        }

        // How bright the light of a picture is, from 0 to 1. `t` is the seconds the mouse has been over the card, or
        // negative when it is not: then the light is steady. Over the card, the LED breathes: it starts dim, grows
        // bright, and dims again, once in 2.8 seconds, with the curve squared so the dim part lasts longer, as a
        // breathing light does. The other two lights follow more faintly and a little faster.
        static double Light(string typeId, float t)
        {
            if (t < 0)
                return typeId == "led" ? 0.3 : 0.7;
            double period = typeId == "led" ? 2.8 : 2.0, wave = 0.5 - 0.5 * Math.Cos(t * 2 * Math.PI / period);
            return typeId == "led" ? 0.08 + 0.92 * wave * wave : 0.35 + 0.65 * wave;
        }

        RectangleF TileRect(int index)
        {
            int columns = Math.Max(1, (int)((Width - Gap) / (TileWidth + Gap)));
            return new RectangleF(Gap + index % columns * (TileWidth + Gap), Gap + index / columns * (TileHeight + Gap), TileWidth, TileHeight);
        }

        int TileAt(PointF p)
        {
            for (int i = 0; i < types.Count; i++)
                if (TileRect(i).Contains(p))
                    return i;
            return -1;
        }

        static Color Shade(Color c, int alpha) => Color.FromArgb(c.Rb, c.Gb, c.Bb, alpha);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.AntiAlias = true;
            Font font = SystemFonts.Default();
            Font small = SystemFonts.Default(7);
            for (int i = 0; i < types.Count; i++)
            {
                YarnType type = types[i];
                RectangleF r = TileRect(i);
                System.Drawing.Color typeColor = YarnPreviewConduit.TypeColors[type.Id];
                Color yarnColor = Color.FromArgb(typeColor.R, typeColor.G, typeColor.B, 255);
                // The card: white with a soft shadow; tinted with a border in the yarn's colour under the mouse, and
                // more strongly while this yarn is the one being placed.
                bool over = i == hovered, placing = canvas.IsPlacing && canvas.FocusType?.Id == type.Id;
                IGraphicsPath card = GraphicsPath.GetRoundRect(r, 8);
                g.FillPath(Color.FromArgb(20, 30, 50, over ? 26 : 12), GraphicsPath.GetRoundRect(new RectangleF(r.X, r.Y + (over ? 3 : 1.5f), r.Width, r.Height), 8));
                g.FillPath(Colors.White, card);
                if (over || placing)
                    g.FillPath(Shade(yarnColor, placing ? 30 : 14), card);
                using (var border = new Pen(over || placing ? yarnColor : CardEdge, placing ? 2 : 1))
                    g.DrawPath(border, card);

                // The picture of its circuit, with the yarn that leaves it at both ends.
                float cx = r.X + r.Width / 2, cy = r.Y + 30;
                g.ImageInterpolation = ImageInterpolation.High;
                g.DrawImage(Picture(type.Id, Light(type.Id, over ? (float)hoverClock.Elapsed.TotalSeconds : -1)),
                    new RectangleF(cx - PictureWidth / 2f, cy - PictureHeight / 2f, PictureWidth, PictureHeight));

                string number = (i + 1).ToString("00");
                g.DrawText(small, QuietColor, new PointF(r.X + 9, r.Y + 7), number);
                SizeF nameSize = g.MeasureString(font, type.Name);
                g.DrawText(font, NameColor, new PointF(cx - nameSize.Width / 2, r.Y + 54), type.Name);
                // The size of its circuit (FPC): that is what the user places (Junke, 2026-11-10). Before: the yarn's length.
                string status = $"FPC {type.CircuitLength:0.#} mm";
                SizeF statusSize = g.MeasureString(small, status);
                g.DrawText(small, QuietColor, new PointF(cx - statusSize.Width / 2, r.Y + 72), status);
            }
            // Without a garment there is nothing to place a yarn on: the library is greyed and does not react.
            if (!Enabled)
                g.FillRectangle(Color.FromArgb(245, 246, 248, 170), new RectangleF(0, 0, Width, Height));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int tile = TileAt(e.Location);
            if (tile != hovered)
            {
                hovered = tile;
                // The light of the card under the mouse starts to change, from its start. The card has no tooltip: it
                // covered the name and the picture (agent's Rhino test, 2026-11-10), and the hint line above the canvas
                // already says to pick a yarn and click a panel.
                hoverClock.Restart();
                if (tile >= 0)
                    animation.Start();
                else
                    animation.Stop();
                Invalidate();
            }
            if (pressed < 0)
                return;
            if (Math.Abs(e.Location.X - pressLocation.X) + Math.Abs(e.Location.Y - pressLocation.Y) < DragDistance)
                return;
            var data = new DataObject();
            data.SetString(types[pressed].Id, PatternCanvas.YarnDragFormat);
            pressed = -1;
            DoDragDrop(data, DragEffects.Copy);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = -1;
            animation.Stop();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressed = e.Buttons == MouseButtons.Primary ? TileAt(e.Location) : -1;
            pressLocation = e.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pressed < 0)
                return;
            YarnType type = types[pressed];
            pressed = -1;
            canvas.StartPlacing(type);
        }
    }
}
