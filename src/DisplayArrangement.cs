using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TVMode
{
    static class DisplayArrangement
    {
        enum Edge { Left, Right, Above, Below }

        public static bool IsValid(IEnumerable<Rectangle> rectangles)
        {
            var all = rectangles.ToList();
            if (all.Count == 0 || all.Any(r => r.Width <= 0 || r.Height <= 0)) return false;
            for (int i = 0; i < all.Count; i++)
                for (int j = i + 1; j < all.Count; j++)
                    if (all[i].IntersectsWith(all[j])) return false;

            var connected = new HashSet<int> { 0 };
            var queue = new Queue<int>();
            queue.Enqueue(0);
            while (queue.Count > 0)
            {
                var screen = all[queue.Dequeue()];
                for (int i = 0; i < all.Count; i++)
                    if (SharedEdge(screen, all[i]).HasValue && connected.Add(i)) queue.Enqueue(i);
            }
            return connected.Count == all.Count;
        }

        static Edge? SharedEdge(Rectangle anchor, Rectangle screen)
        {
            if (anchor.Top < screen.Bottom && screen.Top < anchor.Bottom)
            {
                if (screen.Right == anchor.Left) return Edge.Left;
                if (screen.Left == anchor.Right) return Edge.Right;
            }
            if (anchor.Left < screen.Right && screen.Left < anchor.Right)
            {
                if (screen.Bottom == anchor.Top) return Edge.Above;
                if (screen.Top == anchor.Bottom) return Edge.Below;
            }
            return null;
        }

        static Rectangle Dock(Rectangle anchor, Size size, Edge edge, int offset)
        {
            if (edge == Edge.Left || edge == Edge.Right)
            {
                int y = anchor.Top + Math.Max(1 - size.Height, Math.Min(offset, anchor.Height - 1));
                return new Rectangle(edge == Edge.Left ? anchor.Left - size.Width : anchor.Right, y, size.Width, size.Height);
            }
            int x = anchor.Left + Math.Max(1 - size.Width, Math.Min(offset, anchor.Width - 1));
            return new Rectangle(x, edge == Edge.Above ? anchor.Top - size.Height : anchor.Bottom, size.Width, size.Height);
        }

        static int AlignedOffset(int offset, int startOverlap, int endOverlap, int tolerance)
        {
            int middle = (startOverlap + endOverlap) / 2;
            int nearest = new[] { startOverlap, middle, endOverlap }.OrderBy(value => Math.Abs(value - offset)).First();
            return Math.Abs(nearest - offset) <= tolerance ? nearest : offset;
        }

        public static Rectangle? Snap(Rectangle moving, IEnumerable<Rectangle> stationary, int tolerance, bool align = true)
        {
            var others = stationary.ToList();
            Rectangle? closest = null;
            long distance = (long)tolerance * tolerance + 1;
            foreach (var anchor in others)
            {
                foreach (Edge edge in Enum.GetValues(typeof(Edge)))
                {
                    bool vertical = edge == Edge.Left || edge == Edge.Right;
                    int offset = vertical ? moving.Top - anchor.Top : moving.Left - anchor.Left;
                    int end = vertical ? anchor.Height - moving.Height : anchor.Width - moving.Width;
                    int aligned = align ? AlignedOffset(offset, 0, end, tolerance) : offset;
                    foreach (int step in aligned == offset ? new[] { offset } : new[] { aligned, offset })
                    {
                        var candidate = Dock(anchor, moving.Size, edge, step);
                        long dx = (long)candidate.X - moving.X, dy = (long)candidate.Y - moving.Y;
                        long score = dx * dx + dy * dy;
                        if (score >= distance || !IsValid(others.Concat(new[] { candidate }))) continue;
                        distance = score;
                        closest = candidate;
                        break;
                    }
                }
            }
            return closest;
        }

        public static Dictionary<string, Rectangle> Fit(Dictionary<string, Rectangle> positions, Dictionary<string, Rectangle> current)
        {
            if (!new HashSet<string>(positions.Keys).SetEquals(current.Keys) || !IsValid(positions.Values)) return null;
            string primary = current.FirstOrDefault(pair => pair.Value.Location == Point.Empty).Key ?? current.Keys.First();
            if (positions.All(pair => pair.Value.Size == current[pair.Key].Size))
            {
                Point origin = positions[primary].Location;
                return positions.ToDictionary(pair => pair.Key, pair => new Rectangle(
                    new Point(pair.Value.X - origin.X, pair.Value.Y - origin.Y), pair.Value.Size));
            }

            // Rebuild shared edges when Windows chooses a different resolution or orientation.
            var placed = new Dictionary<string, Rectangle> { { primary, new Rectangle(Point.Empty, current[primary].Size) } };
            var remaining = new HashSet<string>(current.Keys.Where(key => key != primary));
            while (remaining.Count > 0)
            {
                bool progress = false;
                foreach (string key in remaining.ToList())
                {
                    var old = positions[key];
                    var size = current[key].Size;
                    Rectangle? next = null;
                    foreach (var anchor in placed)
                    {
                        var previous = positions[anchor.Key];
                        var edge = SharedEdge(previous, old);
                        if (!edge.HasValue) continue;
                        bool vertical = edge == Edge.Left || edge == Edge.Right;
                        int offset = vertical ? old.Top - previous.Top : old.Left - previous.Left;
                        int oldEnd = vertical ? previous.Height - old.Height : previous.Width - old.Width;
                        int newEnd = vertical ? anchor.Value.Height - size.Height : anchor.Value.Width - size.Width;
                        if (offset != 0 && offset == oldEnd) offset = newEnd;
                        else if (offset != 0 && offset == oldEnd / 2) offset = newEnd / 2;
                        var candidate = Dock(anchor.Value, size, edge.Value, offset);
                        if (!placed.Values.Any(candidate.IntersectsWith)) { next = candidate; break; }
                    }
                    if (!next.HasValue) continue;
                    placed.Add(key, next.Value);
                    remaining.Remove(key);
                    progress = true;
                }
                if (!progress) return null;
            }
            return placed;
        }

        public static Dictionary<string, Rectangle> InRow(IEnumerable<string> keys, Dictionary<string, Rectangle> sizes)
        {
            int x = 0;
            var positions = new Dictionary<string, Rectangle>();
            foreach (string key in keys)
            {
                var size = sizes[key].Size;
                positions.Add(key, new Rectangle(x, 0, size.Width, size.Height));
                x += size.Width;
            }
            return positions;
        }
    }

    class ArrangeDisplaysDialog : ThemedForm
    {
        readonly List<ScreenRef> screens;
        readonly Dictionary<string, Rectangle> positions;
        readonly string rulerOrigin;
        LayoutCanvas canvas;
        Label selection, coordinates, instructions;
        FlatButton liveButton;
        DesktopAlignmentRuler liveRuler;
        string rulerMessage;
        int selected;

        public Dictionary<string, Rectangle> Positions { get { return positions; } }

        public ArrangeDisplaysDialog(string profile, int dpi, List<ScreenRef> screens, Dictionary<string, Rectangle> initial) : base(dpi)
        {
            this.screens = screens;
            positions = new Dictionary<string, Rectangle>(initial);
            rulerOrigin = initial.FirstOrDefault(pair => pair.Value.Location == Point.Empty).Key ?? screens[0].Key;
            Text = "Arrange screens — " + profile;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BuildUi();
        }

        protected override void BuildUi()
        {
            ClearUi();
            var work = (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.PrimaryScreen).WorkingArea;
            float w = Math.Max(460, Math.Min(650, (work.Width - 24) / Sc.F));
            float h = Math.Max(325, Math.Min(462, (work.Height - 56) / Sc.F));
            ClientSize = new Size(Sc.S(w), Sc.S(h));
            AddLabel(this, "Arrange screens", 20, 18, w - 180, 28, Sc.Title(), Theme.Fg);
            liveButton = Place(this, new FlatButton { Font = Sc.Body(true) }, w - 152, 16, 132, 32);
            liveButton.Click += delegate { ToggleLiveRuler(); };
            instructions = AddLabel(this, "", 20, 52, w - 40, 34, Sc.Body(), Theme.Muted);
            UpdateRulerControls();
            canvas = Place(this, new LayoutCanvas(Sc, screens, positions, selected, rulerOrigin), 20, 88, w - 40, h - 194);
            canvas.MeasurementChanged += delegate { selected = canvas.Selected; UpdateSelection(); };
            selection = AddLabel(this, "", 20, h - 100, w - 220, 24, Sc.Body(true), Theme.Fg, ContentAlignment.MiddleLeft);
            coordinates = AddLabel(this, "", w - 194, h - 100, 174, 24, Sc.Body(), Theme.Muted, ContentAlignment.MiddleRight);
            UpdateSelection();
            var reset = Place(this, new FlatButton { Text = "Align in a row", Font = Sc.Body() }, 20, h - 61, 112, 36);
            reset.Click += delegate
            {
                var order = positions.OrderBy(pair => pair.Value.Left).ThenBy(pair => pair.Value.Top).Select(pair => pair.Key);
                var row = DisplayArrangement.InRow(order, positions);
                foreach (var screen in row) positions[screen.Key] = screen.Value;
                canvas.Invalidate();
                UpdateSelection();
            };
            var cancel = Place(this, new FlatButton { Text = "Cancel", Font = Sc.Body() }, w - 222, h - 61, 86, 36);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            var save = Place(this, new FlatButton { Text = "Save positions", Font = Sc.Body(true), Style = FlatButton.Kind.Primary },
                w - 128, h - 61, 108, 36);
            save.Click += delegate { DialogResult = DialogResult.OK; };
            ActiveControl = canvas;
        }

        void UpdateSelection()
        {
            selection.Text = (selected + 1) + " · " + screens[selected].Name;
            Point offset = canvas.SelectedOffset;
            coordinates.Text = "X " + offset.X.ToString("+0;-0;0") + " px    Y " + offset.Y.ToString("+0;-0;0") + " px";
        }

        void UpdateRulerControls()
        {
            liveButton.Text = liveRuler == null ? "Show live ruler" : "Hide live ruler";
            if (liveRuler == null)
            {
                int origin = screens.FindIndex(screen => screen.Key == rulerOrigin) + 1;
                instructions.Text = rulerMessage ?? ("Drag to align screens. The rulers show pixels from screen " + origin + ".");
            }
            else
            {
                string axis = liveRuler.Horizontal ? "Y" : "X";
                string state = (liveRuler.Pinned ? "Ruler pinned at " : "Ruler at ") + axis + " " + liveRuler.Coordinate + " px";
                instructions.Text = state + "\nH / V changes direction · Space pins or unpins · Esc closes";
            }
        }

        void ToggleLiveRuler()
        {
            if (liveRuler != null) { StopLiveRuler(); return; }
            try
            {
                var keys = new HashSet<string>(positions.Keys);
                var active = DisplayManager.CaptureLayout().ScreenBounds()
                    .Where(pair => keys.Contains(pair.Key)).Select(pair => pair.Value).Distinct().ToList();
                if (active.Count < 2)
                {
                    rulerMessage = "Turn on at least two screens from this profile to use the live ruler.";
                }
                else
                {
                    rulerMessage = null;
                    liveRuler = new DesktopAlignmentRuler(this, active);
                    liveRuler.GuideMoved += delegate { UpdateRulerControls(); };
                    SystemEvents.DisplaySettingsChanged += OnRulerDisplayChange;
                    liveRuler.Start();
                    canvas.Focus();
                }
            }
            catch (Exception ex)
            {
                ReleaseRuler();
                rulerMessage = "Couldn't open the live ruler. " + ex.Message;
            }
            UpdateRulerControls();
        }

        void OnRulerDisplayChange(object sender, EventArgs e)
        {
            var ruler = liveRuler;
            if (ruler == null || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (liveRuler != ruler) return;
                    rulerMessage = "The display setup changed. Open the live ruler again to refresh it.";
                    StopLiveRuler();
                });
            }
            catch (InvalidOperationException) { }
        }

        void ReleaseRuler()
        {
            var ruler = liveRuler;
            if (ruler == null) return;
            liveRuler = null;
            SystemEvents.DisplaySettingsChanged -= OnRulerDisplayChange;
            ruler.Dispose();
        }

        void StopLiveRuler()
        {
            ReleaseRuler();
            UpdateRulerControls();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            if (liveRuler != null) StopLiveRuler();
            base.OnDeactivate(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseRuler();
            base.Dispose(disposing);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (liveRuler != null) StopLiveRuler();
                else if (!canvas.CancelDrag()) DialogResult = DialogResult.Cancel;
                e.SuppressKeyPress = true;
                return;
            }
            if (liveRuler != null && e.Modifiers == Keys.None)
            {
                switch (e.KeyCode)
                {
                    case Keys.H: liveRuler.SetHorizontal(true); break;
                    case Keys.V: liveRuler.SetHorizontal(false); break;
                    case Keys.Space: liveRuler.TogglePin(); break;
                    default: base.OnKeyDown(e); return;
                }
                UpdateRulerControls();
                e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }

        class LayoutCanvas : Control
        {
            readonly Scaler scale;
            readonly List<ScreenRef> screens;
            readonly Dictionary<string, Rectangle> positions;
            readonly string rulerOrigin;
            Point mouseStart;
            Rectangle startBounds, dragged;
            Rectangle? snapped;
            bool dragging;
            float viewScale;
            PointF origin;

            public int Selected { get; private set; }
            public event EventHandler MeasurementChanged;

            public LayoutCanvas(Scaler scale, List<ScreenRef> screens, Dictionary<string, Rectangle> positions, int selected, string rulerOrigin)
            {
                this.scale = scale;
                this.screens = screens;
                this.positions = positions;
                this.rulerOrigin = rulerOrigin;
                Selected = selected;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                TabStop = true;
                Cursor = Cursors.SizeAll;
                AccessibleName = "Screen arrangement. Press Space to select a screen, then use the arrow keys to move it.";
            }

            string SelectedKey { get { return screens[Selected].Key; } }
            Rectangle SelectedBounds { get { return dragging ? snapped ?? dragged : positions[SelectedKey]; } }
            Rectangle Diagram { get { return Rectangle.FromLTRB(scale.S(44), scale.S(24), Width, Height); } }

            public Point SelectedOffset
            {
                get
                {
                    var reference = positions[rulerOrigin];
                    return new Point(SelectedBounds.X - reference.X, SelectedBounds.Y - reference.Y);
                }
            }

            void FitView()
            {
                Rectangle bounds = positions.Values.Aggregate(Rectangle.Union);
                Rectangle diagram = Diagram;
                float margin = scale.S(16);
                viewScale = Math.Min(Math.Max(1, diagram.Width - 2 * margin) / (bounds.Width + positions.Values.Max(r => r.Width) / 2f),
                    Math.Max(1, diagram.Height - 2 * margin) / (bounds.Height + positions.Values.Max(r => r.Height) / 2f));
                origin = new PointF(diagram.Left + (diagram.Width - bounds.Width * viewScale) / 2 - bounds.Left * viewScale,
                    diagram.Top + (diagram.Height - bounds.Height * viewScale) / 2 - bounds.Top * viewScale);
            }

            RectangleF Translate(Rectangle bounds)
            {
                return new RectangleF(origin.X + bounds.X * viewScale, origin.Y + bounds.Y * viewScale,
                    bounds.Width * viewScale, bounds.Height * viewScale);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (!dragging) FitView();
                var g = e.Graphics;
                g.Clear(Theme.Inset);
                var state = g.Save();
                g.SetClip(Diagram);
                for (int i = 0; i < screens.Count; i++)
                    if (i != Selected) DrawScreen(g, i, positions[screens[i].Key], false, false);
                DrawGuides(g);
                DrawScreen(g, Selected, SelectedBounds, true, dragging && !snapped.HasValue);
                g.Restore(state);
                DrawRulers(g);
                using (var border = new Pen(Theme.CardBorder)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
                if (Focused && ShowFocusCues) Theme.DrawFocus(g, ClientRectangle, scale.F);
                base.OnPaint(e);
            }

            void DrawGuides(Graphics g)
            {
                var area = Translate(SelectedBounds);
                using (var pen = new Pen(Color.FromArgb(146, dragging && !snapped.HasValue ? Theme.Danger : Theme.Accent)))
                {
                    pen.DashStyle = DashStyle.Dot;
                    foreach (float y in new[] { area.Top, area.Bottom }) g.DrawLine(pen, Diagram.Left, y, Diagram.Right, y);
                    foreach (float x in new[] { area.Left, area.Right }) g.DrawLine(pen, x, Diagram.Top, x, Diagram.Bottom);
                }
            }

            void DrawRulers(Graphics g)
            {
                var diagram = Diagram;
                using (var fill = new SolidBrush(Theme.Card))
                using (var pen = new Pen(Theme.CardBorder))
                {
                    g.FillRectangle(fill, 0, 0, Width, diagram.Top);
                    g.FillRectangle(fill, 0, diagram.Top, diagram.Left, diagram.Height);
                    g.DrawLine(pen, 0, diagram.Top - 1, Width, diagram.Top - 1);
                    g.DrawLine(pen, diagram.Left - 1, 0, diagram.Left - 1, Height);
                }
                var reference = positions[rulerOrigin].Location;
                DrawAxis(g, true, origin.X + reference.X * viewScale);
                DrawAxis(g, false, origin.Y + reference.Y * viewScale);
                TextRenderer.DrawText(g, "px", scale.Small(true), new Rectangle(0, 0, diagram.Left, diagram.Top), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            void DrawAxis(Graphics g, bool horizontal, float zero)
            {
                var diagram = Diagram;
                int start = horizontal ? diagram.Left : diagram.Top;
                int end = horizontal ? diagram.Right : diagram.Bottom;
                int edge = (horizontal ? diagram.Top : diagram.Left) - 1;
                int major = RulerScale.MajorInterval(viewScale, scale.S(horizontal ? 63 : 35));
                int first = (int)Math.Ceiling((start - zero) / viewScale);
                int last = (int)Math.Ceiling((end - zero) / viewScale);
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                    | TextFormatFlags.PreserveGraphicsClipping;
                var state = g.Save();
                g.SetClip(horizontal ? new Rectangle(start, 0, end - start, diagram.Top)
                    : new Rectangle(0, start, diagram.Left, end - start));
                using (var pen = new Pen(Theme.Muted))
                {
                    foreach (int tick in RulerScale.Ticks(first, last, Math.Max(1, major / 5)))
                    {
                        float at = zero + tick * viewScale;
                        bool labeled = tick % major == 0;
                        int length = scale.S(labeled ? 6 : 3);
                        if (horizontal) g.DrawLine(pen, at, edge, at, edge - length);
                        else g.DrawLine(pen, edge, at, edge - length, at);
                        if (!labeled) continue;
                        string text = tick.ToString();
                        int labelStart = (int)at + scale.S(3);
                        if (horizontal && labelStart + TextRenderer.MeasureText(g, text, scale.Small(), Size.Empty, flags).Width >= end) continue;
                        if (!horizontal && labelStart + scale.S(16) >= end) continue;
                        var label = horizontal ? new Rectangle(labelStart, scale.S(2), scale.S(55), scale.S(16))
                            : new Rectangle(scale.S(1), labelStart, edge - scale.S(7), scale.S(16));
                        TextRenderer.DrawText(g, text, scale.Small(), label, tick == 0 ? Theme.Accent : Theme.Muted,
                            horizontal ? flags : flags | TextFormatFlags.Right);
                    }
                }
                g.Restore(state);
            }

            void DrawScreen(Graphics g, int index, Rectangle bounds, bool selected, bool invalid)
            {
                var area = Translate(bounds);
                using (var fill = new SolidBrush(invalid ? Theme.DangerSoft : selected ? Theme.AccentSoft : Theme.Card))
                using (var border = new Pen(invalid ? Theme.Danger : selected ? Theme.Accent : Theme.CardBorder, scale.S(selected ? 2 : 1)))
                {
                    g.FillRectangle(fill, area);
                    g.DrawRectangle(border, area.X, area.Y, area.Width, area.Height);
                }
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                if (area.Width >= scale.S(20) && area.Height >= scale.S(18))
                    TextRenderer.DrawText(g, (index + 1).ToString(), scale.Body(true), Rectangle.Round(area), Theme.Fg, flags);
            }

            void SelectScreen(int index)
            {
                Selected = index;
                UpdateMeasurement();
            }

            void UpdateMeasurement()
            {
                if (MeasurementChanged != null) MeasurementChanged(this, EventArgs.Empty);
                Invalidate();
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left || !Diagram.Contains(e.Location)) return;
                FitView();
                int index = screens.FindIndex(screen => Translate(positions[screen.Key]).Contains(e.Location));
                if (index < 0) return;
                Focus();
                SelectScreen(index);
                startBounds = dragged = positions[SelectedKey];
                mouseStart = e.Location;
                snapped = startBounds;
                dragging = Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!dragging) return;
                dragged = startBounds;
                dragged.Offset((int)Math.Round((e.X - mouseStart.X) / viewScale), (int)Math.Round((e.Y - mouseStart.Y) / viewScale));
                snapped = DisplayArrangement.Snap(dragged, positions.Where(pair => pair.Key != SelectedKey).Select(pair => pair.Value),
                    Math.Max(1, (int)(scale.S(24) / viewScale)));
                UpdateMeasurement();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (dragging && e.Button == MouseButtons.Left)
                {
                    if (snapped.HasValue) positions[SelectedKey] = snapped.Value;
                    CancelDrag();
                }
                base.OnMouseUp(e);
            }

            public bool CancelDrag()
            {
                if (!dragging) return false;
                dragging = false;
                Capture = false;
                UpdateMeasurement();
                return true;
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (!Capture) CancelDrag();
                base.OnMouseCaptureChanged(e);
            }

            protected override bool IsInputKey(Keys keyData)
            {
                Keys key = keyData & Keys.KeyCode;
                return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space)
                {
                    SelectScreen((Selected + 1) % screens.Count);
                    e.SuppressKeyPress = true;
                    return;
                }
                int step = e.Shift ? 1 : 32, dx = 0, dy = 0;
                switch (e.KeyCode)
                {
                    case Keys.Left: dx = -step; break;
                    case Keys.Right: dx = step; break;
                    case Keys.Up: dy = -step; break;
                    case Keys.Down: dy = step; break;
                    default: base.OnKeyDown(e); return;
                }
                var candidate = positions[SelectedKey];
                candidate.Offset(dx, dy);
                var snapped = DisplayArrangement.Snap(candidate, positions.Where(pair => pair.Key != SelectedKey).Select(pair => pair.Value), step, false);
                if (snapped.HasValue) positions[SelectedKey] = snapped.Value;
                UpdateMeasurement();
                e.SuppressKeyPress = true;
            }
        }
    }
}
