using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NG_bear.core.Account;
using NG_bear.core.Hud;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace NG_bear.ViewModels
{
    /// <summary>
    /// 主窗口「账号管理」页的数据管家。
    ///
    /// 账号数据统一走 <see cref="AccountStore"/>：HUD 账号面板与本页共享同一份数据，
    /// 任何一处增删改都会通过 store 的 Changed 事件同步到另一处，不再各写一套读写逻辑。
    /// </summary>
    public partial class AccountManagerViewModel : ObservableObject
    {
        private readonly AccountStore _accountStore;
        private readonly IAccountSwitcher _switcher;
        private readonly NotificationService _notificationService;

        public AccountManagerViewModel(AccountStore accountStore, IAccountSwitcher switcher, NotificationService notificationService)
        {
            _accountStore = accountStore;
            _switcher = switcher;
            _notificationService = notificationService;

            _accountStore.Changed += OnAccountStoreChanged;
            ReloadAccounts();
            SelectedAccount = Accounts.FirstOrDefault();
            if (SelectedAccount == null)
                IsAddingNew = true;
        }

        public ObservableCollection<AccountViewModel> Accounts { get; } = new();

        [ObservableProperty]
        private AccountViewModel? selectedAccount;

        [ObservableProperty]
        private string editDisplayName = "";

        [ObservableProperty]
        private string editAccountName = "";

        [ObservableProperty]
        private string editPassword = "";

        [ObservableProperty]
        private bool isAddingNew;

        [ObservableProperty]
        private string statusMessage = "选择左侧账号进行编辑，或点「新建账号」";

        public string EditorTitle => IsAddingNew ? "新建账号" : "编辑账号";

        partial void OnIsAddingNewChanged(bool value) => OnPropertyChanged(nameof(EditorTitle));

        /// <summary>
        /// 页面层弹确认框；返回 true 才真正删除。
        /// 没有设置时按取消处理，避免误删。
        /// </summary>
        public Func<string, bool>? DeleteConfirmationRequested { get; set; }

        partial void OnSelectedAccountChanged(AccountViewModel? value)
        {
            if (value == null) return;

            IsAddingNew = false;
            LoadFields(value);
        }

        // ========== 命令 ==========

        [RelayCommand]
        private void BeginAdd()
        {
            SelectedAccount = null;
            IsAddingNew = true;
            EditDisplayName = "";
            EditAccountName = "";
            EditPassword = "";
            StatusMessage = "填写账号信息后点「保存」";
        }

        /// <summary>放弃当前编辑：回到选中账号的内容；没有选中项时回到新建状态</summary>
        [RelayCommand]
        private void CancelEdit()
        {
            if (SelectedAccount != null)
            {
                IsAddingNew = false;
                LoadFields(SelectedAccount);
                StatusMessage = "已还原为选中账号的内容";
            }
            else
            {
                BeginAdd();
            }
        }

        [RelayCommand]
        private void Save()
        {
            if (string.IsNullOrWhiteSpace(EditAccountName))
            {
                StatusMessage = "账号不能为空";
                return;
            }

            if (IsAddingNew)
            {
                Account created = _accountStore.Add(EditDisplayName, EditAccountName, EditPassword);

                IsAddingNew = false;
                SelectById(created.Id);
                StatusMessage = "已新建账号";
                return;
            }

            var selected = SelectedAccount;
            if (selected == null)
            {
                StatusMessage = "没有选中的账号";
                return;
            }

            Guid id = selected.Raw.Id;
            if (!_accountStore.Update(id, EditDisplayName, EditAccountName, EditPassword))
            {
                StatusMessage = "账号已不存在，请刷新列表";
                return;
            }

            StatusMessage = "已保存";
        }

        [RelayCommand]
        private void Delete()
        {
            var selected = SelectedAccount;
            if (selected == null)
            {
                StatusMessage = "没有选中的账号";
                return;
            }

            if (DeleteConfirmationRequested != null &&
                !DeleteConfirmationRequested($"确定删除 [{selected.ListDisplayName}]？"))
            {
                return;
            }

            int index = Accounts.IndexOf(selected);
            Guid id = selected.Raw.Id;
            _accountStore.Delete(id);

            // store 已重建列表；选中被删账号后面的那一个
            SelectedAccount = Accounts.Count == 0
                ? null
                : Accounts[Math.Min(index, Accounts.Count - 1)];

            if (SelectedAccount == null)
            {
                BeginAdd();
            }

            StatusMessage = "已删除";
        }

        /// <summary>把选中的账号填进游戏登录界面（后台输入，不抢焦点）</summary>
        [RelayCommand]
        private async Task Switch()
        {
            var selected = SelectedAccount;
            if (selected == null)
            {
                StatusMessage = "先选择一个账号";
                return;
            }

            var account = selected.Raw;
            var name = selected.ListDisplayName;
            StatusMessage = $"正在填写 {name}（后台消息输入，不抢焦点）…";

            bool ok = await Task.Run(() => _switcher.SwitchTo(account));
            StatusMessage = ok
                ? $"已填写 {name}，请在游戏里点击登录"
                : BuildSwitchFailure(name);

            // 切号结果同步推到主 HUD 顶部提示（HUD 未启动时是无操作）
            _notificationService.Show(StatusMessage);
        }

        /// <summary>把切换失败原因转成用户能直接照做的提示</summary>
        private string BuildSwitchFailure(string name)
        {
            var reason = _switcher.LastFailureReason;
            if (string.IsNullOrWhiteSpace(reason))
                return $"填写 {name} 失败，详见日志";

            // 模板没命中通常意味着当前不在登录界面，直接告诉用户先停在哪里
            if (reason.Contains("输入框", StringComparison.Ordinal))
                return $"填写 {name} 失败：请先停在游戏登录界面";

            return $"填写 {name} 失败：{reason}";
        }

        // ========== 私有方法 ==========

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
                Accounts.Add(new AccountViewModel(account, _ => { }));

            if (selectedId.HasValue)
            {
                SelectById(selectedId.Value);
            }
        }

        private void SelectById(Guid id)
            => SelectedAccount = Accounts.FirstOrDefault(a => a.Raw.Id == id);

        private void LoadFields(AccountViewModel account)
        {
            EditDisplayName = account.Raw.DisplayName;
            EditAccountName = account.Raw.AccountName;
            EditPassword = account.Raw.Password;
        }
    }
}
