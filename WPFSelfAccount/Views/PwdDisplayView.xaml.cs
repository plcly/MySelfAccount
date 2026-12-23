using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AvaSlefAccount.Models;
using AvaSlefAccount.Services;
using AvaSlefAccount.ViewModels;

namespace AvaSlefAccount.Views;

public partial class PwdDisplayView : UserControl
{
    private DispatcherTimer? _noticeTimer;
    private PwdDisplayViewModel? _subscribedViewModel;

    public PwdDisplayView()
    {
        InitializeComponent();
        DataContextChanged += PwdDisplayView_DataContextChanged;
        Unloaded += PwdDisplayView_Unloaded;
    }

    private PwdDisplayViewModel? ViewModel => DataContext as PwdDisplayViewModel;

    private void PwdDisplayView_Loaded(object sender, RoutedEventArgs e)
    {
        SubscribeToViewModel();
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                txtSearch.Focus();
                Keyboard.Focus(txtSearch);
            }),
            DispatcherPriority.Input);
    }

    private void PwdDisplayView_Unloaded(object sender, RoutedEventArgs e)
    {
        _noticeTimer?.Stop();
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _subscribedViewModel = null;
        }
    }

    private void PwdDisplayView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        }

        _subscribedViewModel = DataContext as PwdDisplayViewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged += ViewModel_PropertyChanged;
        }
    }

    private void SubscribeToViewModel()
    {
        if (_subscribedViewModel is null && DataContext is PwdDisplayViewModel viewModel)
        {
            _subscribedViewModel = viewModel;
            _subscribedViewModel.PropertyChanged += ViewModel_PropertyChanged;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PwdDisplayViewModel.NoticeMessage)
            || _subscribedViewModel is null
            || string.IsNullOrEmpty(_subscribedViewModel.NoticeMessage))
        {
            return;
        }

        _noticeTimer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _noticeTimer.Tick -= NoticeTimer_Tick;
        _noticeTimer.Tick += NoticeTimer_Tick;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void NoticeTimer_Tick(object? sender, EventArgs e)
    {
        _noticeTimer?.Stop();
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.NoticeMessage = string.Empty;
        }
    }

    private void DataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel?.SelectionChanged(acDataGrid.SelectedItem as Account);
    }

    private void Button_AddNew(object sender, RoutedEventArgs e)
    {
        ViewModel?.OpenEditPanel(null);
        FocusFirstEditField();
    }

    private void Button_OpenSync(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        viewModel.OpenSyncPanelCommand.Execute(null);
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (txtSyncBaseUrl.IsEnabled)
                {
                    txtSyncBaseUrl.Focus();
                    Keyboard.Focus(txtSyncBaseUrl);
                }
            }),
            DispatcherPriority.Input);
    }

    private void Button_ResetSyncLink(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var result = MessageBox.Show(
            owner,
            "重置同步关联只会清除本机的服务端同步库标识（vaultId）与记录映射，不会删除任何本地账户，也不会清理服务器数据。\n下次同步会重新建立关联。\n\n确定继续吗？",
            "重置同步关联",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        viewModel.ResetSyncLink();
    }

    private void Button_Edit(object sender, RoutedEventArgs e)
    {
        if (acDataGrid.SelectedItem is Account selected)
        {
            ViewModel?.OpenEditPanel(selected);
            FocusFirstEditField();
        }
    }

    private void Button_EditRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Account account)
        {
            ViewModel?.OpenEditPanel(account);
            FocusFirstEditField();
        }
    }

    private void Button_CopySelected(object sender, RoutedEventArgs e)
    {
        if (acDataGrid.SelectedItem is Account selected)
        {
            CopyValueToClipboard(selected);
        }
    }

    private void Button_CopyRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Account account)
        {
            CopyValueToClipboard(account);
        }
    }

    private void CopyValueToClipboard(Account account)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            Clipboard.SetText(account.AccountValue);
            viewModel.ErrorMessage = string.Empty;
            viewModel.NoticeMessage = "已复制 Value 到剪贴板";
        }
        catch (Exception ex)
        {
            viewModel.NoticeMessage = string.Empty;
            viewModel.ErrorMessage = $"复制失败：{ex.Message}";
        }
    }

    private async void Button_Delete(object sender, RoutedEventArgs e)
    {
        if (acDataGrid.SelectedItem is not Account selected || ViewModel is not { } viewModel)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var result = MessageBox.Show(
            owner,
            $"确定要删除“{selected.AccountName}”吗？\n删除后无法恢复。",
            "删除账户",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await AccountService.Instance.DeleteAccountAsync(selected.Id);
            viewModel.CloseEditPanel();
            viewModel.SearchAc();
            viewModel.NoticeMessage = "账户已删除";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                owner,
                $"删除失败：{ex.Message}",
                "错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void Button_Cancel(object sender, RoutedEventArgs e)
    {
        ViewModel?.CloseEditPanel();
    }

    private void TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            viewModel.SearchAc();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(viewModel.SearchStr))
        {
            viewModel.ClearSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void DataGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit
            || e.Row.Item is not Account account
            || ViewModel is not { } viewModel)
        {
            return;
        }

        // Wait for the DataGrid to finish committing its binding before saving.
        Dispatcher.BeginInvoke(
            new Action(() => _ = viewModel.SaveInlineAccountAsync(account)),
            DispatcherPriority.Background);
    }

    private void FocusFirstEditField()
    {
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                txtCategory.Focus();
                Keyboard.Focus(txtCategory);
            }),
            DispatcherPriority.Input);
    }
}
