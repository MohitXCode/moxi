using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class CalendarControl : UserControl
{
    public CalendarControl()
    {
        InitializeComponent();
    }

    private void OnActionClick(object sender, RoutedEventArgs e) => e.Handled = true;

    private void OnPreferencesOpenClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _ = Dispatcher.BeginInvoke(() => SystemFirstDayButton.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnPreferencesDoneClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _ = Dispatcher.BeginInvoke(() => PreferencesButton.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not CalendarViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (vm.IsPreferencesOpen)
            {
                vm.TogglePreferencesCommand.Execute(null);
                _ = Dispatcher.BeginInvoke(() => PreferencesButton.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
                e.Handled = true;
            }

            return;
        }

        if (vm.IsPreferencesOpen)
        {
            return;
        }

        // Preserve native Enter/Space button activation on all Calendar buttons (day cells and header/footer).
        if (e.Key is Key.Enter or Key.Space)
        {
            return;
        }

        var isOtherButtonFocused = Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase focusedBtn
            && focusedBtn.DataContext is not CalendarDayCellItem;
        var wasCellFocused = Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase { DataContext: CalendarDayCellItem };

        switch (e.Key)
        {
            case Key.Left when !isOtherButtonFocused:
                vm.MoveSelectionDays(vm.IsRightToLeft ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Right when !isOtherButtonFocused:
                vm.MoveSelectionDays(vm.IsRightToLeft ? -1 : 1);
                e.Handled = true;
                break;
            case Key.Up when !isOtherButtonFocused:
                vm.MoveSelectionDays(-7);
                e.Handled = true;
                break;
            case Key.Down when !isOtherButtonFocused:
                vm.MoveSelectionDays(7);
                e.Handled = true;
                break;
            case Key.PageUp:
                vm.PreviousMonthCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.PageDown:
                vm.NextMonthCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Home when !isOtherButtonFocused:
                vm.JumpToTodayCommand.Execute(null);
                e.Handled = true;
                break;
        }

        if (e.Handled && wasCellFocused)
        {
            _ = Dispatcher.BeginInvoke(() => FocusSelectedDayCell(this), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private static void FocusSelectedDayCell(DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.Primitives.ButtonBase { DataContext: CalendarDayCellItem { IsSelected: true }, IsEnabled: true } btn)
            {
                btn.Focus();
                return;
            }

            FocusSelectedDayCell(child);
        }
    }
}
