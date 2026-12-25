using GenshinPiano.Application.Playback;
using GenshinPiano.Core.Playback;
using GenshinPiano.Core.Scores;
using Xunit;

namespace GenshinPiano.Core.Tests;

public sealed class PracticeSessionTests
{
    [Fact]
    public void Grid_MapsEveryRowFromQToM()
    {
        var grid = new PracticeGrid(.2, .4, .8, .8);
        Assert.True(grid.IsValid);
        var keys = "QWERTYUASDFGHJZXCVBNM";
        for (var i = 0; i < keys.Length; i++)
        {
            var (x, y) = grid.Center(Enum.Parse<GenshinKey>(keys[i].ToString()));
            Assert.Equal(.2 + i % 7 * .1, x, 8);
            Assert.Equal(.4 + i / 7 * .2, y, 8);
        }
    }

    [Theory]
    [InlineData(.8, .8, .2, .4)]
    [InlineData(.2, .4, .21, .41)]
    [InlineData(-.1, .4, .8, .8)]
    [InlineData(.2, .4, .8, 1.1)]
    public void Grid_RejectsInvalidCorners(double x, double y, double right, double bottom) =>
        Assert.False(new PracticeGrid(x, y, right, bottom).IsValid);

    [Fact]
    public void FollowMode_ResumesPartialChordAndIgnoresDuplicateHits()
    {
        var session = CreateSession();
        session.Start();
        Assert.Equal(PracticeKeyResult.Hit, session.Accept(GenshinKey.A));
        Assert.True(session.Pause());
        Assert.True(session.IsMatched(GenshinKey.A));
        Assert.False(session.IsMatched(GenshinKey.S));
        Assert.Equal(PracticeKeyResult.Ignored, session.Accept(GenshinKey.S));

        session.Start();
        Assert.Equal(PracticeKeyResult.Ignored, session.Accept(GenshinKey.A));
        Assert.Equal(PracticeKeyResult.Hit, session.Accept(GenshinKey.S));

        Assert.Equal(480, session.CurrentStep!.Tick);
        Assert.False(session.IsMatched(GenshinKey.A));
        Assert.Equal(1, session.Combo);
        Assert.Equal(2, session.Hits);
        Assert.Equal(2, session.Attempts);
    }

    [Fact]
    public void ChangingMode_ClearsPartialChordAndDoesNotChangeSelectedStep()
    {
        var clock = new ManualClock();
        var session = CreateSession(clock);
        session.Start();
        session.Accept(GenshinKey.A);
        session.SetTimedMode(true);
        Assert.False(session.IsRunning);
        Assert.Equal(0, session.Index);

        session.Start();
        clock.Advance(PracticeSession.PreRoll);
        session.Accept(GenshinKey.S);
        Assert.Equal(0, session.Index);
        session.Accept(GenshinKey.A);
        Assert.Equal(1, session.Index);
    }

    [Fact]
    public void Bookmark_ReturnsToSelectedStepWithoutStartingAndIsClearedOnReload()
    {
        var session = CreateSession();
        session.Bookmark = 1;
        session.Start();
        session.Accept(GenshinKey.A);

        Assert.True(session.ReturnToBookmark());
        Assert.False(session.IsRunning);
        Assert.Equal(480, session.CurrentStep!.Tick);
        Assert.Equal(0, session.Attempts);

        session.Start();
        Assert.Equal(PracticeKeyResult.Hit, session.Accept(GenshinKey.D));
        Assert.True(session.IsComplete);

        session.LoadScore(ScoreDocument.CreateEmpty());
        Assert.False(session.ReturnToBookmark());
        Assert.Empty(session.Steps);
    }

    [Fact]
    public void TimedMode_OnlyUnplayedKeysCountAsMissedWhenChordExpires()
    {
        var clock = new ManualClock();
        var session = CreateSession(clock);
        var missed = new List<GenshinKey>();
        session.NoteMissed += missed.Add;
        session.SetTimedMode(true);
        session.Start();
        clock.Advance(PracticeSession.PreRoll);
        session.Accept(GenshinKey.A);

        clock.Advance(TimeSpan.FromMilliseconds(181));
        session.AdvanceClock();
        Assert.Equal([GenshinKey.S], missed);
        Assert.Equal(1, session.Index);
        Assert.Equal(2, session.Attempts);
        Assert.Equal(1, session.Hits);

        clock.Advance(TimeSpan.FromSeconds(1));
        session.AdvanceClock();
        Assert.True(session.IsComplete);
        Assert.False(session.IsRunning);
        Assert.Equal(3, session.Attempts);
    }

    [Fact]
    public void RhythmGame_SpeedChangePreservesPositionAndAppliesInputDelay()
    {
        var clock = new ManualClock();
        var session = CreateSession(clock);
        session.InputDelayMs = 100;
        session.SetRhythmGame(true);
        session.Start();
        clock.Advance(PracticeSession.PreRoll);

        var position = session.Position;
        session.SetSpeed(.5);
        Assert.Equal(position, session.Position);
        clock.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Equal(TimeSpan.FromMilliseconds(100), session.Position);
        Assert.Equal(PracticeKeyResult.Hit, session.Accept(GenshinKey.A));
        session.Accept(GenshinKey.S);
        Assert.Equal(1, session.Index);
    }

    [Fact]
    public void TimedPractice_LongPauseAndLargeClockJumpDoNotDoubleCountMisses()
    {
        var clock = new ManualClock();
        var session = new PracticeSession(clock);
        var score = ScoreDocument.CreateEmpty();
        for (var i = 0; i < 10000; i++)
            score.Tracks[0].Notes.Add(new NoteEvent { Pitch = 60, StartTick = i * 480, DurationTick = 120 });
        session.LoadScore(score);
        session.SetTimedMode(true);
        session.SetSpeed(.5);
        session.Start();
        session.Pause();
        clock.Advance(TimeSpan.FromHours(8));
        session.AdvanceClock();
        Assert.Equal(0, session.Attempts);
        session.Start();
        clock.Advance(PracticeSession.PreRoll * 2);
        Assert.Equal(PracticeKeyResult.Hit, session.Accept(GenshinKey.A));
        clock.Advance(TimeSpan.FromHours(8));
        session.AdvanceClock();
        session.AdvanceClock();
        Assert.True(session.IsComplete);
        Assert.Equal(10000, session.Attempts);
        Assert.Equal(1, session.Hits);
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1080)]
    [InlineData(3840, 2160)]
    public void AutoAlignment_RequiresAFullKeyboardPattern(int width, int height)
    {
        var pixels = new byte[width * height];
        Assert.Null(PracticeGridDetector.Detect(pixels, width, height));
        int pitch = height / 6, radius = pitch / 3;
        for (var i = 0; i < 21; i++)
        {
            var cx = width / 2 + (i % 7 - 3) * pitch;
            var cy = height / 2 + i / 7 * pitch;
            for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
                if (x*x + y*y <= radius*radius) pixels[(cy+y)*width + cx+x] = 200;
            if (i == 13) Assert.Null(PracticeGridDetector.Detect(pixels, width, height));
        }
        var result = PracticeGridDetector.Detect(pixels, width, height);
        Assert.NotNull(result);
        Assert.InRange(Math.Abs(result.Left * width - (width / 2 - 3 * pitch)), 0, 1);
        Assert.InRange(Math.Abs(result.Bottom * height - (height / 2 + 2 * pitch)), 0, 1);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(12, 14)]
    public void AutoAlignment_AttachedShortcutLabelsDoNotShiftCenters(int halfWidth, int extension)
    {
        const int width = 1000, height = 600, radius = 28;
        var pixels = new byte[width * height];
        for (var i = 0; i < 21; i++)
        {
            int cx = 230 + i % 7 * 90, cy = 360 + i / 7 * 75;
            for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
                if (x*x + y*y <= radius*radius) pixels[(cy+y)*width + cx+x] = 240;
            for (int y = radius - 5; y <= radius + extension; y++)
            for (int x = -halfWidth; x <= halfWidth; x++)
                pixels[(cy+y)*width + cx+x] = 255;
        }
        var grid = PracticeGridDetector.Detect(pixels, width, height);
        Assert.NotNull(grid);
        Assert.InRange(grid.Top * height, 359, 361);
        Assert.InRange(grid.Bottom * height, 509, 511);
    }

    [Fact]
    public void AutoAlignment_BrightPadsWithMissingCornersAndDistractors()
    {
        const int width = 1000, height = 600;
        var pixels = new byte[width * height];
        var random = new Random(42);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)random.Next(35, 175);
        void Pad(int cx, int cy)
        {
            for (int y = -28; y <= 28; y++)
            for (int x = -28; x <= 28; x++)
                if (x*x + y*y <= 784 && Math.Abs(x) + Math.Abs(y) > 12)
                    pixels[(cy+y)*width + cx+x] = 242;
        }
        Pad(55, 400);
        Pad(882, 225);
        for (int i = 0; i < 21; i++)
            if (i is not (0 or 6 or 9 or 14 or 20))
                Pad(230 + i % 7 * 90, 360 + i / 7 * 75);
        var result = PracticeGridDetector.Detect(pixels, width, height);
        Assert.NotNull(result);
        Assert.InRange(result.Left * width, 229, 231);
        Assert.InRange(result.Bottom * height, 509, 511);
    }

    private static PracticeSession CreateSession(TimeProvider? timeProvider = null)
    {
        var score = ScoreDocument.CreateEmpty();
        score.Tracks[0].Notes.AddRange(
        [
            new NoteEvent { Pitch = 60, DurationTick = 120 },
            new NoteEvent { Pitch = 62, DurationTick = 120 },
            new NoteEvent { Pitch = 64, StartTick = 480, DurationTick = 120 },
        ]);
        var session = new PracticeSession(timeProvider);
        session.LoadScore(score);
        return session;
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }
}
