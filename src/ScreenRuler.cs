using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TVMode
{
    static class RulerScale
    {
        public static int MajorInterval(float pixelsPerUnit, int labelSpacing)
        {
            double units = Math.Max(1, labelSpacing / (double)pixelsPerUnit);
            int decade = (int)Math.Pow(10, Math.Floor(Math.Log10(units)));
            return units <= decade ? decade : units <= 2 * decade ? 2 * decade
                : units <= 5 * decade ? 5 * decade : 10 * decade;
        }

        public static IEnumerable<int> Ticks(int start, int end, int interval)
        {
            int first = (int)Math.Ceiling(start / (double)interval) * interval;
            for (int tick = first; tick < end; tick += interval) yield return tick;
        }

        public static Rectangle Band(Rectangle screen, bool horizontal, int coordinate, int thickness)
        {
            int start = horizontal ? screen.Top : screen.Left;
            int end = horizontal ? screen.Bottom : screen.Right;
            if (coordinate < start || coordinate >= end) return Rectangle.Empty;
            thickness = Math.Min(thickness, end - start);
            int position = coordinate <= end - thickness ? coordinate : Math.Max(start, coordinate - thickness + 1);
            return horizontal ? new Rectangle(screen.Left, position, screen.Width, thickness)
                : new Rectangle(position, screen.Top, thickness, screen.Height);
        }
    }

    sealed class DesktopAlignmentRuler : IDisposable
    {
        readonly Form owner;
        readonly List<RulerBand> bands;
        readonly Timer timer;
        Point cursor;
        bool pinned;

        public bool Horizontal { get; private set; }
        public bool Pinned { get { return pinned; } }
        public int Coordinate { get { return Horizontal ? cursor.Y : cursor.X; } }
        public event EventHandler GuideMoved;

        public DesktopAlignmentRuler(Form owner, IEnumerable<Rectangle> screens)
        {
            this.owner = owner;
            Horizontal = true;
            cursor = Cursor.Position;
            bands = screens.Select(bounds => new RulerBand(bounds)).ToList();
            timer = new Timer { Interval = 32 };
            timer.Tick += delegate { FollowPointer(); };
        }

        public void Start()
        {
            UpdateBands();
            timer.Start();
        }

        public void SetHorizontal(bool horizontal)
        {
            Horizontal = horizontal;
            if (!pinned) cursor = Cursor.Position;
            UpdateBands();
        }

        public void TogglePin()
        {
            pinned = !pinned;
            cursor = Cursor.Position;
            UpdateBands();
        }

        void FollowPointer()
        {
            if (pinned) return;
            Point position = Cursor.Position;
            bool moved = Horizontal ? position.Y != cursor.Y : position.X != cursor.X;
            cursor = position;
            if (moved) UpdateBands();
        }

        void UpdateBands()
        {
            foreach (var band in bands) band.ShowAt(owner, Horizontal, Coordinate);
            if (GuideMoved != null) GuideMoved(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            timer.Dispose();
            foreach (var band in bands) band.Dispose();
        }

        sealed class RulerBand : Form
        {
            static readonly Color Background = Color.FromArgb(24, 28, 36);
            static readonly Color Guide = Color.FromArgb(255, 217, 102);
            readonly Rectangle screen;
            Scaler scale;
            Font labelFont;
            bool horizontal;
            int coordinate;

            public RulerBand(Rectangle screen)
            {
                this.screen = screen;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                Opacity = 0.94;
                BackColor = Background;
                AccessibleName = "Live screen alignment ruler";
                Bounds = new Rectangle(screen.Location, new Size(32, 32));
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    const int ToolWindow = 0x80, Transparent = 0x20, NoActivate = 0x08000000;
                    var parameters = base.CreateParams;
                    // Opacity makes the window layered, so the transparent style lets pointer input pass through.
                    parameters.ExStyle |= ToolWindow | Transparent | NoActivate;
                    return parameters;
                }
            }

            public void ShowAt(Form owner, bool horizontal, int coordinate)
            {
                this.horizontal = horizontal;
                this.coordinate = coordinate;
                int start = horizontal ? screen.Top : screen.Left;
                int end = horizontal ? screen.Bottom : screen.Right;
                if (coordinate < start || coordinate >= end)
                {
                    if (Visible) Hide();
                    return;
                }

                // Create the handle on its display before reading the DPI for labels and thickness.
                if (scale == null)
                {
                    scale = new Scaler(UiNative.DpiOf(Handle));
                    labelFont = scale.Small(true);
                }
                var next = RulerScale.Band(screen, horizontal, coordinate, scale.S(horizontal ? 30 : 58));
                if (Bounds != next) Bounds = next;
                if (!Visible) Show(owner);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (scale == null) return;
                int length = horizontal ? Width : Height;
                int start = horizontal ? Left : Top;
                int guide = horizontal ? coordinate - Top : coordinate - Left;
                int direction = guide < (horizontal ? Height : Width) / 2 ? 1 : -1;
                using (var pen = new Pen(Guide))
                using (var tickPen = new Pen(Color.White))
                {
                    if (horizontal) e.Graphics.DrawLine(pen, 0, guide, length - 1, guide);
                    else e.Graphics.DrawLine(pen, guide, 0, guide, length - 1);

                    const int major = 200, minor = 50;
                    foreach (int tick in RulerScale.Ticks(start, start + length, minor))
                    {
                        int along = tick - start;
                        bool labeled = tick % major == 0;
                        int tip = guide + direction * scale.S(labeled ? 8 : 4);
                        if (horizontal) e.Graphics.DrawLine(tickPen, along, guide, along, tip);
                        else e.Graphics.DrawLine(tickPen, guide, along, tip, along);
                        if (!labeled) continue;
                        int label = horizontal ? scale.S(16) : scale.S(38);
                        int across = direction > 0 ? tip + scale.S(1) : tip - label;
                        var rect = horizontal ? new Rectangle(along, across, scale.S(54), label)
                            : new Rectangle(across, along, label, scale.S(17));
                        TextRenderer.DrawText(e.Graphics, tick.ToString(), labelFont, rect, Color.White,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (disposing && labelFont != null) labelFont.Dispose();
            }
        }
    }
}
