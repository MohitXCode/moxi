using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class TimerControl : UserControl
{
    private const double RingSize = 116;
    private const double StrokeThickness = 4.5;

    private TimerViewModel? _boundVm;

    public TimerControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        UpdateProgressArc(0);
    }

    public event EventHandler? InputFocusRequested;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
        }

        _boundVm = e.NewValue as TimerViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnVmPropertyChanged;
            UpdateProgressArc(_boundVm.ProgressFraction);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TimerViewModel.ProgressFraction) && _boundVm is not null)
        {
            UpdateProgressArc(_boundVm.ProgressFraction);
        }
    }

    private void UpdateProgressArc(double fraction)
    {
        var clamped = Math.Clamp(fraction, 0.0, 0.9999);
        if (clamped <= 0.001)
        {
            ProgressArc.Data = null;
            return;
        }

        var radius = (RingSize - StrokeThickness) / 2.0;
        var center = RingSize / 2.0;
        var startPoint = new Point(center, center - radius);
        var angleRad = (clamped * 2.0 * Math.PI) - (Math.PI / 2.0);
        var endPoint = new Point(
            center + (radius * Math.Cos(angleRad)),
            center + (radius * Math.Sin(angleRad)));

        var figure = new PathFigure { StartPoint = startPoint, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment(
            endPoint,
            new Size(radius, radius),
            0,
            isLargeArc: clamped > 0.5,
            SweepDirection.Clockwise,
            isStroked: true));

        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        ProgressArc.Data = geometry;
    }

    private void OnActionClick(object sender, RoutedEventArgs e) => e.Handled = true;

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnCustomBoxGotFocus(object sender, RoutedEventArgs e) =>
        InputFocusRequested?.Invoke(this, EventArgs.Empty);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not TimerViewModel vm)
        {
            return;
        }

        // Do not intercept typing when entering a custom duration or preferences.
        if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key == Key.Enter && Keyboard.FocusedElement == CustomMinutesBox)
            {
                _ = vm.ApplyCustomDurationCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                vm.IsCustomDialogOpen = false;
                vm.IsSettingsOpen = false;
                e.Handled = true;
            }

            return;
        }

        if (vm.IsCustomDialogOpen || vm.IsConfirmingResetStats || vm.IsSettingsOpen)
        {
            if (e.Key == Key.Escape)
            {
                if (vm.IsCustomDialogOpen)
                {
                    vm.IsCustomDialogOpen = false;
                    e.Handled = true;
                }
                else if (vm.IsConfirmingResetStats)
                {
                    vm.CancelResetStatsCommand.Execute(null);
                    e.Handled = true;
                }
                else if (vm.IsSettingsOpen)
                {
                    vm.IsSettingsOpen = false;
                    e.Handled = true;
                }
            }

            return;
        }

        switch (e.Key)
        {
            case Key.Space when Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase:
                _ = vm.StartOrPauseCommand.ExecuteAsync(null);
                e.Handled = true;
                break;
            case Key.R when Keyboard.Modifiers == ModifierKeys.None:
                _ = vm.ResetCommand.ExecuteAsync(null);
                e.Handled = true;
                break;
            case Key.S when Keyboard.Modifiers == ModifierKeys.None:
                _ = vm.SkipPhaseCommand.ExecuteAsync(null);
                e.Handled = true;
                break;
        }
    }
}
