using System.Windows;
using AvaSlefAccount.Services;
using AvaSlefAccount.ViewModels;
using AvaSlefAccount.Views;

namespace AvaSlefAccount;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Settings.Instance.DbPath = Settings.ResolveDatabasePath();
        var mainWindow = new MainWindow
        {
            DataContext = new MainViewModel()
        };
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
