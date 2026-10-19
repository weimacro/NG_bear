using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NG_bear.core.Account;
using NG_bear.core.Window;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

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
        private readonly IWindowManager _windowManager;

        // HUD 自己的窗口句柄，由 HudWindow 加载后传进来，用来动态开关 NOACTIVATE
        private IntPtr _hudHwnd = IntPtr.Zero;

        // 标记：本次编辑是否重置过密码（用于 HasUnsavedChanges 判断）
        private bool _passwordReset;

        public HudViewModel(IAccountRepository repo, IAccountSwitcher switcher, IWindowManager windowManager)
        {
            _accountRepository = repo;
            _accountSwitcher = switcher;
            _windowManager = windowManager;
            ReloadAccounts();
        }

        public void AttachHudHandle(IntPtr hwnd) => _hudHwnd = hwnd;

        // ========== 确认框 ==========
        // 刻意不用系统 MessageBox：它是一个新的顶层窗口，弹出后会抢走前台焦点，
        // 状态机检测到游戏不在前台就会隐藏 HUD（HideHud → ForceExitEditMode → SelectedAccount 被清空）。
        // 改成由 HudWindow 在 HUD 内部显示遮罩层，全程不改变前台窗口。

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

                // 从添加模式切到编辑模式
                if (value != null && IsAddingNew)
                    IsAddingNew = false;
                if (value != null)
                    LoadEditFieldsFromSelected();
            }
        }

        /// <summary>
        /// 尝试选中某个账号。有未保存修改时弹三选项。
        /// 返回 false 表示用户取消，UI 层应还原选中状态。
        /// </summary>
        public async Task<bool> TrySelectAccountAsync(AccountViewModel? newSelection)
        {
            if (_selectedAccount == newSelection) return true;

            if (HasUnsavedChanges)
            {
                var choice = await AskAsync("当前有未保存的修改，是否保存？", ConfirmButtons.YesNoCancel);

                if (choice == ConfirmChoice.Cancel) return false;
                if (choice == ConfirmChoice.Yes) await SaveEditInternalAsync();
                // No：放弃修改
            }

            SelectedAccount = newSelection;
            return true;
        }

        // ========== 编辑区状态 ==========

        [ObservableProperty]
        private bool isEditMode;

        // 窗口尺寸：纯列表模式窄，编辑模式宽（界面绑 Width / Height）
        // 宽度只在这里配置：改 ListModeWidth 一处，编辑模式总宽度和 HUD 的定位都会自动跟随
        public const double ListModeWidth = 280;                 // 列表模式（窄）宽度
        public const double EditPanelWidth = 300;                // 右侧编辑面板展开时额外增加的宽度
        public const double EditModeWidth = ListModeWidth + EditPanelWidth;

        [ObservableProperty]
        private double hudWidth = ListModeWidth;

        [ObservableProperty]
        private double hudHeight = 420;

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

        // 账号管理按钮的文字
        public string EditModeButtonText => IsEditMode ? "退出账号管理" : "账号管理";

        // 编辑区标题
        public string EditTitle => IsAddingNew ? "账号添加" : "账号编辑";

        // 保存按钮文字
        public string SaveButtonText => IsAddingNew ? "添加" : "更新数据";

        // 是否允许点击“添加新账号”
        public bool CanAddNew => !IsAddingNew;

        // 是否有未保存修改
        public bool HasUnsavedChanges
        {
            get
            {
                if (IsAddingNew)
                {
                    return !string.IsNullOrEmpty(EditDisplayName)
                        || !string.IsNullOrEmpty(EditAccountName)
                        || !string.IsNullOrEmpty(EditPassword);
                }

                if (SelectedAccount == null) return false;

                var o = SelectedAccount.Raw;
                if (EditDisplayName != o.DisplayName) return true;
                if (EditAccountName != o.AccountName) return true;
                if (_passwordReset) return true;
                if (IsPasswordEditable && !string.IsNullOrEmpty(EditPassword)) return true;
                return false;
            }
        }

        // 密码清空事件：UI 层订阅，收到后清空 PasswordBox
        public event Action? PasswordShouldClear;

        // 尺寸变化时请求 UI 层调整窗口（SetParent 成子窗口后 WPF 的 Width/Height 不总生效）
        public event Action<double, double>? SizeRequested;

        partial void OnIsEditModeChanged(bool value)
        {
            OnPropertyChanged(nameof(EditModeButtonText));
        }

        // 属性变化时刷新依赖属性
        partial void OnIsAddingNewChanged(bool value)
        {
            OnPropertyChanged(nameof(EditTitle));
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(CanAddNew));
        }

        partial void OnHudWidthChanged(double value)
        {
            SizeRequested?.Invoke(HudWidth, HudHeight);
        }

        partial void OnHudHeightChanged(double value)
        {
            SizeRequested?.Invoke(HudWidth, HudHeight);
        }

        // ========== 命令 ==========

        [RelayCommand]
        private async Task ToggleEditMode()
        {
            if (IsEditMode)
            {
                // 退出编辑区前检查未保存
                if (HasUnsavedChanges)
                {
                    var choice = await AskAsync("有未保存的修改，是否保存？", ConfirmButtons.YesNoCancel);
                    if (choice == ConfirmChoice.Cancel) return;
                    if (choice == ConfirmChoice.Yes) await SaveEditInternalAsync();
                }

                IsEditMode = false;
                SelectedAccount = null;
                IsAddingNew = false;

                // 恢复 NOACTIVATE（HUD 不再抢游戏焦点），窗口缩回列表模式尺寸
                HudWidth = ListModeWidth;

                if (_hudHwnd != IntPtr.Zero)
                    _windowManager.SetNoActivate(_hudHwnd, true);

                // 关键：HUD 在编辑模式已经拿到过键盘焦点，
                // 加 NOACTIVATE 只是让「以后不再被激活」，已持有的焦点不会自动释放，
                // 这里主动把焦点还给游戏窗口
                var gameHwnd = _windowManager.FindWindow("netcraft.exe");
                if (gameHwnd != IntPtr.Zero)
                    _windowManager.ForceFocusToWindow(gameHwnd);
            }
            else
            {
                IsEditMode = true;

                // 扩大窗口，给右侧编辑区腾地方
                HudWidth = EditModeWidth;

                // 去掉 NOACTIVATE 并激活 HUD，编辑框才能拿到键盘焦点
                if (_hudHwnd != IntPtr.Zero)
                {
                    _windowManager.SetNoActivate(_hudHwnd, false);
                    _windowManager.Activate(_hudHwnd);
                }

                // 进入时如果未选中任何账号，默认进入添加模式
                if (SelectedAccount == null && !IsAddingNew)
                    await AddNewInternalAsync();
            }
        }

        /// <summary>
        /// 强制退出编辑模式（不弹提示，放弃修改）
        /// </summary>
        public void ForceExitEditMode()
        {
            if (!IsEditMode) return;

            IsEditMode = false;
            SelectedAccount = null;
            IsAddingNew = false;
            HudWidth = ListModeWidth; // 恢复小窗口尺寸

            if (_hudHwnd != IntPtr.Zero)
            {
                _windowManager.SetNoActivate(_hudHwnd, true);
            }
        }

        [RelayCommand]
        private async Task AddNew() => await AddNewInternalAsync();

        private async Task AddNewInternalAsync()
        {
            if (HasUnsavedChanges)
            {
                var choice = await AskAsync("有未保存的修改，是否保存？", ConfirmButtons.YesNoCancel);
                if (choice == ConfirmChoice.Cancel) return;
                if (choice == ConfirmChoice.Yes) await SaveEditInternalAsync();
            }

            SelectedAccount = null;
            IsAddingNew = true;
            EditDisplayName = "";
            EditAccountName = "";
            EditPassword = "";
            IsPasswordEditable = true;
            _passwordReset = false;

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
        }

        [RelayCommand]
        private async Task ResetPassword()
        {
            // 弹框前先抓局部变量：await 期间 SelectedAccount 可能被 ForceExitEditMode 清空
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
        private void ResetFields()
        {
            if (SelectedAccount == null) return;
            EditDisplayName = SelectedAccount.Raw.DisplayName;
            EditAccountName = SelectedAccount.Raw.AccountName;
            // 密码不在恢复范围内
        }

        [RelayCommand]
        private async Task DeleteAccount()
        {
            // 弹框前先把选中项抓成局部变量：await 期间 HudManager 可能因登录状态变化
            // 调用 ForceExitEditMode()，把 SelectedAccount 置为 null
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

            // 删除后让编辑区切到「添加账号」状态，避免残留被删账号的信息
            await AddNewInternalAsync();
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

        // 双击列表项触发的切换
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
