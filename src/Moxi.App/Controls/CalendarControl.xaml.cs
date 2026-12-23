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
                e.Handled = true;
            }

            return;
        }

        if (vm.IsPreferencesOpen)
        {
            return;
        }

        // Preserve native Enter/Space activation when a header/footer button (not a day cell) is focused.
        if (e.Key == Key.Enter
            && Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase focusedBtn
            && focusedBtn.DataContext is not CalendarDayCellItem)
        {
            return;
        }

        var wasCellFocused = Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase { DataContext: CalendarDayCellItem };

        switch (e.Key)
        {
            case Key.Left:
                vm.MoveSelectionDays(-1);
                e.Handled = true;
                break;
            case Key.Right:
                vm.MoveSelectionDays(1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveSelectionDays(-7);
                e.Handled = true;
                break;
            case Key.Down:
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
            case Key.Home:
                vm.JumpToTodayCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.SelectDayCommand.Execute(new Moxi.Core.Calendar.CalendarDayCell(
                    vm.SelectedDate,
                    IsCurrentMonth: vm.SelectedDate.Year == vm.DisplayYear && vm.SelectedDate.Month == vm.DisplayMonth,
                    IsToday: vm.SelectedDate == vm.Today,
                    IsSelected: true,
                    IsWeekend: vm.SelectedDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                    IsSupported: true));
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
