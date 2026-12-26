// The two things that are drawn by hand: the logo and the block progress bar.
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OmarchyMediaWriter
{
    abstract class Drawn : FrameworkElement
    {
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(Drawn),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register("Track", typeof(Brush), typeof(Drawn),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        protected Brush Fill { get { return (Brush)GetValue(FillProperty); } }
        protected Brush Track { get { return (Brush)GetValue(TrackProperty); } }

        protected Drawn()
        {
            SetResourceReference(FillProperty, "Accent");
            SetResourceReference(TrackProperty, "Track");
            SnapsToDevicePixels = true;
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        }
    }

    /// <summary>Omarchy's text logo, as rectangles, so it looks the same in every font.</summary>
    class Logo : Drawn
    {
        static readonly string[] Lines = Load();
        const double CellW = 5.5, CellH = 11;

        static string[] Load()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Logo.txt"))
            using (var r = new StreamReader(s, Encoding.UTF8))
                return r.ReadToEnd().TrimEnd().Replace("\r", "").Split('\n');
        }

        protected override Size MeasureOverride(Size available)
        {
            int w = 0;
            foreach (string l in Lines) w = Math.Max(w, l.TrimEnd().Length);
            return new Size(w * CellW, Lines.Length * CellH);
        }

        protected override void OnRender(DrawingContext dc)
        {
            for (int y = 0; y < Lines.Length; y++)
                for (int x = 0; x < Lines[y].Length; x++)
                {
                    char c = Lines[y][x];
                    if (c != '\u2588' && c != '\u2584' && c != '\u2580') continue;
                    // Run together equal neighbors, so no seams show.
                    int end = x;
                    while (end + 1 < Lines[y].Length && Lines[y][end + 1] == c) end++;
                    dc.DrawRectangle(Fill, null, new Rect(x * CellW, y * CellH + (c == '\u2584' ? CellH / 2 : 0), (end - x + 1) * CellW, c == '\u2588' ? CellH : CellH / 2));
                    x = end;
                }
        }
    }

    /// <summary>A progress bar made of blocks. While Phase runs, a few blocks travel along it.</summary>
    class BlockBar : Drawn
    {
        const int Cells = 40, Runner = 6;
        public static readonly DependencyProperty PhaseProperty = DependencyProperty.Register("Phase", typeof(double), typeof(BlockBar),
            new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsRender));
        double fraction;
        bool pulsing;

        public BlockBar() { Height = 18; }

        public void Set(double f)
        {
            if (pulsing) { pulsing = false; BeginAnimation(PhaseProperty, null); }
            fraction = Math.Max(0, Math.Min(1, f));
            InvalidateVisual();
        }

        public void Pulse()
        {
            if (pulsing) return;
            pulsing = true;
            BeginAnimation(PhaseProperty, new DoubleAnimation(0, Cells + Runner, TimeSpan.FromSeconds(1.8)) { RepeatBehavior = RepeatBehavior.Forever });
        }

        protected override void OnRender(DrawingContext dc)
        {
            double step = ActualWidth / Cells, phase = (double)GetValue(PhaseProperty);
            for (int i = 0; i < Cells; i++)
            {
                bool on = pulsing ? i < phase && i >= phase - Runner : i < Math.Ceiling(fraction * Cells);
                dc.DrawRectangle(on ? Fill : Track, null, new Rect(i * step, 0, Math.Max(1, step - 3), ActualHeight));
            }
        }
    }
}
