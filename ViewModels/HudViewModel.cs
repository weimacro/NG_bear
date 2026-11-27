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
    /// <summary>确认框的按钮组合</summary>
    public enum ConfirmButtons
    {
        Ok,          // 只有「确定」
        YesNo,       // 「取消」「确定」
        YesNoCancel  // 「取消」「不保存」「保存」
    }

    /// <summary>用户在确认框里的选择</summary>
    public enum ConfirmChoice { Yes, No, Cancel }

    // 整个 HUD 界面的数据管家
    public partial class HudViewModel : ObservableObject
    {
        private readonly AccountStore _accountStore;
        private readonly IAccountSwitcher _accountSwitcher;
        private readonly NotificationService _notificationService;

        // 标记：本次编辑是否重置过密码（用于 HasUnsavedChanges 判断）
        private bool _passwordReset;

        public HudViewModel(AccountStore accountStore, IAccountSwitcher switcher, NotificationService notificationService)
        {
            _accountStore = accountStore;
            _accountSwitcher = switcher;
            _notificationService = notificationService;

            // 主界面「账号管理」页改了账号，HUD 这边自动跟着刷新（以前要重启 HUD 才看得到）
            _accountStore.Changed += OnAccountStoreChanged;
            ReloadAccounts();
        }

        // ========== 确认框 ==========
        // 刻意不用系统 MessageBox：它是一个新的顶层窗口，弹出后会抢走前台焦点，
        // 状态机检测到游戏不在前台就会隐藏 HUD（HideHud → ForceCloseDialog → SelectedAccount 被清空）。
        // 改成由 AccountHudView 在 HUD 内部显示遮罩层，全程不改变前台窗口。

        /// <summary>UI 层订阅：显示确认框并返回用户选择</summary>
        public event Func<string, ConfirmButtons, bool, Task<ConfirmChoice>>? ConfirmRequested;

        /// <summary>danger=true 时确定按钮显示为警示红</summary>
        private async Task<ConfirmChoice> AskAsync(string message, ConfirmButtons buttons, bool danger = false)
        {
            // 没有 UI 订阅者时一律当取消，避免误执行删除这类破坏性操作
            if (ConfirmRequested == null) return ConfirmChoice.Cancel;
            return await ConfirmRequested.Invoke(message, buttons, danger);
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

        /// <summary>右键菜单点击“修改”前，由界面代码把目标行设为选中</summary>
        public void SelectAccount(AccountViewModel? account) => SelectedAccount = account;

        // ========== 编辑弹窗状态 ==========

        // HUD 只有账号列表；账号编辑 / 添加走弹窗，由它自己的状态控制显示
        [ObservableProperty]
        private bool isDialogOpen;

        [ObservableProperty]
        private bool isAddingNew;

        [ObservableProperty]
        private string editDisplayName = "";

        [ObservableProperty]
        private string editAccountName = "";

        [ObservableProperty]
        private string editPassword = "";

        [ObservableProperty]
        private bool isPasswordEditable;

        // 编辑弹窗标题
        public string EditTitle => IsAddingNew ? "添加账号" : "修改账号";

        // 保存按钮文字
        public string SaveButtonText => IsAddingNew ? "添加" : "更新数据";

        // 密码清空事件：UI 层订阅，收到后清空 PasswordBox
        public event Action? PasswordShouldClear;

        // 属性变化时刷新依赖属性
        partial void OnIsAddingNewChanged(bool value)
        {
            OnPropertyChanged(nameof(EditTitle));
            OnPropertyChanged(nameof(SaveButtonText));
        }

        // ========== 命令 ==========

        /// <summary>右键菜单「修改」：把选中账号载入弹窗并打开</summary>
        [RelayCommand]
        private void BeginEdit()
        {
            if (SelectedAccount == null) return;

            IsAddingNew = false;
            LoadEditFieldsFromSelected();
            IsDialogOpen = true;
        }

        /// <summary>右键菜单「添加新账号」：清空字段，以添加模式打开弹窗</summary>
        [RelayCommand]
        private void AddNew()
        {
            SelectedAccount = null;
            IsAddingNew = true;
            EditDisplayName = "";
            EditAccountName = "";
            EditPassword = "";
            IsPasswordEditable = true;
            _passwordReset = false;

            PasswordShouldClear?.Invoke();
            IsDialogOpen = true;
        }

        [RelayCommand]
        private void CancelEdit() => ForceCloseDialog();

        /// <summary>强制关闭编辑弹窗（不保存）：HUD 收起 / 被隐藏时调用</summary>
        public void ForceCloseDialog()
        {
            if (!IsDialogOpen) return;

            IsDialogOpen = false;
            IsAddingNew = false;
            EditPassword = "";
            PasswordShouldClear?.Invoke();
        }

        [RelayCommand]
        private async Task SaveEdit() => await SaveEditInternalAsync();

        private async Task SaveEditInternalAsync()
        {
            if (string.IsNullOrWhiteSpace(EditAccountName))
            {
                await AskAsync("账号不能为空", ConfirmButtons.Ok);
                return;
            }

            if (IsAddingNew)
            {
                Account created = _accountStore.Add(EditDisplayName, EditAccountName, EditPassword);

                // store 的 Changed 已经重建过列表，这里把新账号选中
                SelectAccountById(created.Id);
                IsAddingNew = false;
                _passwordReset = false;
                IsPasswordEditable = string.IsNullOrEmpty(created.Password);
                EditPassword = "";
                PasswordShouldClear?.Invoke();
                IsDialogOpen = false;
                return;
            }

            if (SelectedAccount == null) return;

            Guid id = SelectedAccount.Raw.Id;
            bool setPassword = _passwordReset || IsPasswordEditable;
            if (!_accountStore.Update(id, EditDisplayName, EditAccountName,
                    setPassword ? EditPassword : null))
            {
                return;
            }

            Account? updated = _accountStore.Find(id);
            _passwordReset = false;
            IsPasswordEditable = string.IsNullOrEmpty(updated?.Password);
            EditPassword = "";
            PasswordShouldClear?.Invoke();
            IsDialogOpen = false;
        }

        [RelayCommand]
        private async Task ResetPassword()
        {
            // 弹框前先抓局部变量：await 期间 SelectedAccount 可能被收起 HUD 清空
            var selected = SelectedAccount;
            if (selected == null) return;

            var choice = await AskAsync(
                "更改密码会立即清空现有密码，且不可恢复。\n是否继续？",
                ConfirmButtons.YesNo, danger: true);
            if (choice != ConfirmChoice.Yes) return;

            // 立即清空数据里的密码并保存（store 会通知列表刷新）
            Guid rawId = selected.Raw.Id;
            _accountStore.ClearPassword(rawId);

            _passwordReset = true;
            EditPassword = "";
            IsPasswordEditable = true;
            PasswordShouldClear?.Invoke();
        }

        [RelayCommand]
        private async Task DeleteAccount()
        {
            // 弹框前先把选中项抓成局部变量：await 期间 HudManager 可能因登录状态变化
            // 收起 HUD，把 SelectedAccount 置为 null
            var selected = SelectedAccount;
            if (selected == null) return;

            var choice = await AskAsync($"确定删除 [{selected.ListDisplayName}]？",
                ConfirmButtons.YesNo, danger: true);
            if (choice != ConfirmChoice.Yes) return;

            // Id 在弹框前取好，避免 await 期间选中项被收起 HUD 清空
            Guid rawId = selected.Raw.Id;
            _accountStore.Delete(rawId);

            SelectedAccount = null;

            // 弹窗里删除时一并关掉，回到纯列表
            ForceCloseDialog();
        }

        /// <summary>
        /// 拖拽时调整集合顺序，界面通过 ObservableCollection.Move 实时让位
        /// </summary>
        public void MoveAccount(int fromIndex, int toIndex)
        {
            if (fromIndex < 0 || fromIndex >= Accounts.Count) return;
            if (toIndex < 0 || toIndex >= Accounts.Count) return;
            if (fromIndex == toIndex) return;
            Accounts.Move(fromIndex, toIndex);
        }

        /// <summary>
        /// 拖拽结束后重新分配 Order 并保存
        /// </summary>
        public void SaveOrder()
        {
            _accountStore.Reorder(Accounts.Select(vm => vm.Raw.Id));
        }

        // 列表行要求切换账号（点击已选中行 / 切换按钮）时触发的切换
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
        /// store 变化（本页或其他页面改了账号）后重建列表，并尽量保留当前选中项。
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

        private void LoadEditFieldsFromSelected()
        {
            if (SelectedAccount == null) return;
            EditDisplayName = SelectedAccount.Raw.DisplayName;
            EditAccountName = SelectedAccount.Raw.AccountName;
            EditPassword = "";
            IsPasswordEditable = !SelectedAccount.HasPassword;
            _passwordReset = false;
            PasswordShouldClear?.Invoke();
        }
    }
}
