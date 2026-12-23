using GenshinPiano.Core.Playback;

namespace GenshinPiano.Application.Playback;

// Centers of Q and M, relative to the game client area.
public sealed record PracticeGrid(double Left, double Top, double Right, double Bottom)
{
    public bool IsValid => Left >= 0 && Top >= 0 && Right <= 1 && Bottom <= 1 &&
                           Right - Left >= .15 && Bottom - Top >= .06;

    public (double X, double Y) Center(GenshinKey key)
    {
        var index = "QWERTYUASDFGHJZXCVBNM".IndexOf(key.ToString(), StringComparison.Ordinal);
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(key));
        return (Left + index % 7 * (Right - Left) / 6, Top + index / 7 * (Bottom - Top) / 2);
    }
}
