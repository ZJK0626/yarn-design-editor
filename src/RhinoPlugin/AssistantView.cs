using System;
using System.Collections.Generic;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using YarnDesignEditor.Core;

namespace YarnDesignEditor
{
    // The design assistant (Core.Guide; Junke, 2026-11-10), for a user who does not know circuits or which yarn to pick.
    // It opens from the "Assistant" button of the toolbar, beside the canvas, and closes again: it is not always there.
    // It leads through three steps, one at a time, with a row of three numbered dots at the top that shows where the
    // user is:
    // 1. Goal: what should the garment do? A card for each ability, with a picture, a name, and a line of text. The user
    //    switches cards on.
    // 2. Place: one card for each kind of yarn that takes, with the yarn's picture, dots for how many are placed, and the
    //    reason. The first kind that is not complete has the button that starts placing it; while a kind needs more, the
    //    next yarn of it follows by itself. The canvas shows where the yarn fits (PatternCanvas.GuideOn).
    // 3. Check: what the design has and what it still lacks, each with a mark, and the button for the wires.
    // A first version showed all three steps at once as text, in a column that was always there (Junke: hard to read,
    // hardly any response to the mouse, and the steps should come one after the other). Everything is drawn here, so
    // each card and button answers the mouse clearly: a border and a tint under it, a stronger tint when chosen.
    // It never places a yarn by itself, and its rules are placeholders (Guide.json).
    public sealed class AssistantView : Drawable
    {
        const float Pad = 16, Gap = 8;

        static readonly Color Accent = Color.FromArgb(0, 120, 215, 255);
        static readonly Color AccentTint = Color.FromArgb(229, 241, 253, 255);
        static readonly Color Ink = Color.FromArgb(32, 36, 42, 255);
        static readonly Color Quiet = Color.FromArgb(104, 112, 126, 255);
        static readonly Color Edge = Color.FromArgb(218, 223, 230, 255);
        static readonly Color HoverFill = Color.FromArgb(243, 247, 252, 255);
        static readonly Color HoverEdge = Color.FromArgb(110, 170, 230, 255);
        static readonly Color Good = Color.FromArgb(30, 150, 80, 255);
        static readonly Color Missing = Color.FromArgb(214, 138, 0, 255);

        readonly YarnPreviewConduit model;
        readonly PatternCanvas canvas;
        readonly Action generateWires, close;

        int step = 1;
        readonly HashSet<string> chosen = new HashSet<string>();

        // What can be clicked, found again at every paint: its area, a name for the hover, and what a click does.
        readonly List<(RectangleF Area, string Id, Action Act)> hits = new List<(RectangleF, string, Action)>();
        string? hover;

        // The kind of yarn being placed from step 2, and how many of it there are: when one is placed and the kind
        // still needs more, the next one is started.
        string? following;
        int followingCount;

        // How far the content is scrolled up, in pixels, the height of the content, and the step it was drawn for. The
        // view scrolls by itself with the mouse wheel when the panel is too short for a step. In an Eto Scrollable, with
        // its height set to fit its content, it was painted about 2000 times a second, and Rhino's Idle event never
        // came, so the editor no longer followed the document (agent's Rhino test, 2026-11-10).
        float scroll, contentHeight;
        int drawnStep;

        public AssistantView(YarnPreviewConduit model, PatternCanvas canvas, Action generateWires, Action close)
        {
            this.model = model;
            this.canvas = canvas;
            this.generateWires = generateWires;
            this.close = close;
            model.Updated += Invalidate;
            // Straight after a yarn is placed, not when the model has read the document again: a click in between
            // would not place the next yarn.
            canvas.PlacingEnded += placed =>
            {
                Part? part = following != null && step == 2 && placed?.Id == following ? Parts().FirstOrDefault(p => p.YarnType == following) : null;
                if (part != null && ++followingCount < part.Count)
                    canvas.StartPlacing(placed!);
                else
                    following = null;
                Invalidate();
            };
        }

        // Called when the assistant is closed: nothing follows by itself any more.
        public void Stop() => following = null;

        // Goes to a step. A yarn that was being placed from step 2 is not placed any more in another step.
        void Go(int to)
        {
            if (step == 2 && to != 2 && following != null)
            {
                following = null;
                canvas.StopPlacing();
            }
            step = to;
        }

        List<Part> Parts() => Guide.Parts(model.Assistant, chosen);

        int Count(string yarnType) => model.Yarns2d.Count(y => y.Type.Id == yarnType);

        void Place(Part part)
        {
            following = part.YarnType;
            followingCount = Count(part.YarnType);
            canvas.StartPlacing(model.YarnTypes.First(t => t.Id == part.YarnType));
        }

        // ---- drawing helpers

        static List<string> Wrap(Font font, string text, float width)
        {
            var lines = new List<string>();
            string line = "";
            foreach (string word in text.Split(' '))
            {
                string longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && font.MeasureString(longer).Width > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                    line = longer;
            }
            lines.Add(line);
            return lines;
        }

        // Draws text wrapped to a width and gives the y below it.
        static float Text(Graphics g, Font font, Color color, float x, float y, float width, string text)
        {
            foreach (string line in Wrap(font, text, width))
            {
                g.DrawText(font, color, new PointF(x, y), line);
                y += font.LineHeight;
            }
            return y;
        }

        static void Box(Graphics g, RectangleF r, float radius, Color fill, Color edge, float edgeWidth = 1)
        {
            IGraphicsPath path = GraphicsPath.GetRoundRect(r, radius);
            g.FillPath(fill, path);
            using var pen = new Pen(edge, edgeWidth);
            g.DrawPath(pen, path);
        }

        // A tick, as in a done step or a chosen card.
        static void Tick(Graphics g, float cx, float cy, float size, Color color)
        {
            using var pen = new Pen(color, Math.Max(1.6f, size / 5)) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            g.DrawLines(pen, new PointF(cx - size * 0.42f, cy + size * 0.02f), new PointF(cx - size * 0.1f, cy + size * 0.32f), new PointF(cx + size * 0.44f, cy - size * 0.3f));
        }

        // A button: filled with the accent colour if primary, an outline otherwise; clearly darker or tinted under the mouse.
        void Button(Graphics g, RectangleF r, string text, string id, Action act, bool primary, bool enabled = true)
        {
            bool over = enabled && hover == id;
            if (primary)
                Box(g, r, 7, !enabled ? Color.FromArgb(176, 196, 220, 255) : over ? Color.FromArgb(0, 96, 180, 255) : Accent, Colors.Transparent, 0);
            else
                Box(g, r, 7, over ? AccentTint : Colors.White, over ? Accent : Color.FromArgb(180, 188, 200, 255), over ? 1.5f : 1);
            Font font = SystemFonts.Bold();
            SizeF size = font.MeasureString(text);
            g.DrawText(font, primary ? Colors.White : over ? Accent : Ink, new PointF(r.X + (r.Width - size.Width) / 2, r.Y + (r.Height - font.LineHeight) / 2), text);
            if (enabled)
                hits.Add((r, id, act));
        }

        // The picture of an ability: a line drawing on a grid of 18, drawn `scale` times as large at (x, y).
        static void AbilityIcon(Graphics g, string id, float x, float y, float scale, Color color)
        {
            g.SaveTransform();
            g.TranslateTransform(x, y);
            g.ScaleTransform(scale);
            using var pen = new Pen(color, 1.4f) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            void L(params float[] xy)
            {
                var points = new PointF[xy.Length / 2];
                for (int i = 0; i < points.Length; i++)
                    points[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
                g.DrawLines(pen, points);
            }
            switch (id)
            {
                case "movement":
                    // Three axes from one corner.
                    L(5, 13, 16, 13); L(13.8f, 11, 16, 13, 13.8f, 15);
                    L(5, 13, 5, 2); L(3, 4.2f, 5, 2, 7, 4.2f);
                    L(5, 13, 1.8f, 16.2f); L(1.8f, 13.6f, 1.8f, 16.2f, 4.4f, 16.2f);
                    break;
                case "pulse":
                    // A heartbeat on a line.
                    L(1, 10, 5, 10, 7, 4.5f, 10, 14.5f, 12, 7.5f, 13.5f, 10, 17, 10);
                    break;
                case "touch":
                    // A fingertip and the rings of a touch.
                    g.DrawEllipse(pen, 6.8f, 9.8f, 4.4f, 4.4f);
                    g.DrawArc(pen, 3.5f, 6.5f, 11, 11, 205, 130);
                    g.DrawArc(pen, 0.5f, 3.5f, 17, 17, 210, 120);
                    break;
                case "light":
                    // A sun.
                    g.DrawEllipse(pen, 5.8f, 5.8f, 6.4f, 6.4f);
                    L(9, 1, 9, 3); L(9, 15, 9, 17); L(1, 9, 3, 9); L(15, 9, 17, 9);
                    L(3.3f, 3.3f, 4.7f, 4.7f); L(13.3f, 13.3f, 14.7f, 14.7f); L(3.3f, 14.7f, 4.7f, 13.3f); L(13.3f, 4.7f, 14.7f, 3.3f);
                    break;
                case "climate":
                    // A thermometer.
                    g.DrawArc(pen, 6.5f, 1.5f, 4, 4, 180, 180);
                    L(6.5f, 3.5f, 6.5f, 10.2f); L(10.5f, 3.5f, 10.5f, 10.2f);
                    g.DrawArc(pen, 5, 9.4f, 7, 7, -60, 300);
                    L(8.5f, 6, 8.5f, 12);
                    L(13, 4, 15, 4); L(13, 6.5f, 15, 6.5f); L(13, 9, 15, 9);
                    break;
                case "glow":
                    // A light bulb.
                    g.DrawArc(pen, 4, 1.5f, 10, 10, 140, 260);
                    L(5.8f, 9.6f, 7.2f, 12.5f, 10.8f, 12.5f, 12.2f, 9.6f);
                    L(7.4f, 14.6f, 10.6f, 14.6f); L(8.2f, 16.6f, 9.8f, 16.6f);
                    break;
                case "vibrate":
                    // A small body with lines of shaking on both sides.
                    g.DrawRectangle(pen, 6.5f, 3, 5, 12);
                    L(4, 6, 4, 12); L(1.6f, 7.8f, 1.6f, 10.2f); L(14, 6, 14, 12); L(16.4f, 7.8f, 16.4f, 10.2f);
                    break;
            }
            g.RestoreTransform();
        }

        // ---- the steps

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.AntiAlias = true;
            hits.Clear();
            if (drawnStep != step)
            {
                drawnStep = step;
                scroll = 0;
            }
            scroll = Math.Min(scroll, Math.Max(0, contentHeight - Height));
            g.SaveTransform();
            g.TranslateTransform(0, -scroll);
            float width = Width - 2 * Pad, y = Pad;
            Font normal = SystemFonts.Default(), bold = SystemFonts.Bold(), small = SystemFonts.Default(8), title = SystemFonts.Bold(12), caption = SystemFonts.Bold(7);

            // The name and the cross that closes the assistant.
            g.DrawText(bold, Quiet, new PointF(Pad, y + 3), "DESIGN ASSISTANT");
            var cross = new RectangleF(Width - Pad - 24, y - 2, 24, 24);
            if (hover == "close")
                Box(g, cross, 6, Color.FromArgb(232, 236, 242, 255), Colors.Transparent, 0);
            using (var pen = new Pen(hover == "close" ? Ink : Quiet, 1.6f) { LineCap = PenLineCap.Round })
            {
                g.DrawLine(pen, cross.X + 8, cross.Y + 8, cross.Right - 8, cross.Bottom - 8);
                g.DrawLine(pen, cross.X + 8, cross.Bottom - 8, cross.Right - 8, cross.Y + 8);
            }
            hits.Add((cross, "close", close));
            y += 34;

            // The three steps as numbered dots joined by a line: done ones ticked, this one filled, later ones grey. A
            // click on a dot goes to that step.
            string[] names = { "Goal", "Place", "Check" };
            float[] centres = { Pad + 26, Width / 2f, Width - Pad - 26 };
            using (var line = new Pen(Edge, 2))
                g.DrawLine(line, centres[0], y + 13, centres[2], y + 13);
            using (var done = new Pen(Accent, 2))
                g.DrawLine(done, centres[0], y + 13, centres[step - 1], y + 13);
            for (int i = 0; i < 3; i++)
            {
                string id = "step" + (i + 1);
                bool past = i + 1 < step, here = i + 1 == step, over = hover == id;
                var dot = new RectangleF(centres[i] - 13, y, 26, 26);
                g.FillEllipse(past || here ? Accent : Colors.White, dot);
                using (var ring = new Pen(past || here ? Accent : over ? HoverEdge : Color.FromArgb(190, 197, 208, 255), 2))
                    g.DrawEllipse(ring, dot);
                if (past)
                    Tick(g, centres[i], y + 13, 12, Colors.White);
                else
                {
                    string number = (i + 1).ToString();
                    SizeF size = bold.MeasureString(number);
                    g.DrawText(bold, here ? Colors.White : Quiet, new PointF(centres[i] - size.Width / 2, y + 13 - bold.LineHeight / 2), number);
                }
                SizeF nameSize = (here ? bold : normal).MeasureString(names[i]);
                g.DrawText(here ? bold : normal, here ? Ink : Quiet, new PointF(centres[i] - nameSize.Width / 2, y + 31), names[i]);
                int target = i + 1;
                hits.Add((new RectangleF(centres[i] - 30, y - 2, 60, 52), id, () => Go(target)));
            }
            y += 62;

            y = step == 1 ? Goal(g, y, width, title, normal, bold, small, caption)
                : step == 2 ? PlaceStep(g, y, width, title, normal, bold, small)
                : Check(g, y, width, title, normal, bold);

            g.RestoreTransform();
            contentHeight = y + Pad;
            // A thin bar at the right shows which part is seen, when not all of it is.
            if (contentHeight > Height)
                Box(g, new RectangleF(Width - 5, scroll / contentHeight * Height, 3, Height / contentHeight * Height), 1.5f, Color.FromArgb(190, 197, 208, 255), Colors.Transparent, 0);
        }

        float Goal(Graphics g, float y, float width, Font title, Font normal, Font bold, Font small, Font caption)
        {
            y = Text(g, title, Ink, Pad, y, width, "What should the garment do?");
            y = Text(g, normal, Quiet, Pad, y + 4, width, "Pick one or more. You do not need to know the parts: the next step lists them.") + 12;
            foreach ((string kind, string heading) in new[] { ("sense", "IT SENSES"), ("respond", "IT RESPONDS") })
            {
                g.DrawText(caption, Quiet, new PointF(Pad, y), heading);
                y += caption.LineHeight + 6;
                List<Ability> abilities = model.Assistant.Abilities.Where(a => a.Kind == kind).ToList();
                float cardWidth = (width - Gap) / 2;
                for (int i = 0; i < abilities.Count; i += 2)
                {
                    // Two cards in a row, as tall as the taller text of the two. A title too long for the card goes on a
                    // second line: "Sense warmth and moisture" ran over the card's edge (agent's Rhino test, 2026-11-12).
                    List<Ability> row = abilities.Skip(i).Take(2).ToList();
                    float height = row.Max(a => 50 + Wrap(bold, a.Title, cardWidth - 24).Count * bold.LineHeight
                        + Wrap(small, a.Description, cardWidth - 24).Count * small.LineHeight + 12);
                    for (int k = 0; k < row.Count; k++)
                    {
                        Ability ability = row[k];
                        string id = "ability " + ability.Id;
                        bool on = chosen.Contains(ability.Id), over = hover == id;
                        var card = new RectangleF(Pad + k * (cardWidth + Gap), y, cardWidth, height);
                        if (over && !on)
                            g.FillPath(Color.FromArgb(20, 30, 50, 22), GraphicsPath.GetRoundRect(new RectangleF(card.X, card.Y + 3, card.Width, card.Height), 10));
                        Box(g, card, 10, on ? AccentTint : over ? HoverFill : Colors.White, on ? Accent : over ? HoverEdge : Edge, on || over ? 2 : 1);
                        AbilityIcon(g, ability.Id, card.X + 12, card.Y + 12, 1.6f, on ? Accent : Ink);
                        // The mark of a chosen card, or an empty ring that says the card can be chosen.
                        float mx = card.Right - 20, my = card.Y + 20;
                        if (on)
                        {
                            g.FillEllipse(Accent, mx - 9, my - 9, 18, 18);
                            Tick(g, mx, my, 9, Colors.White);
                        }
                        else
                            using (var ring = new Pen(over ? HoverEdge : Color.FromArgb(196, 203, 214, 255), 1.5f))
                                g.DrawEllipse(ring, mx - 8, my - 8, 16, 16);
                        float below = Text(g, bold, on ? Color.FromArgb(0, 84, 160, 255) : Ink, card.X + 12, card.Y + 48, cardWidth - 24, ability.Title);
                        Text(g, small, Quiet, card.X + 12, below + 2, cardWidth - 24, ability.Description);
                        hits.Add((card, id, () =>
                        {
                            if (!chosen.Remove(ability.Id))
                                chosen.Add(ability.Id);
                        }));
                    }
                    y += height + Gap;
                }
                y += 6;
            }
            string next = chosen.Count == 0 ? "Pick at least one" : chosen.Count == 1 ? "Next: place the yarns for it" : $"Next: place the yarns for these {chosen.Count}";
            Button(g, new RectangleF(Pad, y + 2, width, 38), next, "next", () => Go(2), true, chosen.Count > 0);
            return y + 40;
        }

        float PlaceStep(Graphics g, float y, float width, Font title, Font normal, Font bold, Font small)
        {
            List<Part> parts = Parts();
            y = Text(g, title, Ink, Pad, y, width, "Place the yarns");
            y = Text(g, normal, Quiet, Pad, y + 4, width,
                "One kind at a time. The pattern turns green where a yarn fits and rose where it does not, and outlines mark the regions that suit it best. Click in a region, or any place you like, then click again to place the yarn.") + 12;
            // The first kind that is not complete is the one to do now. While a kind is being placed, only its card stands
            // out.
            int now = parts.FindIndex(p => Count(p.YarnType) < p.Count);
            bool anyPlacing = canvas.IsPlacing && parts.Exists(p => p.YarnType == canvas.FocusType?.Id);
            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                YarnType type = model.YarnTypes.First(t => t.Id == part.YarnType);
                int have = Count(part.YarnType);
                bool complete = have >= part.Count, current = i == now && !anyPlacing, placing = canvas.IsPlacing && canvas.FocusType?.Id == type.Id;
                string id = "part " + part.YarnType;
                bool over = hover == id;
                List<string> reason = Wrap(small, part.Reason, width - 24);
                float height = 70 + reason.Count * small.LineHeight + (current || placing ? 50 : 12);
                var card = new RectangleF(Pad, y, width, height);
                Box(g, card, 10, current || placing ? AccentTint : complete ? Color.FromArgb(244, 250, 246, 255) : over ? HoverFill : Colors.White,
                    current || placing ? Accent : complete ? Color.FromArgb(160, 210, 180, 255) : over ? HoverEdge : Edge, current || placing || over ? 2 : 1);
                // The yarn's picture from the library, its name, and a dot for each yarn of this kind: filled when placed.
                g.ImageInterpolation = ImageInterpolation.High;
                g.DrawImage(YarnLibraryView.Picture(type.Id, 0.7), new RectangleF(card.X + 6, card.Y + 14, 103, 40));
                g.DrawText(bold, Ink, new PointF(card.X + 112, card.Y + 14), type.Name);
                for (int k = 0; k < part.Count; k++)
                {
                    float px = card.X + 113 + k * 16, py = card.Y + 18 + bold.LineHeight;
                    if (k < have)
                        g.FillEllipse(Good, px, py, 11, 11);
                    else
                        using (var ring = new Pen(Color.FromArgb(170, 178, 190, 255), 1.5f))
                            g.DrawEllipse(ring, px + 0.75f, py + 0.75f, 9.5f, 9.5f);
                }
                string progress = complete ? "placed" : $"{have} of {part.Count} placed";
                g.DrawText(small, complete ? Good : Quiet, new PointF(card.X + 118 + part.Count * 16, card.Y + 17 + bold.LineHeight), progress);
                if (complete)
                {
                    g.FillEllipse(Good, card.Right - 30, card.Y + 10, 20, 20);
                    Tick(g, card.Right - 20, card.Y + 20, 10, Colors.White);
                }
                float below = Text(g, small, Quiet, card.X + 12, card.Y + 64, width - 24, part.Reason);
                if (placing)
                {
                    // While this kind is being placed: what to do now, in place of the button.
                    var note = new RectangleF(card.X + 12, below + 8, width - 24, 32);
                    Box(g, note, 7, Colors.White, Accent, 1);
                    string what = "Click in a region, then click again";
                    SizeF size = bold.MeasureString(what);
                    g.DrawText(bold, Accent, new PointF(note.X + (note.Width - size.Width) / 2, note.Y + (note.Height - bold.LineHeight) / 2), what);
                }
                else
                {
                    // A click anywhere on a card places a yarn of its kind: the kind to do now, which also has a button,
                    // one more of a complete kind, or a later kind first.
                    hits.Add((card, id, () => Place(part)));
                    if (current)
                        Button(g, new RectangleF(card.X + 12, below + 8, width - 24, 32), have == 0 ? $"Place the {type.Name}" : $"Place the next {type.Name}", id, () => Place(part), true, model.Panels.Count > 0);
                }
                y += height + Gap;
            }
            y += 4;
            float half = (width - Gap) / 2;
            Button(g, new RectangleF(Pad, y, half, 38), "Back", "back", () => Go(1), false);
            Button(g, new RectangleF(Pad + half + Gap, y, half, 38), now < 0 ? "Next: check" : "Skip to the check", "next", () => Go(3), now < 0);
            return y + 38;
        }

        float Check(Graphics g, float y, float width, Font title, Font normal, Font bold)
        {
            List<Part> parts = Parts();
            List<CheckItem> items = Guide.Checklist(model.Yarns2d.Select(yarn => yarn.Type.Id).ToList(), parts, model.YarnTypes.ToDictionary(t => t.Id, t => t.Name),
                model.Yarns2d.Count(yarn => yarn.Check.Problem != null), model.Wires.Count, Math.Max(0, model.Chain.Count - 1), model.WiresCurrent);
            int open = items.Count(item => item.Ok == false);
            y = Text(g, title, open == 0 ? Good : Ink, Pad, y, width, open == 0 ? "Everything is in place" : open == 1 ? "One thing left" : $"{open} things left");
            y = Text(g, normal, Quiet, Pad, y + 4, width, "Green is done. Amber still needs you.") + 12;
            // The line about the wires is the one after the lines of the parts and the line of the warnings.
            int wiresLine = parts.Count + 1;
            for (int i = 0; i < items.Count; i++)
            {
                CheckItem item = items[i];
                bool wires = i == wiresLine && item.Ok == false;
                // A kind of yarn that is not all placed: its line goes back to the step that places it.
                bool missing = i < parts.Count && Count(parts[i].YarnType) < parts[i].Count;
                string id = "check " + i;
                float textWidth = width - 52 - (missing ? 64 : 0);
                List<string> lines = Wrap(normal, item.Text, textWidth);
                float height = Math.Max(40, lines.Count * normal.LineHeight + 20) + (wires ? 42 : 0);
                var row = new RectangleF(Pad, y, width, height);
                Box(g, row, 9, item.Ok == true ? Color.FromArgb(244, 250, 246, 255) : item.Ok == false ? (hover == id ? Color.FromArgb(255, 238, 205, 255) : Color.FromArgb(255, 248, 232, 255)) : Color.FromArgb(247, 248, 250, 255),
                    item.Ok == true ? Color.FromArgb(170, 215, 188, 255) : item.Ok == false ? Color.FromArgb(240, 200, 120, 255) : Edge, hover == id ? 2 : 1);
                if (missing)
                {
                    hits.Add((row, id, () => Go(2)));
                    SizeF size = bold.MeasureString("Place it");
                    g.DrawText(bold, Accent, new PointF(row.Right - 14 - size.Width, row.Y + (40 - bold.LineHeight) / 2), "Place it");
                }
                // The mark: a green disc with a tick, an amber ring, or a grey dot for a note.
                float mx = row.X + 20, my = row.Y + 20;
                if (item.Ok == true)
                {
                    g.FillEllipse(Good, mx - 10, my - 10, 20, 20);
                    Tick(g, mx, my, 10, Colors.White);
                }
                else if (item.Ok == false)
                    using (var ring = new Pen(Missing, 2.5f))
                        g.DrawEllipse(ring, mx - 8.5f, my - 8.5f, 17, 17);
                else
                    g.FillEllipse(Color.FromArgb(170, 178, 190, 255), mx - 3, my - 3, 6, 6);
                float below = Text(g, normal, item.Ok == null ? Quiet : Ink, row.X + 40, row.Y + (Math.Max(40, lines.Count * normal.LineHeight + 20) - lines.Count * normal.LineHeight) / 2, textWidth, item.Text);
                if (wires)
                    Button(g, new RectangleF(row.X + 40, below + 8, width - 52, 32), "Generate wires", "wires", generateWires, true);
                y += height + 6;
            }
            y += 6;
            float half = (width - Gap) / 2;
            Button(g, new RectangleF(Pad, y, half, 38), "Back", "back", () => Go(2), false);
            Button(g, new RectangleF(Pad + half + Gap, y, half, 38), "Done", "next", close, open == 0);
            return y + 38;
        }

        // ---- the mouse

        string? HitAt(PointF p) => hits.Cast<(RectangleF Area, string Id, Action Act)?>().LastOrDefault(h => h!.Value.Area.Contains(p))?.Id;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string? over = HitAt(new PointF(e.Location.X, e.Location.Y + scroll));
            if (over == hover)
                return;
            hover = over;
            Cursor = over == null ? Cursors.Default : Cursors.Pointer;
            Invalidate();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            hover = null;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Buttons != MouseButtons.Primary)
                return;
            // The last area drawn at the point: a button on a card wins over the card.
            foreach ((RectangleF area, string _, Action act) in Enumerable.Reverse(hits).ToList())
                if (area.Contains(new PointF(e.Location.X, e.Location.Y + scroll)))
                {
                    act();
                    Invalidate();
                    return;
                }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scroll = Math.Clamp(scroll - e.Delta.Height * 48, 0, Math.Max(0, contentHeight - Height));
            Invalidate();
        }
    }
}
