using AvaSlefAccount.Models;
using AvaSlefAccount.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaSlefAccount.ViewModels;

public partial class AddNewAccountViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _accountCategory = string.Empty;

    [ObservableProperty]
    private string _accountName = string.Empty;

    [ObservableProperty]
    private string _accountKey = string.Empty;

    [ObservableProperty]
    private string _accountValue = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isSubmitting;

    [RelayCommand]
    private void Return(MainViewModel? mainVM)
    {
        mainVM?.NavigateVM(nameof(PwdDisplayViewModel));
    }

    [RelayCommand]
    private async Task Submit(MainViewModel? mainVM)
    {
        if (mainVM is null || IsSubmitting)
        {
            return;
        }

        ErrorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(AccountCategory)
            || string.IsNullOrWhiteSpace(AccountName)
            || string.IsNullOrWhiteSpace(AccountKey)
            || string.IsNullOrWhiteSpace(AccountValue))
        {
            ErrorMessage = "请填写类型、名称、Key 和 Value。";
            return;
        }

        IsSubmitting = true;
        try
        {
            var account = new Account
            {
                AccountCategory = AccountCategory,
                AccountName = AccountName,
                AccountKey = AccountKey,
                AccountValue = AccountValue
            };

            var result = await AccountService.Instance.AddOrUpdateAccountAsync(account);
            if (result)
            {
                mainVM.NavigateVM(nameof(PwdDisplayViewModel));
            }
            else
            {
                ErrorMessage = "保存失败，请重试。";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"保存失败：{ex.Message}";
        }
        finally
        {
            IsSubmitting = false;
        }
    }
}
