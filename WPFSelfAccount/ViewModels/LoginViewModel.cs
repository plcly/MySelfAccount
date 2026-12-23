using AvaSlefAccount.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaSlefAccount.ViewModels;

public partial class LoginViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _key = string.Empty;

    [ObservableProperty]
    private string _iV = "0123456789abcdef";

    [RelayCommand]
    private void Login(MainViewModel? mainVM)
    {
        if (mainVM is null)
        {
            return;
        }

        ErrorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(Key))
        {
            ErrorMessage = "请输入密钥 (Key)。";
            return;
        }

        if (IV is null || IV.Length != 16)
        {
            ErrorMessage = "IV 必须为 16 个字符。";
            return;
        }

        try
        {
            var unlocked = AccountService.Instance.Init(Key, IV);
            if (!unlocked)
            {
                ErrorMessage = "Key, IV 错误，请重试!";
                return;
            }

            mainVM.NavigateVM(nameof(PwdDisplayViewModel));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"登录失败：{ex.Message}";
        }
    }
}
