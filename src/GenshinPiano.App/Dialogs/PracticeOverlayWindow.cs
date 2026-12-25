using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GenshinPiano.App.Controls;
using GenshinPiano.App.Services;
using GenshinPiano.Application.Playback;
using GenshinPiano.Core.Playback;
using GenshinPiano.Infrastructure.Input;

namespace GenshinPiano.App.Dialogs;

internal sealed class PracticeOverlayWindow : Window
{
    private readonly PracticeSession _session;
    private readonly WindowsGlobalEscapeListener _input;
    private readonly IUserSettingsService _settings;
    private readonly WindowsForegroundProcessGuard _guard = new([
#if DEBUG
        "PracticeSimulator",
#endif
        "YuanShen", "GenshinImpact"
    ]);
#if DEBUG
    internal Func<Point>? SimulatorCursor { get; init; }
    internal nint SimulatorTarget { get; init; }
    internal void SimulateKey(int key, bool down) => KeyChanged(key, down);
#endif
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    public event Action? FocusLost;
    public event Action? ReturnRequested;
    public string? ExitStatus { get; private set; }
    private bool _calibrating, _instrumentSeen, _mouseDown;
    private int _missing;
    private long _nextProbe;
    private TimeSpan? _resumePosition;
    private readonly PracticeReturnWindow _returnWindow = new();
    private readonly Border _statusPanel;
    private readonly OverlayKeyPreview _keyPreview;
    private readonly HashSet<int> _held = [];
    private readonly Canvas _canvas = new();
    private bool _previewRequested, _alignmentFailed;
    private long _previewUntil;
    private bool _ended;
    private readonly Geometry _pauseShape = Geometry.Parse("M0,0 H9 V32 H0 Z M17,0 H26 V32 H17 Z");
    private readonly Geometry _playShape = Geometry.Parse("M0,2 Q0,-1 3,1 L25,14 Q28,16 25,18 L3,31 Q0,33 0,30 Z");
    private readonly Path _stateIcon = new()
    {
        Stretch = Stretch.Fill, Opacity = .60,
        StrokeThickness = 0, Visibility = Visibility.Hidden
    };
    private readonly TextBlock _label = new()
    {
        Foreground = Brushes.White, FontSize = 16, TextAlignment = TextAlignment.Center,
        LineHeight = 25, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
    };
    private readonly Dictionary<GenshinKey, (Ellipse Ring, Ellipse Edge)> _rings = [];
    private readonly Dictionary<GenshinKey, (Brush Color, long Until)> _feedback = [];
    private PracticeGrid? _grid;
    private Point? _first;
    private bool _invalid;
    private bool _scanning, _manual;
    private bool _captureUnavailable;
    private long _scanAt;
    private int _revision;
    private nint _handle, _target;
    private int _inputProcess;
    private CancellationTokenSource? _broker;
    private (int X, int Y, int W, int H) _bounds;

    public PracticeOverlayWindow(PracticeSession session, WindowsGlobalEscapeListener input, IUserSettingsService settings)
    {
        _session = session;
        _keyPreview = new OverlayKeyPreview(session);
        _input = input;
        _settings = settings;
        _grid = settings.Current.Practice.OverlayGrid is { IsValid: true } grid ? grid : null;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = ShowActivated = IsHitTestVisible = false;
        Topmost = true;
        _statusPanel = PanelFor(_label);
        _statusPanel.SizeChanged += (_, _) => PositionReturnButton();
        Content = new Grid
        {
            Children =
            {
                _canvas,
                CreateHeader()
            }
        };
        var edges = new Canvas();
        _canvas.Children.Add(edges);
        foreach (var key in Enum.GetValues<GenshinKey>())
        {
            var ring = new Ellipse { StrokeThickness = 3, Visibility = Visibility.Hidden };
            var edge = new Ellipse { Visibility = Visibility.Hidden };
            _rings.Add(key, (ring, edge));
            edges.Children.Add(edge);
            _canvas.Children.Add(ring);
        }
        _stateIcon.SetResourceReference(Shape.FillProperty, "OverlayIconBrush");
        _canvas.Children.Add(_stateIcon);
        _canvas.Children.Add(_keyPreview);
    }

    private static Border PanelFor(UIElement content) => new()
    {
        Child = content, Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(12),
        Background = new SolidColorBrush(Color.FromArgb(215, 19, 29, 48))
    };

    private Grid CreateHeader()
    {
        var header = new Grid { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 24, 0, 0) };
        foreach (var share in new[] { 6, 21, 46, 27 })
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });

        var shortcuts = new StackPanel();
        foreach (var (key, resource) in new[] { ("F5", "Auto"), ("F6", "Manual"), ("F9", "Toggle"), ("F10", "End"), ("Esc", "Exit") })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            var keycap = new Border
            {
                Width = 38, Padding = new Thickness(0, 2, 0, 2), CornerRadius = new CornerRadius(5),
                Child = new TextBlock { Text = key, TextAlignment = TextAlignment.Center,
                    FontSize = 14, FontWeight = FontWeights.Bold }
            };
            keycap.SetResourceReference(Border.BackgroundProperty, "OverlayKeyBackgroundBrush");
            ((TextBlock)keycap.Child).SetResourceReference(TextBlock.ForegroundProperty, "OverlayKeyTextBrush");
            row.Children.Add(keycap);
            var description = new TextBlock { Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, FontSize = 15 };
            description.SetResourceReference(TextBlock.TextProperty, "Overlay_" + resource);
            row.Children.Add(description);
            shortcuts.Children.Add(row);
        }
        var legend = new Viewbox { Child = PanelFor(shortcuts), StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(legend, 1);
        header.Children.Add(legend);
        var status = _statusPanel;
        status.HorizontalAlignment = HorizontalAlignment.Center;
        status.VerticalAlignment = VerticalAlignment.Top;
        status.Margin = new Thickness(6, 0, 6, 0);
        Grid.SetColumn(status, 2);
        header.Children.Add(status);
        return header;
    }

    public void BeginTracking(bool focusTarget = false)
    {
        _handle = new WindowInteropHelper(this).EnsureHandle();
        _returnWindow.Owner = this;
        _returnWindow.ReturnButton.Click += (_, _) => StopAndReturn();
        _returnWindow.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(_returnWindow).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000);
        };
        // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE on the layered WPF window.
        SetWindowLong(_handle, -20, GetWindowLong(_handle, -20) | 0x08000020);
        _session.NoteMissed += OnMissed;
        _timer.Tick += Track;
        _timer.Start();
        if (focusTarget) _guard.TryFocusFirstPlaybackTarget();
    }

    private void StopAndReturn()
    {
        Close();
        ReturnRequested?.Invoke();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _broker?.Cancel();
        _session.NoteMissed -= OnMissed;
        _input.PracticeKeyChanged -= KeyChanged;
        _target = 0;
        _session.Pause();
        base.OnClosed(e);
    }

    private void SelectInput(nint hwnd)
    {
        var pid = PracticeInputBroker.WindowProcess(hwnd);
        if (pid == _inputProcess) return;
        _inputProcess = pid;
        _held.Clear();
        _broker?.Cancel();
        _broker = null;
        _input.PracticeKeyChanged -= KeyChanged;
        if (PracticeInputBroker.NeedsElevation(pid))
        {
            _broker = new CancellationTokenSource();
            ListenElevatedAsync(pid, _broker);
        }
        else _input.PracticeKeyChanged += KeyChanged;
    }

    private async void ListenElevatedAsync(int pid, CancellationTokenSource lifetime)
    {
        try
        {
            await PracticeInputBroker.ListenAsync(pid, KeyChanged, lifetime.Token);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException
            or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (lifetime.IsCancellationRequested) return;
            ExitStatus = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                ? "Overlay_ElevationCancelled" : "Overlay_ElevationFailed";
            StopAndReturn();
        }
        finally
        {
            if (_broker == lifetime) _broker = null;
            lifetime.Dispose();
        }
    }

    private void Track(object? sender, EventArgs e)
    {
        var hwnd = GetForegroundWindow();
#if DEBUG
        if (SimulatorTarget != 0 && hwnd != SimulatorTarget) hwnd = 0;
#endif
        NativePoint origin = default;
        if (hwnd == 0 || (hwnd != _target && !_guard.IsPlaybackTargetFocused()) ||
            !GetClientRect(hwnd, out var rect) || rect.Right <= 0 || rect.Bottom <= 0 ||
            !ClientToScreen(hwnd, ref origin) || hwnd != GetForegroundWindow())
        {
            if (_target != 0)
            {
                _target = 0;
                _resumePosition = null;
                _missing = 0;
                _held.Clear();
                _session.Pause();
                _returnWindow.Hide();
                Hide();
                _timer.Interval = TimeSpan.FromMilliseconds(150);
                FocusLost?.Invoke();
            }
            return;
        }

        if (rect.Right < 800 || rect.Bottom < 450)
        {
            ExitStatus = "Overlay_Small";
            StopAndReturn();
            return;
        }

        var bounds = (origin.X, origin.Y, rect.Right, rect.Bottom);
        if (hwnd != _target || bounds != _bounds)
        {
            if (hwnd != _target || rect.Right != _bounds.W || rect.Bottom != _bounds.H)
            {
                _session.Pause();
                ResetProbe();
                _first = null;
                _calibrating = _invalid = false;
                _previewRequested = false;
                _previewUntil = 0;
                _feedback.Clear();
                _revision++;
                if (!_manual)
                {
                    _scanAt = Environment.TickCount64 + 160;
                    _grid = null;
                    _captureUnavailable = false;
                    _alignmentFailed = false;
                }
            }
            _bounds = bounds;
            _target = hwnd;
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            if (!IsVisible) Show();
            SetWindowPos(_handle, -1, origin.X, origin.Y, rect.Right, rect.Bottom, 0x0010);
            if (!_returnWindow.IsVisible) _returnWindow.Show();
            PositionReturnButton();
            SelectInput(hwnd);
        }
        if (!_scanning && !_manual && !_calibrating && !_session.IsRunning && Environment.TickCount64 >= _scanAt)
            DetectGrid(hwnd);
        if (_grid != null && !_calibrating && !_scanning &&
            _settings.Current.Practice.ExitWhenInstrumentCloses && CheckInstrument(hwnd, _grid))
        {
            ExitStatus = "Overlay_Gone";
            Close();
            return;
        }
        if (_session.IsRunning && _session.IsTimed)
        {
            _session.AdvanceClock();
        }
        Draw();
    }

    private void ResetProbe()
    {
        _missing = 0;
        _instrumentSeen = false;
        _resumePosition = null;
        _nextProbe = 0;
    }

    private bool CheckInstrument(nint hwnd, PracticeGrid grid)
    {
        var now = Environment.TickCount64;
        bool down = GetAsyncKeyState(1) < 0;
        if (_mouseDown && !down && _missing == 0 && GetCursorPos(out var cursor) &&
            cursor.X - _bounds.X >= _bounds.W * .85 && cursor.Y - _bounds.Y <= _bounds.H * .16)
            _nextProbe = Math.Min(_nextProbe, now + 100);
        _mouseDown = down;
        if (now < _nextProbe) return false;
        _nextProbe = now + 500;
        var visible = InstrumentProbe.Read(hwnd, _bounds.W, _bounds.H, grid);
        if (hwnd != GetForegroundWindow()) return false;
        if (visible == false && _instrumentSeen)
        {
            if (_missing++ == 0 && _session.IsRunning)
            {
                _resumePosition = _session.Position;
                _session.Pause();
            }
            return _missing >= 3;
        }

        if (visible == true) _instrumentSeen = true;
        _missing = 0;
        if (_resumePosition is { } position) _session.StartAt(position);
        _resumePosition = null;
        return false;
    }

    private void PositionReturnButton()
    {
        if (!_returnWindow.IsVisible || _target == 0) return;
        // Follow the centered panel, reserving the outer 10% for game controls.
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var left = (int)Math.Round((_bounds.W + _statusPanel.ActualWidth * scale) / 2 + 10 * scale);
        var width = Math.Clamp((int)(_bounds.W * .9) - left, 1, (int)(154 * scale));
        SetWindowPos(new WindowInteropHelper(_returnWindow).Handle, -1,
            _bounds.X + left, _bounds.Y + (int)(24 * scale), width, (int)(42 * scale), 0x0010);
    }

    private void KeyChanged(int key, bool down)
    {
        if (!down) { _held.Remove(key); return; }
        var hwnd = _target;
        if (hwnd == 0 || hwnd != GetForegroundWindow() || !_held.Add(key)) return;
        // Leave the hook before doing any UI work or saving calibration.
        Dispatcher.InvokeAsync(() =>
        {
            if (_target != hwnd || GetForegroundWindow() != hwnd) return;
            switch (key)
            {
                case 0x79: // F10 ends this run without closing the overlay.
                    _session.Reset();
                    _resumePosition = null;
                    _feedback.Clear();
                    _ended = true;
                    _previewUntil = 0;
                    _previewRequested = _calibrating = _invalid = false;
                    _first = null;
                    return;
                case 0x1B: Close(); return;
                case 0x74: // F5: discard partial calibration and any in-flight result.
                    _previewRequested = true;
                    _previewUntil = 0;
                    _alignmentFailed = false;
                    _session.Pause();
                    _revision++;
                    ResetProbe();
                    _manual = _calibrating = _invalid = _captureUnavailable = false;
                    _first = null;
                    _grid = null;
                    _scanAt = 0;
                    return;
                case 0x75: Calibrate(); return; // F6
                case 0x20: // Space
                case 0x78: // F9
                    if (_grid == null || _calibrating || _missing > 0) return;
                    _previewUntil = 0;
                    _previewRequested = _ended = false;
                    _feedback.Clear();
                    if (!_session.Pause())
                    {
                        if (_session.IsComplete) _session.Reset();
                        _session.Start();
                    }
                    return;
            }
            if (!_session.IsRunning || !Enum.TryParse<GenshinKey>(((char)key).ToString(), out var note)) return;
            var result = _session.Accept(note);
            if (result != PracticeKeyResult.Ignored)
                Flash(note, result == PracticeKeyResult.Hit ? Brushes.SpringGreen : Brushes.Tomato);
        }, DispatcherPriority.Input);
    }

    private async void DetectGrid(nint hwnd)
    {
        _scanning = true;
        var revision = _revision;
        var (_, _, width, height) = _bounds;
        try
        {
            var pixels = PracticeWindowCapture.Read(hwnd, width, height);
            var unavailable = pixels == null || !pixels.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)8);
            var detected = unavailable || pixels == null ? null :
                await Task.Run(() => PracticeGridDetector.Detect(pixels, width, height));
            if (revision != _revision || _manual || _target != hwnd || _session.IsRunning ||
                hwnd != GetForegroundWindow()) return;
            _captureUnavailable = unavailable;
            _alignmentFailed = detected == null;
            if (detected != null && _previewRequested)
            {
                _previewUntil = Environment.TickCount64 + 1500;
                _previewRequested = false;
            }
            if (detected != null) _instrumentSeen = true;
            _grid = detected ?? (_settings.Current.Practice.OverlayGrid is { IsValid: true } saved ? saved : null);
            _scanAt = detected == null ? Environment.TickCount64 + 1800 : long.MaxValue;
        }
        finally { _scanning = false; }
    }

    private void Calibrate()
    {
        _session.Pause();
        if (!_calibrating)
        {
            ResetProbe();
            _revision++;
            _calibrating = true;
            _first = null;
            return;
        }
        if (!GetCursorPos(out var cursor)) return;
        var point = new Point((cursor.X - _bounds.X) / (double)_bounds.W, (cursor.Y - _bounds.Y) / (double)_bounds.H);
#if DEBUG
        if (SimulatorCursor != null) point = SimulatorCursor();
#endif
        _invalid = false;
        if (_first is not { } q) { _first = point; return; }
        _first = null;
        var candidate = new PracticeGrid(q.X, q.Y, point.X, point.Y);
        if (!candidate.IsValid) { _invalid = true; return; }
        _settings.SetPracticeGrid(candidate);
        _alignmentFailed = _previewRequested = false;
        _previewUntil = Environment.TickCount64 + 1500;
        _grid = candidate;
        _manual = true;
        _calibrating = false;
    }

    private void Flash(GenshinKey key, Brush color) =>
        _feedback[key] = (color, Environment.TickCount64 + 150);

    private void OnMissed(GenshinKey key) => Flash(key, Brushes.Tomato);

    private void Draw()
    {
        var preview = !_calibrating && !_session.IsRunning && Environment.TickCount64 < _previewUntil;
        var paused = _session.IsPaused;
        var instruction = _invalid ? "Overlay_Invalid" : _first != null ? "Overlay_M" :
            _calibrating ? "Overlay_MarkQ" : _missing > 0 ? "Overlay_Checking" :
            _captureUnavailable && !_manual && !_session.IsRunning && !_session.IsComplete ? "Overlay_CaptureUnavailable" :
            _alignmentFailed && !_session.IsRunning ? "Overlay_AlignFailed" :
            _grid == null ? "Overlay_Q" : _session.IsRunning ? null :
            paused ? "Overlay_ResumeHint" : "Overlay_StartHint";
        var status = _session.IsComplete ? "Practice_Complete" :
            paused ? "Overlay_Paused" :
            !_session.IsRunning ? (_ended ? "Overlay_Ended" : "Overlay_Ready") :
            _session.IsTimed ? "Practice_TimedMode" : "Practice_FollowMode";
        var accuracy = _session.Attempts == 0 ? "—" : $"{100d * _session.Hits / _session.Attempts:0}%";
        var caption = $"{FindResource(status)}    {_session.Index}/{_session.Steps.Count}    " +
            $"{FindResource("Practice_Combo")} {_session.Combo}    {FindResource("Practice_Accuracy")} {accuracy}";
        if (instruction != null) caption += "\n\n" + FindResource(instruction);
        if (_label.Text != caption) _label.Text = caption;
        const double approachExpansion = .48;
        var keyDiameter = _grid == null ? 0 : Math.Min(
            (_grid.Right - _grid.Left) * _canvas.ActualWidth / 6,
            (_grid.Bottom - _grid.Top) * _canvas.ActualHeight / 2) * .74;
        if (_grid is { } keyboard)
        {
            // Keep the strip clear of the largest approach ring, even while paused.
            var radius = keyDiameter * (1 + approachExpansion) / 2;
            var top = keyboard.Top * _canvas.ActualHeight - radius - 10 - _keyPreview.Height;
            var width = Math.Min(_keyPreview.MaxWidth, Math.Max(0, _canvas.ActualWidth * .46 - 12));
            _keyPreview.Width = width;
            Canvas.SetLeft(_keyPreview, Math.Clamp((keyboard.Left + keyboard.Right) * _canvas.ActualWidth / 2
                - width / 2, 0, _canvas.ActualWidth - width));
            Canvas.SetTop(_keyPreview, Math.Max(0, top));
        }
        _keyPreview.Update(_grid != null && !_calibrating && !preview && _missing == 0);

        var showIcon = !preview && instruction is "Overlay_ResumeHint" or "Overlay_StartHint";
        _stateIcon.Visibility = showIcon ? Visibility.Visible : Visibility.Hidden;
        if (showIcon && _grid is { } grid)
        {
            _stateIcon.Data = paused ? _pauseShape : _playShape;
            var height = Math.Min((grid.Bottom - grid.Top) * ActualHeight * .65,
                                  (grid.Right - grid.Left) * ActualWidth * .25);
            _stateIcon.Height = height;
            _stateIcon.Width = height * 26 / 32;
            Canvas.SetLeft(_stateIcon, ((grid.Left + grid.Right) * ActualWidth - _stateIcon.Width) / 2);
            Canvas.SetTop(_stateIcon, ((grid.Top + grid.Bottom) * ActualHeight - height) / 2);
        }

        var progress = _session.IsTimed ? Math.Clamp(_session.ApproachProgress, 0, 1) : 1;
        var now = Environment.TickCount64;
        var alignment = (Brush)FindResource("OverlayAlignmentBrush");
        var alignmentEdge = (Brush)FindResource("OverlayAlignmentEdgeBrush");
        var approach = (Brush)FindResource("OverlayApproachBrush");
        var focus = (Brush)FindResource("OverlayFocusBrush");
        var focusEdge = (Brush)FindResource("OverlayFocusEdgeBrush");
        var ink = (Brush)FindResource("OverlayInkBrush");
        foreach (var (key, pair) in _rings)
        {
            var (ring, edge) = pair;
            if (_grid == null || (!_session.IsRunning && !preview))
            {
                ring.Visibility = edge.Visibility = Visibility.Hidden;
                continue;
            }
            var (x, y) = _grid.Center(key);
            var size = keyDiameter;
            var focused = false;
            var feedback = false;
            if (_feedback.TryGetValue(key, out var flash) && flash.Until > now)
            {
                feedback = true;
                ring.Stroke = flash.Color;
            }
            else if (!_session.IsRunning)
                ring.Stroke = alignment;
            else if (_session.IsMatched(key))
            {
                feedback = true;
                ring.Stroke = Brushes.SpringGreen;
            }
            else if (_session.CurrentStep?.KeysDown.Contains(key) == true)
            {
                focused = progress >= 1;
                ring.Stroke = focused ? focusEdge : approach;
                size *= 1 + approachExpansion * (1 - progress);
            }
            else
            {
                ring.Visibility = edge.Visibility = Visibility.Hidden;
                continue;
            }
            ring.Fill = focused ? focus : null;
            const double outline = 1;
            // WPF draws the stroke inside the ellipse, keeping the outer diameter fixed.
            ring.StrokeThickness = feedback ? 6 : preview ? 2 : 3;
            edge.StrokeThickness = ring.StrokeThickness + 2 * outline;
            edge.Stroke = preview ? alignmentEdge : ink;
            ring.Visibility = Visibility.Visible;
            edge.Visibility = focused || feedback ? Visibility.Hidden : Visibility.Visible;
            ring.Width = ring.Height = size;
            edge.Width = edge.Height = size + 2 * outline;
            Canvas.SetLeft(edge, x * ActualWidth - size / 2 - outline);
            Canvas.SetTop(edge, y * ActualHeight - size / 2 - outline);
            Canvas.SetLeft(ring, x * ActualWidth - size / 2);
            Canvas.SetTop(ring, y * ActualHeight - size / 2);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
