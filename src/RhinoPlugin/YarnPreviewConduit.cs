using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.UI;
using YarnDesignEditor.Core;

namespace YarnDesignEditor
{
    // Reads the panels and the yarn instances from the document and draws each yarn at the matching
    // place on the 3D garment. A yarn instance is a polyline of control points on the hidden
    // "Yarn Instances 2D" layer, with its yarn type ID in a user string. The yarn is the smooth curve through
    // the control points, cut to the yarn length (Core.YarnPath). It is placed and edited in the 2D canvas.
    // Everything is recomputed on the next idle after any object is added, replaced, deleted, or undeleted.
    // A yarn that breaks a rule of Core.YarnPlacement.Check gets a red "!" marker at the problem. Moving the mouse
    // over the marker in a viewport shows the problem. While the canvas places or drags a yarn, that yarn is shown live.
    public class YarnPreviewConduit : DisplayConduit
    {
        public const string YarnsLayerName = "Yarn Instances 2D";
        public const string YarnTypeKey = "YarnType";

        // On a yarn: its own length in mm ("R" format, invariant culture), and for a yarn of a yarn group, the group's ID
        // and the yarn's number in it (Junke, 2026-10-15). A yarn without a length, saved before, has its type's default.
        public const string YarnLengthKey = "YarnLength";
        public const string YarnGroupKey = "YarnGroup";
        public const string YarnGroupIndexKey = "YarnGroupIndex";

        // On a yarn whose circuit is not in its middle: where the circuit is, mm from the yarn's start ("R" format,
        // invariant culture). The user drags it along the yarn (Junke, 2026-10-22).
        public const string YarnCircuitCenterKey = "YarnCircuitCenter";

        // Wires (DESIGN.md M7 step 3): one polyline per section on this hidden layer, with the wire's number in WireKey,
        // the section's order in WireSectionKey, and the panel ID in YarnEditorPanel.PanelIdKey. Wire n joins yarn
        // Chain[n - 1] to yarn Chain[n].
        public const string WiresLayerName = "Yarn Wires 2D";
        public const string WireKey = "YarnWire";
        public const string WireSectionKey = "YarnWireSection";
        // The control points of a section (DESIGN.md M7 step 4), as "x y" pairs joined by ";", and "1" on every section of
        // a wire the user has edited, which "Generate wires" keeps.
        public const string WireControlsKey = "YarnWireControls";
        public const string WireEditedKey = "YarnWireEdited";

        public static string ControlsText(IEnumerable<Point2> controls) =>
            string.Join(";", controls.Select(c => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{c.X:R} {c.Y:R}")));
        public static readonly Color WireColor = Color.FromArgb(45, 45, 45);

        // A keep-out region (Junke, 2026-11-10) is a closed polyline on this hidden layer, in the plane of its panel, with
        // KeepOutKey and the panel ID (YarnEditorPanel.PanelIdKey) in user strings. No yarn and no wire may go into it.
        public const string KeepOutLayerName = "Yarn Keep Out 2D";
        public const string KeepOutKey = "YarnKeepOut";
        public static readonly Color KeepOutColor = Color.FromArgb(110, 110, 110);

        // The preview is drawn on both sides of the fabric, this far from the mesh, so the shaded mesh does not hide it.
        const double SurfaceOffset = 0.5;

        // A warning marker is lifted this far (mm) off the fabric, and picked by the mouse within this many pixels.
        const double MarkerLift = 3;
        const int MarkerPickRadius = 10;

        static readonly Color WarningColor = Color.FromArgb(220, 0, 0);

        // One colour per yarn type, so the types can be told apart in the canvas, the 3D view, and the library.
        // Red is left out: it means a problem. Blue is left out: it means a selection.
        // Which stretch the "Show stretch" control shows (DESIGN.md M8): the largest principal stretch, the change of area,
        // or where a circuit (FPC) may not go.
        public enum StretchMeasure { Largest, Area, Circuit }

        // Where a circuit (FPC) may not go: the largest stretch there is over the strictest circuit limit of the library
        // (meeting of 2026-10-28). This is the display only. The check of each yarn samples its circuit's own footprint,
        // which is 10 mm long, about as long as a triangle, so a circuit next to a coloured triangle can still warn.
        public static readonly Color CircuitForbiddenColor = Color.FromArgb(239, 138, 98), CircuitAllowedColor = Color.FromArgb(247, 247, 247);

        public double CircuitLimit => YarnTypes.Min(t => t.CircuitMaxStretch);

        // The colour of a triangle, or of a vertex with the mean of its triangles, for the measure shown.
        public Color ColorOf(StretchMeasure measure, double largest, double area) => measure switch
        {
            StretchMeasure.Largest => StretchColor(largest),
            StretchMeasure.Area => StretchColor(area),
            _ => largest > CircuitLimit ? CircuitForbiddenColor : CircuitAllowedColor,
        };

        // The colour of a stretch in percent: blue for compressed, near white for unchanged, then yellow, orange, and
        // red at 20 percent and above. The same scale is used in the canvas, the 3D view, and the key in the canvas.
        public static readonly (double Percent, Color Color)[] StretchScale =
        {
            (-5, Color.FromArgb(49, 130, 189)), (0, Color.FromArgb(247, 247, 247)), (5, Color.FromArgb(254, 224, 139)),
            (10, Color.FromArgb(253, 141, 60)), (20, Color.FromArgb(215, 25, 28)),
        };

        public static Color StretchColor(double percent)
        {
            if (percent <= StretchScale[0].Percent)
                return StretchScale[0].Color;
            for (int i = 1; i < StretchScale.Length; i++)
                if (percent <= StretchScale[i].Percent)
                {
                    (double p0, Color c0) = StretchScale[i - 1];
                    (double p1, Color c1) = StretchScale[i];
                    double f = (percent - p0) / (p1 - p0);
                    return Color.FromArgb((int)(c0.R + f * (c1.R - c0.R)), (int)(c0.G + f * (c1.G - c0.G)), (int)(c0.B + f * (c1.B - c0.B)));
                }
            return StretchScale[^1].Color;
        }

        // The stretch shown, or null while "Show stretch" is off.
        public StretchMeasure? ShowStretch
        {
            get => showStretch;
            set
            {
                showStretch = value;
                stretchMeshes = null;
                RhinoDoc.ActiveDoc.Views.Redraw();
            }
        }

        // Whether the stretch shown is the most over all poses (true) or that of the pose the 3D view shows (false).
        public bool StretchAllPoses
        {
            get => stretchAllPoses;
            set
            {
                stretchAllPoses = value;
                stretchMeshes = null;
                RhinoDoc.ActiveDoc.Views.Redraw();
            }
        }

        // The stretch of each triangle of a panel (Core.Stretch): the most over all poses, or in the shown pose.
        public (double Largest, double Area)[] StretchOf(Core.Panel panel) =>
            stretchAllPoses ? Stretch.MostOverPoses(panel) : Stretch.OfTriangles(InShownPose(panel) with { OtherPoses = Array.Empty<Point3[]>() });

        // The names of the poses added to the garment (DESIGN.md M8 step 3), in the order of Core.Panel.OtherPoses.
        public List<string> PoseNames { get; private set; } = new List<string>();

        // The pose the 3D view shows, or null for the garment as imported. The 3D view shows a pose by showing its layer
        // and hiding the layers of the imported garment and avatar, and the yarns follow on the pose's 3D meshes.
        public string? ShownPose
        {
            get => shownPose;
            set
            {
                shownPose = value;
                RhinoDoc doc = RhinoDoc.ActiveDoc;
                void Show(string layerName, bool visible)
                {
                    if (doc.Layers.FindName(layerName) is Layer layer && layer.IsVisible != visible)
                    {
                        layer.IsVisible = visible;
                        doc.Layers.Modify(layer, layer.Index, true);
                    }
                }
                Show(YarnEditorPanel.Panels3dLayerName, value == null);
                Show(YarnEditorPanel.AvatarLayerName, value == null);
                foreach (string name in PoseNames)
                    Show(YarnEditorPanel.PoseLayerPrefix + name, name == value);
                stretchMeshes = null;
                dirty = true;
                if (highlighted != null)
                    HighlightPanel(highlighted);
                doc.Views.Redraw();
            }
        }

        // A panel with its 3D vertices in the shown pose.
        Core.Panel InShownPose(Core.Panel panel) => shownPose == null ? panel : panel with { Vertices3d = panel.OtherPoses[PoseNames.IndexOf(shownPose)] };

        public static readonly Dictionary<string, Color> TypeColors = new Dictionary<string, Color>
        {
            ["microcontroller"] = Color.FromArgb(70, 70, 160),
            ["led"] = Color.FromArgb(40, 160, 60),
            ["vibrotactile"] = Color.FromArgb(150, 90, 200),
            ["battery"] = Color.FromArgb(140, 90, 60),
            ["light_sensor"] = Color.FromArgb(225, 170, 0),
            ["temperature_humidity"] = Color.FromArgb(0, 160, 170),
            ["imu"] = Color.FromArgb(255, 110, 0),
            ["capacitive_touch"] = Color.FromArgb(230, 90, 170),
            ["ppg"] = Color.FromArgb(150, 150, 0),
        };

        // One yarn in 3D: its lines on both sides of the fabric in the colour of its type, and its warning marker
        // and problem, if any.
        sealed record Yarn3d(List<(Point3d[] Polyline, int Thickness)> Lines, Color Color, Point3d? Marker, string? Problem);

        List<(Guid Id, Yarn3d Shape)> stored = new List<(Guid, Yarn3d)>();
        Yarn3d? live;
        Guid? liveReplaces;
        (Point3d Marker, string Text)? hovered;
        Guid hoveredViewport;
        StretchMeasure? showStretch;
        // The garment coloured by stretch, 1 mm off the fabric on both sides, built when first drawn.
        Mesh[]? stretchMeshes;
        bool stretchAllPoses = true;
        string? shownPose;
        // Set when a document is opened, so the first update shows the garment as imported.
        bool resetPose;
        string? highlighted;
        Mesh[] highlightMeshes = Array.Empty<Mesh>();
        (Point3d At, string Name) highlightLabel;
        static readonly DisplayMaterial HighlightMaterial = new DisplayMaterial(Color.FromArgb(0, 120, 215), 0.5);
        readonly MarkerHover hover;
        bool dirty = true;

        public IReadOnlyList<YarnType> YarnTypes { get; } = YarnLibrary.Load();

        // The design assistant's knowledge (Core.Guide; Junke, 2026-11-10), and what can be measured at every triangle of
        // every panel, by panel ID: stretch, the gap to the avatar, bend, and facing. The sites take about two seconds
        // for the sample, so they are worked out when first asked for, and again only when the garment, its poses, or
        // the avatar change. In the document z is up and the avatar faces -y (YarnEditorPanel.RhinoMesh).
        public GuideData Assistant { get; } = Guide.Load();
        Dictionary<string, Site[]> sites = new Dictionary<string, Site[]>();
        string sitesOf = "";

        public IReadOnlyDictionary<string, Site[]> Sites()
        {
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            Layer? layer = doc.Layers.FindName(YarnEditorPanel.AvatarLayerName);
            var onLayer = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Mesh, HiddenObjects = true, LockedObjects = true, LayerIndexFilter = layer?.Index ?? -1 };
            List<Mesh> avatar = layer == null ? new List<Mesh>() : doc.Objects.GetObjectList(onLayer).Select(o => ((MeshObject)o).MeshGeometry).ToList();
            string of = string.Join("|", Panels.Select(p => $"{p.Id} {p.Vertices3d.Length} {p.Vertices3d[0]} {p.OtherPoses.Count}"))
                + "|" + string.Join(",", avatar.Select(m => m.Vertices.Count));
            if (of == sitesOf)
                return sites;
            var vertices = new List<Point3>();
            var triangles = new List<int>();
            foreach (Mesh mesh in avatar)
            {
                int first = vertices.Count;
                vertices.AddRange(mesh.Vertices.Select(v => new Point3(v.X, v.Y, v.Z)));
                foreach (MeshFace face in mesh.Faces)
                {
                    triangles.AddRange(new[] { first + face.A, first + face.B, first + face.C });
                    if (face.IsQuad)
                        triangles.AddRange(new[] { first + face.A, first + face.C, first + face.D });
                }
            }
            var body = new BodySurface(new TriangleMesh(vertices.ToArray(), triangles.ToArray()));
            sites = Guide.Sites(Panels, body, new Point3(0, 0, 1), new Point3(0, -1, 0));
            sitesOf = of;
            return sites;
        }

        // Panels rebuilt from the document, for placement checks in the canvas.
        public List<Core.Panel> Panels { get; private set; } = new List<Core.Panel>();

        // Per panel ID: how far the import moved the flat panel from its CLO 2D pattern position, or null for a
        // garment imported before design files existed. Read from the 2D mesh (YarnEditorPanel.LayoutOffsetKey).
        public Dictionary<string, Point2?> LayoutOffsets { get; private set; } = new Dictionary<string, Point2?>();

        // Outlines of the flat panels, for the 2D canvas.
        public List<(string PanelId, Point3d[] Points)> Outlines2d { get; private set; } = new List<(string, Point3d[])>();

        // Seams between panel edges, for the 2D canvas. Both sides of every seam are on panels in Panels.
        public List<Seam> Seams { get; private set; } = new List<Seam>();

        // The seams a yarn may cross: Seams without those of bands such as the neck ribbing (Core.YarnPlacement.CrossableSeams).
        public List<Seam> CrossableSeams { get; private set; } = new List<Seam>();

        // Yarn instances in 2D with the result of their check, for the canvas.
        public List<(Guid Id, YarnType Type, List<Point2> Controls, YarnCheck Check)> Yarns2d { get; private set; } = new List<(Guid, YarnType, List<Point2>, YarnCheck)>();

        // The bus (DESIGN.md M7): the yarns that start on a panel, with their terminals, and the chain from the one
        // microcontroller yarn, as indexes into Bus. The chain is empty without exactly one microcontroller yarn. BusNote
        // says why there is no chain, or how many yarns are left out, or is null.
        public List<(Guid Id, YarnType Type, (Terminal Start, Terminal End) Ends)> Bus { get; private set; } = new List<(Guid, YarnType, (Terminal, Terminal))>();
        public List<ChainLink> Chain { get; private set; } = new List<ChainLink>();
        public string? BusNote { get; private set; }

        // The wires in the document by number, and whether each still joins the terminals of its connection in Chain.
        // They do not after a yarn of the chain moved or the chain changed; then they must be generated again.
        public List<(int Number, List<WireSection> Sections)> Wires { get; private set; } = new List<(int, List<WireSection>)>();
        public bool WiresCurrent { get; private set; } = true;
        List<Yarn3d> wires3d = new List<Yarn3d>();

        // The document object of each wire section, by wire number and section order, and the wires edited by hand.
        public Dictionary<(int Wire, int Section), Guid> WireObjects { get; private set; } = new Dictionary<(int, int), Guid>();
        public HashSet<int> EditedWires { get; private set; } = new HashSet<int>();

        // The link of the chain a wire joins, 1 for the wire from the microcontroller yarn, or null if it does not join
        // ends of two yarns next to each other in the chain.
        public int? LinkOf(List<WireSection> wire)
        {
            bool AtEnd(Point2 p, int link)
            {
                (Terminal start, Terminal end) = Bus[Chain[link].Yarn].Ends;
                return Math.Abs(p.X - start.Point.X) + Math.Abs(p.Y - start.Point.Y) <= 0.01 || Math.Abs(p.X - end.Point.X) + Math.Abs(p.Y - end.Point.Y) <= 0.01;
            }
            for (int link = 1; link < Chain.Count; link++)
                if (AtEnd(wire[0].Points[0], link - 1) && AtEnd(wire[^1].Points[^1], link))
                    return link;
            return null;
        }

        // The yarn group of each yarn that has one, and the jumpers of the groups, worked out from their yarns (Core.Wiring.Snake).
        // A group is one unit of the bus, with the group's two terminals.
        public Dictionary<Guid, (string Group, int Index)> GroupOf { get; private set; } = new Dictionary<Guid, (string, int)>();
        public List<(string Group, WireSection Jumper)> Jumpers { get; private set; } = new List<(string, WireSection)>();

        // The keep-out regions in the document: the object, its panel, and its corners without the first one repeated.
        public List<(Guid Id, string PanelId, Point2[] Points)> KeepOuts { get; private set; } = new List<(Guid, string, Point2[])>();
        List<Yarn3d> keepOuts3d = new List<Yarn3d>();

        // Raised after Panels, Outlines2d, Yarns2d, the bus, and the wires are recomputed.
        public event Action? Updated;

        public YarnPreviewConduit()
        {
            RhinoDoc.AddRhinoObject += (sender, e) => dirty = true;
            RhinoDoc.DeleteRhinoObject += (sender, e) => dirty = true;
            RhinoDoc.UndeleteRhinoObject += (sender, e) => dirty = true;
            RhinoDoc.ReplaceRhinoObject += (sender, e) => dirty = true;
            // Moving a yarn's circuit changes only its attributes (Junke, 2026-10-22).
            RhinoDoc.ModifyObjectAttributes += (sender, e) => dirty = true;
            RhinoDoc.EndOpenDocument += (sender, e) => dirty = resetPose = true;
            RhinoApp.Idle += OnIdle;
            hover = new MarkerHover(this) { Enabled = true };
        }

        void OnIdle(object? sender, EventArgs e)
        {
            if (!dirty)
                return;
            dirty = false;
            RhinoDoc? doc = RhinoDoc.ActiveDoc;
            if (doc == null)
                return;

            // Rebuild the panels from the document. The 2D meshes are on a hidden layer.
            // The user can edit or delete the mesh objects, so each pair is checked before use.
            var meshes = new Dictionary<string, (string Name, List<Mesh> Mesh2d, List<Mesh> Mesh3d)>();
            var offsets = new Dictionary<string, Point2?>();
            // The 3D meshes of the added poses: pose name, then panel ID.
            var poses = new SortedDictionary<string, Dictionary<string, Mesh>>(StringComparer.Ordinal);
            var meshSettings = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Mesh, HiddenObjects = true, LockedObjects = true };
            foreach (RhinoObject obj in doc.Objects.GetObjectList(meshSettings))
            {
                string? poseName = obj.Attributes.GetUserString(YarnEditorPanel.PoseKey);
                string? posePanel = obj.Attributes.GetUserString(YarnEditorPanel.PosePanelKey);
                if (poseName != null && posePanel != null)
                {
                    poses.TryAdd(poseName, new Dictionary<string, Mesh>());
                    poses[poseName][posePanel] = ((MeshObject)obj).MeshGeometry;
                }
                string? id = obj.Attributes.GetUserString(YarnEditorPanel.PanelIdKey);
                if (id == null)
                    continue;
                // The import names the meshes "<pattern name> 2D" and "<pattern name> 3D".
                string name = obj.Attributes.Name;
                if (!meshes.ContainsKey(id))
                    meshes[id] = (name.EndsWith(" 2D") || name.EndsWith(" 3D") ? name[..^3] : name, new List<Mesh>(), new List<Mesh>());
                Mesh mesh = ((MeshObject)obj).MeshGeometry;
                if (obj.Attributes.GetUserString(YarnEditorPanel.PanelMeshKey) == "2D")
                {
                    meshes[id].Mesh2d.Add(mesh);
                    string? offset = obj.Attributes.GetUserString(YarnEditorPanel.LayoutOffsetKey);
                    double[]? xy = offset?.Split(' ').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    offsets[id] = xy == null ? null : new Point2(xy[0], xy[1]);
                }
                else
                    meshes[id].Mesh3d.Add(mesh);
            }

            var panels = new List<Core.Panel>();
            var outlines = new List<(string, Point3d[])>();
            foreach ((string id, (string name, List<Mesh> list2d, List<Mesh> list3d)) in meshes)
            {
                if (list2d.Count != 1 || list3d.Count != 1)
                {
                    RhinoApp.WriteLine($"Panel {name} ({id}) has {list2d.Count} 2D and {list3d.Count} 3D meshes. Expected one of each. Not shown.");
                    continue;
                }
                Mesh m2 = list2d[0], m3 = list3d[0];
                bool sameTopology = m2.Vertices.Count == m3.Vertices.Count && m2.Faces.Count == m3.Faces.Count;
                for (int f = 0; sameTopology && f < m2.Faces.Count; f++)
                {
                    MeshFace a = m2.Faces[f], b = m3.Faces[f];
                    sameTopology = !a.IsQuad && !b.IsQuad && a.A == b.A && a.B == b.B && a.C == b.C;
                }
                if (!sameTopology)
                {
                    RhinoApp.WriteLine($"Panel {name} ({id}): the 2D and 3D meshes no longer have the same vertices and triangles. Not shown.");
                    continue;
                }

                var v2 = new Point2[m2.Vertices.Count];
                var v3 = new Point3[m3.Vertices.Count];
                for (int i = 0; i < v2.Length; i++)
                {
                    v2[i] = new Point2(m2.Vertices[i].X, m2.Vertices[i].Y);
                    v3[i] = new Point3(m3.Vertices[i].X, m3.Vertices[i].Y, m3.Vertices[i].Z);
                }
                var triangles = new int[m2.Faces.Count * 3];
                for (int f = 0; f < m2.Faces.Count; f++)
                {
                    triangles[3 * f] = m2.Faces[f].A;
                    triangles[3 * f + 1] = m2.Faces[f].B;
                    triangles[3 * f + 2] = m2.Faces[f].C;
                }
                panels.Add(new Core.Panel(id, name, v3, v2, triangles));
                foreach (Polyline loop in m2.GetNakedEdges())
                    outlines.Add((id, loop.ToArray()));
            }

            // Each pose must have a mesh for every panel, with the panel's vertices and triangles. A pose that does not is
            // left out, with a message.
            var poseNames = new List<string>();
            foreach ((string poseName, Dictionary<string, Mesh> poseMeshes) in poses)
            {
                Core.Panel? wrong = panels.FirstOrDefault(p => !poseMeshes.TryGetValue(p.Id, out Mesh? m) || m.Vertices.Count != p.Vertices3d.Length || m.Faces.Count * 3 != p.Triangles.Length);
                if (wrong != null)
                {
                    RhinoApp.WriteLine($"Pose {poseName} has no mesh with the vertices and triangles of panel {wrong.Name} ({wrong.Id}). The pose is left out.");
                    continue;
                }
                poseNames.Add(poseName);
            }
            // The keep-out regions: closed polylines of at least three corners, each on a known panel. The layer can be
            // edited by hand, so each object is checked.
            var keepOuts = new List<(Guid Id, string PanelId, Point2[] Points)>();
            Layer? keepOutLayer = doc.Layers.FindName(KeepOutLayerName);
            var keepOutSettings = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Curve, HiddenObjects = true, LayerIndexFilter = keepOutLayer?.Index ?? -1 };
            foreach (RhinoObject obj in keepOutLayer == null ? Array.Empty<RhinoObject>() : doc.Objects.GetObjectList(keepOutSettings))
            {
                string? panelId = obj.Attributes.GetUserString(YarnEditorPanel.PanelIdKey);
                if (obj.Attributes.GetUserString(KeepOutKey) == null || !panels.Exists(p => p.Id == panelId)
                    || !((CurveObject)obj).CurveGeometry.TryGetPolyline(out Polyline polyline) || !polyline.IsClosed || polyline.Count < 4)
                {
                    RhinoApp.WriteLine($"Object {obj.Id} on layer {KeepOutLayerName} is not a keep-out region on a panel. Not used.");
                    continue;
                }
                keepOuts.Add((obj.Id, panelId!, polyline.Take(polyline.Count - 1).Select(q => new Point2(q.X, q.Y)).ToArray()));
            }
            for (int i = 0; i < panels.Count; i++)
                panels[i] = panels[i] with
                {
                    OtherPoses = poseNames.Select(n => poses[n][panels[i].Id].Vertices.Select(v => new Point3(v.X, v.Y, v.Z)).ToArray()).ToArray(),
                    KeepOut = keepOuts.Where(k => k.PanelId == panels[i].Id).Select(k => k.Points).ToArray(),
                };
            // Before the yarns are mapped to 3D, which uses the shown pose.
            PoseNames = poseNames;
            if (resetPose || (shownPose != null && !poseNames.Contains(shownPose)))
            {
                resetPose = false;
                ShownPose = null;
            }

            // Seams: two polylines per seam, sides A and B, on a hidden layer. Both must be there and lie on known panels.
            var sides = new Dictionary<string, Dictionary<string, SeamSide>>();
            Layer? seamsLayer = doc.Layers.FindName(YarnEditorPanel.SeamsLayerName);
            var seamSettings = new ObjectEnumeratorSettings
            {
                ObjectTypeFilter = ObjectType.Curve,
                HiddenObjects = true,
                LayerIndexFilter = seamsLayer?.Index ?? -1,
            };
            foreach (RhinoObject obj in seamsLayer == null ? Array.Empty<RhinoObject>() : doc.Objects.GetObjectList(seamSettings))
            {
                string? seamId = obj.Attributes.GetUserString(YarnEditorPanel.SeamIdKey);
                string? sideName = obj.Attributes.GetUserString(YarnEditorPanel.SeamSideKey);
                string? panelId = obj.Attributes.GetUserString(YarnEditorPanel.PanelIdKey);
                if (seamId == null || sideName == null || panelId == null || !((CurveObject)obj).CurveGeometry.TryGetPolyline(out Polyline polyline))
                {
                    RhinoApp.WriteLine($"Object {obj.Id} on layer {YarnEditorPanel.SeamsLayerName} is not a seam side. Not shown.");
                    continue;
                }
                sides.TryAdd(seamId, new Dictionary<string, SeamSide>());
                sides[seamId][sideName] = new SeamSide(panelId, polyline.Select(q => new Point2(q.X, q.Y)).ToArray());
            }
            var seams = new List<Seam>();
            foreach ((string seamId, Dictionary<string, SeamSide> pair) in sides)
            {
                if (pair.Count != 2 || !pair.ContainsKey("A") || !pair.ContainsKey("B")
                    || !panels.Exists(pn => pn.Id == pair["A"].PanelId) || !panels.Exists(pn => pn.Id == pair["B"].PanelId))
                {
                    RhinoApp.WriteLine($"Seam {seamId} does not have sides A and B on existing panels. Not shown.");
                    continue;
                }
                seams.Add(new Seam(seamId, pair["A"], pair["B"]));
            }

            // Sorted, so the canvas numbers the seams the same way every time.
            seams.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));

            List<Seam> crossable = YarnPlacement.CrossableSeams(panels, seams);
            var yarns = new List<(Guid, YarnType, List<Point2>, YarnCheck)>();
            var groupOf = new Dictionary<Guid, (string Group, int Index)>();
            var shapes = new List<(Guid, Yarn3d)>();
            Layer? yarnsLayer = doc.Layers.FindName(YarnsLayerName);
            var curveSettings = new ObjectEnumeratorSettings
            {
                ObjectTypeFilter = ObjectType.Curve,
                HiddenObjects = true,
                LayerIndexFilter = yarnsLayer?.Index ?? -1,
            };
            foreach (RhinoObject obj in yarnsLayer == null ? Array.Empty<RhinoObject>() : doc.Objects.GetObjectList(curveSettings))
            {
                // Yarns are changed only by the canvas, but the hidden layer can still be edited by hand.
                string? typeId = obj.Attributes.GetUserString(YarnTypeKey);
                YarnType? type = YarnTypes.FirstOrDefault(t => t.Id == typeId);
                if (type == null || !((CurveObject)obj).CurveGeometry.TryGetPolyline(out Polyline polyline))
                {
                    RhinoApp.WriteLine($"Object {obj.Id} on layer {YarnsLayerName} is not a polyline of a known yarn type. Not shown.");
                    continue;
                }
                string? lengthText = obj.Attributes.GetUserString(YarnLengthKey);
                if (lengthText != null)
                {
                    if (!double.TryParse(lengthText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double length)
                        || !(length >= type.ShortestLength))
                    {
                        RhinoApp.WriteLine($"Yarn {obj.Id} has the length '{lengthText}', which is not a number of mm of at least {type.ShortestLength}. Not shown.");
                        continue;
                    }
                    type = type.WithLength(length);
                }
                string? centerText = obj.Attributes.GetUserString(YarnCircuitCenterKey);
                if (centerText != null)
                {
                    if (!double.TryParse(centerText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double center)
                        || !(center >= type.CircuitLength / 2 && center <= type.Length - type.CircuitLength / 2))
                    {
                        RhinoApp.WriteLine($"Yarn {obj.Id} has its circuit at '{centerText}', which is not a place on the yarn where the whole circuit fits. Not shown.");
                        continue;
                    }
                    type = type.WithCircuitAt(center);
                }
                string? group = obj.Attributes.GetUserString(YarnGroupKey);
                if (group != null)
                    groupOf[obj.Id] = (group, int.TryParse(obj.Attributes.GetUserString(YarnGroupIndexKey), out int index) ? index : 0);
                List<Point2> controls = polyline.Select(p => new Point2(p.X, p.Y)).ToList();
                yarns.Add((obj.Id, type, controls, YarnPlacement.Check(panels, type, controls, crossable)));
            }
            // The rules of the circuits (hardware team, 2026-10-22): one of them is between yarns, so they are added once every
            // yarn is checked on its own.
            yarns = yarns.Select((y, i) => (y.Item1, y.Item2, y.Item3,
                YarnPlacement.CheckCircuit(y.Item4, y.Item2, yarns.Where((_, j) => j != i).Select(o => (o.Item2, o.Item4))))).ToList();
            foreach ((Guid id, YarnType type, List<Point2> _, YarnCheck check) in yarns)
                shapes.Add((id, Build(panels, type, check)));

            // The bus: the terminals of the yarns on panels, and the chain from the one microcontroller yarn.
            // A yarn group is one unit, joined inside like a snake, unless two of its yarns to be joined end on different
            // panels; then its yarns are units of their own.
            var bus = new List<(Guid Id, YarnType Type, (Terminal Start, Terminal End) Ends)>();
            var jumpers = new List<(string Group, WireSection Jumper)>();
            var groupNotes = new List<string>();
            foreach ((Guid id, YarnType type, List<Point2> _, YarnCheck check) in yarns)
                if (!groupOf.ContainsKey(id) && Wiring.Terminals(check) is { } ends)
                    bus.Add((id, type, ends));
            foreach (var group in yarns.Where(y => groupOf.ContainsKey(y.Item1)).GroupBy(y => groupOf[y.Item1].Group))
            {
                var members = group.OrderBy(y => groupOf[y.Item1].Index)
                    .Select(y => (Id: y.Item1, Type: y.Item2, Ends: Wiring.Terminals(y.Item4))).Where(m => m.Ends != null).ToList();
                if (members.Count == 0)
                    continue;
                if (Wiring.Snake(members.Select(m => m.Ends!.Value).ToList()) is { } snake)
                {
                    bus.Add((members[0].Id, members[0].Type, snake.Ends));
                    jumpers.AddRange(snake.Jumpers.Select(j => (group.Key, j)));
                }
                else
                {
                    groupNotes.Add($"A group of {members[0].Type.Name}s has yarns that end on different panels, so its yarns are wired one by one.");
                    bus.AddRange(members.Select(m => (m.Id, m.Type, m.Ends!.Value)));
                }
            }
            List<int> controllers = Enumerable.Range(0, bus.Count).Where(i => bus[i].Type.Id == "microcontroller").ToList();
            var chain = new List<ChainLink>();
            string? busNote = null;
            if (controllers.Count == 1)
                chain = Wiring.Chain(bus.Select(b => b.Ends).ToList(), controllers[0]);
            else
                busNote = controllers.Count == 0
                    ? "Place a Microcontroller Yarn: the bus starts there."
                    : $"The bus starts at one microcontroller yarn, and there are {controllers.Count}. Delete all but one.";
            int offPanels = yarns.Count(y => Wiring.Terminals(y.Item4) == null);
            if (offPanels > 0)
                busNote = (busNote == null ? "" : busNote + " ") + $"{offPanels} yarns start off every panel and are left out.";
            foreach (string note in groupNotes)
                busNote = (busNote == null ? "" : busNote + " ") + note;

            // The wires: the sections of each, in order. Objects on the layer can be edited by hand, so each is checked.
            Layer? wiresLayer = doc.Layers.FindName(WiresLayerName);
            var wireSettings = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Curve, HiddenObjects = true, LayerIndexFilter = wiresLayer?.Index ?? -1 };
            var wireParts = new SortedDictionary<int, SortedDictionary<int, WireSection>>();
            var wireObjects = new Dictionary<(int, int), Guid>();
            var editedWires = new HashSet<int>();
            foreach (RhinoObject obj in wiresLayer == null ? Array.Empty<RhinoObject>() : doc.Objects.GetObjectList(wireSettings))
            {
                Core.Panel? panel = panels.Find(p => p.Id == obj.Attributes.GetUserString(YarnEditorPanel.PanelIdKey));
                if (!int.TryParse(obj.Attributes.GetUserString(WireKey), out int number) || !int.TryParse(obj.Attributes.GetUserString(WireSectionKey), out int part)
                    || panel == null || !((CurveObject)obj).CurveGeometry.TryGetPolyline(out Polyline polyline))
                {
                    RhinoApp.WriteLine($"Object {obj.Id} on layer {WiresLayerName} is not a wire section on a panel. Not shown.");
                    continue;
                }
                wireParts.TryAdd(number, new SortedDictionary<int, WireSection>());
                // Wires generated before 2026-10-28 have no control points; they show, and are edited after generating again.
                string? controlsText = obj.Attributes.GetUserString(WireControlsKey);
                List<Point2>? controls = controlsText?.Split(';').Select(pair =>
                {
                    double[] xy = pair.Split(' ').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    return new Point2(xy[0], xy[1]);
                }).ToList();
                wireParts[number][part] = new WireSection(panel, polyline.Select(q => new Point2(q.X, q.Y)).ToList()) { Controls = controls };
                wireObjects[(number, part)] = obj.Id;
                if (obj.Attributes.GetUserString(WireEditedKey) == "1")
                    editedWires.Add(number);
            }
            List<(int Number, List<WireSection> Sections)> wires = wireParts.Select(w => (w.Key, w.Value.Values.ToList())).ToList();
            // Wire n joins an end of yarn Chain[n - 1] to an end of yarn Chain[n]: "Generate wires" chooses the ends.
            bool AtEnd(Point2 p, int link)
            {
                (Terminal start, Terminal end) = bus[chain[link].Yarn].Ends;
                return Math.Abs(p.X - start.Point.X) + Math.Abs(p.Y - start.Point.Y) <= 0.01 || Math.Abs(p.X - end.Point.X) + Math.Abs(p.Y - end.Point.Y) <= 0.01;
            }
            WiresCurrent = wires.All(w => w.Number >= 1 && w.Number < chain.Count && AtEnd(w.Sections[0].Points[0], w.Number - 1) && AtEnd(w.Sections[^1].Points[^1], w.Number));
            Bus = bus;
            Chain = chain;
            BusNote = busNote;
            Wires = wires;
            WireObjects = wireObjects;
            EditedWires = editedWires;
            wires3d = wires.Select(w => BuildWire(w.Sections)).Concat(jumpers.Select(j => BuildWire(new List<WireSection> { j.Jumper }))).ToList();
            GroupOf = groupOf;
            Jumpers = jumpers;
            KeepOuts = keepOuts;
            // Each region's outline on the 3D garment, as a closed wire section of its panel.
            keepOuts3d = keepOuts.Select(k => BuildWire(new List<WireSection> { new WireSection(panels.Find(p => p.Id == k.PanelId)!, k.Points.Append(k.Points[0]).ToList()) }) with { Color = KeepOutColor }).ToList();

            stored = shapes;
            if (highlighted != null && !panels.Exists(pn => pn.Id == highlighted))
                HighlightPanel(null);
            Panels = panels;
            stretchMeshes = null;
            LayoutOffsets = offsets;
            Outlines2d = outlines;
            Seams = seams;
            CrossableSeams = crossable;
            Yarns2d = yarns;
            doc.Views.Redraw();
            Updated?.Invoke();
        }

        // Shows a yarn that is being placed or dragged in the canvas. `replaces` is the stored yarn it hides, if any.
        public void ShowLive(YarnType type, YarnCheck check, Guid? replaces)
        {
            live = Build(Panels, type, check);
            liveReplaces = replaces;
            RhinoDoc.ActiveDoc.Views.Redraw();
        }

        // Shows which part of the 3D garment a panel is: a see-through blue copy of its 3D mesh, and its name.
        // Pass null to clear. The copy is drawn 1 mm off the fabric on both sides, so the garment does not hide it
        // and it does not flicker against the garment mesh.
        public void HighlightPanel(string? panelId)
        {
            highlighted = panelId;
            highlightMeshes = Array.Empty<Mesh>();
            if (panelId != null)
            {
                Core.Panel panel = InShownPose(Panels.Find(pn => pn.Id == panelId)!);
                var mesh = new Mesh();
                foreach (Point3 v in panel.Vertices3d)
                    mesh.Vertices.Add(v.X, v.Y, v.Z);
                for (int t = 0; t < panel.Triangles.Length; t += 3)
                    mesh.Faces.AddFace(panel.Triangles[t], panel.Triangles[t + 1], panel.Triangles[t + 2]);
                mesh.Normals.ComputeNormals();
                highlightMeshes = new[] { 1.0, -1.0 }
                    .Select(d => mesh.Offset(d) ?? throw new InvalidOperationException($"Rhino could not offset the 3D mesh of {panel.Name}."))
                    .ToArray();
                // The label sits on the garment, at the point nearest to the middle of the panel.
                highlightLabel = (mesh.ClosestPoint(mesh.GetBoundingBox(true).Center), panel.Name);
            }
            RhinoDoc.ActiveDoc.Views.Redraw();
        }

        // Hides the problem label of a 3D marker, for example when the mouse has moved on to the 2D canvas.
        public void ClearHover()
        {
            if (hovered == null)
                return;
            hovered = null;
            RhinoDoc.ActiveDoc.Views.Redraw();
        }

        public void ClearLive()
        {
            live = null;
            liveReplaces = null;
            RhinoDoc.ActiveDoc.Views.Redraw();
        }

        // A point of a panel in 3D, lifted `lift` mm along the surface normal.
        static Point3d To3d(Core.Panel panel, Core.MeshPoint located, double lift)
        {
            Point3 p = PanelMapping.To3d(panel, located);
            int t = located.Triangle * 3;
            Point3 a = panel.Vertices3d[panel.Triangles[t]], b = panel.Vertices3d[panel.Triangles[t + 1]], c = panel.Vertices3d[panel.Triangles[t + 2]];
            Vector3d normal = Vector3d.CrossProduct(new Vector3d(b.X - a.X, b.Y - a.Y, b.Z - a.Z), new Vector3d(c.X - a.X, c.Y - a.Y, c.Z - a.Z));
            normal.Unitize();
            return new Point3d(p.X, p.Y, p.Z) + normal * lift;
        }

        // A 2D path on a panel in 3D, in the shown pose, on both sides of the fabric: a line outside, then one inside, for
        // every stretch of the path that lies on the panel. A point where the path crosses a seam lies on the panel edge
        // only to within rounding, so a point within 0.01 mm of the panel counts as on it. Without this the 3D line would
        // stop short of the seam.
        List<Point3d[]> Lines3d(Core.Panel panel, List<Point2> path)
        {
            panel = InShownPose(panel);
            var lines = new List<Point3d[]>();
            var outside = new List<Point3d>();
            var inside = new List<Point3d>();
            void EndStretch()
            {
                if (outside.Count >= 2)
                {
                    lines.Add(outside.ToArray());
                    lines.Add(inside.ToArray());
                }
                outside = new List<Point3d>();
                inside = new List<Point3d>();
            }
            foreach (Point2 s in path)
            {
                Core.MeshPoint? located = PanelMapping.Locate2d(panel, s);
                if (located == null)
                {
                    Core.MeshPoint closest = PanelMapping.Closest2d(panel, s);
                    Point2 on = PanelMapping.To2d(panel, closest);
                    if (Math.Abs(on.X - s.X) + Math.Abs(on.Y - s.Y) <= 0.01)
                        located = closest;
                }
                if (located == null)
                {
                    EndStretch();
                    continue;
                }
                outside.Add(To3d(panel, located.Value, SurfaceOffset));
                inside.Add(To3d(panel, located.Value, -SurfaceOffset));
            }
            EndStretch();
            return lines;
        }

        // A wire in 3D (DESIGN.md M7 step 3), thinner than a yarn and dark. Its 2D sections are straight between a few
        // points, so they are sampled every 2 mm first; the 3D line between points far apart would cut through the garment.
        Yarn3d BuildWire(List<WireSection> wire)
        {
            var lines = new List<(Point3d[], int)>();
            foreach (WireSection section in wire)
            {
                var dense = new List<Point2> { section.Points[0] };
                for (int i = 0; i + 1 < section.Points.Count; i++)
                {
                    Point2 a = section.Points[i], b = section.Points[i + 1];
                    int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) / 2));
                    for (int k = 1; k <= steps; k++)
                        dense.Add(new Point2(a.X + (b.X - a.X) * k / steps, a.Y + (b.Y - a.Y) * k / steps));
                }
                lines.AddRange(Lines3d(section.Panel, dense).Select(line => (line, 2)));
            }
            return new Yarn3d(lines, WireColor, null, null);
        }

        // Maps a checked yarn to 3D. The part of the yarn that runs off its panel cannot be mapped and is left out.
        // Each part is drawn on its panel in the shown pose (DESIGN.md M8 step 3): the panels share their triangles in every pose.
        Yarn3d Build(List<Core.Panel> panels, YarnType type, YarnCheck check)
        {
            var lines = new List<(Point3d[], int)>();
            Point3d? lastMapped = null;

            // Adds a 2D path on both sides of the fabric. The end of the first stretch mapped is where the marker goes
            // if the problem is off every panel.
            void Add(Core.Panel panel, List<Point2> path, int thickness)
            {
                List<Point3d[]> mapped = Lines3d(panel, path);
                if (mapped.Count > 0)
                    lastMapped ??= mapped[0][^1];
                lines.AddRange(mapped.Select(line => (line, thickness)));
            }

            // Each part of the yarn on the panel it lies on (DESIGN.md M6), with the circuit part thicker.
            foreach (YarnSection section in check.Sections.Where(sec => sec.Panel != null))
                Add(section.Panel!, section.Points, 3);
            foreach ((Core.Panel? panel, List<Point2> part) in YarnPlacement.CircuitParts(check, type).Where(part => part.Panel != null))
                Add(panel!, part, 7);

            Color color = TypeColors[type.Id];
            if (check.Where == null)
                return new Yarn3d(lines, color, null, null);
            // The marker sits at the problem if that point is on a panel, otherwise at the end of the first mapped stretch.
            Point2 where = check.Where.Value;
            Core.Panel? markerPanel = new[] { check.Panel }.Concat(panels).FirstOrDefault(p => p != null && PanelMapping.Locate2d(p, where) != null);
            Point3d? marker = markerPanel != null ? To3d(InShownPose(markerPanel), PanelMapping.Locate2d(markerPanel, where)!.Value, MarkerLift) : lastMapped;
            return new Yarn3d(lines, color, marker, check.Problem);
        }

        IEnumerable<Yarn3d> Shown()
        {
            foreach ((Guid id, Yarn3d shape) in stored)
                if (id != liveReplaces)
                    yield return shape;
            if (live != null)
                yield return live;
        }

        // Called by MarkerHover when the mouse moves in a viewport.
        void Hover(RhinoView view, System.Drawing.Point mouse)
        {
            (Point3d, string)? found = null;
            foreach (Yarn3d shape in Shown())
            {
                if (shape.Marker == null)
                    continue;
                Point2d screen = view.ActiveViewport.WorldToClient(shape.Marker.Value);
                if (Math.Abs(screen.X - mouse.X) <= MarkerPickRadius && Math.Abs(screen.Y - mouse.Y) <= MarkerPickRadius)
                    found = (shape.Marker.Value, shape.Problem!);
            }
            if (found == hovered && view.ActiveViewport.Id == hoveredViewport)
                return;
            hovered = found;
            hoveredViewport = view.ActiveViewport.Id;
            view.Redraw();
        }

        // Each panel's 3D mesh coloured by its stretch, twice: 1 mm off the fabric on each side, so the garment does not
        // hide it. The mesh keeps the panel's own vertices, and each vertex gets the mean stretch of the triangles around
        // it, so the colours blend. A first version gave every triangle its own three vertices and colour: six times as
        // many vertices, and redrawing them on every mouse move while placing a yarn made the editor slow (Junke, 2026-10-15).
        Mesh[] BuildStretchMeshes(StretchMeasure measure)
        {
            var meshes = new List<Mesh>();
            foreach (Core.Panel imported in Panels)
            {
                (double Largest, double Area)[] stretch = StretchOf(imported);
                Core.Panel panel = InShownPose(imported);
                int[] tri = panel.Triangles;
                var sumLargest = new double[panel.Vertices3d.Length];
                var sumArea = new double[panel.Vertices3d.Length];
                var count = new int[panel.Vertices3d.Length];
                var normals = new Vector3d[panel.Vertices3d.Length];
                for (int t = 0; t < tri.Length; t += 3)
                {
                    Point3 a = panel.Vertices3d[tri[t]], b = panel.Vertices3d[tri[t + 1]], c = panel.Vertices3d[tri[t + 2]];
                    // Not unitized, so larger triangles count more in the vertex normal.
                    Vector3d normal = Vector3d.CrossProduct(new Vector3d(b.X - a.X, b.Y - a.Y, b.Z - a.Z), new Vector3d(c.X - a.X, c.Y - a.Y, c.Z - a.Z));
                    for (int k = 0; k < 3; k++)
                    {
                        sumLargest[tri[t + k]] += stretch[t / 3].Largest;
                        sumArea[tri[t + k]] += stretch[t / 3].Area;
                        count[tri[t + k]]++;
                        normals[tri[t + k]] += normal;
                    }
                }
                foreach (double side in new[] { 1.0, -1.0 })
                {
                    var mesh = new Mesh();
                    for (int i = 0; i < panel.Vertices3d.Length; i++)
                    {
                        Vector3d normal = normals[i];
                        normal.Unitize();
                        Point3 v = panel.Vertices3d[i];
                        mesh.Vertices.Add(new Point3d(v.X, v.Y, v.Z) + normal * side);
                        mesh.VertexColors.Add(ColorOf(measure, sumLargest[i] / count[i], sumArea[i] / count[i]));
                    }
                    for (int t = 0; t < tri.Length; t += 3)
                        mesh.Faces.AddFace(tri[t], tri[t + 1], tri[t + 2]);
                    meshes.Add(mesh);
                }
            }
            return meshes.ToArray();
        }

        protected override void PostDrawObjects(DrawEventArgs e)
        {
            if (showStretch != null)
            {
                stretchMeshes ??= BuildStretchMeshes(showStretch.Value);
                // It does not write depth, so it is still hidden behind the garment where it should be, but the yarns
                // drawn after it, 0.5 mm off the fabric, stay in front of it (Junke, 2026-10-15: it covered them).
                e.Display.PushDepthWriting(false);
                foreach (Mesh mesh in stretchMeshes)
                    e.Display.DrawMeshFalseColors(mesh);
                e.Display.PopDepthWriting();
            }

            foreach (Mesh mesh in highlightMeshes)
                e.Display.DrawMeshShaded(mesh, HighlightMaterial);

            // The wires first, so a yarn they come out of is drawn over them.
            foreach (Yarn3d wire in wires3d.Concat(keepOuts3d))
                foreach ((Point3d[] polyline, int thickness) in wire.Lines)
                    e.Display.DrawPolyline(polyline, wire.Color, thickness);

            // A yarn with a problem has a red outline: wider red lines under the yarn. They do not write depth, so
            // the yarn drawn at the same place stays in front of them.
            e.Display.PushDepthWriting(false);
            foreach (Yarn3d shape in Shown())
                if (shape.Problem != null)
                    foreach ((Point3d[] polyline, int thickness) in shape.Lines)
                        e.Display.DrawPolyline(polyline, WarningColor, thickness + 4);
            e.Display.PopDepthWriting();
            foreach (Yarn3d shape in Shown())
                foreach ((Point3d[] polyline, int thickness) in shape.Lines)
                    e.Display.DrawPolyline(polyline, shape.Color, thickness);

            // Warnings stay visible even when the garment or the avatar is in front of them.
            // They are drawn here and not in DrawForeground, which showed nothing in Rhino 8.35.
            e.Display.PushDepthTesting(false);
            if (highlighted != null)
                e.Display.DrawDot(highlightLabel.At, highlightLabel.Name, Color.FromArgb(0, 120, 215), Color.White);
            foreach (Yarn3d shape in Shown())
                if (shape.Marker != null)
                    e.Display.DrawDot(shape.Marker.Value, "!", WarningColor, Color.White);
            if (hovered != null && e.Viewport.Id == hoveredViewport)
            {
                // The problem as a label just above the marker. A text dot is used because Measure2dText and
                // Draw2dText did not give a usable box in Rhino 8.35.
                (Point3d marker, string text) = hovered.Value;
                Point2d screen = e.Viewport.WorldToClient(marker);
                e.Display.DrawDot((float)screen.X, (float)screen.Y - 24, text, Color.FromArgb(255, 255, 225), Color.Black);
            }
            e.Display.PopDepthTesting();
        }

        // Shows the problem of a warning marker while the mouse is over it in a viewport.
        sealed class MarkerHover : MouseCallback
        {
            readonly YarnPreviewConduit conduit;

            public MarkerHover(YarnPreviewConduit conduit) => this.conduit = conduit;

            protected override void OnMouseMove(MouseCallbackEventArgs e) => conduit.Hover(e.View, e.ViewportPoint);
        }
    }
}
