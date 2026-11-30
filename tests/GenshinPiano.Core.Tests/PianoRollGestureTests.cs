using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Xml.Linq;
using GenshinPiano.App.Controls;
using GenshinPiano.Core.Scores;
using Xunit;

namespace GenshinPiano.Core.Tests;

public sealed class PianoRollGestureTests
{
    [Theory]
    [InlineData(18, PianoRollPitchLayoutMode.Genshin21)]
    [InlineData(24, PianoRollPitchLayoutMode.Genshin21)]
    [InlineData(42, PianoRollPitchLayoutMode.Genshin21)]
    [InlineData(18, PianoRollPitchLayoutMode.Piano88)]
    [InlineData(24, PianoRollPitchLayoutMode.Piano88)]
    [InlineData(42, PianoRollPitchLayoutMode.Piano88)]
    public Task NoteHitIncludesTheRowPadding_AtEverySupportedRowHeight(double height, PianoRollPitchLayoutMode layout) => OnSta(() =>
    {
        var note = Note(0);
        var surface = Surface(note);
        surface.RowHeight = height;
        surface.PitchLayoutMode = layout;
        var bounds = Bounds(surface, note);
        var row = (int)Invoke(surface, "PitchToRow", note.Pitch)!;
        var top = PianoRollSurface.RulerHeight + row * height;
        var x = bounds.X + bounds.Width / 2;
        Assert.Same(note, Hit(surface, new Point(x, top + 0.1)));
        Assert.Same(note, Hit(surface, new Point(x, top + height - 0.1)));
        Assert.Same(note, Hit(surface, Center(surface, note)));
        Assert.Null(Hit(surface, new Point(x, top - 0.1)));
        Assert.Null(Hit(surface, new Point(x, top + height)));
    });

    [Fact]
    public Task RowAndTimeBoundariesSelectTheCorrectAdjacentNote() => OnSta(() =>
    {
        var first = Note(0);
        var lower = Note(0) with { Pitch = 59 };
        var later = Note(480);
        var surface = Surface(later, lower, first);
        var bounds = Bounds(surface, first);
        var row = (int)Invoke(surface, "PitchToRow", first.Pitch)!;
        var bottom = PianoRollSurface.RulerHeight + (row + 1) * surface.RowHeight;
        Assert.Same(first, Hit(surface, new Point(10, bottom - 0.1)));
        Assert.Same(lower, Hit(surface, new Point(10, bottom)));
        Assert.Same(later, Hit(surface, new Point(bounds.Right, Center(surface, first).Y)));
        surface.SetViewport(0, bottom - 10, 800, 400);
        Assert.Null(Hit(surface, new Point(10, bottom))); // Sticky ruler covers these coordinates.
    });

    [Fact]
    public Task RepeatedCreationInsideAnOccupiedSnapCellSelectsTheExistingNote() => OnSta(() =>
    {
        var note = Note(0) with { RhythmTick = 20, DurationTick = 16 };
        var surface = Surface(note);
        surface.SnapDivision = 4;
        var point = new Point(surface.PixelsPerBeat / 8, Center(surface, note).Y);
        Assert.Null(Hit(surface, point)); // Beyond this short note, but still within its snap cell.
        var original = surface.Score;
        var created = 0;
        surface.NoteCreated += (_, _) => created++;
        for (var index = 0; index < 20; index++) Invoke(surface, "CreateNote", point);
        Assert.Same(original, surface.Score);
        Assert.Same(note, Assert.Single(Notes(surface)));
        Assert.Equal(note.Id, surface.SelectedNote!.Id);
        Assert.Equal(0, created);
        surface.UndoEdit();
        Assert.Same(original, surface.Score);
    });

    [Fact]
    public Task RepeatedCreationOnlyAddsOneNote_AndOtherTimesAndPitchesRemainAvailable() => OnSta(() =>
    {
        var surface = Surface();
        surface.SnapDivision = 4;
        var point = new Point(1, PianoRollSurface.RulerHeight + surface.RowHeight / 2);
        Invoke(surface, "CreateNote", point);
        for (var index = 0; index < 10; index++) Invoke(surface, "CreateNote", point);
        Assert.Single(Notes(surface));
        surface.UndoEdit();
        Assert.Empty(Notes(surface));
        Invoke(surface, "CreateNote", point);
        Invoke(surface, "CreateNote", new Point(surface.PixelsPerBeat / 4 + 1, point.Y));
        Invoke(surface, "CreateNote", new Point(point.X, point.Y + surface.RowHeight));
        Assert.Equal(3, Notes(surface).Count);
        Assert.Equal(3, Notes(surface).Select(note => (note.Pitch, note.StartTick)).Distinct().Count());
    });

    [Fact]
    public Task CreatingNotesKeepsTheirCountHidden_UntilAnExplicitSelection() => OnSta(() =>
    {
        var surface = Surface();
        surface.SnapDivision = 4;
        var point = new Point(1, PianoRollSurface.RulerHeight + surface.RowHeight / 2);
        var notifications = new List<(int Count, bool Visible)>();
        surface.SelectedNoteChanged += (_, _) => notifications.Add((surface.SelectedNoteCount, surface.ShowSelectionCount));
        surface.NoteCreated += (_, _) => Assert.False(surface.ShowSelectionCount);
        Invoke(surface, "CreateNote", point);
        Invoke(surface, "CreateNote", new Point(surface.PixelsPerBeat / 4 + 1, point.Y));
        Assert.Equal([(1, false), (1, false)], notifications);
        Assert.False(surface.ShowSelectionCount);
        surface.SelectAllNotes();
        Assert.True(surface.ShowSelectionCount);
        Assert.Equal(2, surface.SelectedNoteCount);
        Invoke(surface, "CreateNote", new Point(surface.PixelsPerBeat / 2 + 1, point.Y));
        Assert.Equal((1, false), notifications.Last());
        // Re-selecting the same count intentionally must show it, even when the count stays at one.
        var marquee = Bounds(surface, Notes(surface)[0]);
        marquee.Inflate(-0.1, -0.1);
        Invoke(surface, "UpdateMarqueeSelection", marquee);
        Assert.Equal((1, true), notifications.Last());
        Invoke(surface, "ClearSelection");
        Assert.False(surface.ShowSelectionCount);
    });

    [Fact]
    public Task MarqueeSelectionReportsItsCountAsItChanges_AndLocalizedFormatsAcceptThatCount() => OnSta(() =>
    {
        static string Text(string language)
        {
            var document = XDocument.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", $"Strings.{language}.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            return document.Root!.Elements().Single(element => (string?)element.Attribute(xaml + "Key") == "Editor_SelectedNotes").Value;
        }
        var first = Note(0);
        var second = Note(960);
        var surface = Surface(first, second);
        var counts = new List<int>();
        surface.SelectedNoteChanged += (_, _) => counts.Add(surface.SelectedNoteCount);
        var bounds = Bounds(surface, first);
        var both = new Rect(bounds.Left, bounds.Top, Bounds(surface, second).Right - bounds.Left, bounds.Height);
        Invoke(surface, "UpdateMarqueeSelection", both);
        Assert.Equal(2, surface.SelectedNoteCount);
        Assert.True(surface.ShowSelectionCount);
        Assert.Equal("已选中 2 个音符", string.Format(Text("zh-CN"), surface.SelectedNoteCount));
        Assert.Equal("Selected notes: 2", string.Format(Text("en-US"), surface.SelectedNoteCount));
        Invoke(surface, "UpdateMarqueeSelection", bounds);
        Assert.Equal(1, surface.SelectedNoteCount);
        Invoke(surface, "ClearSelection");
        Assert.Equal(0, surface.SelectedNoteCount);
        Assert.False(surface.ShowSelectionCount);
        Assert.Equal([2, 1, 0], counts);
    });

    [Fact]
    public Task DoubleClickDeletesOnlyTheHitNote_AndCanBeUndone() => OnSta(() =>
    {
        var first = Note(0);
        var second = Note(960);
        var surface = Surface(first, second);
        surface.SelectAllNotes();
        var point = Center(surface, first);
        Assert.False(Left(surface, point, 1));
        Assert.Equal(2, Notes(surface).Count);
        Assert.True(Left(surface, point, 2));
        Assert.Equal(second.Id, Assert.Single(Notes(surface)).Id);
        Assert.Equal(1, surface.SelectedNoteCount);
        surface.UndoEdit();
        Assert.Equal([first.Id, second.Id], Notes(surface).Select(note => note.Id));
    });

    [Fact]
    public Task EmptySpaceDifferentNotesAndModifierClicks_DoNotDelete() => OnSta(() =>
    {
        var first = Note(0);
        var second = Note(960);
        var surface = Surface(first, second);
        surface.SelectAllNotes();
        Assert.False(Left(surface, new Point(1000, 100), 1));
        Assert.False(Left(surface, Center(surface, first), 2));
        Assert.False(Left(surface, Center(surface, first), 1));
        Assert.False(Left(surface, Center(surface, second), 2));
        foreach (var modifier in new[] { ModifierKeys.Control, ModifierKeys.Shift, ModifierKeys.Alt })
        {
            Left(surface, Center(surface, first), 1);
            Assert.False(Left(surface, Center(surface, first), 2, modifier));
        }
        surface.IsEditingEnabled = false;
        Assert.False(Left(surface, Center(surface, first), 1));
        Assert.False(Left(surface, Center(surface, first), 2));
        Assert.Equal(2, Notes(surface).Count);
    });

    [Fact]
    public Task DoubleRightClickRequiresTwoEmptyPresses_AndPreservesTheScore() => OnSta(() =>
    {
        var note = Note(0);
        var surface = Surface(note);
        surface.SelectAllNotes();
        var requests = 0;
        surface.NewNoteLengthRestoreRequested += (_, _) => requests++;
        var empty = new Point(1000, 100);
        var original = surface.Score;
        Right(surface, empty, 1);
        Assert.Equal(0, surface.SelectedNoteCount);
        Assert.Equal(0, requests);
        Right(surface, empty, 2);
        Assert.Equal(1, requests);
        Assert.Same(original, surface.Score);
        Right(surface, new Point(100, 5), 1);
        Right(surface, new Point(100, 5), 2);
        Right(surface, Center(surface, note), 1);
        Right(surface, empty, 2);
        Assert.Equal(1, requests);
        surface.IsEditingEnabled = false;
        Right(surface, empty, 1);
        Right(surface, empty, 2);
        Assert.Equal(1, requests);
    });

    private static NoteEvent Note(long start) => new() { Pitch = 60, StartTick = start, RhythmTick = 480, DurationTick = 384 };
    private static PianoRollSurface Surface(params NoteEvent[] notes) => new()
    {
        Score = ScoreDocument.CreateEmpty("Gestures") with { Tracks = [new() { Notes = notes.ToList() }] },
    };
    private static IReadOnlyList<NoteEvent> Notes(PianoRollSurface surface) => surface.Score!.Tracks.Single().Notes;
    private static Point Center(PianoRollSurface surface, NoteEvent note)
    {
        var bounds = Bounds(surface, note);
        return new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
    }
    private static Rect Bounds(PianoRollSurface surface, NoteEvent note)
    {
        object?[] args = [note, surface.Score!.Timing.Ppq, Rect.Empty];
        Assert.True((bool)Invoke(surface, "TryGetNoteBounds", args)!);
        return (Rect)args[2]!;
    }
    private static NoteEvent? Hit(PianoRollSurface surface, Point point)
    {
        var hit = Invoke(surface, "HitTestNote", point);
        return hit?.GetType().GetProperty("Note")!.GetValue(hit) as NoteEvent;
    }
    private static bool Left(PianoRollSurface surface, Point point, int count, ModifierKeys modifiers = ModifierKeys.None) =>
        (bool)Invoke(surface, "TryDeleteDoubleClickedNote", point, count, modifiers)!;
    private static void Right(PianoRollSurface surface, Point point, int count)
    {
        Invoke(surface, "HandleRightButtonDown", point, count, ModifierKeys.None);
        Invoke(surface, "HandleRightButtonUp", point);
    }
    private static object? Invoke(PianoRollSurface surface, string name, params object?[] args) =>
        typeof(PianoRollSurface).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(surface, args);

    // No real input, visible windows or keyboard focus changes.
    private static Task OnSta(Action test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { test(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
