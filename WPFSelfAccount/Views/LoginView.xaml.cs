using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AvaSlefAccount.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
    }

    private void LoginView_Loaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                KeyBox.Focus();
                Keyboard.Focus(KeyBox);
            }),
            DispatcherPriority.Input);
    }
}
