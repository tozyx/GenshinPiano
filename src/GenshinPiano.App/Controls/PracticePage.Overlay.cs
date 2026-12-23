using System.Windows;
using GenshinPiano.App.Dialogs;

namespace GenshinPiano.App.Controls;

public partial class PracticePage
{
    private PracticeOverlayWindow? _overlay;

    private void GameOverlay_OnClick(object sender, RoutedEventArgs e)
    {
        if (_overlay != null) { _overlay.Close(); return; }
        if (_viewModel?.IsPlaying == true) { Status("Overlay_Playing"); return; }
        if (_session.Steps.Count == 0) { Status("Practice_NoNotes"); return; }
        if (System.Windows.Application.Current is not App app || app.PracticeInput is not { } input)
        {
            Status("Overlay_Error");
            return;
        }

        PausePractice();
        if (_session.IsComplete) Reset();
        var overlay = new PracticeOverlayWindow(_session, input, app.UserSettingsService);
        _overlay = overlay;
        overlay.FocusLost += () =>
        {
            Status(_session.IsComplete ? "Practice_Complete" : "Overlay_Wait");
            Refresh(false);
        };
        overlay.Closed += (_, _) =>
        {
            _overlay = null;
            GameOverlayButton.SetResourceReference(ContentProperty, "Overlay_Open");
            Status(overlay.ExitStatus ?? (_session.IsComplete ? "Practice_Complete" : "Practice_Paused"));
            Refresh(false);
        };
        GameOverlayButton.SetResourceReference(ContentProperty, "Overlay_Close");
        Status("Overlay_Wait");
        overlay.ReturnRequested += () =>
        {
            if (Window.GetWindow(this) is MainWindow main) main.RestoreAndActivate();
        };
        overlay.BeginTracking(focusTarget: true);
    }
}
