using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Moxi.Core.Notch;

namespace Moxi.App.Controls;

public partial class HomeWidgetControl : UserControl
{
    public event EventHandler? OpenMediaRequested;
    public event EventHandler? OpenTimerRequested;

    public HomeWidgetControl()
    {
        InitializeComponent();
    }

    public void SetStateCaption(string text) => StateCaption.Text = text;

    public void ApplyPresentation(HomePresentationSpec spec, bool isMediaPlaying, bool isTimerRunning)
    {
        IdlePanel.Visibility = spec.Mode == HomeContextMode.Idle ? Visibility.Visible : Visibility.Collapsed;
        SingleContextPanel.Visibility = spec.Mode is HomeContextMode.MediaOnly or HomeContextMode.TimerOnly
            ? Visibility.Visible
            : Visibility.Collapsed;
        SingleMediaCard.Visibility = spec.Mode == HomeContextMode.MediaOnly ? Visibility.Visible : Visibility.Collapsed;
        SingleTimerCard.Visibility = spec.Mode == HomeContextMode.TimerOnly ? Visibility.Visible : Visibility.Collapsed;
        DualContextPanel.Visibility = spec.Mode == HomeContextMode.Dual ? Visibility.Visible : Visibility.Collapsed;

        SingleMediaOpenButton.IsEnabled = spec.CanOpenMediaWidget;
        DualMediaOpenButton.IsEnabled = spec.CanOpenMediaWidget;
        SingleTimerOpenButton.IsEnabled = spec.CanOpenTimerWidget;
        DualTimerOpenButton.IsEnabled = spec.CanOpenTimerWidget;

        var mediaGlyph = (Geometry)Resources[isMediaPlaying ? "HomePauseIcon" : "HomePlayIcon"];
        SingleMediaPlayGlyph.Data = mediaGlyph;
        DualMediaPlayGlyph.Data = mediaGlyph;

        var timerGlyph = (Geometry)Resources[isTimerRunning ? "HomePauseIcon" : "HomePlayIcon"];
        SingleTimerToggleGlyph.Data = timerGlyph;
        DualTimerToggleGlyph.Data = timerGlyph;
    }

    private void OnOpenMediaClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenMediaRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenTimerClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenTimerRequested?.Invoke(this, EventArgs.Empty);
    }
}
