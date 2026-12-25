using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PracticeSimulator;

internal sealed partial class Simulator : Window
{
    private const string Keys = "QWERTYUASDFGHJZXCVBNM";
    private readonly Canvas _board = new();
    private readonly Dictionary<char, Border> _pads = [];
    private readonly TextBlock _status = new() { Foreground = Brushes.White, FontSize = 15 };
    private double _scale = 1;
    private static readonly Brush Idle = new SolidColorBrush(Color.FromRgb(38, 72, 91));

    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application();
        var simulator = new Simulator();
#if DEBUG
        if (args.Length > 1 && args[0] == "--detect")
        {
            foreach (var file in args.Skip(1))
            {
                using var stream = System.IO.File.OpenRead(file);
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(stream);
                var gray = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, PixelFormats.Gray8, null, 0);
                var w = gray.PixelWidth;
                var h = gray.PixelHeight;
                var pixels = new byte[w * h];
                gray.CopyPixels(pixels, w, 0);
                var result = GenshinPiano.Application.Playback.PracticeGridDetector.Detect(pixels, w, h);
                Console.WriteLine($"{file} {w}x{h} " + (result == null ? "miss" :
                    $"Q=({result.Left*w:F1},{result.Top*h:F1}) M=({result.Right*w:F1},{result.Bottom*h:F1})"));
            }
            return 0;
        }
        if (args.Contains("--test"))
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            simulator.ContentRendered += simulator.RunOnce;
        }
#endif
        return app.Run(simulator);
    }

    private Simulator()
    {
        Title = "GenshinPiano  ·  21 键练习模拟器";
        Width = 1000; Height = 640; MinWidth = 620; MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new LinearGradientBrush(Color.FromRgb(11, 20, 43), Color.FromRgb(25, 71, 78), 75);
        Content = _board;
        var info = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = "练习模拟器     /     F5 自动    F6 手动     F9 或空格开始或暂停     F10 结束     Esc 留在原神",
            Foreground = Brushes.LightCyan, FontSize = 17, Margin = new Thickness(0,0,0,8)
        });
        info.Children.Add(_status);
        _board.Children.Add(info);
        foreach (var key in Keys)
        {
            var pad = new Border
            {
                Background = Idle, BorderBrush = Brushes.PaleTurquoise, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(200),
                Child = new TextBlock { Text = key.ToString(), FontSize = 20, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            pad.MouseLeftButtonDown += (_, _) => UpdateStatus($"鼠标点击 {key}");
            _pads.Add(key, pad);
            _board.Children.Add(pad);
        }
        _board.SizeChanged += (_, _) => LayoutPads();
        Deactivated += (_, _) => { foreach (var pad in _pads.Values) pad.Background = Idle; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.IsRepeat) return;
            if (e.Key is Key.OemMinus or Key.OemPlus)
            {
                _scale = Math.Clamp(_scale + (e.Key == Key.OemPlus ? .05 : -.05), .7, 1.15);
                LayoutPads();
            }
            if (_pads.TryGetValue((char)KeyInterop.VirtualKeyFromKey(e.Key), out var pad))
                pad.Background = Brushes.DarkCyan;
            UpdateStatus($"按下 {e.Key}");
        };
        PreviewKeyUp += (_, e) =>
        {
            if (_pads.TryGetValue((char)KeyInterop.VirtualKeyFromKey(e.Key), out var pad)) pad.Background = Idle;
        };
    }

    private void UpdateStatus(string message) => _status.Text =
        $"{_board.ActualWidth:0} × {_board.ActualHeight:0}    键位 {_scale:P0}  (− / +)    {message}";

    private void LayoutPads()
    {
        var w = _board.ActualWidth;
        var h = _board.ActualHeight;
        var header = _board.Children[0];
        Canvas.SetTop(header, h * .26);
        Canvas.SetLeft(header, Math.Max(12, w / 2 - 215));
        var size = Math.Min(.115 * w, .17 * h) * .74 * _scale;
        for (var i = 0; i < Keys.Length; i++)
        {
            var pad = _pads[Keys[i]];
            pad.Width = pad.Height = size;
            Canvas.SetLeft(pad, w * (.5 + (i % 7 - 3) * .115 * _scale) - size / 2);
            Canvas.SetTop(pad, h * (.66 + (i / 7 - 1) * .17 * _scale) - size / 2);
        }
        UpdateStatus("等待输入");
    }
}
