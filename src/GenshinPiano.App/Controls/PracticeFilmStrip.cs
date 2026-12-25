using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GenshinPiano.Application.Playback;

namespace GenshinPiano.App.Controls;

internal static class PracticeFilmStrip
{
    internal const double DurationMs = 320;

    internal static double Interpolate(double from, double to, double progress) =>
        from + (to - from) * (1 - Math.Pow(1 - progress, 3));

    internal static IEnumerable<(int Index, Rect Bounds, double Opacity)> Layout(
        int count, double position, double width, double centerY, double slotWidth, int radius,
        double growth = .12, double focusHeight = 48)
    {
        for (var offset = -radius; offset <= radius; offset++)
        {
            var index = (int)Math.Round(position) + offset;
            if (index < 0 || index >= count) continue;
            var distance = index - position;
            var focus = Math.Max(0, 1 - Math.Abs(distance));
            var itemWidth = slotWidth * (1 + growth * focus);
            var itemHeight = 40 + (focusHeight - 40) * focus;
            // Make room for the enlarged center card without shifting the center line.
            var centerX = width / 2 + distance * (slotWidth + 10)
                + Math.Clamp(distance, -1, 1) * slotWidth * growth / 2;
            var opacity = distance >= 0 ? 1 : Math.Max(.15, .78 + .16 * distance);
            yield return (index, new Rect(centerX - itemWidth / 2, centerY - itemHeight / 2,
                itemWidth, itemHeight), opacity);
        }
    }
}

internal sealed class OverlayKeyPreview : FrameworkElement
{
    private static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
        "Position", typeof(double), typeof(OverlayKeyPreview),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    private const double Growth = .36;
    private readonly PracticeSession _session;
    private readonly string[] _labels;
    private readonly Brush _panel = new SolidColorBrush(Color.FromArgb(230, 19, 29, 48));
    private Brush? _accent;
    private readonly Dictionary<(int Index, bool Current), FormattedText> _textCache = [];
    private double _dpi;
    private int _index = -1;

    internal OverlayKeyPreview(PracticeSession session)
    {
        _session = session;
        _labels = session.Steps.Select(step => string.Join("+", step.KeysDown)).ToArray();
        Height = 64;
        MaxWidth = 960;
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;
    }

    internal void Update(bool show)
    {
        if (!show || _session.IsComplete || _labels.Length == 0)
        {
            if (_index < 0) return;
            BeginAnimation(PositionProperty, null);
            Visibility = Visibility.Collapsed;
            _index = -1;
            return;
        }
        Visibility = Visibility.Visible;
        var accent = (Brush)FindResource("OverlayKeyTextBrush");
        if (_accent != accent)
        {
            _accent = accent;
            _textCache.Clear();
            InvalidateVisual();
        }
        if (_index == _session.Index) return;
        var advance = _index >= 0 && _session.Index == _index + 1;
        var from = (double)GetValue(PositionProperty);
        _index = _session.Index;
        SetValue(PositionProperty, (double)_index);
        // Let WPF sample the motion each render frame, independent of window tracking.
        BeginAnimation(PositionProperty, advance ? new DoubleAnimation(from, _index,
            TimeSpan.FromMilliseconds(230))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        } : null);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_index < 0 || ActualWidth < 80 || _accent == null) return;
        var radius = ActualWidth >= 620 ? 4 : ActualWidth >= 460 ? 3 : ActualWidth >= 275 ? 2 : 1;
        var width = Math.Min(96, (ActualWidth - 4 - 20 * radius) / (2 * radius + 1 + Growth));
        var accent = _accent;
        var ink = (Brush)FindResource("OverlayInkBrush");
        var edge = (Brush)FindResource("OverlayFocusEdgeBrush");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_dpi != dpi || _textCache.Count > 32) _textCache.Clear();
        _dpi = dpi;
        foreach (var (index, rect, opacity) in PracticeFilmStrip.Layout(
                     _labels.Length, (double)GetValue(PositionProperty), ActualWidth, ActualHeight / 2,
                     width, radius, Growth, 58))
        {
            var current = index == _index;
            var marked = index == _session.Bookmark;
            dc.PushOpacity(current ? 1 : opacity);
            dc.DrawRoundedRectangle(current ? accent : _panel,
                new Pen(marked ? Brushes.Coral : current ? edge : accent, current || marked ? 2 : 1), rect, 9, 9);
            if (!_textCache.TryGetValue((index, current), out var text))
            {
                text = new FormattedText(_labels[index], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
                        current ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal),
                    current ? 23 : 15, current ? ink : Brushes.White, dpi);
                _textCache[(index, current)] = text;
            }
            var scale = Math.Min(1, (rect.Width - 8) / text.Width);
            var x = rect.X + rect.Width / 2;
            var y = rect.Y + rect.Height / 2;
            if (scale < 1) dc.PushTransform(new ScaleTransform(scale, scale, x, y));
            dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
            if (scale < 1) dc.Pop();
            dc.Pop();
        }
    }
}
