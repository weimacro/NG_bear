using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NG_bear.core.Account;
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
        private readonly IAccountRepository _accountRepository;
        private readonly IAccountSwitcher _accountSwitcher;

        // 标记：本次编辑是否重置过密码（用于 HasUnsavedChanges 判断）
        private bool _passwordReset;

        public HudViewModel(IAccountRepository repo, IAccountSwitcher switcher)
        {
            _accountRepository = repo;
            _accountSwitcher = switcher;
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

            var all = _accountRepository.Load();

            if (IsAddingNew)
            {
                int maxOrder = all.Count > 0 ? all.Max(a => a.Order) : -1;
                var newAccount = new Account
                {
                    DisplayName = EditDisplayName,
                    AccountName = EditAccountName,
                    Password = EditPassword,
                    Order = maxOrder + 1
                };
                all.Add(newAccount);
                _accountRepository.Save(all);

                var vm = new AccountViewModel(newAccount, OnSwitchRequested);
                Accounts.Add(vm);
                SelectedAccount = vm;
                IsAddingNew = false;
                _passwordReset = false;
                IsPasswordEditable = !vm.HasPassword;
                EditPassword = "";
                PasswordShouldClear?.Invoke();
                IsDialogOpen = false;
                return;
            }

            if (SelectedAccount == null) return;

            // 不重建列表，直接更新当前对象
            var target = all.FirstOrDefault(a => a != null && a.Id == SelectedAccount.Raw.Id);
            if (target == null) return;
            target.DisplayName = EditDisplayName;
            target.AccountName = EditAccountName;
            if (_passwordReset || IsPasswordEditable)
                target.Password = EditPassword;
            _accountRepository.Save(all);

            // 同步内存对象
            SelectedAccount.Raw.DisplayName = EditDisplayName;
            SelectedAccount.Raw.AccountName = EditAccountName;
            if (_passwordReset || IsPasswordEditable)
                SelectedAccount.Raw.Password = EditPassword;
            SelectedAccount.Refresh();

            _passwordReset = false;
            IsPasswordEditable = !SelectedAccount.HasPassword;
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

            // 立即清空数据里的密码并保存
            var rawId = selected.Raw.Id;
            var all = _accountRepository.Load();
            var target = all.FirstOrDefault(a => a != null && a.Id == rawId);
            if (target != null)
            {
                target.Password = "";
                _accountRepository.Save(all);
            }
            selected.Raw.Password = "";
            selected.Refresh();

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

            // Id 同样在弹框前取好，lambda 只引用局部变量
            var rawId = selected.Raw.Id;

            var all = _accountRepository.Load();
            // a != null：文件里混入 null 脏数据时不至于直接 NRE
            var target = all.FirstOrDefault(a => a != null && a.Id == rawId);
            if (target != null)
            {
                all.Remove(target);
                // 重新编号 Order，保持连续
                for (int i = 0; i < all.Count; i++) all[i].Order = i;
                _accountRepository.Save(all);
            }

            Accounts.Remove(selected);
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
            var all = _accountRepository.Load();
            for (int i = 0; i < Accounts.Count; i++)
            {
                var target = all.FirstOrDefault(a => a != null && a.Id == Accounts[i].Raw.Id);
                if (target != null) target.Order = i;
            }
            _accountRepository.Save(all);
        }

        // 列表行要求切换账号（点击已选中行 / 切换按钮）时触发的切换
        private void OnSwitchRequested(Account account)
        {
            // 放到后台线程执行，避免阻塞 UI
            Task.Run(() => _accountSwitcher.SwitchTo(account));
        }

        // ========== 私有方法 ==========

        private void ReloadAccounts()
        {
            Accounts.Clear();
            foreach (var a in _accountRepository.Load())
                Accounts.Add(new AccountViewModel(a, OnSwitchRequested));
        }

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
