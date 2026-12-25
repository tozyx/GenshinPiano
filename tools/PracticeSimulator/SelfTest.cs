#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using GenshinPiano.App.Dialogs;
using GenshinPiano.App.Services;
using GenshinPiano.Application.Playback;
using GenshinPiano.Core.Playback;
using GenshinPiano.Core.Scores;
using GenshinPiano.Infrastructure.Input;

namespace PracticeSimulator;

internal sealed partial class Simulator
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(System.Drawing.Point point);

    private sealed class TestClock : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    private async void RunOnce(object? sender, EventArgs args)
    {
        ContentRendered -= RunOnce;
        var log = new List<string>();
        var code = 1;
        var path = Path.Combine(AppContext.BaseDirectory, "test-settings-" + Guid.NewGuid() + ".json");
        try
        {
            Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/GenshinPiano;component/Resources/Localization/Strings.zh-CN.xaml", UriKind.Relative)
            });
            var palettes = Application.Current.Resources.MergedDictionaries;
            palettes.Add(ThemePalette.Create(AppTheme.Dark, AppColorScheme.Blue));
            Brush ColorFor(string role) => (Brush)palettes[^1]["Overlay" + role + "Brush"];
            using var input = new WindowsGlobalEscapeListener();
            var clock = new TestClock();
            var session = new PracticeSession(clock);
            var score = ScoreDocument.CreateEmpty();
            score.Tracks[0].Notes.AddRange([
                new NoteEvent { Pitch = 60, DurationTick = 120 },
                new NoteEvent { Pitch = 62, DurationTick = 120 },
                new NoteEvent { Pitch = 64, StartTick = 480, DurationTick = 120 }
            ]);
            session.LoadScore(score);
            var settings = new UserSettingsService(path);
            Point cursor = default;
            var overlay = new PracticeOverlayWindow(session, input, settings)
            {
                SimulatorCursor = () => cursor,
                SimulatorTarget = new System.Windows.Interop.WindowInteropHelper(this).Handle
            };
            var canvas = (Canvas)((Grid)overlay.Content).Children[0];
            var rings = canvas.Children.OfType<Ellipse>().ToArray();
            var pauseIcon = canvas.Children.OfType<System.Windows.Shapes.Path>().Single();
            void Check(bool ok, string name)
            {
                if (!ok) throw new InvalidOperationException(name);
                log.Add("PASS " + name);
            }
            async Task Press(int key)
            {
                overlay.SimulateKey(key, true);
                overlay.SimulateKey(key, false);
                // Let the queued input consume the current calibration point before moving it.
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                await Task.Delay(65);
            }
            Point Center(Border pad) => pad.TranslatePoint(new Point(pad.ActualWidth / 2, pad.ActualHeight / 2), _board);
            async Task Mark(char key)
            {
                var p = Center(_pads[key]);
                cursor = new Point(p.X / _board.ActualWidth, p.Y / _board.ActualHeight);
                await Press(0x75);
            }
            void VerifyAlignment()
            {
                var header = (Grid)((Grid)overlay.Content).Children[1];
                var legend = (Viewbox)header.Children[0];
                var status = (Border)header.Children[1];
                var center = status.TranslatePoint(new Point(status.ActualWidth / 2, 0), header).X;
                Check(legend.ActualWidth > 0 && legend.TranslatePoint(new Point(legend.ActualWidth, 0), header).X <
                    status.TranslatePoint(default, header).X && Math.Abs(center - header.ActualWidth / 2) < 2,
                    "separate left shortcuts and centered status");
                var button = overlay.OwnedWindows.OfType<PracticeReturnWindow>().Single();
                var edge = status.PointToScreen(new Point(status.ActualWidth, 0));
                var gap = button.PointToScreen(default).X - edge.X;
                Check(gap > 0 && gap <= 14 * VisualTreeHelper.GetDpi(status).DpiScaleX &&
                    button.PointToScreen(new Point(button.ActualWidth, 0)).X <=
                    _board.PointToScreen(new Point(_board.ActualWidth * .9, 0)).X + 2,
                    "return button beside status, game close area clear");
                foreach (var pad in _pads.Values)
                {
                    var p = _board.PointToScreen(Center(pad));
                    if (WindowFromPoint(new System.Drawing.Point((int)p.X, (int)p.Y)) !=
                        new System.Windows.Interop.WindowInteropHelper(this).Handle)
                        throw new InvalidOperationException("Overlay intercepts pointer or simulator is obscured.");
                    Check(rings.Count(r => r.IsVisible &&
                        (r.PointToScreen(new Point(r.ActualWidth / 2, r.ActualHeight / 2)) - p).Length <= 3) == 1,
                        "alignment " + ((TextBlock)pad.Child).Text);
                }
            }

            Activate();
            log.Add($"window={new System.Windows.Interop.WindowInteropHelper(this).Handle} foreground={GetForegroundWindow()}");
            // This fixture already owns focus. Do not activate another running simulator.
            overlay.BeginTracking();
            for (var i = 0; i < 20 && !overlay.IsVisible; i++) await Task.Delay(100);
            log.Add($"foreground={GetForegroundWindow()}");
            log.Add($"process={System.Diagnostics.Process.GetCurrentProcess().ProcessName}, active={IsActive}, visible={overlay.IsVisible}, hitTest={overlay.IsHitTestVisible}, guard={new WindowsForegroundProcessGuard(["PracticeSimulator"]).IsPlaybackTargetFocused()}");
            Check(overlay.IsVisible && IsActive && !overlay.IsHitTestVisible, "foreground and passive overlay");
            var returnWindow = overlay.OwnedWindows.OfType<PracticeReturnWindow>().Single();
            var center = returnWindow.PointToScreen(new Point(returnWindow.ActualWidth / 2, returnWindow.ActualHeight / 2));
            Check(WindowFromPoint(new System.Drawing.Point((int)center.X, (int)center.Y)) ==
                new System.Windows.Interop.WindowInteropHelper(returnWindow).Handle, "return button receives pointer");
            var statusLabel = (TextBlock)((Border)((Grid)((Grid)overlay.Content).Children[1]).Children[1]).Child;
            var preview = canvas.Children.OfType<GenshinPiano.App.Controls.OverlayKeyPreview>().Single();
            for (var i = 0; i < 35 && !pauseIcon.IsVisible; i++) await Task.Delay(100);
            var playShape = pauseIcon.Data;
            Check(preview.IsVisible && preview.RenderSize.Width > 0 &&
                preview.PointToScreen(new Point(0, preview.ActualHeight)).Y <
                _board.PointToScreen(Center(_pads['Q'])).Y - _pads['Q'].ActualHeight / 2,
                "key preview above first row");
            foreach (var theme in Enum.GetValues<AppTheme>())
            foreach (var scheme in Enum.GetValues<AppColorScheme>())
            {
                palettes[palettes.Count - 1] = ThemePalette.Create(theme, scheme);
                await Task.Delay(35);
                Check(pauseIcon.Fill == ColorFor("Icon") && pauseIcon.Stroke == null && pauseIcon.StrokeThickness == 0,
                    $"live icon palette {theme} {scheme}");
                var dark = ThemePalette.Create(AppTheme.Dark, scheme);
                foreach (var role in new[] { "Icon", "Alignment", "Approach", "Focus", "FocusEdge" })
                    Check(((SolidColorBrush)ColorFor(role)).Color == ((SolidColorBrush)dark["Overlay" + role + "Brush"]).Color,
                        $"shared {role} color {theme} {scheme}");
            }
            Check(pauseIcon.IsVisible && playShape != null && rings.All(r => !r.IsVisible) &&
                statusLabel.Text.EndsWith("\n\n按 F9 或空格开始", StringComparison.Ordinal), "ready play icon and third-line start");
            await Press(0x74);
            for (var i = 0; i < 35 && !rings.All(r => r.IsVisible); i++) await Task.Delay(100);
            VerifyAlignment();
            Check(settings.Current.Practice.OverlayGrid == null, "automatic alignment without saved calibration");
            Check(rings.All(r => r.Stroke == ColorFor("Alignment")), "themed alignment rings");
            Check(!preview.IsVisible, "alignment hides key preview");
            _scale = .8;
            Width -= 90; Height -= 40;
            LayoutPads();
            await Task.Delay(850);
            await Press(0x74);
            for (var i = 0; i < 30 && !rings.All(r => r.IsVisible); i++) await Task.Delay(100);
            VerifyAlignment();
            await Press(0x75);
            Check(statusLabel.Text.Contains("Q") && !statusLabel.Text.Contains("M"), "first F6 only prompts for Q");
            await Mark('M'); await Mark('Q');
            await Press(0x78);
            Check(!session.IsRunning && settings.Current.Practice.OverlayGrid == null, "reject inverted calibration");
            await Mark('Q'); await Mark('M');
            Check(new UserSettingsService(path).Current.Practice.OverlayGrid is { IsValid: true }, "save calibration");
            VerifyAlignment();
            _scale = 1;
            LayoutPads();
            await Press(0x75);
            await Mark('Q');
            Check(statusLabel.Text.Contains("M"), "second F6 requests M");
            var header = (Grid)((Grid)overlay.Content).Children[1];
            var lines = ((TextBlock)((Border)header.Children[1]).Child).Text.Split('\n');
            Check(lines.Length == 3 && lines[1].Length == 0 && lines[2].Contains("F6"), "instruction on line three");
            await Press(0x74);
            for (var i = 0; i < 30 && !rings.All(r => r.IsVisible); i++) await Task.Delay(100);
            Check(rings.All(r => r.IsVisible), "F5 cancels partial F6 and detects new spacing");
            VerifyAlignment();
            Width -= 60; Height -= 60; Left += 30;
            await Task.Delay(850);
            Check(pauseIcon.IsVisible && rings.All(r => !r.IsVisible), "no permanent calibration rings after resize");
            await Press(0x78);
            var playingTop = Canvas.GetTop(preview);
            Check(session.IsRunning && rings.Count(r => r.IsVisible && r.Fill == ColorFor("Focus") &&
                r.Stroke == ColorFor("FocusEdge") && r.Fill.Opacity is > 0 and < 1 && r.Opacity == 1) == 2, "follow chord");
            palettes[palettes.Count - 1] = ThemePalette.Create(AppTheme.Dark, AppColorScheme.Purple);
            await Task.Delay(100);
            var edges = canvas.Children.OfType<Canvas>().Single().Children.OfType<Ellipse>();
            Check(rings.Count(r => r.IsVisible && r.Fill == ColorFor("Focus") && r.Stroke == ColorFor("FocusEdge")) == 2 &&
                !edges.Any(r => r.IsVisible),
                "chord fill and single dark border follow theme");
            var diameter = rings.First(r => r.IsVisible).Width;
            bool HasFeedback(Brush color) => rings.Any(r => r.IsVisible && r.Stroke == color &&
                r.Fill == null && r.StrokeThickness == 6 && r.Width == diameter) && !edges.Any(r => r.IsVisible);
            await Press('Z');
            Check(session.Index == 0 && session.Attempts == 1 && HasFeedback(Brushes.Tomato), "wrong key");
            overlay.SimulateKey('A', true);
            await Press('A');
            Check(session.Index == 0 && session.Hits == 1 && session.Attempts == 2 &&
                HasFeedback(Brushes.SpringGreen), "held key and partial chord");
            overlay.SimulateKey(0x20, true);
            await Press(0x20);
            Check(Canvas.GetTop(preview) == playingTop, "pause hint leaves preview anchored");
            Check(session.IsPaused && preview.IsVisible && pauseIcon.IsVisible && pauseIcon.Opacity is > 0 and < 1 &&
                rings.All(r => !r.IsVisible) && pauseIcon.Data != playShape &&
                statusLabel.Text.EndsWith("\n\n按 F9 或空格继续", StringComparison.Ordinal), "pause hides rings and shows resume hint");
            var iconCenter = pauseIcon.PointToScreen(new Point(pauseIcon.ActualWidth / 2, pauseIcon.ActualHeight / 2));
            Check((iconCenter - _board.PointToScreen(Center(_pads['F']))).Length < 3, "pause centered on keyboard");
            await Press(0x20);
            Check(session.IsRunning && session.Hits == 1 && !pauseIcon.IsVisible, "resume partial chord");
            Hide();
            await Task.Delay(350);
            Check(!overlay.IsVisible && session.IsPaused, "focus loss");
            Show(); Activate();
            for (var i = 0; i < 20 && !overlay.IsVisible; i++) await Task.Delay(100);
            Check(overlay.IsVisible && session.IsPaused, "no automatic resume");
            for (var i = 0; i < 30 && !pauseIcon.IsVisible; i++) await Task.Delay(100);
            Check(pauseIcon.IsVisible && rings.All(r => !r.IsVisible), "focus pause has no rings");
            await Press(0x78); await Press('S'); await Press('D');
            Check(session.IsComplete && session.Combo == 2 && !preview.IsVisible, "resume and finish");
            session.SetTimedMode(true);
            await Press(0x78);
            await Task.Delay(200);
            Check(rings.Count(r => r.IsVisible && r.Stroke == ColorFor("Approach")) == 2, "timed approach");
            clock.Now += 1200;
            await Press('A');
            clock.Now += 181;
            await Task.Delay(60);
            Check(session.Index == 1 && session.Attempts == 2 && session.Hits == 1 &&
                rings.Count(r => r.IsVisible && r.Stroke == Brushes.Tomato) == 1, "only missing chord key flashes");
            clock.Now += 319;
            await Press('D');
            Check(session.IsComplete && session.Hits == 2, "timed finish");
            var returns = 0;
            overlay.ReturnRequested += () => returns++;
            await Press(0x79);
            Check(session.Index == 0 && session.Hits == 0 && session.Attempts == 0 && session.Combo == 0 &&
                !session.IsRunning && returns == 0 && overlay.IsVisible && returnWindow.IsVisible &&
                pauseIcon.IsVisible && pauseIcon.Data == playShape && rings.All(r => !r.IsVisible) &&
                statusLabel.Text.EndsWith("\n\n按 F9 或空格开始", StringComparison.Ordinal), "F10 resets progress with play icon");
            await Press(0x78);
            clock.Now += 1200;
            await Press('A');
            Check(session.IsRunning && session.Hits == 1, "restart after end");
            await Press(0x78);
            await Press(0x79);
            Check(!session.IsPaused && session.Hits == 0 && !session.IsMatched(GenshinKey.A) &&
                overlay.IsVisible && pauseIcon.IsVisible && pauseIcon.Data == playShape, "F10 clears paused chord");
            await Press(0x1B);
            foreach (var click in new[] { true, false })
            {
                overlay = new PracticeOverlayWindow(session, input, settings);
                overlay.ReturnRequested += () => returns++;
                overlay.BeginTracking();
                for (var i = 0; i < 25 && !overlay.IsVisible; i++) await Task.Delay(100);
                Check(overlay.IsVisible, "reopen overlay");
                if (click)
                    overlay.OwnedWindows.OfType<PracticeReturnWindow>().Single().ReturnButton
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else await Press(0x1B);
                Check(!overlay.IsVisible && returns == 1, click ? "return button" : "Escape exits without return");
            }
            overlay = new PracticeOverlayWindow(session, input, settings);
            overlay.BeginTracking();
            await Task.Delay(1000);
            await Press(0x78);
            Check(session.IsRunning, "start instrument monitoring");
            void PadsVisible(bool show)
            {
                foreach (var pad in _pads.Values)
                    pad.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            }
            var position = session.Position;
            var originalBackground = Background;
            Background = Brushes.Black;
            PadsVisible(false);
            await Task.Delay(1800);
            Check(session.IsRunning && overlay.IsVisible, "black frames do not end practice");
            settings.SetExitWhenInstrumentCloses(false);
            Background = originalBackground;
            await Task.Delay(1800);
            Check(session.IsRunning && overlay.IsVisible &&
                !new UserSettingsService(path).Current.Practice.ExitWhenInstrumentCloses, "auto exit disabled and saved");
            PadsVisible(true);
            await Task.Delay(100);
            settings.SetExitWhenInstrumentCloses(true);
            await Task.Delay(600);
            PadsVisible(false);
            for (var i = 0; i < 20 && session.IsRunning; i++) await Task.Delay(60);
            Check(session.IsPaused && overlay.IsVisible, "first missing frame suspends judgment");
            clock.Now += 3000;
            PadsVisible(true);
            await Task.Delay(750);
            Check(session.IsRunning && session.Position == position, "transient loss restores exact time");
            PadsVisible(false);
            await Task.Delay(1950);
            Check(overlay.ExitStatus == "Overlay_Gone" && !overlay.IsVisible && IsActive, "instrument closed, stay in game");
            overlay = new PracticeOverlayWindow(session, input, settings);
            overlay.BeginTracking();
            await Task.Delay(1050);
            var failure = (TextBlock)((Border)((Grid)((Grid)overlay.Content).Children[1]).Children[1]).Child;
            Check(failure.Text.Contains("\n\n自动校准失败，请按 F6 手动校准"), "initial calibration failure asks for F6");
            overlay.Close();
            PadsVisible(true);
            MinWidth = 250;
            Width = 360;
            await Task.Delay(200);
            overlay = new PracticeOverlayWindow(session, input, settings);
            overlay.BeginTracking();
            await Task.Delay(450);
            Check(overlay.ExitStatus == "Overlay_Small" && !overlay.IsVisible, "reject undersized window");
            code = 0;
        }
        catch (Exception ex) { log.Add("FAIL " + ex); }
        finally
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "self-test.log"), log);
            File.Delete(path);
            Application.Current.Shutdown(code);
        }
    }
}
#endif
