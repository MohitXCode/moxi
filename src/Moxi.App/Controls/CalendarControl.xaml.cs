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
    }
}
