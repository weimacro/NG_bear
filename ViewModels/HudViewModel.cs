using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Account;
using NG_bear.core.Hud;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace NG_bear.ViewModels
{
    /// <summary>
    /// 游戏内账号 HUD 的数据管家：只维护只读列表、当前选中项与切换动作。
    /// 编辑 / 删除 / 添加不在 HUD 提供，统一走主窗口「账号管理」页；
    /// 那边改完账号后由 AccountStore.Changed 自动刷新这里的列表。
    /// </summary>
    public partial class HudViewModel : ObservableObject
    {
        private readonly AccountStore _accountStore;
        private readonly IAccountSwitcher _accountSwitcher;
        private readonly NotificationService _notificationService;

        public HudViewModel(AccountStore accountStore, IAccountSwitcher switcher, NotificationService notificationService)
        {
            _accountStore = accountStore;
            _accountSwitcher = switcher;
            _notificationService = notificationService;

            // 主界面「账号管理」页改了账号，HUD 这边自动跟着刷新（以前要重启 HUD 才看得到）
            _accountStore.Changed += OnAccountStoreChanged;
            ReloadAccounts();
        }

        // 账号列表，界面绑定这个属性
        public ObservableCollection<AccountViewModel> Accounts { get; } = new();

        // ========== 选中项 ==========

        private AccountViewModel? _selectedAccount;
        public AccountViewModel? SelectedAccount
        {
            get => _selectedAccount;
            private set
            {
                if (_selectedAccount == value) return;
                _selectedAccount = value;
                OnPropertyChanged();
            }
        }

        /// <summary>界面点某一行时把目标行设为选中，保证列表状态与实际登录账号一致</summary>
        public void SelectAccount(AccountViewModel? account) => SelectedAccount = account;

        // 列表行要求切换账号（行内切换按钮）时触发的切换
        private async void OnSwitchRequested(Account account)
        {
            string name = string.IsNullOrWhiteSpace(account.DisplayName) ? "账号" : account.DisplayName;

            // 放到后台线程执行，避免阻塞 UI
            bool ok = await Task.Run(() => _accountSwitcher.SwitchTo(account));
            string message = ok
                ? $"已填写 {name}，请在游戏里点击登录"
                : BuildSwitchFailure(name);

            // 切号结果统一走主 HUD 顶部的提示 HUD（HUD 未启动时是无操作）
            _notificationService.Show(message);
        }

        /// <summary>把切换失败原因转成用户能直接照做的提示</summary>
        private string BuildSwitchFailure(string name)
        {
            var reason = _accountSwitcher.LastFailureReason;
            if (string.IsNullOrWhiteSpace(reason))
                return $"填写 {name} 失败，详见日志";

            if (reason.Contains("输入框", StringComparison.Ordinal))
                return $"填写 {name} 失败：请先停在游戏登录界面";

            return $"填写 {name} 失败：{reason}";
        }

        // ========== 私有方法 ==========

        /// <summary>
        /// store 变化（账号管理页改了账号）后重建列表，并尽量保留当前选中项。
        /// </summary>
        private void OnAccountStoreChanged()
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(ReloadAccounts));
                return;
            }

            ReloadAccounts();
        }

        private void ReloadAccounts()
        {
            Guid? selectedId = SelectedAccount?.Raw.Id;

            Accounts.Clear();
            foreach (Account account in _accountStore.Accounts)
                Accounts.Add(new AccountViewModel(account, OnSwitchRequested));

            if (selectedId.HasValue)
                SelectAccountById(selectedId.Value);
        }

        private void SelectAccountById(Guid id)
            => SelectedAccount = Accounts.FirstOrDefault(vm => vm.Raw.Id == id);
    }
}
