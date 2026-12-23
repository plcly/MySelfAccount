using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaSlefAccount.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    [ObservableProperty]
    private ViewModelBase? _contentView;

    [ObservableProperty]
    private string? _hello = "确定";

    public MainViewModel()
    {
        ContentView = new LoginViewModel();
    }

    [RelayCommand]
    private void NavigateTo(string? viewModelName)
    {
        NavigateVM(viewModelName);
    }

    public void NavigateVM(string? viewModelName)
    {
        ContentView = viewModelName switch
        {
            nameof(LoginViewModel) => new LoginViewModel(),
            nameof(PwdDisplayViewModel) => new PwdDisplayViewModel(),
            nameof(AddNewAccountViewModel) => new AddNewAccountViewModel(),
            _ => throw new ArgumentException($"未知的视图模型：{viewModelName}", nameof(viewModelName))
        };
    }
}
