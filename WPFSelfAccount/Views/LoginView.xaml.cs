using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AvaSlefAccount.ViewModels;
using Microsoft.Win32;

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

    private void SelectDatabase_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LoginViewModel vm || !vm.CanSelectDatabase)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择数据库文件",
            Filter = "SQLite 数据库 (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|所有文件 (*.*)|*.*",
            CheckFileExists = false,
            Multiselect = false,
        };

        try
        {
            var currentDirectory = Path.GetDirectoryName(vm.DbPath);
            if (!string.IsNullOrEmpty(currentDirectory) && Directory.Exists(currentDirectory))
            {
                dialog.InitialDirectory = currentDirectory;
            }
        }
        catch (Exception)
        {
            // An invalid current path should not prevent opening the picker.
        }

        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            vm.SwitchDatabase(dialog.FileName);
        }
    }
}
