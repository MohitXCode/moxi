using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class TimerControl : UserControl
{
    private const double RingSize = 62.0;
    private const double StrokeThickness = 4.5;
    private const double RingRadius = (RingSize - StrokeThickness) / 2.0;
    private const double RingCenter = RingSize / 2.0;

    private static readonly EllipseGeometry FullCircleGeometry = CreateFullCircleGeometry();

    private readonly ArcSegment _arcSegment;
    private readonly PathGeometry _arcGeometry;

    private TimerViewModel? _boundVm;
    private bool _isSubscribed;
    private double _lastRenderedFraction = -1.0;

    public TimerControl()
    {
        InitializeComponent();

        var startPoint = new Point(RingCenter, RingCenter - RingRadius);
        _arcSegment = new ArcSegment(
            startPoint,
            new Size(RingRadius, RingRadius),
            0,
            isLargeArc: false,
            SweepDirection.Clockwise,
            isStroked: true);
        var figure = new PathFigure { StartPoint = startPoint, IsClosed = false, IsFilled = false };
        figure.Segments.Add(_arcSegment);
        _arcGeometry = new PathGeometry([figure]);

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateProgressArc(0);
    }

    public event EventHandler? InputFocusRequested;

    private static EllipseGeometry CreateFullCircleGeometry()
    {
        var g = new EllipseGeometry(new Point(RingCenter, RingCenter), RingRadius, RingRadius);
        g.Freeze();
        return g;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachVm(_boundVm ?? DataContext as TimerViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachVm();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();
        _boundVm = e.NewValue as TimerViewModel;
        if (_boundVm is not null)
        {
            AttachVm(_boundVm);
            UpdateProgressArc(_boundVm.ProgressFraction);
        }
        else
        {
            UpdateProgressArc(0);
        }
    }

    private void AttachVm(TimerViewModel? vm)
    {
        if (vm is null || _isSubscribed)
        {
            return;
        }

        _boundVm = vm;
        _boundVm.PropertyChanged += OnVmPropertyChanged;
        _isSubscribed = true;
        UpdateProgressArc(_boundVm.ProgressFraction);
    }

    private void DetachVm()
    {
        if (_boundVm is not null && _isSubscribed)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
        }

        _isSubscribed = false;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundVm is null)
        {
            return;
        }

        if (e.PropertyName == nameof(TimerViewModel.ProgressFraction))
        {
            UpdateProgressArc(_boundVm.ProgressFraction);
        }
        else if (e.PropertyName == nameof(TimerViewModel.IsSettingsOpen) && IsLoaded)
        {
            var wasFocused = IsKeyboardFocusWithin;
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsLoaded || _boundVm is null)
                {
                    return;
                }

                if (_boundVm.IsSettingsOpen && wasFocused)
                {
                    PrefFocusBox.Focus();
                }
                else if (!_boundVm.IsSettingsOpen && (wasFocused || Keyboard.FocusedElement is null))
                {
                    SettingsButton.Focus();
                }
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(TimerViewModel.IsCustomDialogOpen) && IsLoaded)
        {
            var wasFocused = IsKeyboardFocusWithin;
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsLoaded || _boundVm is null)
                {
                    return;
                }

                if (_boundVm.IsCustomDialogOpen && wasFocused)
                {
                    CustomMinutesBox.Focus();
                }
                else if (!_boundVm.IsCustomDialogOpen && wasFocused)
                {
                    CustomPresetButton.Focus();
                }
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    internal void UpdateProgressArc(double fraction)
    {
        var clamped = double.IsNaN(fraction) || double.IsInfinity(fraction)
            ? 0.0
            : Math.Clamp(fraction, 0.0, 1.0);

        if (clamped == _lastRenderedFraction)
        {
            return;
        }

        _lastRenderedFraction = clamped;

        if (clamped <= 0.0)
        {
            ProgressArc.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(ProgressArc.Data, _arcGeometry))
            {
                ProgressArc.Data = _arcGeometry;
            }
            return;
        }

        ProgressArc.Visibility = Visibility.Visible;

        if (clamped >= 1.0)
        {
            ProgressArc.Data = FullCircleGeometry;
            return;
        }

        // Prevent ArcSegment StartPoint == EndPoint degeneracy when fraction is infinitesimally below 1.0.
        var angleFraction = Math.Min(clamped, 0.999999);
        var angleRad = (angleFraction * 2.0 * Math.PI) - (Math.PI / 2.0);
        _arcSegment.Point = new Point(
            RingCenter + (RingRadius * Math.Cos(angleRad)),
            RingCenter + (RingRadius * Math.Sin(angleRad)));
        _arcSegment.IsLargeArc = clamped > 0.5;

        if (!ReferenceEquals(ProgressArc.Data, _arcGeometry))
        {
            ProgressArc.Data = _arcGeometry;
        }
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
            if (e.Key == Key.Enter)
            {
                if (Keyboard.FocusedElement == CustomMinutesBox)
                {
                    _ = vm.ApplyCustomDurationCommand.ExecuteAsync(null);
                    e.Handled = true;
                }
                else if (vm.IsSettingsOpen)
                {
                    _ = vm.ApplyPreferencesCommand.ExecuteAsync(null);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Escape)
            {
                DismissActiveOverlay(vm);
                e.Handled = true;
            }

            return;
        }

        if (vm.IsCustomDialogOpen || vm.IsConfirmingResetStats || vm.IsSettingsOpen)
        {
            if (e.Key == Key.Escape)
            {
                DismissActiveOverlay(vm);
                e.Handled = true;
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

    private void DismissActiveOverlay(TimerViewModel vm)
    {
        if (vm.IsCustomDialogOpen)
        {
            vm.IsCustomDialogOpen = false;
            vm.ClearError();
            CustomPresetButton.Focus();
        }
        else if (vm.IsConfirmingResetStats)
        {
            vm.CancelResetStatsCommand.Execute(null);
        }
        else if (vm.IsSettingsOpen)
        {
            if (vm.IsConfirmingRestoreDefaults)
            {
                vm.CancelRestoreDefaultsCommand.Execute(null);
            }
            else
            {
                vm.ToggleSettingsCommand.Execute(null);
                SettingsButton.Focus();
            }
        }
    }
}
