using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using YarnDesignEditor.Core;

namespace YarnDesignEditor
{
    // The 2D design space (Figma panel 04). Shows the flat panels and the yarn instances, and places and edits yarns.
    // A yarn instance is a polyline of control points on the hidden "Yarn Instances 2D" layer. The yarn is the smooth
    // curve through them, cut to the yarn length (Core.YarnPath). All edits go through the document with an undo
    // record, and the canvas redraws from YarnPreviewConduit.Updated.
    //
    // Every yarn is drawn in the colour of its type (YarnPreviewConduit.TypeColors), the same colour as in the 3D view
    // and the library. It is checked by Core.YarnPlacement.Check: it leaves a panel only through a seam, it is long
    // enough, and no bend is sharper than the yarn allows. A yarn that crosses a seam (DESIGN.md M6) is drawn on each
    // panel it lies on, with the whole yarn dashed around it, and each control point shows on the panel of its part. A yarn with a problem gets a red outline and a red "!" marker next to the
    // problem, and is still saved. Moving the mouse over a marker shows the problem. While a yarn is placed or dragged, the 3D view
    // shows it live through YarnPreviewConduit.ShowLive.
    //
    // Input follows Rhino:
    // - Placing a yarn (after picking it in the library or dropping it on the canvas; Junke, 2026-11-10): a first
    //   click on a panel sets where its circuit (FPC) goes. Then the yarn turns to the mouse, and a second click places
    //   it. A second click on the same spot places it the way the last yarn lay. A right click or Esc after the first
    //   click lets the yarn go again. The yarn is straight and as short as its type allows: with the new yarns the wires
    //   between circuits are free in length, so the user places the circuit and "Generate wires" joins them. A first
    //   version placed the yarn with one click and turned it with a press and a drag.
    //   A length typed and confirmed with Enter makes the yarn that long; a box next to the mouse shows it. A red cross
    //   marks a point off every panel. Before, the user clicked a start and an end point, as for a line in Rhino.
    //   With "Array" of the toolbar on (ArrayOn; Junke, 2026-11-10), the same two clicks place an array of the yarn
    //   (Core.YarnArray): rows and columns of it around the point of the first click, the rows turned to the mouse.
    //   Before, pressing and dragging filled a rectangle with a yarn group (Core.YarnGroup): long yarns side by side.
    //   Esc or a right click cancels.
    // - Otherwise a left click selects a yarn and shows its control points. Dragging a control point pulls the yarn
    //   like a string of fixed length (Core.YarnPath.Pull): the points next to it follow, so the length never changes. Dragging the yarn moves it. Delete removes the selected yarn.
    //   A double click on the selected yarn adds a control point there. A double click on a control point removes it.
    //   A length typed and confirmed with Enter makes the selected yarn that long, by cutting or extending its end. A box
    //   next to its end shows its length, and what is typed. Its circuit (FPC) keeps its distance from the start.
    //   Dragging the circuit of the selected yarn, its thick part, moves the circuit along the yarn (Junke, 2026-10-22).
    //   The circuit is rigid: the yarn runs straight along it and bends next to it (Core.YarnPlacement.Check). A circuit
    //   may not overlap another yarn's circuit (Core.YarnPlacement.CheckCircuit).
    //   Esc clears the selection. Ctrl+Z undoes.
    // - Right drag pans. The wheel zooms around the cursor.
    //
    // Clicking a panel where there is no yarn highlights it here and its part of the 3D garment in the viewport.
    // Clicking outside the panels or Esc clears it.
    //
    // Seams (DESIGN.md M4) are drawn along the panel edges when ShowSeams is on (off by default). Both sides of a
    // seam share a colour and a number. Moving the mouse over a seam highlights both sides and says which panels it joins.
    public class PatternCanvas : Drawable
    {
        // Data format for dragging a yarn type from the library onto the canvas. The value is the yarn type ID.
        public const string YarnDragFormat = "YarnDesignEditor.YarnType";

        // A click within this many pixels of a yarn or a control point picks it.
        const float PickRadius = 6;

        // A right button press that moves less than this many pixels is a click, not a pan.
        const float ClickTolerance = 3;

        // Half the size of a drawn control point, in pixels.
        const float ControlSize = 4;

        // Radius of a warning marker, in pixels, and its offset from the problem so it does not hide the yarn.
        const float MarkerRadius = 8;
        const float MarkerOffset = 12;

        // A left button press that moves more than this many pixels is a drag: it draws a region's rectangle. Less is a
        // click. The yarn being placed turns to the mouse once the mouse is this far from the point of the first click.
        const float DragTolerance = 8;

        static readonly Color SnapColor = Color.FromArgb(0, 160, 70, 255);
        static readonly Color FreeColor = Color.FromArgb(0, 120, 215, 255);

        static readonly Color Background = Color.FromArgb(241, 243, 246, 255);
        static readonly Color PanelFill = Colors.White;
        static readonly Color PanelEdge = Color.FromArgb(75, 85, 99, 255);
        static readonly Color LabelColor = Color.FromArgb(120, 128, 140, 255);
        static readonly Color SelectedColor = Color.FromArgb(0, 120, 215, 255);
        static readonly Color InvalidColor = Color.FromArgb(200, 0, 0, 255);
        static readonly Color HighlightFill = Color.FromArgb(220, 235, 250, 255);
        static readonly Color HighlightOutline = Color.FromArgb(150, 200, 245, 255);

        // Seam colours, used in turn. Red and orange are left out: they mean a problem and a yarn.
        static readonly Color[] SeamColors =
        {
            Color.FromArgb(31, 119, 180, 255), Color.FromArgb(44, 160, 44, 255), Color.FromArgb(148, 103, 189, 255),
            Color.FromArgb(140, 86, 75, 255), Color.FromArgb(227, 119, 194, 255), Color.FromArgb(23, 190, 207, 255),
            Color.FromArgb(188, 189, 34, 255), Color.FromArgb(100, 100, 200, 255),
        };

        readonly YarnPreviewConduit model;

        // World to screen: screen.X = (world.X - left) * scale, screen.Y = (top - world.Y) * scale.
        double left, top, scale = 1;

        // While true, the view refits whenever the canvas or the set of panels changes.
        // Panning or zooming by the user turns it off. Fit view turns it on again.
        bool autoFit = true;
        int outlineCount;

        PointF mouse;
        // Whether the mouse has moved over the canvas since the yarn being placed was picked. Until then `mouse` is where
        // it was last, which says nothing: the yarn may have been picked in the library or in the assistant.
        bool mouseSeen;

        // Placing a new yarn. placeType is the yarn type with the length the yarn has now. fixedLength is a length that
        // was typed and confirmed. typedLength is what was typed so far, for the yarn being placed or the selected yarn.
        YarnType? placing;
        YarnType? placeType;
        double? fixedLength;
        string typedLength = "";
        // placeStart is the point pressed: the middle of the yarn's circuit (FPC), or the first corner of a yarn group.
        Point2? placeStart;
        List<Point2>? placeControls;
        YarnCheck? placeCheck;

        // The way a placed yarn lies, a unit vector: from the point of the first click to the mouse. It is kept for the
        // yarns placed after it, so several can be placed the same way with two clicks on one spot each.
        Point2 placeDirection = new Point2(1, 0);

        // `turning`: the first click has set where the circuit goes, and the yarn turns to the mouse until the second
        // click places it (Junke, 2026-11-10).
        bool turning;

        // An array of the yarn being placed (Core.YarnArray; Junke, 2026-11-10): with ArrayOn, the two clicks place
        // ArrayPerRow yarns in each of ArrayPerColumn rows, ArraySpacing mm apart, around the point of the first click.
        // "Array" in the Yarn group of the toolbar switches it on, for the yarn picked in the library, and its three
        // numbers show there while it is on. It goes off when placing ends. `placeArray` has the yarns as they are shown.
        bool arrayOn;
        int arrayPerRow = 3, arrayPerColumn = 3;
        double arraySpacing = YarnArray.DefaultSpacing;
        List<(List<Point2> Controls, YarnCheck Check)>? placeArray;

        public bool ArrayOn
        {
            get => arrayOn;
            set
            {
                if (arrayOn == value)
                    return;
                arrayOn = value;
                UpdatePlacePreview();
                Invalidate();
                // The toolbar shows the array's numbers while it is on.
                FocusChanged?.Invoke();
            }
        }

        public int ArrayPerRow
        {
            get => arrayPerRow;
            set
            {
                arrayPerRow = value;
                UpdatePlacePreview();
                Invalidate();
            }
        }

        public int ArrayPerColumn
        {
            get => arrayPerColumn;
            set
            {
                arrayPerColumn = value;
                UpdatePlacePreview();
                Invalidate();
            }
        }

        public double ArraySpacing
        {
            get => arraySpacing;
            set
            {
                arraySpacing = value;
                UpdatePlacePreview();
                Invalidate();
            }
        }

        // Selecting and editing an existing yarn. dragPoint is the index of the dragged control point, or -1 when
        // the whole yarn is dragged.
        Guid? selected;
        // The selected wire (DESIGN.md M7 step 4), by number, and while one of its control points is dragged, the section
        // and the point, and the wire as it is being changed.
        int? selectedWire;
        int wireDragSection = -1, wireDragPoint = -1;
        List<WireSection>? editWire;
        bool dragging;
        int dragPoint;
        Point2 dragAnchor;

        // Maps the dragged yarn's own plane to the plane of the panel where the drag started (DESIGN.md M6).
        Transform2 dragMap;

        // True while the circuit of the selected yarn is dragged along it; editType is the yarn's type with the circuit
        // where the drag puts it.
        bool dragCircuit;
        YarnType? editType;
        List<Point2> editControls = new List<Point2>();
        YarnCheck? editCheck;

        // Drawing a region on a panel (Junke, 2026-11-10): a keep-out region, where no yarn and no wire may go, or the
        // region to fill with fillCount yarns of fillType (Core.RegionFill). Clicks add corners; a click on the first
        // corner, a double click, or Enter closes it. Dragging from the first corner makes a rectangle instead.
        enum RegionUse { KeepOut, Fill }
        RegionUse? drawingRegion;
        YarnType? fillType;
        Core.Panel? regionPanel;
        readonly List<Point2> regionPoints = new List<Point2>();
        PointF? regionPress;
        bool regionDrag;

        // How many yarns "Fill region" places. Set in the Regions group of the toolbar.
        public int FillCount { get; set; } = 4;

        // The design assistant's guidance while a yarn is placed (Core.Guide; Junke, 2026-11-10): the panels are coloured
        // by how well each place suits the yarn's type, the regions that suit it best are outlined and numbered from the
        // best (Core.Guide.BestRegions; Junke, 2026-11-12: regions, not single points), and the hint says why the place
        // under the mouse is good or weak. It only advises: the user still clicks where the yarn goes, in a region or
        // not. Before, up to five rings marked single points, and a click on a ring placed the yarn on its point.
        bool guideOn;
        List<GuideRegion> guideRegions = new List<GuideRegion>();
        (Bitmap Image, RectangleF World)? guideImage;
        (string? TypeId, IReadOnlyDictionary<string, Site[]>? Sites) guideKey;

        public bool GuideOn
        {
            get => guideOn;
            set
            {
                guideOn = value;
                if (placing != null)
                    FindGuideRegions();
                Invalidate();
            }
        }

        void FindGuideRegions() => guideRegions = !guideOn || placing == null || model.Panels.Count == 0
            ? new List<GuideRegion>()
            : Guide.BestRegions(model.Panels, model.Sites(), placing, model.Assistant.Rules[placing.Id], 5);

        // Pale colours, so the yarns and wires on the panels stay clear: rose for a place that does not suit, through
        // yellow, to green for one that suits well.
        static Color GuideColor(double score)
        {
            (double R, double G, double B) low = (240, 204, 198), mid = (250, 238, 198), high = (200, 235, 208);
            ((double R, double G, double B) a, (double R, double G, double B) b, double t) = score < 0.5 ? (low, mid, score / 0.5) : (mid, high, (score - 0.5) / 0.5);
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t), 255);
        }

        // The panels coloured by how well each triangle suits a yarn type, as one picture of the whole layout, drawn once
        // for each type and set of sites, as the picture of the stretch is (StretchImage).
        (Bitmap Image, RectangleF World) GuideImage(YarnType type)
        {
            IReadOnlyDictionary<string, Site[]> sites = model.Sites();
            if (guideImage != null && guideKey.TypeId == type.Id && ReferenceEquals(guideKey.Sites, sites))
                return guideImage.Value;
            guideImage?.Image.Dispose();
            PlacementRule rule = model.Assistant.Rules[type.Id];
            List<Point2> all = model.Panels.SelectMany(p => p.Vertices2d).ToList();
            double minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
            double pixelsPerMm = Math.Min(1, 4096 / Math.Max(maxX - minX, maxY - minY));
            int width = (int)Math.Ceiling((maxX - minX) * pixelsPerMm) + 1, height = (int)Math.Ceiling((maxY - minY) * pixelsPerMm) + 1;
            var image = new Bitmap(width, height, PixelFormat.Format32bppRgba);
            PointF ToImage(Point2 p) => new PointF((float)((p.X - minX) * pixelsPerMm), (float)((maxY - p.Y) * pixelsPerMm));
            using (var g = new Graphics(image))
                foreach (Core.Panel panel in model.Panels)
                {
                    Site[] panelSites = sites[panel.Id];
                    for (int t = 0; t < panel.Triangles.Length; t += 3)
                        g.FillPolygon(GuideColor(Guide.Rate(panelSites[t / 3], type, rule).Score),
                            ToImage(panel.Vertices2d[panel.Triangles[t]]), ToImage(panel.Vertices2d[panel.Triangles[t + 1]]), ToImage(panel.Vertices2d[panel.Triangles[t + 2]]));
                }
            guideImage = (image, new RectangleF((float)minX, (float)maxY, (float)(width / pixelsPerMm), (float)(height / pixelsPerMm)));
            guideKey = (type.Id, sites);
            return guideImage.Value;
        }

        // The outlines of the best regions, each with its number, from the best, in a small disc; the region under the
        // mouse stands out. And the key of the colours at the bottom left.
        void DrawGuide(Graphics g, Eto.Drawing.Font font)
        {
            if (!guideOn || placing == null || model.Panels.Count == 0 || model.ShowStretch != null)
                return;
            Color edge = Color.FromArgb(30, 140, 70, 255);
            Point2 under = ToWorld(mouse);
            Core.Panel? underPanel = model.Panels.Find(pn => PanelMapping.Locate2d(pn, under) != null);
            int underTriangle = underPanel == null ? -1 : PanelMapping.Locate2d(underPanel, under)!.Value.Triangle;
            for (int i = 0; i < guideRegions.Count; i++)
            {
                GuideRegion region = guideRegions[i];
                bool over = mouseSeen && region.Panel == underPanel && region.Triangles.Contains(underTriangle);
                using var pen = new Pen(edge, over ? 2.5f : 1.5f) { LineJoin = PenLineJoin.Round };
                foreach (List<Point2> line in region.Outline)
                    g.DrawLines(pen, line.Select(ToScreen));
                const float disc = 9;
                PointF at = ToScreen(region.Label);
                g.FillEllipse(over ? edge : Color.FromArgb(255, 255, 255, 230), at.X - disc, at.Y - disc, 2 * disc, 2 * disc);
                using (var round = new Pen(edge, 1.5f))
                    g.DrawEllipse(round, at.X - disc, at.Y - disc, 2 * disc, 2 * disc);
                string number = (i + 1).ToString();
                SizeF size = g.MeasureString(font, number);
                g.DrawText(font, over ? Colors.White : edge, new PointF(at.X - size.Width / 2, at.Y - size.Height / 2), number);
            }
            const float width = 170, height = 10, margin = 12;
            float x = margin, y = Height - margin - height - 36;
            DrawBox(g, new RectangleF(x - 6, y - 24, width + 12, height + 66), Color.FromArgb(255, 255, 255, 235), Color.FromArgb(222, 226, 232, 255));
            g.DrawText(font, Colors.Black, new PointF(x, y - 20), $"Where a {placing.Name} fits");
            for (int i = 0; i < width; i++)
                g.FillRectangle(GuideColor(i / (width - 1)), new RectangleF(x + i, y, 1, height));
            g.DrawText(font, LabelColor, new PointF(x, y + height + 2), "poorly");
            SizeF well = g.MeasureString(font, "well");
            g.DrawText(font, LabelColor, new PointF(x + width - well.Width, y + height + 2), "well");
            // What the outlines are, or that there are none.
            using (var sample = new Pen(edge, 1.5f))
                g.DrawRectangle(sample, x + 1, y + height + 23, 16, 10);
            g.DrawText(font, LabelColor, new PointF(x + 24, y + height + 20), guideRegions.Count > 0 ? "the regions that suit it best" : "no region suits it well");
        }

        // Raised after "Fill region" has put its yarns into the document, so the panel can generate the wires.
        public event Action? RegionFilled;

        // The selected keep-out region, or null.
        Guid? selectedRegion;

        // What the mouse is over, for the hover highlight and the cursor: a yarn, a wire by number, or nothing.
        Guid? hoveredYarn;
        int? hoveredWire;

        // Animations (Junke, 2026-11-10), driven by a timer that runs only while one of them does:
        // - The view glides to its target after "Fit view" and a wheel step. The offsets and 1 / scale change linearly,
        //   so the point under the mouse stays under it during a zoom.
        // - New wires are drawn in from their start after "Generate wires".
        // - A yarn that has just been added shows a halo that fades.
        const double ViewSeconds = 0.18, RevealSeconds = 0.6, PulseSeconds = 0.5;
        readonly UITimer animation = new UITimer { Interval = 1.0 / 60 };
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        (double Left, double Top, double Scale) viewFrom, viewTo;
        double? viewStart, revealStart;
        bool revealNext;
        readonly Dictionary<Guid, double> pulses = new Dictionary<Guid, double>();
        HashSet<Guid> knownYarns = new HashSet<Guid>();

        PointF? rightPress;
        PointF lastPan;
        bool panning;

        // The warning marker under the mouse, if any.
        (PointF Marker, string Text)? hoveredMarker;

        // The panel clicked last, shown highlighted here and in the 3D view, or null.
        string? highlightedPanel;

        // Index in model.Seams of the seam under the mouse, or -1.
        int hoveredSeam = -1;
        bool showSeams;

        public bool ShowSeams
        {
            get => showSeams;
            set
            {
                showSeams = value;
                hoveredSeam = -1;
                Invalidate();
            }
        }

        // "Show connections" (DESIGN.md M7 step 1): the terminals of the yarns and the chain of the bus, which the model
        // works out again whenever the yarns change.
        bool showConnections;
        static readonly Color ConnectionColor = Color.FromArgb(50, 50, 50, 255);

        public bool ShowConnections
        {
            get => showConnections;
            set
            {
                showConnections = value;
                Invalidate();
            }
        }

        public PatternCanvas(YarnPreviewConduit model)
        {
            this.model = model;
            BackgroundColor = Background;
            CanFocus = true;
            AllowDrop = true;
            model.Updated += () =>
            {
                if (model.Outlines2d.Count != outlineCount)
                {
                    outlineCount = model.Outlines2d.Count;
                    autoFit = true;
                }
                if (autoFit)
                    Fit();
                // The best places for the yarn being placed depend on the yarns that are there.
                if (placing != null)
                    FindGuideRegions();
                if ((selected != null && !model.Yarns2d.Exists(y => y.Id == selected)) || (selectedRegion != null && !model.KeepOuts.Exists(k => k.Id == selectedRegion)))
                {
                    selected = null;
                    selectedRegion = null;
                    FocusChanged?.Invoke();
                }
                // A few yarns that were just added show a halo that fades; a whole design that was loaded does not.
                HashSet<Guid> yarnIds = model.Yarns2d.Select(y => y.Id).ToHashSet();
                List<Guid> added = yarnIds.Where(id => !knownYarns.Contains(id)).ToList();
                if (added.Count <= 12)
                    foreach (Guid id in added)
                        pulses[id] = clock.Elapsed.TotalSeconds;
                knownYarns = yarnIds;
                if (revealNext)
                {
                    revealNext = false;
                    revealStart = clock.Elapsed.TotalSeconds;
                }
                if (pulses.Count > 0 || revealStart != null)
                    animation.Start();
                // A garment was imported or removed: the idle hint changes with it.
                if ((Hint == NoGarmentHint || Hint == GarmentHint) && Hint != DefaultHint)
                    ShowHint(DefaultHint);
                Invalidate();
            };
            SizeChanged += (sender, e) =>
            {
                if (autoFit)
                    Fit();
                Invalidate();
            };
            animation.Elapsed += (sender, e) =>
            {
                double now = clock.Elapsed.TotalSeconds;
                if (viewStart != null)
                {
                    double t = Math.Min(1, (now - viewStart.Value) / ViewSeconds), ease = 1 - Math.Pow(1 - t, 3);
                    left = viewFrom.Left + (viewTo.Left - viewFrom.Left) * ease;
                    top = viewFrom.Top + (viewTo.Top - viewFrom.Top) * ease;
                    scale = 1 / (1 / viewFrom.Scale + (1 / viewTo.Scale - 1 / viewFrom.Scale) * ease);
                    if (t >= 1)
                        viewStart = null;
                }
                if (revealStart != null && now - revealStart.Value >= RevealSeconds)
                    revealStart = null;
                foreach (Guid id in pulses.Where(p => now - p.Value >= PulseSeconds).Select(p => p.Key).ToList())
                    pulses.Remove(id);
                if (viewStart == null && revealStart == null && pulses.Count == 0)
                    animation.Stop();
                Invalidate();
            };
            Hint = DefaultHint;
        }

        // Lets the view glide to another offset and scale.
        void GlideTo(double toLeft, double toTop, double toScale)
        {
            viewFrom = (left, top, scale);
            viewTo = (toLeft, toTop, toScale);
            viewStart = clock.Elapsed.TotalSeconds;
            animation.Start();
        }

        // The wires in the document after the next update are drawn in from their start: "Generate wires" asks for it.
        public void RevealWires() => revealNext = true;

        const string NoGarmentHint =
            "Start with \"Import CLO garment...\": pick the OBJ exported from CLO 3D, with the avatar. The pattern JSON in the same folder is found.";

        const string GarmentHint =
            "Pick a yarn in the library, then click a panel where its circuit (FPC) goes. \"Generate wires\" joins the yarns. " +
            "Click a yarn to select it. Right drag pans, wheel zooms.";

        // What the user can do when nothing is being placed or selected: import a garment first, if there is none.
        string DefaultHint => model.Panels.Count == 0 ? NoGarmentHint : GarmentHint;

        // Whether a yarn is selected, for "Fit circuit", and whether a yarn or a keep-out region is, for "Delete".
        public bool HasYarnSelection => selected != null;
        public bool HasSelection => selected != null || selectedRegion != null;

        // Whether a yarn type is picked for placing, for "Fill region".
        public bool IsPlacing => placing != null;
        // Whether the region to fill with yarns is being drawn.
        public bool IsFilling => drawingRegion == RegionUse.Fill;

        const string SelectedHint =
            "Drag a point to reshape the yarn, the thick part to move the circuit along it, the yarn to move it. Double click the yarn to add a control point, " +
            "double click a point to remove it. Type a length and press Enter to change it. Delete removes the yarn. Esc clears the selection.";

        // What the user can do now, or why the last action was rejected.
        public string Hint { get; private set; }

        public event Action? HintChanged;

        public void ShowHint(string text)
        {
            Hint = text;
            HintChanged?.Invoke();
            // Every start or end of placing and every change of selection shows a new hint, so this is also where the
            // yarn type in focus can have changed.
            FocusChanged?.Invoke();
        }

        // The yarn type to show information about (DESIGN.md M8 step 4): the one being placed, or else the type of the
        // selected yarn, or null.
        public YarnType? FocusType => placeType ?? placing ?? (selected == null ? null : model.Yarns2d.Find(y => y.Id == selected).Type);

        public event Action? FocusChanged;

        // Raised when placing a yarn ends: with the library's yarn type if a yarn was placed, with null if not. The
        // design assistant starts the next yarn of a kind from it.
        public event Action<YarnType?>? PlacingEnded;

        public void StartPlacing(YarnType type)
        {
            placing = type;
            mouseSeen = false;
            // As it will be placed, so "Yarn Information" shows the length the yarn will have, not the library's default.
            placeType = type.WithLength(type.ShortestLength);
            fixedLength = null;
            typedLength = "";
            placeStart = null;
            placeControls = null;
            placeCheck = null;
            placeArray = null;
            turning = false;
            selected = null;
            selectedWire = null;
            selectedRegion = null;
            drawingRegion = null;
            regionPoints.Clear();
            FindGuideRegions();
            // The yarn shows once the mouse is over the canvas: it comes from the library, and where it was last is stale.
            ShowHint($"Click a point on a panel: the circuit (FPC) of the {type.Name} goes there. Esc or right click cancels.");
            Cursor = Cursors.Crosshair;
            Focus();
            Invalidate();
        }

        public void FitView()
        {
            autoFit = true;
            if (FitTarget() is { } target)
                GlideTo(target.Left, target.Top, target.Scale);
        }

        // Starts drawing a keep-out region (Junke, 2026-11-10).
        public void StartKeepOut()
        {
            if (placing != null)
                CancelPlacing();
            StartRegion(RegionUse.KeepOut, null,
                "Draw a keep-out region: click its corners on a panel, and click the first corner again, double click, or press Enter to close it. " +
                "Or drag a rectangle. No yarn and no wire may go into it. Esc or right click cancels.");
        }

        // Starts drawing the region to fill with FillCount yarns of the type picked in the library (Junke, 2026-11-10).
        // The yarns are as long as the length typed and confirmed for the picked yarn, or else as short as the type allows:
        // the wires between the yarns do the rest.
        public void StartFill()
        {
            if (placing == null)
            {
                ShowHint("Pick a yarn in the library first, then press \"Fill region\".");
                return;
            }
            YarnType type = placing.WithLength(fixedLength ?? placing.ShortestLength);
            CancelPlacing();
            StartRegion(RegionUse.Fill, type,
                $"Draw the region for the {type.Name}s of {type.Length:0.#} mm: click its corners on a panel, and click the first corner again, double click, " +
                "or press Enter to close it. Or drag a rectangle. As many yarns as \"Yarns\" in the toolbar says are spread evenly in it, where they have no warning. Esc or right click cancels.");
        }

        void StartRegion(RegionUse use, YarnType? type, string hint)
        {
            drawingRegion = use;
            fillType = type;
            regionPanel = null;
            regionPoints.Clear();
            regionPress = null;
            regionDrag = false;
            selected = null;
            selectedWire = null;
            selectedRegion = null;
            ShowHint(hint);
            Cursor = Cursors.Crosshair;
            Focus();
            Invalidate();
        }

        void CancelRegion()
        {
            drawingRegion = null;
            regionPoints.Clear();
            regionPress = null;
            regionDrag = false;
            Cursor = Cursors.Default;
            ShowHint(DefaultHint);
            Invalidate();
        }

        // Closes the region being drawn, with the corners given, and uses it: a keep-out region goes into the document,
        // and a region to fill gets its yarns. One undo step each.
        void FinishRegion(List<Point2> corners)
        {
            RegionUse use = drawingRegion!.Value;
            Core.Panel panel = regionPanel!;
            YarnType? type = fillType;
            CancelRegion();
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            if (use == RegionUse.KeepOut)
            {
                uint undo = doc.BeginUndoRecord("Draw keep-out region");
                int layer = doc.Layers.FindName(YarnPreviewConduit.KeepOutLayerName)?.Index
                    ?? doc.Layers.Add(new Layer { Name = YarnPreviewConduit.KeepOutLayerName, IsVisible = false });
                var attributes = new ObjectAttributes { LayerIndex = layer, Name = $"Keep-out region on {panel.Name}" };
                attributes.SetUserString(YarnPreviewConduit.KeepOutKey, "1");
                attributes.SetUserString(YarnEditorPanel.PanelIdKey, panel.Id);
                Guid added = doc.Objects.AddPolyline(corners.Append(corners[0]).Select(c => new Point3d(c.X, c.Y, 0)), attributes);
                doc.EndUndoRecord(undo);
                ShowHint(added == Guid.Empty ? "Rejected: Rhino did not accept this outline. Draw the region again."
                    : $"Keep-out region on {panel.Name}. A yarn or a wire in it gets a warning, and \"Generate wires\" goes round it. Click the region and press Delete to remove it.");
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            List<List<Point2>> yarns = RegionFill.Places(model.Panels, panel, corners, type!, FillCount, model.Yarns2d.Select(y => (y.Type, y.Check)));
            if (yarns.Count == 0)
            {
                ShowHint($"Rejected: no {type!.Name} of {type.Length:0.#} mm fits in this region without a warning. Draw a larger region, or one where the fabric stretches less.");
                return;
            }
            uint fillUndo = doc.BeginUndoRecord("Fill region");
            int layerIndex = YarnsLayerIndex(doc);
            foreach (List<Point2> controls in yarns)
            {
                var attributes = new ObjectAttributes { LayerIndex = layerIndex, Name = type!.Name };
                attributes.SetUserString(YarnPreviewConduit.YarnTypeKey, type.Id);
                attributes.SetUserString(YarnPreviewConduit.YarnLengthKey, type.Length.ToString("R", CultureInfo.InvariantCulture));
                doc.Objects.AddPolyline(controls.Select(c => new Point3d(c.X, c.Y, 0)), attributes);
            }
            doc.EndUndoRecord(fillUndo);
            ShowHint((yarns.Count < FillCount ? $"Only {yarns.Count} of the {FillCount} {type!.Name}s fit in this region without a warning. " : $"Placed {yarns.Count} {type!.Name}s on {panel.Name}. ")
                + $"Found in {watch.ElapsedMilliseconds} ms. The wires are generated again, if there is one microcontroller yarn.");
            RegionFilled?.Invoke();
        }

        // Moves the circuit (FPC) of the selected yarn along it to the nearest place where the fabric under it stretches no
        // more than the yarn allows (DESIGN.md M8 step 5). The user asks for it with "Fit circuit"; the editor does not move
        // a circuit by itself (Junke, 2026-10-28). The yarn itself does not move. One undo step.
        public void FitSelectedCircuit()
        {
            if (selected == null)
                return;
            var yarn = model.Yarns2d.First(y => y.Id == selected);
            if (YarnPlacement.CircuitStretch(yarn.Check.Sections, yarn.Type).Most <= yarn.Type.CircuitMaxStretch)
            {
                ShowHint("Its circuit (FPC) already lies where the fabric stretches little enough.");
                return;
            }
            double? place = YarnPlacement.CircuitPlaceThatFits(model.Panels, yarn.Type, yarn.Controls, model.CrossableSeams);
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            if (place == null)
            {
                // No place along the yarn fits: the whole yarn moves, keeping its shape, the shortest way to where it has no
                // warning (Junke, 2026-10-29).
                List<Point2>? shifted = YarnPlacement.ShiftToFit(model.Panels, yarn.Type, yarn.Controls, model.CrossableSeams,
                    model.Yarns2d.Where(y => y.Id != yarn.Id).Select(y => (y.Type, y.Check)));
                if (shifted == null)
                {
                    ShowHint($"Nowhere along this yarn, and nowhere within {YarnPlacement.MaxShift:0} mm of it, does its circuit (FPC) fit without a warning. Move the yarn.");
                    return;
                }
                uint shiftUndo = doc.BeginUndoRecord("Fit circuit");
                doc.Objects.Replace(yarn.Id, new PolylineCurve(shifted.Select(c => new Point3d(c.X, c.Y, 0))));
                doc.EndUndoRecord(shiftUndo);
                double dx = shifted[0].X - yarn.Controls[0].X, dy = shifted[0].Y - yarn.Controls[0].Y;
                ShowHint($"No place along the yarn fits its circuit (FPC), so the whole yarn moved {Math.Sqrt(dx * dx + dy * dy):F0} mm, keeping its shape, to where it has no warning.");
                return;
            }
            ObjectAttributes moved = doc.Objects.FindId(yarn.Id).Attributes.Duplicate();
            moved.SetUserString(YarnPreviewConduit.YarnCircuitCenterKey, place.Value.ToString("R", CultureInfo.InvariantCulture));
            uint undo = doc.BeginUndoRecord("Fit circuit");
            doc.Objects.ModifyAttributes(yarn.Id, moved, true);
            doc.EndUndoRecord(undo);
            ShowHint($"The circuit (FPC) moved {Math.Abs(place.Value - yarn.Type.CircuitCenter):F0} mm along the yarn, to where the fabric stretches little enough.");
        }

        // Deletes the selected yarn, or the selected keep-out region.
        public void DeleteSelected()
        {
            if (selected == null && selectedRegion == null)
                return;
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            uint undo = doc.BeginUndoRecord(selected != null ? "Delete yarn" : "Delete keep-out region");
            doc.Objects.Delete((selected ?? selectedRegion)!.Value, true);
            doc.EndUndoRecord(undo);
            selected = null;
            selectedRegion = null;
            ShowHint(DefaultHint);
        }

        void HighlightPanel(string? panelId)
        {
            if (panelId == highlightedPanel)
                return;
            highlightedPanel = panelId;
            model.HighlightPanel(panelId);
        }

        // The way the yarn ends that has an end at p, a point of a wire section: its terminal's Outward direction, or null
        // if no yarn of the bus ends there. A wire edited by hand still leaves and meets its yarns in a bend (Wiring.Curve).
        Point2? YarnEndAt(WireSection section, Point2 p) => model.Bus.SelectMany(b => new[] { b.Ends.Start, b.Ends.End })
            .Where(t => t.Panel.Id == section.Panel.Id && Math.Abs(t.Point.X - p.X) + Math.Abs(t.Point.Y - p.Y) <= 0.01)
            .Select(t => (Point2?)t.Outward).FirstOrDefault();

        // After the first click of placing a yarn: the yarn follows the mouse again, as before that click.
        void LetGo()
        {
            turning = false;
            placeStart = null;
            UpdatePlacePreview();
            Invalidate();
        }

        // Ends placing a yarn, if one is being placed: the design assistant does when the user leaves its placing step.
        public void StopPlacing()
        {
            if (placing != null)
                CancelPlacing();
        }

        void CancelPlacing(YarnType? placed = null)
        {
            placing = null;
            placeType = null;
            fixedLength = null;
            typedLength = "";
            placeStart = null;
            placeControls = null;
            placeCheck = null;
            placeArray = null;
            arrayOn = false;
            turning = false;
            model.ClearLive();
            Cursor = Cursors.Default;
            ShowHint(DefaultHint);
            Invalidate();
            PlacingEnded?.Invoke(placed);
        }

        // The view that shows all panels, or null without panels or before the canvas has a size.
        (double Left, double Top, double Scale)? FitTarget()
        {
            List<Point3d> points = model.Outlines2d.SelectMany(o => o.Points).ToList();
            if (points.Count == 0 || Width <= 0 || Height <= 0)
                return null;
            // Pixels: room for the panel names under the panels and the scale bar.
            const double margin = 32;
            double minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
            double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
            double fit = Math.Min((Width - 2 * margin) / (maxX - minX), (Height - 2 * margin) / (maxY - minY));
            return ((minX + maxX) / 2 - Width / 2 / fit, (minY + maxY) / 2 + Height / 2 / fit, fit);
        }

        // Shows all panels at once, without gliding: after the canvas changed size or a garment was imported.
        void Fit()
        {
            if (FitTarget() is not { } target)
                return;
            viewStart = null;
            (left, top, scale) = target;
            Invalidate();
        }

        // The yarn being placed (Junke, 2026-11-10). With the new yarns the wires between circuits are free in length and
        // only join their pins, so the user places the circuit (FPC), not a line from a start to an end point. The yarn is
        // as short as its type allows, or as long as the length typed, straight, with its circuit in the middle: at the
        // point of the first click, or under the mouse before it. It lies along placeDirection. After the first click it
        // turns to the mouse, once the mouse is more than a few pixels away: a second click on the same spot keeps the
        // direction. A point off every panel shows no yarn. With ArrayOn it is an array of such yarns around that point,
        // its rows along placeDirection; the 3D view shows no array before it is placed.
        void UpdatePlacePreview()
        {
            if (placing == null)
                return;
            Point2 middle = placeStart ?? ToWorld(mouse);
            if (turning && Distance(mouse, ToScreen(middle)) > DragTolerance)
            {
                Point2 to = ToWorld(mouse);
                double dx = to.X - middle.X, dy = to.Y - middle.Y, d = Math.Sqrt(dx * dx + dy * dy);
                placeDirection = new Point2(dx / d, dy / d);
            }
            placeType = placing.WithLength(fixedLength ?? placing.ShortestLength);
            string typed = typedLength.Length > 0 ? $" Typed: {typedLength} mm. Enter makes it that long." : "";
            if (!model.Panels.Exists(pn => PanelMapping.Locate2d(pn, middle) != null))
            {
                if (placeControls != null)
                    model.ClearLive();
                placeControls = null;
                placeCheck = null;
                placeArray = null;
                string off = arrayOn ? $"Click a point on a panel: the middle of the array of {placing.Name}s goes there.{typed} Esc or right click cancels."
                    : $"Click a point on a panel: the circuit (FPC) of the {placing.Name} goes there.{typed} Esc or right click cancels.";
                if (off != Hint)
                    ShowHint(off);
                return;
            }
            List<(YarnType Type, YarnCheck Check)> others = model.Yarns2d.Select(y => (y.Type, y.Check)).ToList();
            string warning;
            if (arrayOn)
            {
                // Each yarn is checked by itself and against the yarns that are there; among themselves they are checked
                // once they are placed.
                placeArray = YarnArray.Layout(middle, placeDirection, arrayPerRow, arrayPerColumn, arraySpacing, placeType.Length)
                    .Select(c => (c, YarnPlacement.CheckCircuit(YarnPlacement.Check(model.Panels, placeType, c, model.CrossableSeams), placeType, others))).ToList();
                (placeControls, placeCheck) = placeArray[0];
                model.ClearLive();
                int warnings = placeArray.Count(y => y.Check.Problem != null);
                warning = warnings > 0 ? $"Warning: {warnings} of the {placeArray.Count} yarns have a problem, shown by a red \"!\". They are placed anyway. " : "";
            }
            else
            {
                double half = placeType.Length / 2;
                placeArray = null;
                placeControls = YarnPath.Straight(new Point2(middle.X - placeDirection.X * half, middle.Y - placeDirection.Y * half), middle, placeType.Length);
                placeCheck = YarnPlacement.CheckCircuit(YarnPlacement.Check(model.Panels, placeType, placeControls, model.CrossableSeams), placeType, others);
                model.ShowLive(placeType, placeCheck, null);
                warning = placeCheck.Problem != null ? $"Warning: {placeCheck.Problem} It is placed anyway, with the warning. " : "";
            }

            string what = arrayOn ? $"the array of {arrayPerRow} by {arrayPerColumn} {placing.Name}s" : $"the {placing.Name}";
            string hint = turning ? $"{warning}Move the mouse to turn {what}, then click again to place it.{typed} Esc or right click lets it go."
                : warning.Length > 0 ? warning.TrimEnd() + typed + " Esc or right click cancels."
                : (arrayOn ? $"Click where the middle of {what} goes. Then move the mouse to turn it, and click again to place it. \"Per row\", \"Per column\", and \"Spacing\" in the toolbar set it."
                    : guideOn ? $"{AdviceAt(middle)} Click to set its place. The outlined regions suit it best."
                    : $"Click where the circuit (FPC) of the {placing.Name} goes. Then move the mouse to turn it, and click again to place it. It is {placeType.Length:0.#} mm long; type a length and press Enter for a longer one. " +
                      "\"Array\" places rows and columns of it. \"Fill region\" spreads several over a region.") + typed + " Esc or right click cancels.";
            if (hint != Hint)
                ShowHint(hint);
        }

        // What the assistant says about placing the yarn being placed at p, a point on a panel.
        string AdviceAt(Point2 p)
        {
            Core.Panel panel = model.Panels.First(pn => PanelMapping.Locate2d(pn, p) != null);
            return Guide.Rate(model.Sites()[panel.Id][PanelMapping.Locate2d(panel, p)!.Value.Triangle], placing!, model.Assistant.Rules[placing!.Id]).Reason;
        }

        static int YarnsLayerIndex(RhinoDoc doc) =>
            doc.Layers.FindName(YarnPreviewConduit.YarnsLayerName)?.Index ?? doc.Layers.Add(new Layer { Name = YarnPreviewConduit.YarnsLayerName, IsVisible = false });

        // Warning markers of the yarns as they are drawn now: stored yarns, the yarn being dragged, the yarn being placed.
        List<(PointF Marker, string Text)> Markers()
        {
            var checks = new List<YarnCheck>();
            foreach (var yarn in model.Yarns2d)
                checks.Add(yarn.Id == selected && dragging ? editCheck! : yarn.Check);
            if (placing != null && placeArray != null)
                checks.AddRange(placeArray.Select(y => y.Check));
            else if (placing != null && placeCheck != null && placeControls != null)
                checks.Add(placeCheck);
            var problems = checks.Where(c => c.Where != null).Select(c => (Where: c.Where!.Value, Problem: c.Problem!)).ToList();
            // Wires edited by hand that leave their panel (DESIGN.md M7 step 4).
            // Any wire that goes into a keep-out region: one edited by hand, or routed before the region was drawn.
            foreach ((int number, List<WireSection> sections) in model.Wires)
                foreach (WireSection section in number == selectedWire && editWire != null ? editWire : sections)
                {
                    if ((model.EditedWires.Contains(number) || number == selectedWire) && Wiring.Leaves(section) is Point2 off)
                        problems.Add((off, WireLeavesProblem));
                    if (Wiring.InKeepOut(section) is Point2 inRegion)
                        problems.Add((inRegion, WireKeepOutProblem));
                }
            return problems
                .Select(p =>
                {
                    PointF at = ToScreen(p.Where);
                    return (new PointF(at.X + MarkerOffset, at.Y - MarkerOffset), p.Problem);
                })
                .ToList();
        }

        PointF ToScreen(Point2 p) => new PointF((float)((p.X - left) * scale), (float)((top - p.Y) * scale));

        const string WireLeavesProblem = "The wire leaves its panel here. Drag its points back onto the panel.";

        const string WireSelectedHint =
            "Drag a point to reshape the wire; its grey ends stay on the yarns and seams. Double click the wire to add a point, " +
            "double click a point to remove it. \"Generate wires\" keeps a wire you changed. Esc clears the selection.";

        const string WireKeepOutProblem = "The wire goes into a keep-out region here. Press \"Generate wires\" to route it round the region.";

        // The wire under a point of the canvas, by number, or null.
        int? WireAt(PointF location) => model.Wires.Cast<(int Number, List<WireSection> Sections)?>().FirstOrDefault(w => w!.Value.Sections.Any(section =>
        {
            PointF[] screen = section.Points.Select(ToScreen).ToArray();
            return Enumerable.Range(0, screen.Length - 1).Any(i => DistanceToSegment(location, screen[i], screen[i + 1]) <= PickRadius);
        }))?.Number;

        // Puts a changed wire into the document in one undo step: each changed section's curve, and on every section its
        // control points and the mark that the user edited it.
        void CommitWire(int number, List<WireSection> sections, string undoName)
        {
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            uint undo = doc.BeginUndoRecord(undoName);
            for (int s = 0; s < sections.Count; s++)
            {
                Guid id = model.WireObjects[(number, s)];
                doc.Objects.Replace(id, new PolylineCurve(sections[s].Points.Select(p => new Point3d(p.X, p.Y, 0))));
                ObjectAttributes attributes = doc.Objects.FindId(id).Attributes.Duplicate();
                attributes.SetUserString(YarnPreviewConduit.WireControlsKey, YarnPreviewConduit.ControlsText(sections[s].Controls!));
                attributes.SetUserString(YarnPreviewConduit.WireEditedKey, "1");
                doc.Objects.ModifyAttributes(id, attributes, true);
            }
            doc.EndUndoRecord(undo);
            ShowHint(sections.Any(s => Wiring.Leaves(s) != null) ? $"Warning: {WireLeavesProblem}" : WireSelectedHint);
        }

        // Where the control points of a yarn show: each on the panel of the part of the yarn it lies in (DESIGN.md M6).
        List<PointF> ControlsOnScreen(YarnCheck check, List<Point2> controls) =>
            YarnPlacement.ControlSections(check, controls).Zip(controls, (section, c) => ToScreen(section.Transform.Apply(c))).ToList();

        // The part of a yarn drawn under a point of the canvas, or null.
        YarnSection? SectionAt(YarnCheck check, PointF at) => check.Sections.FirstOrDefault(section =>
        {
            PointF[] screen = section.Points.Select(ToScreen).ToArray();
            return Enumerable.Range(0, screen.Length - 1).Any(i => DistanceToSegment(at, screen[i], screen[i + 1]) <= PickRadius);
        });

        PointF ToScreen(Point3d p) => ToScreen(new Point2(p.X, p.Y));

        Point2 ToWorld(PointF p) => new Point2(left + p.X / scale, top - p.Y / scale);

        // Draws a yarn in the colour of its type. A yarn with a problem gets a red outline, a selected yarn a light blue one.
        // `yarnId` is the stored yarn drawn, for the hover highlight and the halo of a new yarn, or null.
        void DrawYarn(Graphics g, YarnType type, List<Point2> controls, YarnCheck check, bool selected, Guid? yarnId = null)
        {
            System.Drawing.Color typeColor = YarnPreviewConduit.TypeColors[type.Id];
            Color color = Color.FromArgb(typeColor.R, typeColor.G, typeColor.B, 255);
            // Each part of the yarn on the panel it lies on, and of its circuit.
            List<PointF[]> yarn = check.Sections.Select(section => section.Points.Select(ToScreen).ToArray()).ToList();
            List<PointF[]> circuit = YarnPlacement.CircuitParts(check, type).Select(part => part.Points.Select(ToScreen).ToArray()).ToList();
            // A yarn on one panel that would be only a few pixels long at this zoom is drawn as a mark of a fixed size
            // instead, through its circuit and along its direction (agent's Rhino test, 2026-11-10): with the whole garment
            // in view, a 30 mm yarn was a dot, and which way it lay could not be seen.
            const float markLength = 22, markCircuit = 10;
            if (yarn.Count == 1 && circuit.Count == 1 && type.Length * scale < markLength)
            {
                PointF a = yarn[0][0], b = yarn[0][^1], c0 = circuit[0][0], c1 = circuit[0][^1];
                float length = (float)Distance(a, b);
                if (length > 0)
                {
                    float ux = (b.X - a.X) / length, uy = (b.Y - a.Y) / length, mx = (c0.X + c1.X) / 2, my = (c0.Y + c1.Y) / 2;
                    yarn[0] = new[] { new PointF(mx - ux * markLength / 2, my - uy * markLength / 2), new PointF(mx + ux * markLength / 2, my + uy * markLength / 2) };
                    circuit[0] = new[] { new PointF(mx - ux * markCircuit / 2, my - uy * markCircuit / 2), new PointF(mx + ux * markCircuit / 2, my + uy * markCircuit / 2) };
                }
            }

            // The yarn with round ends and turns; the circuit, which is rigid, thicker and with square ends.
            void Draw(Color c, float extra)
            {
                using var yarnPen = new Pen(c, 3 + extra) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round };
                foreach (PointF[] line in yarn)
                    g.DrawLines(yarnPen, line);
                using var circuitPen = new Pen(c, 8 + extra) { LineJoin = PenLineJoin.Round, LineCap = extra > 0 ? PenLineCap.Round : PenLineCap.Butt };
                foreach (PointF[] line in circuit)
                    g.DrawLines(circuitPen, line);
            }
            // A yarn that was just added: a halo in its colour that grows and fades.
            if (yarnId != null && pulses.TryGetValue(yarnId.Value, out double since))
            {
                double t = Math.Clamp((clock.Elapsed.TotalSeconds - since) / PulseSeconds, 0, 1);
                Draw(Color.FromArgb(color.Rb, color.Gb, color.Bb, (int)(150 * (1 - t))), (float)(4 + 18 * t));
            }
            // A yarn that crosses seams: on each panel it lies on, the whole yarn is also drawn thin and dashed, as if
            // the panel went on past its seams. The parts on other panels are drawn where those panels lie in the canvas,
            // often far away, and without this the yarn seemed to vanish where it crossed a seam (Junke, 2026-10-09).
            if (check.Sections.Count > 1)
            {
                using var ghost = new Pen(Color.FromArgb(color.Rb, color.Gb, color.Bb, 140), 1) { DashStyle = DashStyles.Dash };
                foreach (YarnSection section in check.Sections.Where(sec => sec.Panel != null))
                    g.DrawLines(ghost, check.Path.Select(p => ToScreen(section.Transform.Apply(p))));
            }
            // Under the yarn: red for a problem, light blue for the selection, a soft band of its own colour under the
            // mouse, and otherwise a thin white edge that sets it off from the wires and the panel edges.
            if (check.Problem != null)
                Draw(InvalidColor, 4);
            else if (selected)
                Draw(HighlightOutline, 5);
            else if (yarnId != null && yarnId == hoveredYarn)
                Draw(Color.FromArgb(color.Rb, color.Gb, color.Bb, 70), 7);
            else
                Draw(Color.FromArgb(255, 255, 255, 220), 2);
            Draw(color, 0);
            if (!selected)
                return;
            foreach (PointF s in ControlsOnScreen(check, controls))
                DrawControl(g, s, Colors.White);
        }

        // A control point of the selected yarn or wire: a round handle, larger under the mouse.
        void DrawControl(Graphics g, PointF s, Color fill)
        {
            float r = Distance(mouse, s) <= PickRadius ? ControlSize + 2 : ControlSize;
            g.FillEllipse(fill, s.X - r, s.Y - r, 2 * r, 2 * r);
            using var ring = new Pen(SelectedColor, 1.5f);
            g.DrawEllipse(ring, s.X - r, s.Y - r, 2 * r, 2 * r);
        }

        // A filled box with round corners and a border, for the notes, the hover boxes, and the keys.
        static void DrawBox(Graphics g, RectangleF box, Color fill, Color border)
        {
            IGraphicsPath path = GraphicsPath.GetRoundRect(box, 4);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // The canvas can have its new size only after SizeChanged: when the assistant's card opened beside it, the
            // view was not fitted again (agent's Rhino test, 2026-11-10). So the fit is also done here.
            if (autoFit && viewStart == null && FitTarget() is { } fit)
                (left, top, scale) = fit;
            Graphics g = e.Graphics;
            DrawGrid(g);
            g.AntiAlias = true;
            // With "Show stretch" on, the panels are coloured by stretch instead of filled white (DESIGN.md M8).
            if (model.ShowStretch == null || model.Panels.Count == 0)
                foreach ((string panelId, Point3d[] outline) in model.Outlines2d)
                {
                    // Each panel lies on the canvas like a piece of paper, with a soft shadow below it.
                    PointF[] screen = outline.Select(ToScreen).ToArray();
                    foreach ((float drop, int alpha) in new[] { (5f, 8), (3f, 12), (1.5f, 16) })
                        g.FillPolygon(Color.FromArgb(20, 30, 50, alpha), screen.Select(p => new PointF(p.X, p.Y + drop)).ToArray());
                    g.FillPolygon(panelId == highlightedPanel ? HighlightFill : PanelFill, screen);
                }
            else
            {
                (Bitmap image, RectangleF world) = StretchImage(model.ShowStretch.Value);
                PointF corner = ToScreen(new Point2(world.X, world.Y));
                g.ImageInterpolation = ImageInterpolation.Medium;
                g.DrawImage(image, new RectangleF(corner.X, corner.Y, (float)(world.Width * scale), (float)(world.Height * scale)));
            }
            // While a yarn is placed with the assistant's guidance on, the panels are coloured by how well each place
            // suits it, over their white.
            if (guideOn && placing != null && model.ShowStretch == null && model.Panels.Count > 0)
            {
                (Bitmap image, RectangleF world) = GuideImage(placing);
                PointF corner = ToScreen(new Point2(world.X, world.Y));
                g.ImageInterpolation = ImageInterpolation.Medium;
                g.DrawImage(image, new RectangleF(corner.X, corner.Y, (float)(world.Width * scale), (float)(world.Height * scale)));
            }
            Eto.Drawing.Font font = SystemFonts.Default();
            var named = new HashSet<string>();
            foreach ((string panelId, Point3d[] outline) in model.Outlines2d)
            {
                using var edge = new Pen(panelId == highlightedPanel ? SelectedColor : PanelEdge, panelId == highlightedPanel ? 2 : 1.25f) { LineJoin = PenLineJoin.Round };
                PointF[] screen = outline.Select(ToScreen).ToArray();
                g.DrawPolygon(edge, screen);
                // The panel's name under it, if the panel is wide enough on the screen to carry it.
                string name = model.Panels.Find(p => p.Id == panelId)?.Name ?? "";
                SizeF nameSize = g.MeasureString(font, name);
                float minX = screen.Min(p => p.X), maxX = screen.Max(p => p.X);
                if (named.Add(panelId) && maxX - minX >= nameSize.Width)
                    g.DrawText(font, panelId == highlightedPanel ? SelectedColor : LabelColor, new PointF((minX + maxX - nameSize.Width) / 2, screen.Max(p => p.Y) + 6), name);
            }

            // The keep-out regions (Junke, 2026-11-10): hatched grey, with a dashed outline, blue when selected.
            System.Drawing.Color keepOutColor = YarnPreviewConduit.KeepOutColor;
            Color keepOut = Color.FromArgb(keepOutColor.R, keepOutColor.G, keepOutColor.B, 255);
            void DrawRegion(PointF[] corners, Color outline, bool dashed)
            {
                var path = new GraphicsPath();
                path.AddLines(corners);
                path.CloseFigure();
                g.FillPath(Color.FromArgb(outline.Rb, outline.Gb, outline.Bb, 28), path);
                g.SetClip(path);
                float x0 = corners.Min(p => p.X), x1 = corners.Max(p => p.X), y0 = corners.Min(p => p.Y), y1 = corners.Max(p => p.Y);
                using (var hatch = new Pen(Color.FromArgb(outline.Rb, outline.Gb, outline.Bb, 90), 1))
                    for (float x = x0 - (y1 - y0); x < x1; x += 8)
                        g.DrawLine(hatch, x, y1, x + (y1 - y0), y0);
                g.ResetClip();
                using var edge = new Pen(outline, 1.5f) { LineJoin = PenLineJoin.Round };
                if (dashed)
                    edge.DashStyle = DashStyles.Dash;
                g.DrawPath(edge, path);
            }
            foreach ((Guid id, string _, Point2[] corners) in model.KeepOuts)
                DrawRegion(corners.Select(ToScreen).ToArray(), id == selectedRegion ? SelectedColor : keepOut, id != selectedRegion);
            for (int i = 0; showSeams && i < model.Seams.Count; i++)
            {
                Color color = SeamColors[i % SeamColors.Length];
                using var seamPen = new Pen(color, i == hoveredSeam ? 6 : 3);
                foreach (SeamSide side in new[] { model.Seams[i].A, model.Seams[i].B })
                {
                    g.DrawLines(seamPen, side.Curve.Select(ToScreen));
                    // The seam number in a small circle at the middle of each side.
                    PointF middle = ToScreen(YarnPath.Slice(side.Curve, 0, YarnPath.Length(side.Curve) / 2)[^1]);
                    string number = (i + 1).ToString();
                    SizeF size = g.MeasureString(font, number);
                    float radius = Math.Max(size.Width, size.Height) / 2 + 2;
                    g.FillEllipse(Colors.White, middle.X - radius, middle.Y - radius, 2 * radius, 2 * radius);
                    g.DrawEllipse(color, middle.X - radius, middle.Y - radius, 2 * radius, 2 * radius);
                    g.DrawText(font, color, new PointF(middle.X - size.Width / 2, middle.Y - size.Height / 2), number);
                }
            }

            // The wires (DESIGN.md M7 step 3), under the yarns they come out of.
            System.Drawing.Color wireColor = YarnPreviewConduit.WireColor;
            // After "Generate wires", each wire is drawn in from its start (RevealWires).
            double shown = revealStart == null ? 1 : 1 - Math.Pow(1 - Math.Clamp((clock.Elapsed.TotalSeconds - revealStart.Value) / RevealSeconds, 0, 1), 3);
            Color wireInk = Color.FromArgb(wireColor.R, wireColor.G, wireColor.B, 255);
            using (var wirePen = new Pen(wireInk, 2) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round })
            using (var hoverPen = new Pen(Color.FromArgb(wireColor.R, wireColor.G, wireColor.B, 60), 8) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round })
            {
                foreach ((int number, List<WireSection> sections) in model.Wires)
                {
                    double total = sections.Sum(s => YarnPath.Length(s.Points)), before = 0;
                    foreach (WireSection section in sections)
                    {
                        double length = YarnPath.Length(section.Points), upTo = Math.Min(length, total * shown - before);
                        before += length;
                        if (upTo <= 0)
                            continue;
                        PointF[] line = (upTo < length ? YarnPath.Slice(section.Points, 0, upTo) : section.Points).Select(ToScreen).ToArray();
                        if (number == hoveredWire && number != selectedWire)
                            g.DrawLines(hoverPen, line);
                        g.DrawLines(wirePen, line);
                    }
                }
                // The jumpers that join the yarns of each yarn group.
                foreach ((string _, WireSection jumper) in model.Jumpers)
                    g.DrawLines(wirePen, jumper.Points.Select(ToScreen));
            }
            // The selected wire (DESIGN.md M7 step 4): blue, with its control points; the ends of each section, which stay,
            // are drawn grey.
            if (selectedWire != null && model.Wires.Find(w => w.Number == selectedWire).Sections is { } shownWire)
            {
                using var selectedPen = new Pen(SelectedColor, 3) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round };
                foreach (WireSection section in editWire ?? shownWire)
                {
                    g.DrawLines(selectedPen, section.Points.Select(ToScreen));
                    for (int k = 0; k < (section.Controls?.Count ?? 0); k++)
                        DrawControl(g, ToScreen(section.Controls![k]), k == 0 || k == section.Controls.Count - 1 ? Color.FromArgb(200, 200, 200, 255) : Colors.White);
                }
            }

            foreach ((Guid id, YarnType type, List<Point2> controls, YarnCheck check) in model.Yarns2d)
            {
                if (id != selected)
                    DrawYarn(g, type, controls, check, false, id);
                else if (dragging)
                    DrawYarn(g, editType!, editControls, editCheck!, true);
                else
                    DrawYarn(g, type, controls, check, true);
            }
            if (showConnections)
                DrawConnections(g, font);
            if (placing != null && placeArray != null)
                foreach ((List<Point2> arrayControls, YarnCheck arrayCheck) in placeArray)
                    DrawYarn(g, placeType!, arrayControls, arrayCheck, false);
            else if (placing != null && placeControls != null)
                DrawYarn(g, placeType!, placeControls, placeCheck!, false);
            if (placing != null && placeControls == null && mouseSeen)
            {
                // Off every panel: a red cross, since no yarn can go here.
                using var cross = new Pen(InvalidColor, 2);
                g.DrawLine(cross, new PointF(mouse.X - 6, mouse.Y - 6), new PointF(mouse.X + 6, mouse.Y + 6));
                g.DrawLine(cross, new PointF(mouse.X - 6, mouse.Y + 6), new PointF(mouse.X + 6, mouse.Y - 6));
            }
            else if (placing != null && turning)
            {
                // While the yarn is turned: a line from its circuit to the mouse.
                using var aim = new Pen(FreeColor, 1) { DashStyle = DashStyles.Dash };
                g.DrawLine(aim, ToScreen(placeStart!.Value), mouse);
            }
            // The region being drawn: its corners so far and the line to the mouse, or the rectangle being dragged.
            if (drawingRegion != null && regionPoints.Count > 0)
            {
                Color ink = drawingRegion == RegionUse.KeepOut ? keepOut : FreeColor;
                List<Point2> corners = regionDrag ? RectangleCorners(regionPoints[0], ToWorld(mouse)) : regionPoints.Append(ToWorld(mouse)).ToList();
                if (corners.Count >= 3)
                    DrawRegion(corners.Select(ToScreen).ToArray(), ink, true);
                else
                    g.DrawLine(ink, ToScreen(corners[0]), ToScreen(corners[1]));
                // The first corner: a click on it closes the region, once there are three corners.
                PointF first = ToScreen(regionPoints[0]);
                bool closes = !regionDrag && regionPoints.Count >= 3 && Distance(mouse, first) <= 2 * PickRadius;
                float r = closes ? 7 : 4;
                g.FillEllipse(closes ? SnapColor : Colors.White, first.X - r, first.Y - r, 2 * r, 2 * r);
                g.DrawEllipse(closes ? SnapColor : ink, first.X - r, first.Y - r, 2 * r, 2 * r);
                foreach (PointF corner in regionDrag ? Array.Empty<PointF>() : regionPoints.Skip(1).Select(ToScreen))
                {
                    g.FillEllipse(Colors.White, corner.X - 3, corner.Y - 3, 6, 6);
                    g.DrawEllipse(ink, corner.X - 3, corner.Y - 3, 6, 6);
                }
            }

            DrawGuide(g, font);
            DrawLengthBox(g, font);
            if (model.ShowStretch != null && model.Panels.Count > 0)
                DrawStretchKey(g, font, model.ShowStretch.Value);
            DrawScaleBar(g, font);
            DrawNotes(g, font);

            // A small box with text to the right of a point, for hover details.
            void InfoBox(PointF at, string text, Color border)
            {
                SizeF size = g.MeasureString(font, text);
                var box = new RectangleF(at.X + MarkerRadius + 4, at.Y - size.Height / 2 - 4, size.Width + 12, size.Height + 8);
                // It stays inside the canvas.
                box.X = Math.Max(4, Math.Min(box.X, Width - box.Width - 4));
                DrawBox(g, box, Color.FromArgb(255, 255, 255, 245), border);
                g.DrawText(font, Colors.Black, new PointF(box.X + 6, box.Y + 4), text);
            }

            foreach ((PointF marker, string _) in Markers())
            {
                g.FillEllipse(Colors.White, marker.X - MarkerRadius - 1.5f, marker.Y - MarkerRadius - 1.5f, 2 * MarkerRadius + 3, 2 * MarkerRadius + 3);
                g.FillEllipse(InvalidColor, marker.X - MarkerRadius, marker.Y - MarkerRadius, 2 * MarkerRadius, 2 * MarkerRadius);
                SizeF mark = g.MeasureString(font, "!");
                g.DrawText(font, Colors.White, new PointF(marker.X - mark.Width / 2, marker.Y - mark.Height / 2), "!");
            }
            if (hoveredMarker != null)
                InfoBox(hoveredMarker.Value.Marker, hoveredMarker.Value.Text, InvalidColor);
            else if (hoveredSeam >= 0)
            {
                Seam seam = model.Seams[hoveredSeam];
                string Describe(SeamSide side) =>
                    $"{model.Panels.Find(pn => pn.Id == side.PanelId)!.Name} ({YarnPath.Length(side.Curve):F0} mm)";
                InfoBox(mouse, $"Seam {hoveredSeam + 1}: {Describe(seam.A)} is sewn to {Describe(seam.B)}", SeamColors[hoveredSeam % SeamColors.Length]);
            }
        }

        // The terminals of the yarns as small rings, a dashed line for each connection of the chain, and each yarn's place
        // in the chain next to the terminal the bus comes in at (the first yarn, where it leaves). The lines are straight:
        // they show which ends are joined, not where the wires will run (DESIGN.md M7 step 1).
        void DrawConnections(Graphics g, Eto.Drawing.Font font)
        {
            List<ChainLink> chain = model.Chain;
            (Terminal Start, Terminal End) Ends(int link) => model.Bus[chain[link].Yarn].Ends;
            using var dashed = new Pen(ConnectionColor, 1.5f) { DashStyle = DashStyles.Dash };
            for (int i = 0; i + 1 < chain.Count; i++)
                g.DrawLine(dashed, ToScreen(Wiring.Out(Ends(i), chain[i].Reversed).Point), ToScreen(Wiring.In(Ends(i + 1), chain[i + 1].Reversed).Point));
            foreach ((Guid _, YarnType _, (Terminal start, Terminal end)) in model.Bus)
                foreach (Terminal terminal in new[] { start, end })
                {
                    PointF p = ToScreen(terminal.Point);
                    g.FillEllipse(Colors.White, p.X - 4, p.Y - 4, 8, 8);
                    g.DrawEllipse(ConnectionColor, p.X - 4, p.Y - 4, 8, 8);
                }
            for (int i = 0; i < chain.Count; i++)
            {
                PointF p = ToScreen(i == 0 ? Wiring.Out(Ends(i), chain[i].Reversed).Point : Wiring.In(Ends(i), chain[i].Reversed).Point);
                string number = (i + 1).ToString();
                SizeF size = g.MeasureString(font, number);
                var box = new RectangleF(p.X + 7, p.Y - size.Height - 7, size.Width + 6, size.Height + 2);
                g.FillRectangle(ConnectionColor, box);
                g.DrawText(font, Colors.White, new PointF(box.X + 3, box.Y + 1), number);
            }
        }

        // Notes at the top left of the canvas, one under the other: why there is no chain (with "Show connections" on), and
        // that the wires no longer join the yarns of the chain.
        void DrawNotes(Graphics g, Eto.Drawing.Font font)
        {
            var notes = new List<string>();
            if (showConnections && model.BusNote != null)
                notes.Add(model.BusNote);
            if (!model.WiresCurrent)
                notes.Add("The yarns changed after the wires were generated. Click \"Generate wires\" again.");
            float y = 8;
            foreach (string note in notes)
            {
                SizeF size = g.MeasureString(font, note);
                var box = new RectangleF(8, y, size.Width + 20, size.Height + 10);
                // Amber: something for the user to do.
                DrawBox(g, box, Color.FromArgb(255, 248, 225, 255), Color.FromArgb(230, 160, 20, 255));
                g.FillRectangle(Color.FromArgb(230, 160, 20, 255), new RectangleF(box.X, box.Y + 3, 3, box.Height - 6));
                g.DrawText(font, Colors.Black, new PointF(box.X + 12, box.Y + 5), note);
                y += box.Height + 4;
            }
        }

        // The four corners of the rectangle between two opposite corners.
        static List<Point2> RectangleCorners(Point2 a, Point2 b) =>
            new List<Point2> { a, new Point2(b.X, a.Y), b, new Point2(a.X, b.Y) };

        // A very light grid behind the panels, as in a Rhino viewport (Junke, 2026-11-10): lines a round number of
        // millimetres apart, at least 14 pixels at the current zoom, and every fifth line a little darker. The lines are
        // one pixel wide and drawn without smoothing, on whole pixels, so they stay thin.
        void DrawGrid(Graphics g)
        {
            double step = new double[] { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 }.FirstOrDefault(mm => mm * scale >= 14, 5000);
            using var minor = new Pen(Color.FromArgb(234, 237, 241, 255), 1);
            using var major = new Pen(Color.FromArgb(225, 229, 235, 255), 1);
            g.AntiAlias = false;
            for (long i = (long)Math.Ceiling(left / step); i * step <= left + Width / scale; i++)
            {
                float x = (float)Math.Round((i * step - left) * scale) + 0.5f;
                g.DrawLine(i % 5 == 0 ? major : minor, x, 0, x, Height);
            }
            for (long j = (long)Math.Ceiling((top - Height / scale) / step); j * step <= top; j++)
            {
                float y = (float)Math.Round((top - j * step) * scale) + 0.5f;
                g.DrawLine(j % 5 == 0 ? major : minor, 0, y, Width, y);
            }
        }

        // A scale bar at the bottom right: a round number of millimetres, 60 to 150 pixels long at the current zoom.
        void DrawScaleBar(Graphics g, Eto.Drawing.Font font)
        {
            if (model.Panels.Count == 0)
                return;
            double length = new double[] { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 }.FirstOrDefault(mm => mm * scale >= 60, 5000);
            float pixels = (float)(length * scale), x1 = Width - 14, y = Height - 14;
            using var pen = new Pen(LabelColor, 1.5f);
            g.DrawLine(pen, x1 - pixels, y, x1, y);
            g.DrawLine(pen, x1 - pixels, y - 4, x1 - pixels, y);
            g.DrawLine(pen, x1, y - 4, x1, y);
            string text = length >= 1000 ? $"{length / 1000:0.#} m" : $"{length:0} mm";
            SizeF size = g.MeasureString(font, text);
            g.DrawText(font, LabelColor, new PointF(x1 - pixels / 2 - size.Width / 2, y - size.Height - 5), text);
        }

        // The panels coloured by stretch, each triangle in the colour of its stretch, as a picture of the whole layout at
        // about 1 pixel per millimetre (the triangles are about 10 mm). It is drawn once for each measure and set of
        // panels, and then only scaled and moved with the view. A first version drew it for the current view, so every
        // pan and zoom drew the about 36,000 triangles of the sample again, which made the canvas slow (Junke, 2026-10-15).
        (Bitmap Image, RectangleF World) StretchImage(YarnPreviewConduit.StretchMeasure measure)
        {
            var key = (measure, model.Panels, model.StretchAllPoses, model.ShownPose);
            if (stretchImage != null && stretchKey.Equals(key))
                return stretchImage.Value;
            stretchImage?.Image.Dispose();
            List<Point2> all = model.Panels.SelectMany(p => p.Vertices2d).ToList();
            double minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
            // At most 4096 pixels on the longer side.
            double pixelsPerMm = Math.Min(1, 4096 / Math.Max(maxX - minX, maxY - minY));
            int width = (int)Math.Ceiling((maxX - minX) * pixelsPerMm) + 1, height = (int)Math.Ceiling((maxY - minY) * pixelsPerMm) + 1;
            var image = new Bitmap(width, height, PixelFormat.Format32bppRgba);
            PointF ToImage(Point2 p) => new PointF((float)((p.X - minX) * pixelsPerMm), (float)((maxY - p.Y) * pixelsPerMm));
            using (var g = new Graphics(image))
                foreach (Core.Panel panel in model.Panels)
                {
                    (double Largest, double Area)[] stretch = model.StretchOf(panel);
                    for (int t = 0; t < panel.Triangles.Length; t += 3)
                    {
                        System.Drawing.Color c = model.ColorOf(measure, stretch[t / 3].Largest, stretch[t / 3].Area);
                        g.FillPolygon(Color.FromArgb(c.R, c.G, c.B, 255),
                            ToImage(panel.Vertices2d[panel.Triangles[t]]), ToImage(panel.Vertices2d[panel.Triangles[t + 1]]), ToImage(panel.Vertices2d[panel.Triangles[t + 2]]));
                    }
                }
            // The world rectangle the picture covers: from the top left corner (minX, maxY), width and height in millimetres.
            stretchImage = (image, new RectangleF((float)minX, (float)maxY, (float)(width / pixelsPerMm), (float)(height / pixelsPerMm)));
            stretchKey = key;
            return stretchImage.Value;
        }

        (Bitmap Image, RectangleF World)? stretchImage;
        (YarnPreviewConduit.StretchMeasure, List<Core.Panel>?, bool, string?) stretchKey;

        // The colour key of the stretch, at the bottom left of the canvas.
        void DrawStretchKey(Graphics g, Eto.Drawing.Font font, YarnPreviewConduit.StretchMeasure measure)
        {
            const float width = 240, height = 12, margin = 12;
            if (measure == YarnPreviewConduit.StretchMeasure.Circuit)
            {
                // Two swatches: where a circuit may not go, and where it may.
                float left = margin, top = Height - margin - 2 * (height + 6) - 20;
                string poses = model.StretchAllPoses ? "most over all poses" : $"pose: {model.ShownPose ?? "as imported"}";
                g.FillRectangle(Color.FromArgb(255, 255, 255, 220), new RectangleF(left - 6, top - 6, width + 12, 2 * (height + 6) + 32));
                g.DrawText(font, Colors.Black, new PointF(left, top - 2), $"Circuits (FPC), {poses}");
                (System.Drawing.Color Color, string Text)[] rows =
                {
                    (YarnPreviewConduit.CircuitForbiddenColor, $"May not go: stretch over {model.CircuitLimit:0.#}%"),
                    (YarnPreviewConduit.CircuitAllowedColor, "May go"),
                };
                for (int i = 0; i < rows.Length; i++)
                {
                    float y0 = top + 18 + i * (height + 6);
                    g.FillRectangle(Color.FromArgb(rows[i].Color.R, rows[i].Color.G, rows[i].Color.B, 255), new RectangleF(left, y0, 24, height));
                    g.DrawRectangle(PanelEdge, left, y0, 24, height);
                    g.DrawText(font, Colors.Black, new PointF(left + 30, y0 - 2), rows[i].Text);
                }
                return;
            }
            (double Percent, System.Drawing.Color _)[] scale = YarnPreviewConduit.StretchScale;
            double low = scale[0].Percent, high = scale[^1].Percent;
            float x = margin, y = Height - margin - height - 18;
            string title = (measure == YarnPreviewConduit.StretchMeasure.Largest ? "Largest stretch" : "Change of area")
                + (model.StretchAllPoses ? ", most over all poses" : $", pose: {model.ShownPose ?? "as imported"}");
            g.FillRectangle(Color.FromArgb(255, 255, 255, 220), new RectangleF(x - 6, y - 24, width + 12, height + 48));
            g.DrawText(font, Colors.Black, new PointF(x, y - 20), title);
            for (int i = 0; i < width; i++)
            {
                System.Drawing.Color c = YarnPreviewConduit.StretchColor(low + (high - low) * i / width);
                g.FillRectangle(Color.FromArgb(c.R, c.G, c.B, 255), new RectangleF(x + i, y, 1, height));
            }
            g.DrawRectangle(PanelEdge, x, y, width, height);
            foreach ((double percent, System.Drawing.Color _) in scale)
            {
                string label = percent == high ? $"{percent:F0}%+" : percent == low ? $"{percent:F0}%-" : $"{percent:F0}%";
                SizeF size = g.MeasureString(font, label);
                float at = x + (float)((percent - low) / (high - low)) * width;
                g.DrawText(font, Colors.Black, new PointF(Math.Clamp(at - size.Width / 2, x - 6, x + width + 6 - size.Width), y + height + 2), label);
            }
        }

        // The length box next to the yarn (Junke, 2026-10-15): the length of the yarn being placed, next to the mouse, or
        // of the selected yarn, next to its end. A length being typed shows in it, with a caret, until Enter confirms it.
        void DrawLengthBox(Graphics g, Eto.Drawing.Font font)
        {
            PointF at;
            double? length;
            if (placing != null)
                (at, length) = (mouse, fixedLength);
            else if (placing == null && selected != null && !dragging)
            {
                var yarn = model.Yarns2d.First(y => y.Id == selected);
                (at, length) = (ToScreen(yarn.Check.Sections[^1].Points[^1]), yarn.Type.Length);
            }
            else
                return;
            bool typing = typedLength.Length > 0;
            if (length == null && !typing)
                return;
            string text = typing ? typedLength : $"{length:0.#}";
            string unit = !typing && placing != null && fixedLength != null ? " mm, fixed" : " mm";
            SizeF textSize = g.MeasureString(font, text), unitSize = g.MeasureString(font, unit);
            float width = textSize.Width + unitSize.Width + 14, height = textSize.Height + 6;
            float x = Math.Min(at.X + 14, Width - width - 2), y = Math.Min(at.Y + 14, Height - height - 2);
            g.FillRectangle(Colors.White, new RectangleF(x, y, width, height));
            using (var border = new Pen(SelectedColor, typing ? 2 : 1))
                g.DrawRectangle(border, x, y, width, height);
            g.DrawText(font, Colors.Black, new PointF(x + 6, y + 3), text);
            if (typing)
                using (var caret = new Pen(Colors.Black, 1))
                    g.DrawLine(caret, x + 7 + textSize.Width, y + 3, x + 7 + textSize.Width, y + 3 + textSize.Height);
            g.DrawText(font, PanelEdge, new PointF(x + 8 + textSize.Width, y + 3), unit);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Buttons == MouseButtons.Alternate)
            {
                rightPress = e.Location;
                lastPan = e.Location;
                panning = false;
                return;
            }
            if (e.Buttons != MouseButtons.Primary)
                return;

            Point2 world = ToWorld(e.Location);
            if (drawingRegion != null)
            {
                // The first corner must be on a panel: the region belongs to that panel. A click on the first corner closes
                // the region. The second press of a double click adds no corner twice.
                if (regionPoints.Count == 0)
                {
                    regionPanel = model.Panels.Find(pn => PanelMapping.Locate2d(pn, world) != null);
                    if (regionPanel == null)
                    {
                        ShowHint("Rejected: the first corner of the region must be on a panel. Click a point on a panel.");
                        return;
                    }
                    regionPoints.Add(world);
                    regionPress = e.Location;
                    ShowHint($"Region on {regionPanel.Name}: click the next corners, then click the first corner again, double click, or press Enter to close it. " +
                        "Or keep the button down and drag a rectangle. Backspace removes the last corner. Esc or right click cancels.");
                }
                else if (regionPoints.Count >= 3 && Distance(e.Location, ToScreen(regionPoints[0])) <= 2 * PickRadius)
                    FinishRegion(regionPoints.ToList());
                else if (Distance(e.Location, ToScreen(regionPoints[^1])) > 2)
                    regionPoints.Add(world);
                Invalidate();
                return;
            }
            if (placing != null)
            {
                mouse = e.Location;
                mouseSeen = true;
                if (turning)
                {
                    // The second click: the yarn goes into the document as it is shown, with its circuit at the point
                    // of the first click, turned to the mouse. An array goes in as its yarns, in one undo step.
                    UpdatePlacePreview();
                    bool array = placeArray != null;
                    List<(List<Point2> Controls, YarnCheck Check)> yarns = placeArray ?? new List<(List<Point2>, YarnCheck)> { (placeControls!, placeCheck!) };
                    RhinoDoc placeDoc = RhinoDoc.ActiveDoc;
                    uint placeUndo = placeDoc.BeginUndoRecord(array ? "Place yarn array" : "Place yarn");
                    int layerIndex = YarnsLayerIndex(placeDoc);
                    foreach ((List<Point2> controls, YarnCheck _) in yarns)
                    {
                        var attributes = new ObjectAttributes { LayerIndex = layerIndex, Name = placing.Name };
                        attributes.SetUserString(YarnPreviewConduit.YarnTypeKey, placing.Id);
                        attributes.SetUserString(YarnPreviewConduit.YarnLengthKey, placeType!.Length.ToString("R", CultureInfo.InvariantCulture));
                        placeDoc.Objects.AddPolyline(controls.Select(c => new Point3d(c.X, c.Y, 0)), attributes);
                    }
                    placeDoc.EndUndoRecord(placeUndo);
                    // The design assistant counts single yarns: after an array it starts no next yarn by itself.
                    CancelPlacing(array ? null : placing);
                    int problems = yarns.Count(y => y.Check.Problem != null);
                    if (problems > 0)
                        ShowHint(array ? $"Warning: {problems} of the {yarns.Count} yarns of the array have a problem. Move the mouse over a red \"!\" to see it."
                            : $"Warning: {yarns[0].Check.Problem} Select the yarn and drag it to fix it.");
                    return;
                }
                // The first click sets where the circuit (FPC) goes, or the middle of an array; after it the yarn or the
                // array turns to the mouse.
                if (!model.Panels.Exists(pn => PanelMapping.Locate2d(pn, world) != null))
                {
                    ShowHint("Rejected: the circuit (FPC) must be on a panel. Click a point on a panel.");
                    return;
                }
                placeStart = world;
                turning = true;
                UpdatePlacePreview();
                Invalidate();
                return;
            }

            // A control point of the selected wire first (DESIGN.md M7 step 4). The ends of each section stay where they are.
            if (selectedWire != null && model.Wires.Find(w => w.Number == selectedWire).Sections is { } wireSections)
            {
                for (int s = 0; s < wireSections.Count && wireDragSection < 0; s++)
                {
                    List<Point2>? controls = wireSections[s].Controls;
                    int k = controls == null ? -1 : controls.FindIndex(1, Math.Max(0, controls.Count - 2), c => Distance(e.Location, ToScreen(c)) <= PickRadius);
                    if (k > 0)
                        (wireDragSection, wireDragPoint) = (s, k);
                }
                if (wireDragSection >= 0)
                {
                    editWire = wireSections.ToList();
                    return;
                }
            }

            // A control point of the selected yarn first, then its circuit, then any yarn.
            typedLength = "";
            selectedRegion = null;
            int point = -1;
            dragCircuit = false;
            var current = model.Yarns2d.Find(y => y.Id == selected);
            if (selected != null)
            {
                point = ControlsOnScreen(current.Check, current.Controls).FindIndex(c => Distance(e.Location, c) <= PickRadius);
                if (point >= 0)
                    dragMap = YarnPlacement.ControlSections(current.Check, current.Controls)[point].Transform;
                dragCircuit = point < 0 && YarnPlacement.CircuitParts(current.Check, current.Type).Any(part =>
                {
                    PointF[] screen = part.Points.Select(ToScreen).ToArray();
                    return Enumerable.Range(0, screen.Length - 1).Any(i => DistanceToSegment(e.Location, screen[i], screen[i + 1]) <= PickRadius);
                });
            }
            if (point < 0 && !dragCircuit)
            {
                selected = null;
                foreach (var yarn in model.Yarns2d)
                    if (SectionAt(yarn.Check, e.Location) is YarnSection section)
                    {
                        selected = yarn.Id;
                        current = yarn;
                        dragMap = section.Transform;
                        break;
                    }
            }
            if (selected != null)
            {
                dragging = true;
                dragPoint = point;
                dragAnchor = dragMap.Invert(world);
                editControls = current.Controls.ToList();
                editCheck = current.Check;
                editType = current.Type;
            }
            // A click on a wire, not on a yarn, selects the wire (DESIGN.md M7 step 4).
            selectedWire = selected == null ? WireAt(e.Location) : null;
            if (selectedWire != null)
            {
                HighlightPanel(null);
                ShowHint(model.Wires.Find(w => w.Number == selectedWire).Sections.Any(s => s.Controls == null)
                    ? "This wire was generated before wires could be changed. Press \"Generate wires\" to change it."
                    : $"Wire {selectedWire}. {WireSelectedHint}");
                Invalidate();
                return;
            }
            // A click in a keep-out region, not on a yarn or a wire, selects the region.
            int region = selected == null ? model.KeepOuts.FindIndex(k => Core.Panel.Inside(k.Points, world)) : -1;
            if (region >= 0)
            {
                selectedRegion = model.KeepOuts[region].Id;
                HighlightPanel(null);
                ShowHint("Keep-out region: no yarn and no wire may go into it. Delete removes it. Esc clears the selection.");
                Invalidate();
                return;
            }
            // A click on a panel, not on a yarn, shows which part of the 3D garment the panel is.
            Core.Panel? clickedPanel = selected == null ? model.Panels.Find(pn => PanelMapping.Locate2d(pn, world) != null) : null;
            HighlightPanel(clickedPanel?.Id);
            ShowHint(selected != null ? $"{current.Type.Name}, {current.Type.Length:0.#} mm. {SelectedHint}"
                : clickedPanel != null ? $"{clickedPanel.Name} is highlighted in the 3D view. Click outside the panels or press Esc to clear."
                : DefaultHint);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouse = e.Location;
            mouseSeen = true;
            model.ClearHover();
            if (regionPress != null && !regionDrag && regionPoints.Count == 1 && Distance(e.Location, regionPress.Value) > DragTolerance)
                regionDrag = true;
            // What the mouse is over, when nothing is being placed, drawn, or dragged: it is highlighted, and the cursor
            // becomes a hand.
            if (placing == null && drawingRegion == null && !dragging && wireDragSection < 0 && rightPress == null)
            {
                int over = model.Yarns2d.FindIndex(y => SectionAt(y.Check, e.Location) != null);
                hoveredYarn = over >= 0 ? model.Yarns2d[over].Id : null;
                hoveredWire = over >= 0 ? null : WireAt(e.Location);
                Cursor = hoveredYarn != null || hoveredWire != null ? Cursors.Pointer : Cursors.Default;
            }
            if (rightPress != null)
            {
                if (!panning && Distance(e.Location, rightPress.Value) > ClickTolerance)
                    panning = true;
                if (panning)
                {
                    autoFit = false;
                    viewStart = null;
                    left -= (e.Location.X - lastPan.X) / scale;
                    top += (e.Location.Y - lastPan.Y) / scale;
                    lastPan = e.Location;
                }
            }
            UpdatePlacePreview();
            if (wireDragSection >= 0)
            {
                WireSection section = editWire![wireDragSection];
                List<Point2> controls = section.Controls!.ToList();
                controls[wireDragPoint] = ToWorld(e.Location);
                editWire[wireDragSection] = section with { Points = Wiring.Curve(controls, YarnEndAt(section, controls[0]), YarnEndAt(section, controls[^1])), Controls = controls };
                ShowHint(Wiring.Leaves(editWire[wireDragSection]) != null ? $"Warning: {WireLeavesProblem}" : WireSelectedHint);
            }
            if (dragging)
            {
                var yarn = model.Yarns2d.First(y => y.Id == selected);
                // A dragged point follows the mouse on the panel under it: the yarn's part on that panel gives the map
                // to the yarn's own plane. That part moves while the yarn changes, so the map is taken again on every
                // move; a map fixed at the start of the drag let the point jump away from the mouse (Junke, 2026-10-15).
                Point2 world = ToWorld(e.Location);
                if (dragPoint >= 0 && editCheck!.Sections.FirstOrDefault(sec => sec.Panel != null && PanelMapping.Locate2d(sec.Panel, world) != null) is YarnSection under)
                    dragMap = under.Transform;
                Point2 own = dragMap.Invert(world);
                editType = yarn.Type;
                if (dragCircuit)
                    // The middle of the circuit goes to the point of the yarn nearest the mouse, as far as the circuit fits.
                    editType = yarn.Type.WithCircuitAt(yarn.Type.CircuitWithin(YarnPlacement.LengthTo(yarn.Check, world)));
                else if (dragPoint >= 0)
                    editControls = YarnPath.Pull(yarn.Controls, dragPoint, own, yarn.Type.Length);
                else
                {
                    double dx = own.X - dragAnchor.X, dy = own.Y - dragAnchor.Y;
                    editControls = yarn.Controls.Select(c => new Point2(c.X + dx, c.Y + dy)).ToList();
                }
                editCheck = YarnPlacement.CheckCircuit(YarnPlacement.Check(model.Panels, editType, editControls, model.CrossableSeams), editType,
                    model.Yarns2d.Where(y => y.Id != yarn.Id).Select(y => (y.Type, y.Check)));
                model.ShowLive(editType, editCheck, yarn.Id);
                ShowHint(editCheck.Problem != null ? "Warning: " + editCheck.Problem
                    : dragCircuit ? $"The circuit is {editType.CircuitCenter - editType.CircuitLength / 2:0} mm from the start of the yarn. {SelectedHint}" : SelectedHint);
            }
            hoveredSeam = -1;
            for (int i = 0; showSeams && i < model.Seams.Count && hoveredSeam < 0; i++)
                foreach (SeamSide side in new[] { model.Seams[i].A, model.Seams[i].B })
                {
                    PointF[] screen = side.Curve.Select(ToScreen).ToArray();
                    for (int k = 0; k + 1 < screen.Length; k++)
                        if (DistanceToSegment(e.Location, screen[k], screen[k + 1]) <= PickRadius)
                            hoveredSeam = i;
                }
            hoveredMarker = null;
            foreach (var m in Markers())
                if (Distance(e.Location, m.Marker) <= MarkerRadius + 2)
                    hoveredMarker = m;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (rightPress != null)
            {
                bool wasClick = !panning;
                rightPress = null;
                panning = false;
                if (wasClick && placing != null && turning)
                    LetGo();
                else if (wasClick && placing != null)
                    CancelPlacing();
                else if (wasClick && drawingRegion != null)
                    CancelRegion();
                return;
            }
            if (regionPress != null)
            {
                regionPress = null;
                if (regionDrag)
                    FinishRegion(RectangleCorners(regionPoints[0], ToWorld(e.Location)));
                return;
            }
            if (wireDragSection >= 0)
            {
                List<WireSection> changed = editWire!;
                bool moved = !changed[wireDragSection].Controls!.SequenceEqual(model.Wires.Find(w => w.Number == selectedWire).Sections[wireDragSection].Controls!);
                (wireDragSection, wireDragPoint, editWire) = (-1, -1, null);
                if (moved)
                    CommitWire(selectedWire!.Value, changed, "Edit wire");
                Invalidate();
                return;
            }
            if (!dragging)
                return;
            dragging = false;
            model.ClearLive();
            var yarn = model.Yarns2d.First(y => y.Id == selected);
            if (dragCircuit)
            {
                dragCircuit = false;
                if (editType!.CircuitCenter == yarn.Type.CircuitCenter)
                    return;
                ShowHint(editCheck!.Problem != null ? $"Warning: {editCheck.Problem}" : SelectedHint);
                RhinoDoc moveDoc = RhinoDoc.ActiveDoc;
                ObjectAttributes moved = moveDoc.Objects.FindId(yarn.Id).Attributes.Duplicate();
                moved.SetUserString(YarnPreviewConduit.YarnCircuitCenterKey, editType.CircuitCenter.ToString("R", CultureInfo.InvariantCulture));
                uint moveUndo = moveDoc.BeginUndoRecord("Move circuit");
                moveDoc.Objects.ModifyAttributes(yarn.Id, moved, true);
                moveDoc.EndUndoRecord(moveUndo);
                return;
            }
            if (editControls.SequenceEqual(yarn.Controls))
                return;
            ShowHint(editCheck!.Problem != null ? $"Warning: {editCheck.Problem}" : SelectedHint);
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            uint undo = doc.BeginUndoRecord("Edit yarn");
            doc.Objects.Replace(yarn.Id, new PolylineCurve(editControls.Select(c => new Point3d(c.X, c.Y, 0))));
            doc.EndUndoRecord(undo);
        }

        // A double click on the selected yarn adds a control point there. A double click on one of its control points
        // removes it. The first click of the double click has already selected the yarn.
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (drawingRegion != null)
            {
                // The first click of the double click has added the last corner.
                e.Handled = true;
                if (e.Buttons == MouseButtons.Primary && regionPoints.Count >= 3)
                    FinishRegion(regionPoints.ToList());
                return;
            }
            if (e.Buttons == MouseButtons.Primary && placing == null && selectedWire != null
                && model.Wires.Find(w => w.Number == selectedWire).Sections is { } wire && wire.All(s => s.Controls != null))
            {
                // On the selected wire (DESIGN.md M7 step 4): a double click on a control point removes it, elsewhere on a
                // section adds one. The ends of each section stay.
                for (int s = 0; s < wire.Count; s++)
                {
                    List<Point2> wireControls = wire[s].Controls!;
                    int k = wireControls.FindIndex(1, Math.Max(0, wireControls.Count - 2), c => Distance(e.Location, ToScreen(c)) <= PickRadius);
                    PointF[] screen = wire[s].Points.Select(ToScreen).ToArray();
                    bool on = Enumerable.Range(0, screen.Length - 1).Any(i => DistanceToSegment(e.Location, screen[i], screen[i + 1]) <= PickRadius);
                    if (k < 0 && !on)
                        continue;
                    e.Handled = true;
                    (wireDragSection, wireDragPoint, editWire) = (-1, -1, null);
                    List<Point2> changed = k > 0 ? wireControls.Where((_, i) => i != k).ToList() : YarnPath.InsertControl(wireControls, ToWorld(e.Location));
                    List<WireSection> sections = wire.ToList();
                    sections[s] = wire[s] with { Points = Wiring.Curve(changed, YarnEndAt(wire[s], changed[0]), YarnEndAt(wire[s], changed[^1])), Controls = changed };
                    CommitWire(selectedWire.Value, sections, k > 0 ? "Remove wire point" : "Add wire point");
                    return;
                }
                return;
            }
            if (e.Buttons != MouseButtons.Primary || placing != null || selected == null)
                return;
            var yarn = model.Yarns2d.First(y => y.Id == selected);
            int point = ControlsOnScreen(yarn.Check, yarn.Controls).FindIndex(c => Distance(e.Location, c) <= PickRadius);
            YarnSection? onYarn = SectionAt(yarn.Check, e.Location);
            if (point < 0 && onYarn == null)
                return;
            e.Handled = true;
            dragging = false;
            model.ClearLive();
            if (point >= 0 && yarn.Controls.Count <= 2)
            {
                ShowHint("A yarn needs at least two control points. This one cannot be removed.");
                return;
            }

            List<Point2> controls = yarn.Controls.ToList();
            if (point >= 0)
                controls.RemoveAt(point);
            else
                controls = YarnPath.InsertControl(yarn.Controls, onYarn!.Transform.Invert(ToWorld(e.Location)));
            // The curve through the new points can be a little shorter: the end moves out until the yarn fits.
            YarnPath.ReachLength(controls, yarn.Type.Length);
            YarnCheck check = YarnPlacement.Check(model.Panels, yarn.Type, controls, model.CrossableSeams);
            ShowHint(check.Problem != null ? $"Warning: {check.Problem}" : SelectedHint);
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            uint undo = doc.BeginUndoRecord(point >= 0 ? "Remove control point" : "Add control point");
            doc.Objects.Replace(yarn.Id, new PolylineCurve(controls.Select(c => new Point3d(c.X, c.Y, 0))));
            doc.EndUndoRecord(undo);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            autoFit = false;
            // From the view it is gliding to, if it is: several wheel steps add up. The point under the mouse stays there.
            (double fromLeft, double fromTop, double fromScale) = viewStart != null ? viewTo : (left, top, scale);
            double anchorX = fromLeft + e.Location.X / fromScale, anchorY = fromTop - e.Location.Y / fromScale;
            double zoomed = fromScale * Math.Pow(1.2, e.Delta.Height);
            GlideTo(anchorX - e.Location.X / zoomed, anchorY + e.Location.Y / zoomed, zoomed);
        }

        static readonly Keys[] DigitKeys = { Keys.D0, Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7, Keys.D8, Keys.D9 };
        static readonly Keys[] KeypadKeys = { Keys.Keypad0, Keys.Keypad1, Keys.Keypad2, Keys.Keypad3, Keys.Keypad4, Keys.Keypad5, Keys.Keypad6, Keys.Keypad7, Keys.Keypad8, Keys.Keypad9 };

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (drawingRegion != null)
            {
                if (e.Key == Keys.Escape)
                    CancelRegion();
                else if (e.Key == Keys.Enter && regionPoints.Count >= 3)
                    FinishRegion(regionPoints.ToList());
                else if (e.Key == Keys.Backspace && regionPoints.Count > 1)
                {
                    regionPoints.RemoveAt(regionPoints.Count - 1);
                    Invalidate();
                }
                else
                    return;
                e.Handled = true;
                return;
            }
            // A length in mm can be typed while a yarn is placed or selected, and Enter confirms it.
            bool typing = placing != null || (placing == null && selected != null && !dragging);
            int digit = Math.Max(Array.IndexOf(DigitKeys, e.Key), Array.IndexOf(KeypadKeys, e.Key));
            if (typing && !e.IsChar && e.Modifiers == Keys.None && (digit >= 0 || ((e.Key == Keys.Period || e.Key == Keys.Decimal) && !typedLength.Contains('.')) || (e.Key == Keys.Backspace && typedLength.Length > 0)))
            {
                typedLength = e.Key == Keys.Backspace ? typedLength[..^1] : typedLength + (digit >= 0 ? digit.ToString(CultureInfo.InvariantCulture) : ".");
                ShowTypedLength();
            }
            else if (typing && e.Key == Keys.Enter && typedLength.Length > 0)
                ConfirmTypedLength();
            else if (e.Key == Keys.Escape && placing != null && turning)
                LetGo();
            else if (e.Key == Keys.Escape && placing != null)
                CancelPlacing();
            else if (e.Key == Keys.Escape)
            {
                typedLength = "";
                selected = null;
                selectedWire = null;
                selectedRegion = null;
                HighlightPanel(null);
                ShowHint(DefaultHint);
                Invalidate();
            }
            else if (e.Key == Keys.Delete && placing == null)
                DeleteSelected();
            // Rhino's undo shortcut does not reach the document while the canvas has the focus.
            // RhinoDoc.Undo() called outside a command leaves undo recording switched on, so every later
            // BeginUndoRecord returns 0 and the following edits cannot be undone (seen in Rhino 8.35, 2026-10-09).
            // The Undo command does not have this problem.
            else if (e.Control && e.Key == Keys.Z)
                RhinoApp.RunScript("_Undo", false);
            else
                return;
            e.Handled = true;
        }

        void ShowTypedLength()
        {
            if (placing != null)
                UpdatePlacePreview();
            else
            {
                YarnType type = model.Yarns2d.First(y => y.Id == selected).Type;
                ShowHint($"Typed: {typedLength} mm. Enter makes the {type.Name}, now {type.Length:0.#} mm, this long. Esc clears the selection.");
            }
            Invalidate();
        }

        // The typed length fixes the length of the yarn being placed, or changes the length of the selected yarn by
        // cutting or extending its end (Core.YarnPath.FitToLength).
        void ConfirmTypedLength()
        {
            YarnType type = placing ?? model.Yarns2d.First(y => y.Id == selected).Type;
            string typed = typedLength;
            typedLength = "";
            if (!double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out double length) || length < type.ShortestLength)
            {
                ShowHint($"Rejected: {typed} mm. A {type.Name} is at least {type.ShortestLength:0.#} mm long. Type another length.");
                return;
            }
            if (placing != null)
            {
                fixedLength = length;
                UpdatePlacePreview();
                Invalidate();
                return;
            }
            var yarn = model.Yarns2d.First(y => y.Id == selected);
            List<Point2> controls = YarnPath.FitToLength(yarn.Controls, length);
            // The circuit keeps its distance from the start, as far as it fits on the new length (Junke, 2026-10-22).
            YarnType changed = yarn.Type.WithLength(length);
            changed = changed.WithCircuitAt(changed.CircuitWithin(yarn.Type.CircuitCenter));
            YarnCheck check = YarnPlacement.CheckCircuit(YarnPlacement.Check(model.Panels, changed, controls, model.CrossableSeams), changed,
                model.Yarns2d.Where(y => y.Id != yarn.Id).Select(y => (y.Type, y.Check)));
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            ObjectAttributes attributes = doc.Objects.FindId(yarn.Id).Attributes.Duplicate();
            attributes.SetUserString(YarnPreviewConduit.YarnLengthKey, length.ToString("R", CultureInfo.InvariantCulture));
            attributes.SetUserString(YarnPreviewConduit.YarnCircuitCenterKey, changed.CircuitCenter.ToString("R", CultureInfo.InvariantCulture));
            uint undo = doc.BeginUndoRecord("Change yarn length");
            doc.Objects.Replace(yarn.Id, new PolylineCurve(controls.Select(c => new Point3d(c.X, c.Y, 0))));
            doc.Objects.ModifyAttributes(yarn.Id, attributes, true);
            doc.EndUndoRecord(undo);
            ShowHint(check.Problem != null ? $"Warning: {check.Problem}" : $"The {yarn.Type.Name} is now {length:0.#} mm long. {SelectedHint}");
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (e.Data.Contains(YarnDragFormat))
                e.Effects = DragEffects.Copy;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string id = e.Data.GetString(YarnDragFormat);
            StartPlacing(model.YarnTypes.First(t => t.Id == id));
        }

        static double Distance(PointF a, PointF b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        static double DistanceToSegment(PointF q, PointF a, PointF b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            double t = lengthSquared == 0 ? 0 : Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / lengthSquared, 0, 1);
            return Math.Sqrt(Math.Pow(q.X - (a.X + t * dx), 2) + Math.Pow(q.Y - (a.Y + t * dy), 2));
        }
    }
}
