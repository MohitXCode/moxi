using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.Core.Motion;

namespace Moxi.App.Controls;

public partial class MediaPlayerControl : UserControl
{
    private bool _isDragging;
    private bool _isHoveringSeek;
    private bool _suppressLostCaptureCancel;
    private MediaViewModel? _viewModel;
    private ImageSource? _lastArtwork;
    private long _artworkTransitionId;

    private static readonly CubicEase ArtworkEase = CreateFrozenArtworkEase();

    private static CubicEase CreateFrozenArtworkEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public MediaPlayerControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            SettleArtworkTransition();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => SettleArtworkTransition();

    public void SettleArtworkTransition()
    {
        _artworkTransitionId++;
        OutgoingArtworkBorder.BeginAnimation(OpacityProperty, null);
        ArtworkBorder.BeginAnimation(OpacityProperty, null);
        OutgoingArtworkBorder.Opacity = 0.0;
        OutgoingArtworkBorder.Visibility = Visibility.Collapsed;
        OutgoingArtworkBrush.ImageSource = null;
        ArtworkBorder.Opacity = 1.0;
        _lastArtwork = _viewModel?.Artwork;
    }

    public bool IsSeeking => _isDragging;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.SeekCancelled -= OnSeekCancelled;
        }

        _viewModel = e.NewValue as MediaViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.SeekCancelled += OnSeekCancelled;
            _lastArtwork = _viewModel.Artwork;
            UpdateSeekVisual();
        }
        else
        {
            SettleArtworkTransition();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MediaViewModel.ProgressFraction) or nameof(MediaViewModel.CanSeek))
        {
            if (e.PropertyName == nameof(MediaViewModel.CanSeek) && _isDragging && _viewModel is { CanSeek: false })
            {
                CancelDragSafely();
            }

            UpdateSeekVisual();
        }
        else if (e.PropertyName == nameof(MediaViewModel.Artwork))
        {
            AnimateArtworkTransition();
        }
    }

    private void AnimateArtworkTransition()
    {
        var nextArtwork = _viewModel?.Artwork;
        if (ReferenceEquals(nextArtwork, _lastArtwork))
        {
            return;
        }

        var prevArtwork = _lastArtwork;
        _lastArtwork = nextArtwork;
        var transitionId = ++_artworkTransitionId;

        OutgoingArtworkBorder.BeginAnimation(OpacityProperty, null);
        ArtworkBorder.BeginAnimation(OpacityProperty, null);

        var mode = MotionBehavior.GetEffectiveMode(this);
        var durationMs = MotionTokens.ResolveDurationMs(MotionTokens.ArtworkTransitionMs, mode);

        if (_viewModel is null || !_viewModel.HasArtwork || nextArtwork is null || !IsVisible || durationMs <= 0.0)
        {
            OutgoingArtworkBorder.Opacity = 0.0;
            OutgoingArtworkBorder.Visibility = Visibility.Collapsed;
            OutgoingArtworkBrush.ImageSource = null;
            ArtworkBorder.Opacity = 1.0;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        if (prevArtwork is not null)
        {
            OutgoingArtworkBrush.ImageSource = prevArtwork;
            OutgoingArtworkBorder.Visibility = Visibility.Visible;
            OutgoingArtworkBorder.Opacity = 1.0;

            var fadeOut = new DoubleAnimation(1.0, 0.0, duration) { EasingFunction = ArtworkEase };
            fadeOut.Completed += (_, _) =>
            {
                if (_artworkTransitionId == transitionId)
                {
                    OutgoingArtworkBorder.Visibility = Visibility.Collapsed;
                    OutgoingArtworkBrush.ImageSource = null;
                }
            };
            OutgoingArtworkBorder.BeginAnimation(OpacityProperty, fadeOut);
        }
        else
        {
            OutgoingArtworkBorder.Opacity = 0.0;
            OutgoingArtworkBorder.Visibility = Visibility.Collapsed;
            OutgoingArtworkBrush.ImageSource = null;
        }

        var fadeIn = new DoubleAnimation(prevArtwork is not null ? 0.0 : 0.35, 1.0, duration)
        {
            EasingFunction = ArtworkEase,
        };
        ArtworkBorder.BeginAnimation(OpacityProperty, fadeIn);
    }

    private void OnSeekCancelled(object? sender, EventArgs e)
    {
        CancelDragSafely();
        UpdateSeekVisual();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            CancelDragSafely();
            _viewModel?.CancelSeek();
            UpdateSeekVisual();
            e.Handled = true;
        }
    }

    private async void OnSeekKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.CanSeek)
        {
            return;
        }

        double? target = e.Key switch
        {
            Key.Left => Math.Clamp(_viewModel.ProgressFraction - 0.05, 0.0, 1.0),
            Key.Right => Math.Clamp(_viewModel.ProgressFraction + 0.05, 0.0, 1.0),
            Key.Home => 0.0,
            Key.End => 1.0,
            _ => null,
        };

        if (target is { } fraction)
        {
            e.Handled = true;
            _viewModel.BeginSeek();
            await _viewModel.CommitSeekAsync(fraction);
            UpdateSeekVisual();
        }
    }

    private void OnSeekTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSeekVisual();

    private void UpdateSeekVisual()
    {
        if (_viewModel is null)
        {
            return;
        }

        var trackWidth = SeekTrackHost.ActualWidth;
        if (trackWidth <= 0)
        {
            return;
        }

        var fraction = Math.Clamp(_viewModel.ProgressFraction, 0.0, 1.0);
        var fillWidth = trackWidth * fraction;
        var emphasized = _viewModel.CanSeek && (_isDragging || _isHoveringSeek || SeekTrackHost.IsKeyboardFocused);
        var trackHeight = emphasized ? 4.5 : 3.0;
        var trackRadius = trackHeight / 2.0;
        SeekBgTrack.Height = trackHeight;
        SeekBgTrack.CornerRadius = new CornerRadius(trackRadius);
        SeekFill.Height = trackHeight;
        SeekFill.CornerRadius = new CornerRadius(trackRadius);
        SeekFill.Width = fillWidth;
        SeekThumbTransform.X = Math.Clamp(fillWidth - 5.0, 0.0, Math.Max(0.0, trackWidth - 10.0));
        SeekThumb.Opacity = emphasized ? 1.0 : 0.0;
        SeekTrackHost.Opacity = _viewModel.CanSeek ? 1.0 : 0.45;
        SeekTrackHost.Cursor = _viewModel.CanSeek ? Cursors.Hand : Cursors.Arrow;
    }

    private void OnSeekKeyboardFocusChanged(object sender, KeyboardFocusChangedEventArgs e) => UpdateSeekVisual();

    private void OnSeekMouseEnter(object sender, MouseEventArgs e)
    {
        _isHoveringSeek = true;
        UpdateSeekVisual();
    }

    private void OnSeekMouseLeave(object sender, MouseEventArgs e)
    {
        _isHoveringSeek = false;
        UpdateSeekVisual();
    }

    private void OnSeekMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is null || !_viewModel.CanSeek)
        {
            return;
        }

        e.Handled = true;
        _isDragging = true;
        SeekTrackHost.CaptureMouse();
        _viewModel.BeginSeek();
        _viewModel.PreviewSeek(GetPointerFraction(e));
        UpdateSeekVisual();
    }

    private void OnSeekMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || _viewModel is null)
        {
            return;
        }

        _viewModel.PreviewSeek(GetPointerFraction(e));
        UpdateSeekVisual();
    }

    private async void OnSeekMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging || _viewModel is null)
        {
            return;
        }

        // Mark routed event handled before any async continuation.
        e.Handled = true;
        var fraction = GetPointerFraction(e);
        ReleaseDragCapture();
        await _viewModel.CommitSeekAsync(fraction);
        UpdateSeekVisual();
    }

    private void OnSeekLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_suppressLostCaptureCancel || !_isDragging)
        {
            return;
        }

        _isDragging = false;
        _viewModel?.CancelSeek();
        UpdateSeekVisual();
    }

    private void CancelDragSafely()
    {
        ReleaseDragCapture();
    }

    private void ReleaseDragCapture()
    {
        _isDragging = false;
        if (SeekTrackHost.IsMouseCaptured)
        {
            _suppressLostCaptureCancel = true;
            try
            {
                SeekTrackHost.ReleaseMouseCapture();
            }
            finally
            {
                _suppressLostCaptureCancel = false;
            }
        }
    }

    private void OnTransportButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Prevent clicks inside the media player from bubbling up to collapse the notch.
        e.Handled = true;
    }

    private double GetPointerFraction(MouseEventArgs e)
    {
        var width = SeekTrackHost.ActualWidth;
        if (width <= 0)
        {
            return 0.0;
        }

        return Math.Clamp(e.GetPosition(SeekTrackHost).X / width, 0.0, 1.0);
    }
}

/// <summary>
/// Seek track host exposing <see cref="AutomationControlType.Slider"/> and
/// <see cref="IRangeValueProvider"/> semantics for assistive technologies.
/// </summary>
public sealed class SeekTrackGrid : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new SeekTrackAutomationPeer(this);
}

internal sealed class SeekTrackAutomationPeer : FrameworkElementAutomationPeer, IRangeValueProvider
{
    public SeekTrackAutomationPeer(SeekTrackGrid owner)
        : base(owner)
    {
    }

    private MediaViewModel? ViewModel => ((FrameworkElement)Owner).DataContext as MediaViewModel;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

    protected override string GetClassNameCore() => nameof(SeekTrackGrid);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;

    protected override string GetItemStatusCore()
    {
        var vm = ViewModel;
        return vm is null ? string.Empty : $"{vm.ElapsedText} / {vm.DurationText}";
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

    public bool IsReadOnly => ViewModel is not { CanSeek: true };

    public double Minimum => 0.0;

    public double Maximum => 100.0;

    public double SmallChange => 5.0;

    public double LargeChange => 10.0;

    public double Value => ViewModel is { } vm ? Math.Round(Math.Clamp(vm.ProgressFraction, 0.0, 1.0) * 100.0, 1) : 0.0;

    public void SetValue(double value)
    {
        var vm = ViewModel;
        if (vm is not { CanSeek: true })
        {
            throw new ElementNotEnabledException("Seeking is unavailable for the current media session.");
        }

        if (double.IsNaN(value) || value < Minimum || value > Maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        var fraction = Math.Clamp(value / 100.0, 0.0, 1.0);
        vm.BeginSeek();
        _ = vm.CommitSeekAsync(fraction);
    }
}
