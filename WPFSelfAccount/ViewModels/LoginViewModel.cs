using AvaSlefAccount.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.IO;
using Microsoft.Data.Sqlite;

namespace AvaSlefAccount.ViewModels;

public partial class LoginViewModel : ViewModelBase
{
    public const string DefaultIv = "0123456789abcdef";

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _noticeMessage = string.Empty;

    [ObservableProperty]
    private string _key = string.Empty;

    [ObservableProperty]
    private string _iV = DefaultIv;

    // ---- Database selection state ----

    [ObservableProperty]
    private string _dbPath = string.Empty;

    [ObservableProperty]
    private string _dbDisplayName = string.Empty;

    [ObservableProperty]
    private bool _dbIsDefault = true;

    [ObservableProperty]
    private bool _canResetDatabase;

    public bool CanSelectDatabase => !Settings.IsEnvironmentOverrideActive;

    public string DatabaseHint => Settings.IsEnvironmentOverrideActive
        ? $"已通过环境变量 {Settings.DatabasePathEnvironmentVariable} 指定数据库，界面内无法切换。"
        : "选择其他位置的 .db 文件（不复制，原地使用）；切换后需重新输入 Key 与 IV。";

    public LoginViewModel()
    {
        RefreshDatabaseInfo();
    }

    private void RefreshDatabaseInfo()
    {
        DbPath = Settings.Instance.DbPath;
        DbDisplayName = Settings.Instance.DisplayName;
        DbIsDefault = Settings.Instance.IsDefault;
        CanResetDatabase = !DbIsDefault && CanSelectDatabase;
    }

    /// <summary>
    /// Switches to a user-picked plaintext SQLite file. The file is validated first, then
    /// the current account service is locked and the form is cleared so the user re-enters Key/IV.
    /// A file that does not exist yet is ignored for now: the switch still succeeds and the
    /// database is created automatically after the user enters Key/IV and logs in.
    /// </summary>
    public void SwitchDatabase(string path)
    {
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (!Settings.Instance.TrySelectDatabase(path, out var error))
            {
                ErrorMessage = error;
                return;
            }

            var notice = File.Exists(Settings.Instance.DbPath)
                ? $"已切换到 {Settings.Instance.DisplayName}，请重新输入 Key 与 IV。"
                : $"已切换到 {Settings.Instance.DisplayName}。数据库文件尚不存在，输入 Key 与 IV 后登录时将自动创建。";
            ApplyDatabaseSwitch(notice);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"切换数据库失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void ResetDatabase()
    {
        ErrorMessage = string.Empty;
        NoticeMessage = string.Empty;
        try
        {
            if (!Settings.Instance.TryResetToDefault(out var error))
            {
                ErrorMessage = error;
                return;
            }

            ApplyDatabaseSwitch($"已恢复默认数据库 {Settings.Instance.DisplayName}，请重新输入 Key 与 IV。");
        }
        catch (Exception ex)
        {
            ErrorMessage = $"恢复默认数据库失败：{ex.Message}";
        }
    }

    private void ApplyDatabaseSwitch(string notice)
    {
        // Drop the old DbContext/encryption session so the next unlock opens the newly selected file.
        AccountService.Instance.Dispose();
        RefreshDatabaseInfo();
        Key = string.Empty;
        IV = DefaultIv;
        ErrorMessage = string.Empty;
        NoticeMessage = notice;
    }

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
        catch (SqliteException ex) when (ex.SqliteErrorCode == 14)
        {
            ErrorMessage = $"登录失败：无法打开数据库（SQLite 错误 14）：{Settings.Instance.DbPath}。"
                + "请确认数据库所在目录可写、文件未被其他程序独占，或点击“选择…”换一个可写的数据库文件。";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"登录失败：{ex.Message}";
        }
    }
}
