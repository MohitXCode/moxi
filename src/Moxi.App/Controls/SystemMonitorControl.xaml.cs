using System.Windows.Controls;
using System.Windows.Input;

namespace Moxi.App.Controls;

public partial class SystemMonitorControl : UserControl
{
    public SystemMonitorControl()
    {
        InitializeComponent();
    }

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
