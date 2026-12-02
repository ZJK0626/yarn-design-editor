using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using Eto.Forms;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using YarnDesignEditor.Core;

namespace YarnDesignEditor
{
    // Rhino requires a GUID attribute and a constructor with no parameters
    // or with a single uint document serial number.
    // All editor features live in this panel. The plugin has one command, YarnEditor, that opens it.
    [Guid("c98c443c-7ffb-422f-bf31-fc11ca13135e")]
    public class YarnEditorPanel : Eto.Forms.Panel
    {
        internal const string PanelIdKey = "YarnPanelId";
        internal const string PanelMeshKey = "YarnPanelMesh";
        internal const string SeamIdKey = "YarnSeamId";
        internal const string SeamSideKey = "YarnSeamSide";
        internal const string SeamsLayerName = "Yarn Seams 2D";
        internal const string Panels3dLayerName = "Yarn Panels 3D";
        internal const string AvatarLayerName = "Yarn Avatar";

        // Other poses of the garment (DESIGN.md M8 step 3). Each pose is on its own layer, named with this prefix and the
        // pose name: one 3D mesh per panel, with the panel ID in PosePanelKey, and the avatar. Every object has the pose
        // name in PoseKey. The panel meshes have no PanelIdKey, so they are not taken for the panels themselves.
        internal const string PoseLayerPrefix = "Yarn Pose ";
        internal const string PoseKey = "YarnPose";
        internal const string PosePanelKey = "YarnPosePanelId";

        // On each 2D panel mesh: how far the import moved it from its CLO 2D pattern position, as "x y" in millimetres.
        // Design files store points in CLO pattern coordinates (DESIGN.md M5).
        internal const string LayoutOffsetKey = "YarnLayoutOffset";

        // Space between the 3D model and the flat panels, in millimetres.
        const double LayoutGap = 500;

        public YarnEditorPanel(uint documentSerialNumber)
        {
            YarnPreviewConduit model = YarnDesignEditorPlugIn.Instance.Preview;
            var canvas = new PatternCanvas(model);

            // The toolbar's buttons are drawn by ToolButton, each with an icon and its label (Junke, 2026-11-10).
            var importButton = new ToolButton("Import CLO garment...", ToolButton.GarmentIcon,
                "Import a garment exported from CLO 3D: pick its OBJ, with the avatar. The pattern JSON in the same folder is found. " +
                "If this document has a garment, the new one replaces it and the yarns move to it.");
            // On Windows one panel is reused for every document, so use the active document at click time.
            importButton.Click += () => ImportClo(RhinoDoc.ActiveDoc, model, this);
            // "Get from CLO..." is not in the toolbar for now (Junke, 2026-11-10). GetFromClo, below, and its icon,
            // ToolButton.GetIcon, are kept for when it comes back.
            var poseButton = new ToolButton("Add pose...", ToolButton.PoseIcon,
                "Add the same garment exported from CLO in another pose: pick its OBJ. Stretch warnings then use the most over all poses.");
            poseButton.Click += () => AddPose(RhinoDoc.ActiveDoc, model);
            // The pose the 3D view shows: the garment as imported, or one of the added poses.
            var poseChoice = new DropDown { Items = { "As imported" }, SelectedIndex = 0, ToolTip = "The pose the 3D view shows. Add poses with \"Add pose...\"." };
            bool fillingPoses = false;
            model.Updated += () =>
            {
                // Keep the list and the choice in step with the poses, which change with the document and its undo.
                List<string> names = new[] { "As imported" }.Concat(model.PoseNames).ToList();
                int shown = model.ShownPose == null ? 0 : names.IndexOf(model.ShownPose);
                fillingPoses = true;
                if (!names.SequenceEqual(poseChoice.Items.Select(i => i.Text)))
                {
                    poseChoice.Items.Clear();
                    foreach (string name in names)
                        poseChoice.Items.Add(name);
                }
                if (poseChoice.SelectedIndex != shown)
                    poseChoice.SelectedIndex = shown;
                fillingPoses = false;
            };
            poseChoice.SelectedIndexChanged += (sender, e) =>
            {
                if (fillingPoses)
                    return;
                model.ShownPose = poseChoice.SelectedIndex <= 0 ? null : model.PoseNames[poseChoice.SelectedIndex - 1];
                canvas.Invalidate();
            };
            var saveButton = new ToolButton("Save design...", ToolButton.SaveIcon, "Save the yarns of this design to a file, without the garment.");
            saveButton.Click += () => SaveDesign(model);
            var loadButton = new ToolButton("Load design...", ToolButton.LoadIcon, "Add the yarns of a design file to this garment, or to another garment.");
            loadButton.Click += () => LoadDesign(RhinoDoc.ActiveDoc, model, this);
            var deleteButton = new ToolButton("Delete", ToolButton.DeleteIcon, "Delete the selected yarn or keep-out region. The Delete key does the same.");
            deleteButton.Click += () => canvas.DeleteSelected();
            // Regions drawn on a panel (meeting of 2026-10-28; Junke, 2026-11-10): a keep-out region, where no yarn and no
            // wire may go, and a region to fill with several yarns of the type picked in the library (Core.RegionFill).
            var keepOutButton = new ToolButton("Keep-out region", ToolButton.KeepOutIcon,
                "Draw a region on a panel where no yarn and no wire may go: click its corners, or drag a rectangle. " +
                "Yarns and wires in it get a warning, and \"Generate wires\" goes round it. Click a region and press Delete to remove it.");
            keepOutButton.Click += () => canvas.StartKeepOut();
            var fillButton = new ToolButton("Fill region", ToolButton.FillIcon,
                "Pick a yarn in the library, press this, and draw a region on a panel: click its corners, or drag a rectangle. " +
                "The number of yarns set here is spread evenly in the region, each where it has no warning, and the wires are generated again. " +
                "The yarns are as short as the type allows, or as long as the length you typed and confirmed with Enter.");
            fillButton.Click += () => canvas.StartFill();
            var countStepper = new NumericStepper
            {
                Value = canvas.FillCount,
                MinValue = 1,
                MaxValue = 50,
                DecimalPlaces = 0,
                Increment = 1,
                Width = 60,
                ToolTip = "How many yarns \"Fill region\" places.",
            };
            countStepper.ValueChanged += (sender, e) => canvas.FillCount = (int)countStepper.Value;
            // Moves the selected yarn's circuit along it to the nearest place where the fabric under it hardly stretches
            // (DESIGN.md M8 step 5). Only when asked: the editor does not move a circuit by itself (Junke, 2026-10-28).
            var fitCircuitButton = new ToolButton("Fit circuit", ToolButton.FitCircuitIcon,
                "Move the circuit (FPC) of the selected yarn along it to the nearest place where the fabric under it stretches little enough.");
            fitCircuitButton.Click += () => canvas.FitSelectedCircuit();
            // An array of the yarn picked in the library (Core.YarnArray; Junke, 2026-11-10): rows and columns of it,
            // placed as one. The button is a toggle; its three numbers show in the toolbar only while it is on. Before,
            // a rectangle dragged on the canvas was filled with a yarn group, and "Group pitch" was always there.
            var arrayToggle = new ToolButton("Array", ToolButton.ArrayIcon,
                "Place the yarn picked in the library in rows and columns. Pick a yarn, press this, and set how many go in a row, how many in a column, and how far apart they are. " +
                "Then click a panel where the middle of the array goes, move the mouse to turn it, and click again.", toggle: true);
            arrayToggle.CheckedChanged += () => canvas.ArrayOn = arrayToggle.Checked;
            var perRowStepper = new NumericStepper { Value = canvas.ArrayPerRow, MinValue = 1, MaxValue = 20, DecimalPlaces = 0, Increment = 1, Width = 56, ToolTip = "How many yarns are in one row of the array." };
            perRowStepper.ValueChanged += (sender, e) => canvas.ArrayPerRow = (int)perRowStepper.Value;
            var perColumnStepper = new NumericStepper { Value = canvas.ArrayPerColumn, MinValue = 1, MaxValue = 20, DecimalPlaces = 0, Increment = 1, Width = 56, ToolTip = "How many yarns are in one column of the array: the number of rows." };
            perColumnStepper.ValueChanged += (sender, e) => canvas.ArrayPerColumn = (int)perColumnStepper.Value;
            var spacingStepper = new NumericStepper
            {
                Value = canvas.ArraySpacing,
                MinValue = 2,
                MaxValue = 500,
                DecimalPlaces = 0,
                Increment = 5,
                Width = 64,
                ToolTip = "How far apart the yarns of the array are, from the middle of one circuit to the middle of the next, along a row and from row to row. " +
                    "The yarns lie along the rows, so under the length of a yarn the yarns of a row lie on each other.",
            };
            spacingStepper.ValueChanged += (sender, e) => canvas.ArraySpacing = spacingStepper.Value;
            var fitButton = new ToolButton("Fit view", ToolButton.FitViewIcon, "Show all panels in the 2D design space.");
            fitButton.Click += () => canvas.FitView();
            // What the views show is switched by toggles: buttons that stay tinted while they are on.
            var seamsCheck = new ToolButton("Show seams", ToolButton.SeamsIcon, "Show which panel edges are sewn together.", toggle: true);
            seamsCheck.CheckedChanged += () => canvas.ShowSeams = seamsCheck.Checked;
            // The order in which the bus joins the yarns, before the wires are generated (DESIGN.md M7 step 1).
            var connectionsCheck = new ToolButton("Show connections", ToolButton.ConnectionsIcon,
                "Show which yarn ends the bus joins, in order from the microcontroller yarn. The dashed lines are not the wires.", toggle: true);
            connectionsCheck.CheckedChanged += () => canvas.ShowConnections = connectionsCheck.Checked;
            // Routes the wires of the chain (DESIGN.md M7 step 3).
            // The one filled button of the toolbar: after placing the yarns, this is the step that joins them.
            var wiresButton = new ToolButton("Generate wires", ToolButton.WiresIcon,
                "Route a wire for every connection of the chain from the microcontroller yarn, in place of the wires there are. " +
                "The distances the wires keep are placeholders.", primary: true);
            wiresButton.Click += () =>
            {
                canvas.RevealWires();
                GenerateWires(RhinoDoc.ActiveDoc, model);
            };
            // After "Fill region" the wires are generated again, once the model has taken up the new yarns, if there is
            // exactly one microcontroller yarn and so a chain. Its own undo step.
            canvas.RegionFilled += () =>
            {
                void Once()
                {
                    model.Updated -= Once;
                    if (model.Chain.Count > 1)
                    {
                        canvas.RevealWires();
                        GenerateWires(RhinoDoc.ActiveDoc, model);
                    }
                }
                model.Updated += Once;
            };
            // Colours the panels and the 3D garment by how much the fabric is stretched (DESIGN.md M8).
            var stretchCheck = new ToolButton("Show stretch", ToolButton.StretchIcon, "Colour the panels and the 3D garment by how much the fabric is stretched.", toggle: true);
            // The most over all poses, or the pose the 3D view shows (DESIGN.md M8 step 3).
            var stretchMeasure = new DropDown
            {
                // As wide as its shortest entries, so the View group fits in the first row; the list opens as wide as it needs.
                Width = 180,
                Items =
                {
                    "Largest stretch, all poses", "Largest stretch, shown pose", "Change of area, all poses", "Change of area, shown pose",
                    "Where circuits cannot go, all poses", "Where circuits cannot go, shown pose",
                },
                SelectedIndex = 0,
                ToolTip = "Which stretch to show: the largest stretch, the change of area, or where a circuit (FPC) may not go because the fabric stretches; the most over all poses or in the shown pose.",
            };
            void UpdateStretch()
            {
                model.StretchAllPoses = stretchMeasure.SelectedIndex % 2 == 0;
                model.ShowStretch = !stretchCheck.Checked ? null : (YarnPreviewConduit.StretchMeasure)(stretchMeasure.SelectedIndex / 2);
                canvas.Invalidate();
            }
            stretchCheck.CheckedChanged += UpdateStretch;
            stretchMeasure.SelectedIndexChanged += (sender, e) => UpdateStretch();

            // The hint wraps, so a long text cannot widen the panel and squeeze the canvas.
            var hint = new Label { Text = "1\n2", Wrap = WrapMode.Word };
            // Always two lines high. When the hint grew from one line to two and back, the canvas below it changed
            // size, the view moved, and the mouse was suddenly over another point (Junke, 2026-10-15). A longer hint is
            // cut, and its full text shows when the mouse rests on it. The label measures two lines itself, so its
            // padding counts too: two font line heights cut the second line in half.
            hint.Height = (int)Math.Ceiling(hint.GetPreferredSize().Height);
            // The hint sits in a bar whose colour says what kind it is (Junke, 2026-11-10): blue grey for what to do next,
            // amber for a warning, red for an action that was rejected.
            var hintBar = new Eto.Forms.Panel { Padding = new Eto.Drawing.Padding(10, 5), Content = hint };
            void ShowHint()
            {
                hint.Text = hint.ToolTip = canvas.Hint;
                hintBar.BackgroundColor = canvas.Hint.StartsWith("Warning") ? Eto.Drawing.Color.FromArgb(255, 243, 205, 255)
                    : canvas.Hint.StartsWith("Rejected") ? Eto.Drawing.Color.FromArgb(252, 224, 224, 255)
                    : Eto.Drawing.Color.FromArgb(229, 238, 250, 255);
            }
            ShowHint();
            canvas.HintChanged += ShowHint;

            // Information about the yarn type being placed or of the selected yarn (DESIGN.md M8 step 4): its values, one
            // on a line. Where each value comes from is no longer shown (Junke, 2026-11-10: the grey lines under the
            // values were notes for the team, not for the user). The sources stay in YarnLibrary.json.
            var infoTitle = new Label { Text = "1\n2", Font = Eto.Drawing.SystemFonts.Bold(), Wrap = WrapMode.Word };
            infoTitle.Height = (int)Math.Ceiling(infoTitle.GetPreferredSize().Height);
            var infoRows = new[] { "Length", "Circuit length", "Circuit centre", "Minimum bend radius", "Maximum stretch along the yarn", "Maximum stretch under the circuit" }
                .Select(name => (Name: new Label { Text = name, TextColor = Eto.Drawing.Color.FromArgb(110, 118, 130, 255) }, Value: new Label()))
                .ToArray();
            void ShowYarnInfo(YarnType? type)
            {
                infoTitle.Text = type?.Name ?? "Pick a yarn type in the library, or select a yarn on the canvas, to see its values.";
                double[] values = type == null ? new double[6] : new[] { type.Length, type.CircuitLength, type.CircuitCenter, type.MinBendRadius, type.MaxStretch, type.CircuitMaxStretch };
                string[] units = { " mm", " mm", " mm from the start", " mm", "%", "%" };
                for (int i = 0; i < infoRows.Length; i++)
                    infoRows[i].Value.Text = type == null ? "" : $"{values[i]:0.##}{units[i]}";
            }
            ShowYarnInfo(null);
            canvas.FocusChanged += () => ShowYarnInfo(canvas.FocusType);
            var infoTable = new TableLayout { Spacing = new Eto.Drawing.Size(0, 5) };
            infoTable.Rows.Add(new TableRow(infoTitle));
            foreach ((Label name, Label value) in infoRows)
                infoTable.Rows.Add(new TableRow(new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Items = { name, value } }));
            infoTable.Rows.Add(new TableRow { ScaleHeight = true });
            // Beside the library, about half as wide as it (Junke, 2026-10-15): below it, it took height from the canvas.
            var infoBox = new GroupBox { Text = "Yarn Information", Padding = 6, Content = infoTable };
            SizeChanged += (sender, e) => infoBox.Width = Math.Max(220, (Width - 24) / 3);

            // The design assistant (AssistantView; Junke, 2026-11-10). It is not always there: the "Assistant" button of the
            // toolbar opens it in a white card at the right of the canvas, and the button or the assistant's cross closes
            // it again. While it is open, the canvas shows where the yarn being placed fits. A first version was a
            // column that was always there.
            var assistantToggle = new ToolButton("Assistant", ToolButton.GuideIcon,
                "Open the design assistant. In three steps it asks what the garment should do, shows which yarns that takes and where each fits, and checks the design.", toggle: true);
            var assistant = new AssistantView(model, canvas,
                () =>
                {
                    canvas.RevealWires();
                    GenerateWires(RhinoDoc.ActiveDoc, model);
                },
                () => assistantToggle.Checked = false);
            var assistantCard = new Drawable
            {
                Width = 360,
                Padding = 4,
                Content = assistant,
            };
            assistantCard.Paint += (sender, e) =>
            {
                e.Graphics.AntiAlias = true;
                Eto.Drawing.IGraphicsPath card = Eto.Drawing.GraphicsPath.GetRoundRect(new Eto.Drawing.RectangleF(0.5f, 0.5f, assistantCard.Width - 1, assistantCard.Height - 1), 10);
                e.Graphics.FillPath(Eto.Drawing.Colors.White, card);
                e.Graphics.DrawPath(Eto.Drawing.Color.FromArgb(214, 220, 228, 255), card);
            };
            // The card with the space between it and the canvas: both go when the assistant closes.
            var assistantColumn = new Eto.Forms.Panel { Padding = new Eto.Drawing.Padding(10, 0, 0, 0), Content = assistantCard, Visible = false };
            assistantToggle.CheckedChanged += () =>
            {
                assistantColumn.Visible = assistantToggle.Checked;
                canvas.GuideOn = assistantToggle.Checked;
                if (!assistantToggle.Checked)
                    assistant.Stop();
            };

            // Electronic yarn library (Figma panel 05) below the 2D design space (Figma panel 04).
            // It shows two rows of tiles and scrolls if more rows are needed.
            var libraryView = new YarnLibraryView(model.YarnTypes, canvas);
            var library = new Scrollable
            {
                Content = libraryView,
                ExpandContentWidth = true,
                ExpandContentHeight = false,
                // Two rows of cards. Less tall than at first, with the cards and the toolbar, so the design space keeps
                // more of the panel's height (Junke, 2026-11-10: it was squeezed).
                Height = 212,
            };

            // Without a garment only "Import CLO garment..." can do anything, so everything else is greyed. "Delete yarn"
            // needs a selected yarn, "Pose" an added pose, and the stretch choice "Show stretch" (Junke, 2026-10-15).
            var quiet = Eto.Drawing.Color.FromArgb(128, 136, 148, 255);
            Label Quiet(string text) => new Label { Text = text, TextColor = quiet };
            Label countLabel = Quiet("Yarns");
            Control[] arrayOptions = { Quiet("Per row"), perRowStepper, Quiet("Per column"), perColumnStepper, Quiet("Spacing"), spacingStepper, Quiet("mm") };
            // Lays the toolbar's rows out again (LayoutToolbar, below), and which numbers showed when it was last asked to.
            Action relayout = () => { };
            string shownOptions = "";
            void UpdateEnabled()
            {
                bool garment = model.Panels.Count > 0;
                foreach (Control control in new Control[] { poseButton, saveButton, loadButton, fitButton, seamsCheck, connectionsCheck, wiresButton, stretchCheck, libraryView, keepOutButton, countStepper, assistantToggle })
                    control.Enabled = garment;
                poseChoice.Enabled = garment && model.PoseNames.Count > 0;
                stretchMeasure.Enabled = garment && stretchCheck.Checked;
                deleteButton.Enabled = canvas.HasSelection;
                fitCircuitButton.Enabled = canvas.HasYarnSelection;
                // "Fill region" fills with the yarn type picked in the library.
                fillButton.Enabled = garment && canvas.IsPlacing;
                // "Array" places the yarn picked in the library, as "Fill region" does. The canvas switches it off when
                // placing ends.
                arrayToggle.Enabled = garment && canvas.IsPlacing;
                arrayToggle.Checked = canvas.ArrayOn;
                // The numbers show only while they are of use (Junke, 2026-11-10): those of the array while "Array" is
                // on, and the number of yarns while the region to fill is drawn.
                foreach (Control option in arrayOptions)
                    option.Visible = canvas.ArrayOn;
                countLabel.Visible = countStepper.Visible = canvas.IsFilling;
                // Their groups get wider and narrower with them, so the groups are put into rows again: after this
                // event, not inside it.
                string showing = $"{canvas.ArrayOn} {canvas.IsFilling}";
                if (showing != shownOptions)
                {
                    shownOptions = showing;
                    Application.Instance.AsyncInvoke(() => relayout());
                }
                libraryView.Invalidate();
            }
            model.Updated += UpdateEnabled;
            canvas.FocusChanged += UpdateEnabled;
            stretchCheck.CheckedChanged += UpdateEnabled;
            UpdateEnabled();

            // A group of the toolbar: a small grey caption over its controls in a row (Junke, 2026-11-10). The caption says
            // what the group is for, so a first-time user finds a control by its group, then by its icon and its label.
            // Before, each group was a titled box with plain text buttons.
            // For each group, how wide each of its controls is, and its caption: the width of a group is worked out from
            // these and from which controls show (GroupWidth), not asked of the group. Asked of the group, the width came
            // one change late: when the numbers of "Array" showed, the row was not broken, and when they went, it was
            // (agent's Rhino test, 2026-11-12).
            const int controlGap = 4;
            var groupParts = new List<(float Caption, (Control Control, float Width)[] Controls)>();
            Control Group(string title, params Control[] controls)
            {
                var row = new StackLayout { Orientation = Orientation.Horizontal, Spacing = controlGap, VerticalContentAlignment = VerticalAlignment.Center };
                foreach (Control control in controls)
                    row.Items.Add(control);
                var caption = new Label { Text = title.ToUpperInvariant(), Font = Eto.Drawing.SystemFonts.Default(7), TextColor = quiet };
                // Measured while all show: a hidden control has no width. A control takes a little more room in its row
                // than it asks for by itself, so the difference to the whole row's width is shared out among them.
                bool[] shown = controls.Select(control => control.Visible).ToArray();
                foreach (Control control in controls)
                    control.Visible = true;
                float[] widths = controls.Select(control => control.GetPreferredSize().Width).ToArray();
                float more = (row.GetPreferredSize().Width - widths.Sum() - controlGap * (controls.Length - 1)) / controls.Length;
                for (int i = 0; i < controls.Length; i++)
                    controls[i].Visible = shown[i];
                groupParts.Add((caption.GetPreferredSize().Width + 9, controls.Select((control, i) => (control, widths[i] + Math.Max(0, more))).ToArray()));
                // The caption starts where the icon of the first button starts.
                return new StackLayout { Orientation = Orientation.Vertical, Spacing = 1, Items = { new Eto.Forms.Panel { Padding = new Eto.Drawing.Padding(9, 0, 0, 0), Content = caption }, row } };
            }
            // The groups of the toolbar (order by Junke, 2026-11-10): the garment, the design file, and what the views
            // show in the first row; then, always starting a row of its own, the work on the design: yarns, regions,
            // wires. They fill rows as wide as the panel, with a thin line between two groups, and go on in the next row
            // where a row is full. Before, they were two fixed rows, and a narrow panel cut the right end off.
            Control[] groups =
            {
                Group("Garment", importButton, poseButton, Quiet("Pose"), poseChoice),
                Group("Design file", saveButton, loadButton),
                Group("View", fitButton, seamsCheck, stretchCheck, stretchMeasure),
                Group("Yarn", new Control[] { deleteButton, fitCircuitButton, arrayToggle }.Concat(arrayOptions).ToArray()),
                Group("Regions", keepOutButton, fillButton, countLabel, countStepper),
                Group("Wires", wiresButton, connectionsCheck),
                Group("Guide", assistantToggle),
            };
            // The index in `groups` of "Yarn", which always starts a row.
            const int rowStart = 3;
            const int groupGap = 10, rowGap = 3, panelPadding = 8, cardPadding = 10;
            var toolbar = new StackLayout { Orientation = Orientation.Vertical, Spacing = rowGap };
            string toolbarRows = "";
            void LayoutToolbar()
            {
                // How many groups go in each row at this width. The rows are built again only when that changes. A group
                // is as wide as what shows in it now: the numbers of "Array" and of "Fill region" come and go.
                float[] groupWidths = groupParts.Select(part =>
                {
                    List<float> showing = part.Controls.Where(c => c.Control.Visible).Select(c => c.Width).ToList();
                    return Math.Max(part.Caption, showing.Sum() + controlGap * Math.Max(0, showing.Count - 1));
                }).ToArray();
                float available = Width - 2 * panelPadding - 2 * cardPadding, between = 2 * groupGap + 1;
                var counts = new List<int>();
                float used = 0;
                for (int i = 0; i < groups.Length; i++)
                    if (counts.Count == 0 || i == rowStart || used + between + groupWidths[i] > available)
                    {
                        counts.Add(1);
                        used = groupWidths[i];
                    }
                    else
                    {
                        counts[^1]++;
                        used += between + groupWidths[i];
                    }
                string rows = string.Join(" ", counts);
                if (rows == toolbarRows)
                    return;
                toolbarRows = rows;
                foreach (Control group in groups)
                    group.Detach();
                toolbar.Items.Clear();
                int next = 0;
                foreach (int count in counts)
                {
                    var row = new StackLayout { Orientation = Orientation.Horizontal, Spacing = groupGap, VerticalContentAlignment = VerticalAlignment.Bottom };
                    for (int i = next; i < next + count; i++)
                    {
                        if (i > next)
                            row.Items.Add(new Eto.Forms.Panel { BackgroundColor = Eto.Drawing.Color.FromArgb(226, 230, 236, 255), Width = 1, Height = 26 });
                        row.Items.Add(groups[i]);
                    }
                    toolbar.Items.Add(row);
                    next += count;
                }
            }
            LayoutToolbar();
            relayout = LayoutToolbar;
            // After the layout pass that raised the event, not inside it, since it moves the groups to other rows.
            SizeChanged += (sender, e) => Application.Instance.AsyncInvoke(LayoutToolbar);
            // The toolbar lies on a white card with round corners, like the cards of the yarn library.
            var toolbarCard = new Drawable { Padding = new Eto.Drawing.Padding(cardPadding, 4, cardPadding, 5), Content = toolbar };
            toolbarCard.Paint += (sender, e) =>
            {
                e.Graphics.AntiAlias = true;
                Eto.Drawing.IGraphicsPath card = Eto.Drawing.GraphicsPath.GetRoundRect(new Eto.Drawing.RectangleF(0.5f, 0.5f, toolbarCard.Width - 1, toolbarCard.Height - 1), 8);
                e.Graphics.FillPath(Eto.Drawing.Colors.White, card);
                e.Graphics.DrawPath(Eto.Drawing.Color.FromArgb(222, 226, 232, 255), card);
            };

            // The toolbar across the top. Under it the design space, and under that the yarn library with the yarn
            // information beside it. When the design assistant is open, its card stands at the right of all of that, as
            // tall as both. The inner tables are tables of their own, so their columns do not become columns of the
            // toolbar's row.
            Padding = panelPadding;
            Content = new TableLayout
            {
                Spacing = new Eto.Drawing.Size(8, 8),
                Rows =
                {
                    toolbarCard,
                    new TableRow(new TableLayout
                    {
                        Rows =
                        {
                            new TableRow(
                                new TableCell(new TableLayout
                                {
                                    Spacing = new Eto.Drawing.Size(0, 8),
                                    Rows =
                                    {
                                        new TableRow(new GroupBox
                                        {
                                            Text = "2D Design Space",
                                            Padding = 6,
                                            Content = new TableLayout { Spacing = new Eto.Drawing.Size(6, 6), Rows = { hintBar, new TableRow(canvas) { ScaleHeight = true } } },
                                        }) { ScaleHeight = true },
                                        new TableLayout
                                        {
                                            Spacing = new Eto.Drawing.Size(8, 0),
                                            Rows = { new TableRow(new TableCell(new GroupBox { Text = "Electronic Yarn Library", Padding = 6, Content = library }, true), infoBox) },
                                        },
                                    },
                                }, true),
                                assistantColumn) { ScaleHeight = true },
                        },
                    }) { ScaleHeight = true },
                },
            };
        }

        // Imports a garment exported from CLO 3D (OBJ with avatar, and pattern JSON). The user picks the OBJ; the pattern
        // JSON is found next to it. Each panel becomes two mesh objects, 3D and 2D, linked by the panel ID in user strings.
        // In a document that has a garment, the new garment replaces it and the yarns move to it as "Load design..."
        // moves them, in one undo step (DESIGN.md, simpler CLO import). Before, the user saved the design, opened a new
        // document, imported, and loaded the design.
        static void ImportClo(RhinoDoc doc, YarnPreviewConduit model, Control owner)
        {
            var objDialog = new Rhino.UI.OpenFileDialog { Title = "CLO garment OBJ (with avatar)", Filter = "OBJ files (*.obj)|*.obj" };
            if (objDialog.ShowOpenDialog() && PatternJsonFor(objDialog.FileName) is string jsonPath)
                ImportGarment(doc, model, owner, objDialog.FileName, jsonPath);
        }

        // Imports the garment in these files, or replaces the garment of the document with it (see ImportClo).
        static void ImportGarment(RhinoDoc doc, YarnPreviewConduit model, Control owner, string objPath, string jsonPath)
        {
            const string title = "Import CLO garment";
            if (doc.ModelUnitSystem != UnitSystem.Millimeters)
            {
                if (Rhino.UI.Dialogs.ShowMessage(
                        $"CLO exports in millimetres, and this document uses {doc.ModelUnitSystem}. Switch the document to millimetres? " +
                        "Objects already in it are scaled, so they keep their size.",
                        title, Rhino.UI.ShowMessageButton.YesNo, Rhino.UI.ShowMessageIcon.Question) != Rhino.UI.ShowMessageResult.Yes)
                    return;
                doc.AdjustModelUnitSystem(UnitSystem.Millimeters, true);
                RhinoApp.WriteLine("The document now uses millimetres.");
            }

            CloGarment garment;
            try
            {
                garment = CloImport.Read(objPath, jsonPath);
            }
            catch (InvalidDataException e)
            {
                RhinoApp.WriteLine($"CLO import failed: {e.Message}");
                return;
            }

            // When the garment is replaced, its yarns are placed on the new garment, in CLO pattern coordinates, before the
            // document changes, so cancelling leaves the document as it was.
            List<Seam> crossable = YarnPlacement.CrossableSeams(garment.Panels, garment.Seams);
            bool replace = model.Panels.Count > 0;
            var yarns = new List<(YarnType Type, List<Point2> Controls, string? Group, int GroupIndex)>();
            var notLoaded = new List<string>();
            int oldYarnCount = model.Yarns2d.Count;
            List<string> oldPoses = model.PoseNames;
            int oldKeepOuts = model.KeepOuts.Count;
            if (replace)
            {
                if (LayoutOffset(model) is not Point2 oldOffset)
                    return;
                string yarnText = oldYarnCount == 0 ? "" : $" Its {oldYarnCount} yarns move to the new garment.";
                string poseText = oldPoses.Count == 0 ? "" : $" Its poses ({string.Join(", ", oldPoses)}) are removed: add the poses of the new export again.";
                if (Rhino.UI.Dialogs.ShowMessage($"This document already has a garment. Replace it with the new one?{yarnText}{poseText}",
                        title, Rhino.UI.ShowMessageButton.YesNo, Rhino.UI.ShowMessageIcon.Question) != Rhino.UI.ShowMessageResult.Yes)
                    return;
                if (PlaceDesign(CurrentDesign(model, oldOffset), garment.Panels.ToList(), crossable, model.YarnTypes, owner, "Replace garment", notLoaded) is not { } placed)
                    return;
                yarns = placed;
            }

            Mesh avatar = RhinoMesh(garment.Avatar.Vertices, garment.Avatar.Triangles);
            BoundingBox box3d = avatar.GetBoundingBox(true);
            BoundingBox box2d = BoundingBox.Empty;

            var meshes = new List<(Core.Panel Panel, Mesh Mesh3d, Mesh Mesh2d)>();
            foreach (Core.Panel panel in garment.Panels)
            {
                Mesh mesh3d = RhinoMesh(panel.Vertices3d, panel.Triangles);
                Mesh mesh2d = new Mesh();
                foreach (Point2 v in panel.Vertices2d)
                    mesh2d.Vertices.Add(v.X, v.Y, 0);
                for (int t = 0; t < panel.Triangles.Length; t += 3)
                    mesh2d.Faces.AddFace(panel.Triangles[t], panel.Triangles[t + 1], panel.Triangles[t + 2]);
                mesh2d.Normals.ComputeNormals();
                box3d.Union(mesh3d.GetBoundingBox(true));
                box2d.Union(mesh2d.GetBoundingBox(true));
                meshes.Add((panel, mesh3d, mesh2d));
            }

            // The 2D panels keep their CLO 2D window layout. Move the whole layout beside the 3D model.
            double dx = box3d.Max.X + LayoutGap - box2d.Min.X;
            double dy = box3d.Center.Y - box2d.Center.Y;

            // Changes made outside a command need an explicit undo record.
            uint undoRecord = doc.BeginUndoRecord(replace ? "Replace CLO garment" : "Import CLO garment");
            try
            {
                if (replace)
                {
                    // Every object of the old garment: panels and seam sides (panel ID), pose meshes and avatars (pose
                    // name), yarns (yarn type), and the avatar, on its locked layer. Then the emptied pose layers, so a
                    // pose of the new export can take the same name.
                    Layer? avatarLayer = doc.Layers.FindName(AvatarLayerName);
                    var poseLayers = new HashSet<int>();
                    var all = new ObjectEnumeratorSettings { HiddenObjects = true, LockedObjects = true };
                    foreach (RhinoObject obj in doc.Objects.GetObjectList(all).ToList())
                    {
                        ObjectAttributes a = obj.Attributes;
                        if (a.GetUserString(PoseKey) != null)
                            poseLayers.Add(a.LayerIndex);
                        if ((a.GetUserString(PanelIdKey) != null || a.GetUserString(PoseKey) != null || a.GetUserString(YarnPreviewConduit.YarnTypeKey) != null
                                || a.LayerIndex == avatarLayer?.Index) && !doc.Objects.Delete(obj, true, true))
                            throw new InvalidOperationException($"Rhino could not delete {a.Name} ({obj.Id}) of the old garment.");
                    }
                    foreach (int layer in poseLayers)
                        if (!doc.Layers.Delete(layer, true))
                            throw new InvalidOperationException($"Rhino could not delete the pose layer {doc.Layers[layer].Name}.");
                }

                int FindOrAddLayer(string name, bool locked, bool visible)
                {
                    Layer? existing = doc.Layers.FindName(name);
                    return existing?.Index ?? doc.Layers.Add(new Layer { Name = name, IsLocked = locked, IsVisible = visible });
                }
                int layer3d = FindOrAddLayer(Panels3dLayerName, false, true);
                // The flat panels are shown and edited only in the 2D canvas of this panel.
                int layer2d = FindOrAddLayer("Yarn Panels 2D", false, false);
                int layerAvatar = FindOrAddLayer(AvatarLayerName, true, true);
                int layerSeams = FindOrAddLayer(SeamsLayerName, false, false);

                doc.Objects.AddMesh(avatar, new ObjectAttributes { Name = "Avatar", LayerIndex = layerAvatar });
                foreach ((Core.Panel panel, Mesh mesh3d, Mesh mesh2d) in meshes)
                {
                    mesh2d.Translate(dx, dy, 0);

                    var attributes3d = new ObjectAttributes { Name = $"{panel.Name} 3D", LayerIndex = layer3d };
                    attributes3d.SetUserString(PanelIdKey, panel.Id);
                    attributes3d.SetUserString(PanelMeshKey, "3D");
                    doc.Objects.AddMesh(mesh3d, attributes3d);

                    var attributes2d = new ObjectAttributes { Name = $"{panel.Name} 2D", LayerIndex = layer2d };
                    attributes2d.SetUserString(PanelIdKey, panel.Id);
                    attributes2d.SetUserString(PanelMeshKey, "2D");
                    attributes2d.SetUserString(LayoutOffsetKey, string.Create(CultureInfo.InvariantCulture, $"{dx:R} {dy:R}"));
                    doc.Objects.AddMesh(mesh2d, attributes2d);

                    RhinoApp.WriteLine(
                        $"{panel.Name} ({panel.Id}): 3D {mesh3d.Vertices.Count} vertices, {mesh3d.Faces.Count} faces; " +
                        $"2D {mesh2d.Vertices.Count} vertices, {mesh2d.Faces.Count} faces.");
                }

                // Each seam side is a polyline on the 2D panel edge, moved with the flat panels.
                foreach (Seam seam in garment.Seams)
                    foreach ((string sideName, SeamSide side) in new[] { ("A", seam.A), ("B", seam.B) })
                    {
                        var attributes = new ObjectAttributes { Name = $"Seam {seam.Id} {sideName}", LayerIndex = layerSeams };
                        attributes.SetUserString(SeamIdKey, seam.Id);
                        attributes.SetUserString(SeamSideKey, sideName);
                        attributes.SetUserString(PanelIdKey, side.PanelId);
                        if (doc.Objects.AddPolyline(side.Curve.Select(q => new Point3d(q.X + dx, q.Y + dy, 0)), attributes) == System.Guid.Empty)
                            RhinoApp.WriteLine($"Seam {seam.Id} side {sideName}: Rhino did not accept the polyline. The seam is missing.");
                    }

                AddYarns(doc, yarns, new Point2(dx, dy));
            }
            finally
            {
                doc.EndUndoRecord(undoRecord);
            }

            doc.Views.Redraw();
            RhinoApp.WriteLine($"Imported {garment.Panels.Count} panels, {garment.Seams.Count} seams, and the avatar.");
            if (replace)
            {
                int warnings = yarns.Count(y => YarnPlacement.Check(garment.Panels, y.Type, y.Controls, crossable).Problem != null);
                RhinoApp.WriteLine($"Replaced the old garment. Moved {yarns.Count} of its {oldYarnCount} yarns to the new garment. {warnings} of them have a warning.");
                foreach (string line in notLoaded)
                    RhinoApp.WriteLine($"  Not moved: {line}");
                // Keep-out regions carry the panel ID, so they went with the old panels. They are not moved yet.
                if (oldKeepOuts > 0)
                    RhinoApp.WriteLine($"Removed the {oldKeepOuts} keep-out regions of the old garment. Draw them again on the new one.");
                if (oldPoses.Count > 0)
                    RhinoApp.WriteLine($"Removed the poses of the old garment: {string.Join(", ", oldPoses)}. Add the poses of the new export with \"Add pose...\".");
            }
        }

        // Routes a wire for every connection of the chain (DESIGN.md M7 step 3), each wire an obstacle for the ones after it,
        // and puts them in the document in place of the wires there, in one undo step. The wires keep the placeholder
        // distances of Core.Wiring from the yarns, from each other, and from the edges that are not sewn.
        static void GenerateWires(RhinoDoc doc, YarnPreviewConduit model)
        {
            if (model.Chain.Count == 0)
            {
                RhinoApp.WriteLine(model.BusNote!);
                return;
            }
            if (model.Chain.Count == 1)
            {
                RhinoApp.WriteLine("The microcontroller yarn is the only yarn on the panels. There is nothing to join.");
                return;
            }
            // The yarns, and the jumpers of the yarn groups, each with its group, so a group's terminal can be reached
            // between its yarns (DESIGN.md, yarn groups).
            // Wires may cross yarns and each other, and keep away only from the circuits (Junke, 2026-10-22).
            List<Obstacle> obstacles = model.Yarns2d
                .SelectMany(y => YarnPlacement.CircuitParts(y.Check, y.Type).Where(part => part.Panel != null).Select(part => new Obstacle(part.Panel!, part.Points, YarnPlacement.CircuitWidth,
                    model.GroupOf.TryGetValue(y.Id, out var group) ? group.Group : null)))
                .ToList();
            // Wires edited by hand stay (DESIGN.md M7 step 4; Junke, 2026-10-28), as long as they join two yarns next to each
            // other in the chain. The others are routed again.
            var kept = new List<WireSection>?[model.Chain.Count - 1];
            var dropped = new List<int>();
            foreach ((int number, List<WireSection> sections) in model.Wires.Where(w => model.EditedWires.Contains(w.Number)))
                if (model.LinkOf(sections) is int link && kept[link - 1] == null)
                    kept[link - 1] = sections;
                else
                    dropped.Add(number);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            List<List<WireSection>?> wires = Wiring.RouteChain(model.Panels, model.CrossableSeams, obstacles, model.Bus.Select(b => b.Ends).ToList(), model.Chain, kept);
            long milliseconds = watch.ElapsedMilliseconds;

            uint undoRecord = doc.BeginUndoRecord("Generate wires");
            try
            {
                Layer? layer = doc.Layers.FindName(YarnPreviewConduit.WiresLayerName);
                int layerIndex = layer?.Index ?? doc.Layers.Add(new Layer { Name = YarnPreviewConduit.WiresLayerName, IsVisible = false });
                var onLayer = new ObjectEnumeratorSettings { HiddenObjects = true, LockedObjects = true, LayerIndexFilter = layerIndex };
                foreach (RhinoObject old in doc.Objects.GetObjectList(onLayer).ToList())
                    if (!doc.Objects.Delete(old, true, true))
                        throw new InvalidOperationException($"Rhino could not delete the old wire section {old.Id}.");
                for (int i = 0; i < wires.Count; i++)
                    for (int s = 0; s < (wires[i]?.Count ?? 0); s++)
                    {
                        WireSection section = wires[i]![s];
                        var attributes = new ObjectAttributes { LayerIndex = layerIndex, Name = $"Wire {i + 1}" };
                        attributes.SetUserString(YarnPreviewConduit.WireKey, (i + 1).ToString(CultureInfo.InvariantCulture));
                        attributes.SetUserString(YarnPreviewConduit.WireSectionKey, s.ToString(CultureInfo.InvariantCulture));
                        attributes.SetUserString(PanelIdKey, section.Panel.Id);
                        if (section.Controls != null)
                            attributes.SetUserString(YarnPreviewConduit.WireControlsKey, YarnPreviewConduit.ControlsText(section.Controls));
                        if (kept[i] != null)
                            attributes.SetUserString(YarnPreviewConduit.WireEditedKey, "1");
                        doc.Objects.AddPolyline(section.Points.Select(p => new Point3d(p.X, p.Y, 0)), attributes);
                    }
            }
            finally
            {
                doc.EndUndoRecord(undoRecord);
            }

            double length = wires.Where(w => w != null).Sum(w => w!.Sum(section => YarnPath.Length(section.Points)));
            RhinoApp.WriteLine($"Generated {wires.Count(w => w != null)} of {wires.Count} wires, {length:F0} mm in all, in {milliseconds} ms. " +
                "The distances they keep are placeholders.");
            int keptCount = kept.Count(w => w != null);
            if (keptCount > 0)
                RhinoApp.WriteLine($"  {keptCount} wires edited by hand were kept as they are.");
            foreach (int number in dropped)
                RhinoApp.WriteLine($"  Wire {number}, edited by hand, no longer joins two yarns next to each other in the chain, so it was routed again.");
            for (int i = 0; i < wires.Count; i++)
                if (wires[i] == null)
                    RhinoApp.WriteLine($"  Wire {i + 1}, from the {model.Bus[model.Chain[i].Yarn].Type.Name} to the {model.Bus[model.Chain[i + 1].Yarn].Type.Name}: " +
                        "no way keeps the distances. Move one of the yarns and generate the wires again.");
        }

        // The pattern JSON of a CLO export: the one in the folder of its OBJ, or, if there is none or more than one there,
        // the one the user picks. Null if the user cancels.
        static string? PatternJsonFor(string objPath)
        {
            List<string> found = CloImport.PatternJsonBeside(objPath);
            if (found.Count == 1)
            {
                RhinoApp.WriteLine($"Pattern JSON: {found[0]}");
                return found[0];
            }
            var dialog = new Rhino.UI.OpenFileDialog
            {
                Title = found.Count == 0
                    ? "No pattern JSON next to the OBJ. Pick the CLO pattern JSON (from ExportPatternJSON)"
                    : "More than one pattern JSON next to the OBJ. Pick the one of this export",
                Filter = "JSON files (*.json)|*.json",
                InitialDirectory = Path.GetDirectoryName(objPath),
            };
            return dialog.ShowOpenDialog() ? dialog.FileName : null;
        }

        // The folder through which the editor and the CLO script tools/clo/export_for_yarn_editor.py talk: the editor
        // writes request.json there, with an id and the folder to export into, and the script answers in result.json
        // with the same id. The script finds the same folder from the user's home folder.
        static readonly string CloExchangeFolder = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Documents", "YarnEditor");
        const string CloFolderSetting = "CloExportFolder";

        // Gets the garment open in CLO (DESIGN.md, simpler CLO import; Junke, 2026-10-15). The user picks the folder for
        // the export and whether it is the garment or another pose of it. The editor writes a request and waits; in CLO the
        // user clicks the export script in the Plugin tab, which exports into the folder and answers. The garment is then
        // imported, or the pose added, as with files picked by hand. The CLO documentation shows no way for another program
        // to start an export in CLO, so the click in CLO stays.
        static void GetFromClo(RhinoDoc doc, YarnPreviewConduit model, Control owner)
        {
            PersistentSettings settings = YarnDesignEditorPlugIn.Instance.Settings;
            var folder = new TextBox { Text = settings.GetString(CloFolderSetting, Path.Combine(CloExchangeFolder, "garment")), Width = 420 };
            var browse = new Button { Text = "Browse..." };
            browse.Click += (sender, e) =>
            {
                var pick = new SelectFolderDialog { Title = "Folder for the CLO export", Directory = folder.Text };
                if (pick.ShowDialog(owner) == DialogResult.Ok)
                    folder.Text = pick.Directory;
            };
            var kind = new RadioButtonList
            {
                Orientation = Orientation.Vertical,
                Items = { "Import it as the garment", "Add it as another pose of this garment, named after the folder" },
                SelectedIndex = 0,
                Enabled = model.Panels.Count > 0,
            };
            var status = new Label
            {
                Wrap = WrapMode.Word,
                Width = 520,
                Text = "Click Export, then click \"Export to Yarn Editor\" in the Plugin tab of CLO. " +
                    "The first time, add tools/clo/export_for_yarn_editor.py there with Plug-in Manager, under that name.",
            };
            var exportButton = new Button { Text = "Export" };
            var cancelButton = new Button { Text = "Cancel" };
            var dialog = new Dialog<bool> { Title = "Get the garment from CLO", Padding = 12, DefaultButton = exportButton, AbortButton = cancelButton };

            string requestPath = Path.Combine(CloExchangeFolder, "request.json"), resultPath = Path.Combine(CloExchangeFolder, "result.json");
            string id = Guid.NewGuid().ToString(), target = "";
            bool requested = false, exported = false;
            string message = "";
            // The script writes the answer under another name and then renames it, so a file found here is whole.
            var timer = new UITimer { Interval = 0.5 };
            timer.Elapsed += (sender, e) =>
            {
                if (!File.Exists(resultPath))
                    return;
                using (System.Text.Json.JsonDocument json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath)))
                {
                    if (json.RootElement.GetProperty("id").GetString() != id)
                        return;
                    exported = json.RootElement.GetProperty("ok").GetBoolean();
                    message = json.RootElement.GetProperty("message").GetString()!;
                }
                File.Delete(resultPath);
                dialog.Close(true);
            };
            exportButton.Click += (sender, e) =>
            {
                target = folder.Text.Trim();
                if (!Path.IsPathRooted(target))
                {
                    status.Text = "Pick a folder. The path must be complete, for example C:\\Users\\...\\garment.";
                    return;
                }
                if (kind.SelectedIndex == 1 && model.PoseNames.Contains(new DirectoryInfo(target).Name))
                {
                    status.Text = $"A pose named {new DirectoryInfo(target).Name} is already added. Pick a folder of another name.";
                    return;
                }
                Directory.CreateDirectory(CloExchangeFolder);
                File.Delete(resultPath);
                File.WriteAllText(requestPath, System.Text.Json.JsonSerializer.Serialize(new { id, folder = target }));
                requested = true;
                settings.SetString(CloFolderSetting, target);
                folder.Enabled = browse.Enabled = kind.Enabled = exportButton.Enabled = false;
                status.Text = $"Waiting for CLO. In CLO, click \"Export to Yarn Editor\" in the Plugin tab. It exports into {target}.";
                timer.Start();
            };
            cancelButton.Click += (sender, e) => dialog.Close(false);
            dialog.Content = new StackLayout
            {
                Spacing = 10,
                Items =
                {
                    new Label { Text = "Folder for the export. The garment open in CLO is exported there as OBJ.obj and pattern.json." },
                    new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { folder, browse } },
                    kind,
                    status,
                    new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Items = { exportButton, cancelButton } },
                },
            };
            bool answered = dialog.ShowModal(owner);
            timer.Stop();
            if (!answered)
            {
                // A request that CLO has not taken yet must not be taken later.
                if (requested)
                    File.Delete(requestPath);
                return;
            }
            if (!exported)
            {
                RhinoApp.WriteLine($"The CLO export failed: {message}");
                return;
            }
            RhinoApp.WriteLine($"CLO: {message}");
            string objPath = Path.Combine(target, "OBJ.obj"), jsonPath = Path.Combine(target, "pattern.json");
            if (kind.SelectedIndex == 1)
                AddPose(doc, model, objPath, jsonPath);
            else
                ImportGarment(doc, model, owner, objPath, jsonPath);
        }

        // A Rhino mesh from vertices and triangles exported by CLO. CLO is Y up. Rhino is Z up.
        static Mesh RhinoMesh(Point3[] vertices, int[] triangles)
        {
            var mesh = new Mesh();
            foreach (Point3 v in vertices)
                mesh.Vertices.Add(v.X, -v.Z, v.Y);
            for (int t = 0; t < triangles.Length; t += 3)
                mesh.Faces.AddFace(triangles[t], triangles[t + 1], triangles[t + 2]);
            mesh.Normals.ComputeNormals();
            return mesh;
        }

        // Adds another pose of the open garment (DESIGN.md M8 step 3): the same garment exported from CLO with the avatar
        // in another pose. Each of its panels is matched to a panel of the open garment by its 2D mesh, because CLO can
        // change IDs and order between exports. Only the 3D meshes and the avatar are kept, on a hidden layer of their
        // own; the pose is named after the folder of its OBJ file.
        static void AddPose(RhinoDoc doc, YarnPreviewConduit model)
        {
            var objDialog = new Rhino.UI.OpenFileDialog { Title = "Pose: CLO garment OBJ (with avatar)", Filter = "OBJ files (*.obj)|*.obj" };
            if (objDialog.ShowOpenDialog() && PatternJsonFor(objDialog.FileName) is string jsonPath)
                AddPose(doc, model, objDialog.FileName, jsonPath);
        }

        // Adds the pose in these files to the open garment (see above).
        static void AddPose(RhinoDoc doc, YarnPreviewConduit model, string objPath, string jsonPath)
        {
            if (LayoutOffset(model) is not Point2 offset)
                return;
            string name = new DirectoryInfo(Path.GetDirectoryName(objPath)!).Name;
            if (model.PoseNames.Contains(name))
            {
                RhinoApp.WriteLine($"A pose named {name} is already added. Put the files of another pose in a folder of another name.");
                return;
            }

            CloGarment pose;
            Dictionary<string, Core.Panel> match;
            try
            {
                pose = CloImport.Read(objPath, jsonPath);
                match = Pose.Match(PatternPanels(model, offset), pose.Panels);
            }
            catch (InvalidDataException e)
            {
                RhinoApp.WriteLine($"Could not add the pose {name}. {e.Message}");
                return;
            }

            uint undoRecord = doc.BeginUndoRecord("Add pose");
            try
            {
                int layer = doc.Layers.Add(new Layer { Name = PoseLayerPrefix + name, IsLocked = true, IsVisible = false });
                foreach (Core.Panel panel in model.Panels)
                {
                    var attributes = new ObjectAttributes { Name = $"{panel.Name} 3D, {name}", LayerIndex = layer };
                    attributes.SetUserString(PoseKey, name);
                    attributes.SetUserString(PosePanelKey, panel.Id);
                    doc.Objects.AddMesh(RhinoMesh(match[panel.Id].Vertices3d, match[panel.Id].Triangles), attributes);
                }
                var avatarAttributes = new ObjectAttributes { Name = $"Avatar, {name}", LayerIndex = layer };
                avatarAttributes.SetUserString(PoseKey, name);
                doc.Objects.AddMesh(RhinoMesh(pose.Avatar.Vertices, pose.Avatar.Triangles), avatarAttributes);
            }
            finally
            {
                doc.EndUndoRecord(undoRecord);
            }
            RhinoApp.WriteLine($"Added the pose {name}: {match.Count} panels and the avatar. Pick it in \"Pose\" to see it.");
        }

        // The one layout offset of the open garment, or null with a message if a design file cannot use it.
        static Point2? LayoutOffset(YarnPreviewConduit model)
        {
            if (model.Panels.Count == 0)
            {
                RhinoApp.WriteLine("There is no garment. Import a CLO garment first.");
                return null;
            }
            if (model.LayoutOffsets.Values.Any(o => o == null))
            {
                RhinoApp.WriteLine("This garment was imported before design files existed. Import it again to save or load designs.");
                return null;
            }
            List<Point2> offsets = model.LayoutOffsets.Values.Select(o => o!.Value).Distinct().ToList();
            if (offsets.Count != 1)
            {
                RhinoApp.WriteLine("The panels come from more than one import. A design file needs one garment.");
                return null;
            }
            return offsets[0];
        }

        // The panels moved back from the editor layout to their CLO 2D pattern position.
        static List<Core.Panel> PatternPanels(YarnPreviewConduit model, Point2 offset) => model.Panels
            .Select(p => p with { Vertices2d = p.Vertices2d.Select(v => new Point2(v.X - offset.X, v.Y - offset.Y)).ToArray() })
            .ToList();

        // Writes every yarn instance of the open garment to a design file (DESIGN.md M5).
        static void SaveDesign(YarnPreviewConduit model)
        {
            if (LayoutOffset(model) is not Point2 offset)
                return;
            var dialog = new Rhino.UI.SaveFileDialog { Title = "Save yarn design", Filter = "Yarn design (*.json)|*.json", DefaultExt = "json" };
            if (!dialog.ShowSaveDialog())
                return;

            Design design = CurrentDesign(model, offset);
            DesignFile.Write(dialog.FileName, design);
            RhinoApp.WriteLine($"Saved {design.Yarns.Count} yarns to {dialog.FileName}.");
        }

        // The panels and yarns of the open garment, in CLO pattern coordinates, as a design file holds them.
        static Design CurrentDesign(YarnPreviewConduit model, Point2 offset) => new Design(
            PatternPanels(model, offset).Select(DesignFile.Describe).ToList(),
            model.Yarns2d.Select(y => new DesignYarn(y.Type.Id, y.Check.Panel?.Id, y.Controls.Select(c => new Point2(c.X - offset.X, c.Y - offset.Y)).ToList(), y.Type.Length, y.Type.CircuitCenter,
                model.GroupOf.TryGetValue(y.Id, out var group) ? group.Group : null, model.GroupOf.TryGetValue(y.Id, out var member) ? member.Index : 0)).ToList());

        // Adds the yarns of a design file to the open garment (DESIGN.md M5). If the garment is not the one the design was
        // made on, a dialog asks whether it is a new version of the same garment or a different garment, and which of
        // its panels takes the yarns of each panel of the design. `owner` is the control the dialog opens over.
        static void LoadDesign(RhinoDoc doc, YarnPreviewConduit model, Control owner)
        {
            if (LayoutOffset(model) is not Point2 offset)
                return;
            var fileDialog = new Rhino.UI.OpenFileDialog { Title = "Load yarn design", Filter = "Yarn design (*.json)|*.json" };
            if (!fileDialog.ShowOpenDialog())
                return;

            Design design;
            try
            {
                design = DesignFile.Read(fileDialog.FileName, model.YarnTypes);
            }
            catch (InvalidDataException e)
            {
                RhinoApp.WriteLine($"Could not load {fileDialog.FileName}. {e.Message}");
                return;
            }

            List<Core.Panel> garment = PatternPanels(model, offset);
            List<Seam> garmentSeams = model.CrossableSeams.Select(seam => new Seam(seam.Id,
                seam.A with { Curve = seam.A.Curve.Select(c => new Point2(c.X - offset.X, c.Y - offset.Y)).ToArray() },
                seam.B with { Curve = seam.B.Curve.Select(c => new Point2(c.X - offset.X, c.Y - offset.Y)).ToArray() })).ToList();
            var notLoaded = new List<string>();
            if (PlaceDesign(design, garment, garmentSeams, model.YarnTypes, owner, "Load design", notLoaded) is not { } placed)
                return;

            uint undoRecord = doc.BeginUndoRecord("Load design");
            try
            {
                AddYarns(doc, placed, offset);
            }
            finally
            {
                doc.EndUndoRecord(undoRecord);
            }
            int warnings = placed.Count(y => YarnPlacement.Check(garment, y.Type, y.Controls, garmentSeams).Problem != null);
            RhinoApp.WriteLine($"Loaded {placed.Count} of {design.Yarns.Count} yarns from {fileDialog.FileName}. {warnings} of them have a warning.");
            foreach (string line in notLoaded)
                RhinoApp.WriteLine($"  Not loaded: {line}");
        }

        // The yarns of `design` placed on `garment`, both in CLO pattern coordinates, with the seams a yarn may cross
        // (DESIGN.md M5). If the garment is not the one the design was made on, a dialog titled `title` asks whether it
        // is a new version of the same garment or a different garment, and which of its panels takes the yarns of each
        // panel of the design. Null if the user cancels. `notLoaded` gets a line for each group of yarns not placed.
        // "Load design..." and the replacing of a garment both use it.
        static List<(YarnType Type, List<Point2> Controls, string? Group, int GroupIndex)>? PlaceDesign(Design design, List<Core.Panel> garment, List<Seam> garmentSeams,
            IReadOnlyList<YarnType> types, Control owner, string title, List<string> notLoaded)
        {
            List<string> mismatches = DesignFile.Mismatches(design, garment);
            var placed = new List<(YarnType Type, List<Point2> Controls, string? Group, int GroupIndex)>();
            YarnType TypeOf(DesignYarn yarn) => types.First(t => t.Id == yarn.Type).WithLength(yarn.Length).WithCircuitAt(yarn.CircuitCenter);
            if (mismatches.Count == 0)
                placed = design.Yarns.Select(y => (TypeOf(y), y.Controls.ToList(), y.Group, y.GroupIndex)).ToList();
            else
            {
                // One row per panel of the design that has yarns: a picture of it with its yarns, the panel of the open
                // garment that takes them, and a picture of where they land there. Yarns with a problem are outlined red.
                Dictionary<string, string?> pairs = DesignFile.SuggestPairs(design, garment);
                var choice = new RadioButtonList
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = new Eto.Drawing.Size(20, 0),
                    Items = { "Same garment, new version", "Different garment" },
                    SelectedIndex = design.Panels.Any(p => garment.Exists(g => g.Id == p.Id) || DesignFile.Unchanged(p, garment) != null) ? 0 : 1,
                };
                var explanation = new Label { TextColor = Eto.Drawing.Colors.DimGray, Wrap = WrapMode.Word };
                Eto.Drawing.Color ColorOf(YarnType type)
                {
                    System.Drawing.Color c = YarnPreviewConduit.TypeColors[type.Id];
                    return Eto.Drawing.Color.FromArgb(c.R, c.G, c.B, 255);
                }
                var panelChoices = new Dictionary<string, DropDown>();
                var refreshes = new List<Action>();
                var rows = new TableLayout { Spacing = new Eto.Drawing.Size(12, 12) };
                foreach (DesignPanel panel in design.Panels)
                {
                    List<DesignYarn> yarns = design.Yarns.Where(y => y.PanelId == panel.Id).ToList();
                    if (yarns.Count == 0)
                        continue;
                    var before = new PanelPreview
                    {
                        Outline = panel.Outline,
                        Yarns = yarns.Select(y => (YarnPlacement.Check(Array.Empty<Core.Panel>(), TypeOf(y), y.Controls).Path, ColorOf(TypeOf(y)), false)).ToList(),
                    };
                    var after = new PanelPreview();
                    var result = new Label();
                    var drop = new DropDown();
                    drop.Items.Add("Do not load");
                    foreach (Core.Panel g in garment)
                        drop.Items.Add($"{g.Name} ({g.Id})");
                    drop.SelectedIndex = pairs[panel.Id] == null ? 0 : 1 + garment.FindIndex(g => g.Id == pairs[panel.Id]);
                    void Refresh()
                    {
                        if (drop.SelectedIndex == 0)
                        {
                            after.Outline = null;
                            after.Yarns = new List<(List<Point2>, Eto.Drawing.Color, bool)>();
                            result.Text = $"{yarns.Count} yarns not loaded";
                        }
                        else
                        {
                            Core.Panel to = garment[drop.SelectedIndex - 1];
                            after.Outline = DesignFile.Describe(to).Outline;
                            after.Yarns = yarns.Select(y =>
                            {
                                YarnCheck check = YarnPlacement.Check(garment, TypeOf(y), DesignFile.Reapply(y, panel, to, choice.SelectedIndex == 0), garmentSeams);
                                return (check.Path, ColorOf(TypeOf(y)), check.Problem != null);
                            }).ToList();
                            int warnings = after.Yarns.Count(y => y.Problem);
                            result.Text = warnings == 0 ? $"{yarns.Count} yarns, no warning" : $"{yarns.Count} yarns, {warnings} with a warning";
                        }
                        before.Span = after.Span = Math.Max(before.Extent(), after.Extent());
                        before.Invalidate();
                        after.Invalidate();
                    }
                    drop.SelectedIndexChanged += (sender, e) => Refresh();
                    refreshes.Add(Refresh);
                    panelChoices[panel.Id] = drop;
                    rows.Rows.Add(new TableRow(
                        new StackLayout { Spacing = 4, Items = { new Label { Text = $"In the design: {panel.Name}" }, before } },
                        new Label { Text = "→", VerticalAlignment = VerticalAlignment.Center, Font = Eto.Drawing.SystemFonts.Default(20) },
                        new StackLayout { Spacing = 4, Items = { drop, after, result } }));
                }
                void Explain()
                {
                    explanation.Text = choice.SelectedIndex == 0
                        ? "Yarns on panels that did not change stay exactly where they were. Yarns on a new or changed panel move to the panel you pick."
                        : "Every yarn moves to the panel you pick. It keeps its shape and its distance from the nearest sides of the panel.";
                    foreach (Action refresh in refreshes)
                        refresh();
                }
                choice.SelectedIndexChanged += (sender, e) => Explain();
                Explain();

                var loadButton = new Button { Text = "Place yarns" };
                var cancelButton = new Button { Text = "Cancel" };
                var dialog = new Dialog<bool> { Title = title, Padding = 12, DefaultButton = loadButton, AbortButton = cancelButton };
                loadButton.Click += (sender, e) => dialog.Close(true);
                cancelButton.Click += (sender, e) => dialog.Close(false);
                dialog.Content = new StackLayout
                {
                    Spacing = 10,
                    Items =
                    {
                        new Label { Text = "The yarns were placed on another garment, or on another version of this one. Not the same here: " +
                            string.Join(", ", design.Panels.Where(p => mismatches.Exists(m => m.Contains(p.Id))).Select(p => p.Name)) + "." },
                        choice,
                        explanation,
                        new Label { Text = "Where the yarns go. Pick another panel if a suggestion is wrong." },
                        new Scrollable { Content = rows, Height = Math.Min(600, 220 * panelChoices.Count), Border = BorderType.None },
                        new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Items = { loadButton, cancelButton } },
                    },
                };
                if (!dialog.ShowModal(owner))
                    return null;

                bool sameGarment = choice.SelectedIndex == 0;
                int offPanel = design.Yarns.Count(y => y.PanelId == null);
                if (offPanel > 0)
                    notLoaded.Add($"{offPanel} yarns that started off every panel when the design was saved.");
                foreach (DesignPanel panel in design.Panels.Where(p => panelChoices.ContainsKey(p.Id)))
                {
                    List<DesignYarn> yarns = design.Yarns.Where(y => y.PanelId == panel.Id).ToList();
                    int chosen = panelChoices[panel.Id].SelectedIndex;
                    if (chosen == 0)
                    {
                        notLoaded.Add($"{yarns.Count} yarns of {panel.Name} ({panel.Id}): no panel was chosen for them.");
                        continue;
                    }
                    foreach (DesignYarn yarn in yarns)
                        placed.Add((TypeOf(yarn), DesignFile.Reapply(yarn, panel, garment[chosen - 1], sameGarment), yarn.Group, yarn.GroupIndex));
                }
            }

            return placed;
        }

        // Adds yarns, given in CLO pattern coordinates, to the garment laid out with `offset`, each with its length and yarn
        // group. A group gets a new ID, so a design loaded twice does not make one group of two. The caller holds the undo
        // record.
        static void AddYarns(RhinoDoc doc, List<(YarnType Type, List<Point2> Controls, string? Group, int GroupIndex)> yarns, Point2 offset)
        {
            Layer? layer = doc.Layers.FindName(YarnPreviewConduit.YarnsLayerName);
            int layerIndex = layer?.Index ?? doc.Layers.Add(new Layer { Name = YarnPreviewConduit.YarnsLayerName, IsVisible = false });
            var newGroups = new Dictionary<string, string>();
            foreach ((YarnType type, List<Point2> controls, string? group, int groupIndex) in yarns)
            {
                var attributes = new ObjectAttributes { LayerIndex = layerIndex, Name = type.Name };
                attributes.SetUserString(YarnPreviewConduit.YarnTypeKey, type.Id);
                attributes.SetUserString(YarnPreviewConduit.YarnLengthKey, type.Length.ToString("R", CultureInfo.InvariantCulture));
                if (type.CircuitCenter != type.Length / 2)
                    attributes.SetUserString(YarnPreviewConduit.YarnCircuitCenterKey, type.CircuitCenter.ToString("R", CultureInfo.InvariantCulture));
                if (group != null)
                {
                    newGroups.TryAdd(group, Guid.NewGuid().ToString());
                    attributes.SetUserString(YarnPreviewConduit.YarnGroupKey, newGroups[group]);
                    attributes.SetUserString(YarnPreviewConduit.YarnGroupIndexKey, groupIndex.ToString(CultureInfo.InvariantCulture));
                }
                doc.Objects.AddPolyline(controls.Select(c => new Point3d(c.X + offset.X, c.Y + offset.Y, 0)), attributes);
            }
        }
    }
}
