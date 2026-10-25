using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NG_bear.core.Account;
using System;

namespace NG_bear.ViewModels
{
    // 列表里的一行，代表一个账号
    public partial class AccountViewModel : ObservableObject
    {
        // 原始数据引用，编辑后可以直接读回
        private readonly Account _account;

        // 这一行被要求切换账号时执行的动作（由 HudViewModel 提供）
        private readonly Action<Account> _onSwitchRequested;

        // 暴露原始 Account 引用（供 HudViewModel 直接读写）
        public Account Raw => _account;

        // 界面显示的备注名
        public string DisplayName => _account.DisplayName;

        public string OriginalAccountName => _account.AccountName;

        public string OriginalPassword => _account.Password;

        // 是否有密码
        public bool HasPassword => !string.IsNullOrEmpty(_account.Password);

        // 脱敏账号名：前2位 + *** + 后2位；太短就全遮
        public string MaskedAccountName
        {
            get
            {
                var name = _account.AccountName;
                if (string.IsNullOrEmpty(name)) return "";
                if (name.Length <= 4) return "****";
                return name.Substring(0, 2) + "***" + name.Substring(name.Length - 2);
            }
        }

        // 列表显示：备注名优先，为空时用脱敏账号名
        public string ListDisplayName =>
            string.IsNullOrEmpty(_account.DisplayName) ? MaskedAccountName : _account.DisplayName;

        public AccountViewModel(Account account, Action<Account> onSwitchRequested)
        {
            _account = account;
            _onSwitchRequested = onSwitchRequested;
        }

        // 手动通知所有显示属性刷新（编辑后调用）
        public void Refresh()
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(OriginalAccountName));
            OnPropertyChanged(nameof(OriginalPassword));
            OnPropertyChanged(nameof(HasPassword));
            OnPropertyChanged(nameof(MaskedAccountName));
            OnPropertyChanged(nameof(ListDisplayName));
        }

        // [RelayCommand] 会自动生成一个叫 SwitchCommand 的命令
        [RelayCommand]
        private void Switch()
        {
            _onSwitchRequested?.Invoke(_account);
        }
    }
}
