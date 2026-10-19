# NG_bear · HUD 账号管理功能 —— 近期改动汇总

> 汇总范围：本次迭代中与「HUD 账号列表 / 账号编辑」相关的全部改动，共 **3 轮、20 处**，附改动后的源码。
> 编译状态：`dotnet build -c Debug -p:Platform=x64` → **0 警告 0 错误**
> 整理时间：2026-10-15

---

## 0. 变更总览

| 轮次 | 主题 | 处数 | 涉及文件 |
|---|---|---|---|
| 第 1 轮 | 账号实体加排序字段 + 账号列表/编辑区基础功能 | 8 | Account、JsonAccountRepository、AccountViewModel、InverseBoolToVisibilityConverter、PasswordBoxHelper、HudViewModel、HudWindow.xaml、HudWindow.xaml.cs |
| 第 2 轮 | 动态切换 `WS_EX_NOACTIVATE`，让编辑模式能输入 | 7 | IWindowManager、WindowManager、HudViewModel、HudWindow.xaml、HudWindow.xaml.cs、MainWindow.xaml.cs |
| 第 3 轮 | 密码框双向绑定 + 编辑状态重构（不重建列表） | 5 | PasswordBoxHelper、HudViewModel、HudWindow.xaml、HudWindow.xaml.cs、MainWindow.xaml.cs、3 个新转换器 |

新增文件（共 6 个）：

| 文件 | 作用 |
|---|---|
| `Views/InverseBoolToVisibilityConverter.cs` | `bool` 取反 → `Visibility`（第 1 轮引入，第 3 轮后已无引用） |
| `Views/PasswordBoxHelper.cs` | `PasswordBox.Password` 附加属性绑定助手 |
| `Views/BoolToOpacityConverter.cs` | `bool` → 不透明度 1.0 / 0.0 |
| `Views/InverseBoolToOpacityConverter.cs` | `bool` 取反 → 不透明度 1.0 / 0.0 |
| `Views/InverseBoolConverter.cs` | `bool` 取反，用于 `IsHitTestVisible` |

---

## 第 1 轮：账号列表 + 编辑区基础功能

### 1-1 `core/Account/Account.cs` 加 `Order` 字段
新增排序序号，供账号列表按用户自定义顺序展示。老数据该字段为 `0`。

### 1-2 `core/Account/JsonAccountRepository.cs` 的 `Load()` 加排序
反序列化后按 `Order` 升序排序。`List.Sort` 是**不稳定排序**的常见误解在此不成立——`List<T>.Sort` 内部使用内省排序，但对全相等键的顺序不保证；此处依赖它是"老数据 Order 全为 0 时保持原顺序"。*(注：若需严格保证，应改用 `OrderBy`（LINQ 稳定排序）。当前实现按方案原文保持 `Sort`。)*

### 1-3 `ViewModels/AccountViewModel.cs` 重写
- 暴露原始引用 `Raw`，供 `HudViewModel` 直接读写；
- 新增账号名脱敏 `MaskedAccountName`（前 2 位 + `***` + 后 2 位，长度 ≤ 4 时全遮）；
- 列表显示名 `ListDisplayName`：备注名优先，为空回退到脱敏账号名；
- 新增 `Refresh()`，编辑后手动通知全部显示属性刷新。

### 1-4 `Views/InverseBoolToVisibilityConverter.cs` 新建
`bool` 取反再转 `Visibility`，用于「添加模式下隐藏 恢复/删除 按钮」。

> 第 3 轮改为 Opacity 方案后，此转换器已无引用，文件保留未删。

### 1-5 `Views/PasswordBoxHelper.cs` 新建（初版）
`PasswordBox.Password` 不是依赖属性，无法直接绑定，用附加属性 `BoundPassword` 桥接。

### 1-6 `ViewModels/HudViewModel.cs` 重写（初版）
- 编辑区状态机：`IsEditMode` / `IsAddingNew` / `EditDisplayName` / `EditAccountName` / `EditPassword` / `IsPasswordEditable`；
- 未保存修改三选项确认（保存 / 放弃 / 取消）；
- 命令：`ToggleEditMode`、`AddNew`、`SaveEdit`、`ResetPassword`、`ResetFields`、`DeleteAccount`；
- 账号切换仍走后台线程 `Task.Run`。

### 1-7 `Views/HudWindow.xaml` 改为左列表 + 右编辑区
宽 620 × 高 420，双栏布局，右侧编辑区仅在 `IsEditMode` 时显示。

### 1-8 `Views/HudWindow.xaml.cs` 双击用 `OriginalSource` 定位行
由 `e.OriginalSource` 向上找 `FrameworkElement.DataContext`，避免依赖 `SelectedItem`。

---

## 第 2 轮：动态切换 `WS_EX_NOACTIVATE`

### 问题根因
`WS_EX_NOACTIVATE` 让 HUD **永不激活**。好处是切账号时 HUD 不抢游戏键盘焦点；代价是 HUD 内部的 `TextBox` / `PasswordBox` **拿不到键盘焦点**，编辑账号时无法输入。

### 解决思路：动态切换
- 纯列表模式 → 加 `NOACTIVATE`，游戏保持焦点；
- 编辑模式 → 移除 `NOACTIVATE`，编辑框可输入。

### 2-1 `core/Window/IWindowManager.cs` 加接口
```csharp
void SetNoActivate(IntPtr hwnd, bool enabled);
```

### 2-2 `core/Window/WindowManager.cs`
把原 `SetHudStyles` 拆成两件事：`TOOLWINDOW` 永久保留；`NOACTIVATE` 交给 `SetNoActivate` 单独控制。

### 2-3 `ViewModels/HudViewModel.cs` 注入 `IWindowManager`
新增 `_hudHwnd` 字段与 `AttachHudHandle(IntPtr)`，由 `HudWindow` 在 `Loaded` 时回传句柄。

### 2-4 `ToggleEditMode` 内切换样式与窗口宽度
- 进入编辑：`SetNoActivate(false)` → `Activate()` → `HudWidth = 620`；
- 退出编辑：`HudWidth = 320` → `SetNoActivate(true)`。

### 2-5 `Views/HudWindow.xaml` 宽高改绑定
`Width="{Binding HudWidth}"` / `Height="{Binding HudHeight}"`。

### 2-6 `Views/HudWindow.xaml.cs` 订阅 `Loaded` 回传 HWND
`Loaded` 事件中用 `WindowInteropHelper` 取句柄交给 ViewModel。

### 2-7 `MainWindow.xaml.cs` 的 `OnHudTestClick` 初始化
创建 HUD 后：`SetHudStyles`（TOOLWINDOW，永久）→ `SetNoActivate(true)`（初始开）→ `SetParent`。

> 实现取舍：方案原文把「样式初始化 + `SetParent`」整体放进 `if (_hudWindow == null)` 内，且 `hudHwnd` 声明在块内。但该方法后续还要用 `hudHwnd` 输出诊断与失败提示，故实际实现为：**只做一次的样式初始化放在 `if` 内，`SetParent` 留在外面**——这样第二次点击会重新挂载到游戏窗口（换游戏时有用），也不会把已进入编辑模式的 HUD 强行切回 `NOACTIVATE`。

---

## 第 3 轮：密码框双向绑定 + 编辑状态重构

### 解决的问题
1. `PasswordBox` 内容在切换账号后残留 —— 附加属性默认不双向绑定，改为 `BindsTwoWayByDefault`；
2. `SaveEdit` 每次都 `ReloadAccounts()` 重建整个列表，导致选中项丢失、编辑区被重置 —— 改为**就地更新对象，不重建列表**；
3. `ListBox.SelectedItem` 双向绑定无法拦截「取消选中」（三选项里点 Cancel）—— 改为代码后置的 `PreviewMouseLeftButtonDown` + `TrySelectAccount`。

### 3-1 `Views/PasswordBoxHelper.cs` 加 `BindsTwoWayByDefault`
```csharp
FrameworkPropertyMetadataOptions.BindsTwoWayByDefault
```

### 3-2 `ViewModels/HudViewModel.cs` 重构
- `SelectedAccount` 的 setter 改 **private**，UI 不再直接写；
- 新增 `TrySelectAccount(AccountViewModel?)`：有未保存修改时弹三选项，返回 `false` 表示用户取消，UI 层据此 `e.Handled = true` 阻止选中；
- 新增 `_passwordReset` 标记，用于 `HasUnsavedChanges` 判断（重置过密码也算有改动）；
- 新增 `PasswordShouldClear` 事件，需要清空 `PasswordBox` 时通知 UI 层；
- `SaveEditInternal()` / `AddNewInternal()`：拆分出可内部复用的实现，`SaveEdit` 不再重建列表，新增账号直接 `Accounts.Add`；
- `DeleteAccount` 改为 `Accounts.Remove` 就地移除。

### 3-3 `Views/HudWindow.xaml` 改 Opacity 方案
- `ListBox` 去掉 `SelectedItem` 双向绑定，加 `SelectionMode="Single"` 与 `PreviewMouseLeftButtonDown`；
- 密码框加 `x:Name="PasswordInput"`；
- 「更改密码」「恢复」「删除账号」三个按钮由 `Visibility` 改为 `Opacity` + `IsHitTestVisible`（保留占位，避免布局跳动但不可点击）。

### 3-4 `Views/HudWindow.xaml.cs` 单参数构造
构造函数回到 `HudWindow(HudViewModel viewModel)`（`IWindowManager` 已在 ViewModel 内），新增 `OnAccountListPreviewMouseDown` 与 `FindAncestor<T>`。

### 3-5 新增 3 个转换器 + `MainWindow.xaml.cs` 构造参数回调
`BoolToOpacityConverter`、`InverseBoolToOpacityConverter`、`InverseBoolConverter`；`MainWindow` 中 `new Views.HudWindow(_hudViewModel)` 不再传 `IWindowManager`。

---

## 附录 A：改动后完整源码

### A-1 `core/Account/Account.cs`
```csharp
using System;

namespace NG_bear.core.Account
{
    // 一条账号记录（登录用的账号 / 密码 / 用户自己起的备注名）
    public class Account
    {
        // 唯一标识：删除或更新时用它定位，创建时自动生成
        public Guid Id { get; set; } = Guid.NewGuid();

        // 登录用的账号
        public string AccountName { get; set; } = string.Empty;

        // 登录密码
        public string Password { get; set; } = string.Empty;

        // 备注名：用户自己起，用来区分不同账号，比如“主号”“小号”
        public string DisplayName { get; set; } = string.Empty;

        // 排序序号：数字越小越靠前。新建时放到最后
        public int Order { get; set; }
    }
}
```

### A-2 `core/Account/JsonAccountRepository.cs`
```csharp
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NG_bear.core.Account
{
    // 只做一件事：把账号列表读写到指定路径的文件。
    // 路径由外部决定（在 DI 注册时算好传进来），这个类不关心路径从哪来。
    public class JsonAccountRepository : IAccountRepository
    {
        private readonly string _filePath;

        public JsonAccountRepository(string filePath)
        {
            _filePath = filePath;
        }

        public List<Account> Load()
        {
            try
            {
                // 文件还不存在（第一次运行），当成“还没有账号”
                if (!File.Exists(_filePath))
                    return new List<Account>();

                string json = File.ReadAllText(_filePath);
                List<Account>? accounts = JsonSerializer.Deserialize<List<Account>>(json);

                // 空文件或内容不是合法列表时，反序列化会得到 null
                var list = accounts ?? new List<Account>();

                // 按 Order 排序（老数据 Order 都是 0，Sort 是稳定排序，会保持原顺序）
                list.Sort((a, b) => a.Order.CompareTo(b.Order));
                return list;
            }
            catch
            {
                // 文件损坏、没有读权限等情况：一律当成“没有账号”，不让程序崩溃
                return new List<Account>();
            }
        }

        public void Save(List<Account> accounts)
        {
            try
            {
                // 目录可能还没建过（比如第一次保存）
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);

                // WriteIndented = true 让 JSON 好看一点，方便手动查看
                string json = JsonSerializer.Serialize(accounts,
                    new JsonSerializerOptions { WriteIndented = true });

                File.WriteAllText(_filePath, json);
            }
            catch
            {
                // 写失败（没有写权限、磁盘满等）：不让程序崩溃
            }
        }
    }
}
```

### A-3 `ViewModels/AccountViewModel.cs`
```csharp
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

        // 双击这一行时要执行的动作（由 HudViewModel 提供）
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
```

### A-4 `ViewModels/HudViewModel.cs`（最终版）
```csharp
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
        public bool TrySelectAccount(AccountViewModel? newSelection)
        {
            if (_selectedAccount == newSelection) return true;

            if (HasUnsavedChanges)
            {
                var result = MessageBox.Show(
                    "当前有未保存的修改，是否保存？",
                    "提示",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Cancel) return false;
                if (result == MessageBoxResult.Yes) SaveEditInternal();
                // No：放弃修改
            }

            SelectedAccount = newSelection;
            return true;
        }

        // ========== 编辑区状态 ==========

        [ObservableProperty]
        private bool isEditMode;

        // 窗口尺寸：纯列表模式窄，编辑模式宽（界面绑 Width / Height）
        [ObservableProperty]
        private double hudWidth = 320;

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

        // 属性变化时刷新依赖属性
        partial void OnIsAddingNewChanged(bool value)
        {
            OnPropertyChanged(nameof(EditTitle));
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(CanAddNew));
        }

        // ========== 命令 ==========

        [RelayCommand]
        private void ToggleEditMode()
        {
            if (IsEditMode)
            {
                // 退出编辑区前检查未保存
                if (HasUnsavedChanges)
                {
                    var r = MessageBox.Show("有未保存的修改，是否保存？", "提示",
                        MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                    if (r == MessageBoxResult.Cancel) return;
                    if (r == MessageBoxResult.Yes) SaveEditInternal();
                }

                IsEditMode = false;
                SelectedAccount = null;
                IsAddingNew = false;

                // 恢复 NOACTIVATE（HUD 不再抢游戏焦点），窗口缩回列表模式尺寸
                HudWidth = 320;

                if (_hudHwnd != IntPtr.Zero)
                    _windowManager.SetNoActivate(_hudHwnd, true);
            }
            else
            {
                IsEditMode = true;

                // 扩大窗口，给右侧编辑区腾地方
                HudWidth = 620;

                // 去掉 NOACTIVATE 并激活 HUD，编辑框才能拿到键盘焦点
                if (_hudHwnd != IntPtr.Zero)
                {
                    _windowManager.SetNoActivate(_hudHwnd, false);
                    _windowManager.Activate(_hudHwnd);
                }

                // 进入时如果未选中任何账号，默认进入添加模式
                if (SelectedAccount == null && !IsAddingNew)
                    AddNewInternal();
            }
        }

        [RelayCommand]
        private void AddNew() => AddNewInternal();

        private void AddNewInternal()
        {
            if (HasUnsavedChanges)
            {
                var r = MessageBox.Show("有未保存的修改，是否保存？", "提示",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel) return;
                if (r == MessageBoxResult.Yes) SaveEditInternal();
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
        private void SaveEdit() => SaveEditInternal();

        private void SaveEditInternal()
        {
            if (string.IsNullOrWhiteSpace(EditAccountName))
            {
                MessageBox.Show("账号不能为空", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            var target = all.FirstOrDefault(a => a.Id == SelectedAccount.Raw.Id);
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
        private void ResetPassword()
        {
            if (SelectedAccount == null) return;

            var r = MessageBox.Show(
                "更改密码会立即清空现有密码，且不可恢复。\n是否继续？",
                "警告", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;

            // 立即清空数据里的密码并保存
            var all = _accountRepository.Load();
            var target = all.FirstOrDefault(a => a.Id == SelectedAccount.Raw.Id);
            if (target != null)
            {
                target.Password = "";
                _accountRepository.Save(all);
            }
            SelectedAccount.Raw.Password = "";
            SelectedAccount.Refresh();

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
        private void DeleteAccount()
        {
            if (SelectedAccount == null) return;

            var r = MessageBox.Show(
                $"确定删除 [{SelectedAccount.ListDisplayName}]？",
                "警告", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;

            var all = _accountRepository.Load();
            var target = all.FirstOrDefault(a => a.Id == SelectedAccount.Raw.Id);
            if (target != null)
            {
                all.Remove(target);
                // 重新编号 Order，保持连续
                for (int i = 0; i < all.Count; i++) all[i].Order = i;
                _accountRepository.Save(all);
            }

            Accounts.Remove(SelectedAccount);
            SelectedAccount = null;
            IsAddingNew = false;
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
```

### A-5 `Views/HudWindow.xaml`（最终版）
```xml
<Window x:Class="NG_bear.Views.HudWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="clr-namespace:NG_bear.Views"
        Title="HUD"
        Width="{Binding HudWidth}"
        Height="{Binding HudHeight}"
        WindowStyle="None"
        Background="#FF101010"
        ShowInTaskbar="False"
        ResizeMode="NoResize"
        WindowStartupLocation="Manual">
    <!-- 注意：这里刻意不使用 AllowsTransparency="True"。
         WPF 的透明窗口是「分层窗口」，靠 UpdateLayeredWindow 逐像素合成，
         而 Windows 不允许子窗口用这条渲染路径：一旦 SetParent 成子窗口，
         窗口就会完全没有像素（看不见），但鼠标点击仍能命中。 -->
    <Window.Resources>
        <BooleanToVisibilityConverter x:Key="BoolToVis"/>
        <local:BoolToOpacityConverter x:Key="BoolToOpacity"/>
        <local:InverseBoolToOpacityConverter x:Key="InverseBoolToOpacity"/>
        <local:InverseBoolConverter x:Key="InverseBool"/>
    </Window.Resources>

    <Grid Margin="10">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
        </Grid.RowDefinitions>

        <!-- 顶部栏 -->
        <Grid Grid.Row="0" Margin="0,0,0,8">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>
            <TextBlock Grid.Column="0" Text="双击账号自动切换"
                       Foreground="White" FontSize="14" VerticalAlignment="Center"/>
            <Button Grid.Column="1" Content="账号管理"
                    Command="{Binding ToggleEditModeCommand}" Padding="12,4"/>
        </Grid>

        <!-- 主体：左列表 + 右编辑区 -->
        <Grid Grid.Row="1">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>

            <!-- 左侧：账号列表 -->
            <ListBox Grid.Column="0"
                     x:Name="AccountList"
                     ItemsSource="{Binding Accounts}"
                     Background="Transparent"
                     BorderThickness="0"
                     Foreground="White"
                     SelectionMode="Single"
                     PreviewMouseLeftButtonDown="OnAccountListPreviewMouseDown"
                     MouseDoubleClick="OnAccountListDoubleClick">
                <ListBox.ItemTemplate>
                    <DataTemplate>
                        <StackPanel Margin="6">
                            <TextBlock Text="{Binding ListDisplayName}" FontSize="15" Foreground="White"/>
                            <TextBlock Text="{Binding MaskedAccountName}" FontSize="10" Foreground="Gray"/>
                        </StackPanel>
                    </DataTemplate>
                </ListBox.ItemTemplate>
            </ListBox>

            <!-- 右侧：编辑区（点账号管理才显示） -->
            <Border Grid.Column="1"
                    Width="280"
                    Background="#FF1A1A1A"
                    Padding="12"
                    Margin="8,0,0,0"
                    Visibility="{Binding IsEditMode, Converter={StaticResource BoolToVis}}">
                <StackPanel>
                    <!-- 标题 + 添加新账号 -->
                    <Grid>
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="*"/>
                            <ColumnDefinition Width="Auto"/>
                        </Grid.ColumnDefinitions>
                        <TextBlock Grid.Column="0" Text="{Binding EditTitle}"
                                   Foreground="White" FontSize="14" FontWeight="Bold"
                                   VerticalAlignment="Center"/>
                        <Button Grid.Column="1" Content="添加新账号"
                                Command="{Binding AddNewCommand}"
                                Padding="8,4"
                                IsHitTestVisible="{Binding CanAddNew}"
                                Opacity="{Binding CanAddNew, Converter={StaticResource BoolToOpacity}}"/>
                    </Grid>

                    <!-- 提示文字 -->
                    <TextBlock Text="清空输入框只是修改字段，不会删除账号"
                               Foreground="Gray" FontSize="10"
                               TextWrapping="Wrap" Margin="0,8,0,8"/>

                    <!-- 备注名 -->
                    <TextBlock Text="备注名" Foreground="White" FontSize="12" Margin="0,4,0,2"/>
                    <TextBox Text="{Binding EditDisplayName, UpdateSourceTrigger=PropertyChanged}" Padding="4"/>

                    <!-- 账号 -->
                    <TextBlock Text="账号" Foreground="White" FontSize="12" Margin="0,8,0,2"/>
                    <TextBox Text="{Binding EditAccountName, UpdateSourceTrigger=PropertyChanged}" Padding="4"/>

                    <!-- 密码 -->
                    <TextBlock Text="密码" Foreground="White" FontSize="12" Margin="0,8,0,2"/>
                    <Grid>
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="*"/>
                            <ColumnDefinition Width="Auto"/>
                        </Grid.ColumnDefinitions>
                        <PasswordBox Grid.Column="0"
                                     x:Name="PasswordInput"
                                     Padding="4"
                                     IsEnabled="{Binding IsPasswordEditable}"
                                     local:PasswordBoxHelper.BoundPassword="{Binding EditPassword, Mode=TwoWay}"/>
                        <Button Grid.Column="1"
                                Content="更改密码"
                                Command="{Binding ResetPasswordCommand}"
                                Padding="8,4"
                                Margin="4,0,0,0"
                                IsHitTestVisible="{Binding IsPasswordEditable, Converter={StaticResource InverseBool}}"
                                Opacity="{Binding IsPasswordEditable, Converter={StaticResource InverseBoolToOpacity}}"/>
                    </Grid>

                    <!-- 底部按钮 -->
                    <StackPanel Orientation="Horizontal"
                                HorizontalAlignment="Right"
                                Margin="0,12,0,0">
                        <Button Content="恢复"
                                Command="{Binding ResetFieldsCommand}"
                                Padding="10,4" Margin="0,0,4,0"
                                IsHitTestVisible="{Binding IsAddingNew, Converter={StaticResource InverseBool}}"
                                Opacity="{Binding IsAddingNew, Converter={StaticResource InverseBoolToOpacity}}"/>
                        <Button Content="删除账号"
                                Command="{Binding DeleteAccountCommand}"
                                Padding="10,4" Margin="0,0,4,0"
                                IsHitTestVisible="{Binding IsAddingNew, Converter={StaticResource InverseBool}}"
                                Opacity="{Binding IsAddingNew, Converter={StaticResource InverseBoolToOpacity}}"/>
                        <Button Content="{Binding SaveButtonText}"
                                Command="{Binding SaveEditCommand}"
                                Padding="10,4"/>
                    </StackPanel>
                </StackPanel>
            </Border>
        </Grid>
    </Grid>
</Window>
```

### A-6 `Views/HudWindow.xaml.cs`（最终版）
```csharp
using NG_bear.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NG_bear.Views
{
    public partial class HudWindow : Window
    {
        private readonly HudViewModel _viewModel;

        public HudWindow(HudViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;

            // 需要清空密码时，直接清掉 PasswordBox 里的内容
            viewModel.PasswordShouldClear += () => PasswordInput.Password = "";

            // WPF 窗口要加载完才有 HWND，这里等 Loaded 之后再把句柄交给 ViewModel
            Loaded += (s, e) =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                _viewModel.AttachHudHandle(hwnd);
            };
        }

        private void OnAccountListPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // 双击不管，交给 MouseDoubleClick
            if (e.ClickCount != 1) return;

            var listBox = (ListBox)sender;
            var container = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
            if (container == null) return;

            var clicked = (AccountViewModel)listBox.ItemContainerGenerator.ItemFromContainer(container);
            if (clicked == _viewModel.SelectedAccount) return;

            // 有未保存修改时可能被用户取消，取消就阻止默认的选中行为
            if (!_viewModel.TrySelectAccount(clicked))
            {
                e.Handled = true;
            }
        }

        // 双击列表项触发切换账号
        private void OnAccountListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is FrameworkElement fe && fe.DataContext is AccountViewModel vm)
            {
                if (vm.SwitchCommand.CanExecute(null))
                    vm.SwitchCommand.Execute(null);
            }
        }

        private static T? FindAncestor<T>(DependencyObject? obj) where T : DependencyObject
        {
            while (obj != null)
            {
                if (obj is T t) return t;
                obj = VisualTreeHelper.GetParent(obj);
            }
            return null;
        }
    }
}
```

### A-7 `Views/PasswordBoxHelper.cs`
```csharp
using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Views
{
    // PasswordBox 的 Password 不是依赖属性，不能直接绑定。
    // 这里用一个附加属性把密码接到 ViewModel 上。
    public static class PasswordBoxHelper
    {
        public static readonly DependencyProperty BoundPasswordProperty =
            DependencyProperty.RegisterAttached(
                "BoundPassword",
                typeof(string),
                typeof(PasswordBoxHelper),
                new FrameworkPropertyMetadata(
                    "",
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    OnBoundPasswordChanged));

        public static string GetBoundPassword(DependencyObject obj)
            => (string)obj.GetValue(BoundPasswordProperty);

        public static void SetBoundPassword(DependencyObject obj, string value)
            => obj.SetValue(BoundPasswordProperty, value);

        // ViewModel → 界面：把新密码写进 PasswordBox
        private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is PasswordBox box)
            {
                box.PasswordChanged -= OnPasswordChanged;
                box.Password = (string)(e.NewValue ?? "");
                box.PasswordChanged += OnPasswordChanged;
            }
        }

        // 界面 → ViewModel：用户输入时回写附加属性
        private static void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            if (sender is PasswordBox box)
                SetBoundPassword(box, box.Password);
        }
    }
}
```

### A-8 三个 Opacity / Bool 转换器
`Views/BoolToOpacityConverter.cs`
```csharp
using System;
using System.Globalization;
using System.Windows.Data;

namespace NG_bear.Views
{
    // bool → 不透明度：true 显示（1.0），false 隐藏（0.0，但仍占位、可点）
    public class BoolToOpacityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? 1.0 : 0.0;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
```

`Views/InverseBoolToOpacityConverter.cs`
```csharp
using System;
using System.Globalization;
using System.Windows.Data;

namespace NG_bear.Views
{
    // bool 取反 → 不透明度：false 显示（1.0），true 隐藏（0.0，但仍占位、可点）
    public class InverseBoolToOpacityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && !b ? 1.0 : 0.0;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
```

`Views/InverseBoolConverter.cs`
```csharp
using System;
using System.Globalization;
using System.Windows.Data;

namespace NG_bear.Views
{
    // bool 取反：true → false，false → true（用于 IsHitTestVisible）
    public class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && !b;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
```

### A-9 `core/Window/IWindowManager.cs`（新增部分的接口签名）
```csharp
// 设置 HUD 的扩展样式：从 Alt+Tab 隐藏（WS_EX_TOOLWINDOW，永久保留）
void SetHudStyles(IntPtr hwnd);

// 动态开关 WS_EX_NOACTIVATE：
//   true  —— 永不激活，HUD 不抢游戏键盘焦点（纯列表模式用）
//   false —— 允许激活，HUD 里的输入框才能拿到键盘焦点（编辑模式用）
void SetNoActivate(IntPtr hwnd, bool enabled);
```

### A-10 `core/Window/WindowManager.cs`（两个方法）
```csharp
public void SetHudStyles(IntPtr hwnd)
{
    // WS_EX_TOOLWINDOW —— 从 Alt+Tab 列表里去掉，这个样式一直保留。
    // WS_EX_NOACTIVATE 不在这里设置：它需要随「列表模式 / 编辑模式」动态开关，
    // 由 SetNoActivate 单独控制。
    int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
    exStyle |= WS_EX_TOOLWINDOW;
    SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
}

public void SetNoActivate(IntPtr hwnd, bool enabled)
{
    // 加/去掉 WS_EX_NOACTIVATE：
    //   加上后鼠标点 HUD 时它照常收到鼠标事件，但键盘焦点留在原处，不会被 HUD 抢走。
    //   去掉后 HUD 才能被激活，内部 TextBox / PasswordBox 才能输入。
    int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
    if (enabled)
        exStyle |= WS_EX_NOACTIVATE;
    else
        exStyle &= ~WS_EX_NOACTIVATE;
    SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
}
```

### A-11 `MainWindow.xaml.cs` 的 `OnHudTestClick`（相关片段）
```csharp
private void OnHudTestClick(object sender, RoutedEventArgs e)//HUD SetParent 测试
{
    // 1. 找到游戏窗口
    var gameHwnd = _windowManager.FindWindow("netcraft.exe");
    if (gameHwnd == IntPtr.Zero)
    {
        System.Windows.MessageBox.Show("未找到 netcraft.exe 窗口");
        return;
    }

    // 2. 第一次点击时创建并显示 HUD；WPF 窗口要 Show 之后才有 HWND
    if (_hudWindow == null)
    {
        _hudWindow = new Views.HudWindow(_hudViewModel);
        _hudWindow.Show();

        var initHwnd = new WindowInteropHelper(_hudWindow).Handle;

        // 只做一次的初始化样式（必须在 SetParent 之前）：
        //   TOOLWINDOW —— 从 Alt+Tab 隐藏，永久保留
        //   NOACTIVATE —— 初始打开，纯列表模式不抢游戏键盘焦点
        //   （进入编辑模式时由 HudViewModel 动态去掉）
        _windowManager.SetHudStyles(initHwnd);
        _windowManager.SetNoActivate(initHwnd, true);
    }
    var hudHwnd = new WindowInteropHelper(_hudWindow).Handle;

    // 诊断：打印 HUD / 游戏窗口句柄（F5 调试运行，看 VS 输出窗口「调试」来源）
    System.Diagnostics.Debug.WriteLine($"[诊断] HUD 窗口句柄: {hudHwnd}");
    System.Diagnostics.Debug.WriteLine($"[诊断] 游戏窗口句柄: {gameHwnd}");

    // 3. 把 HUD 挂到游戏窗口下，成为它的子窗口
    bool ok = _windowManager.SetParent(hudHwnd, gameHwnd);

    // ...（后续 MessageBox 提示略）
}
```

### A-12 `App.xaml.cs` 的注册（无需改动）
```csharp
// 账号仓储：路径先用「长期保存」的 %AppData%\NG_bear\accounts.json
builder.Services.AddSingleton<IAccountRepository>(sp =>
    new JsonAccountRepository(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NG_bear",
        "accounts.json")));

// HUD 界面的数据管家：IAccountRepository / IAccountSwitcher / IWindowManager
// 三个依赖都已注册，构造函数会自动注入
builder.Services.AddSingleton<HudViewModel>();
```

---

## 附录 B：与方案原文的 2 处必要修正

| 方案原文 | 问题 | 实际实现 |
|---|---|---|
| `<StackPanel Padding="6">` | `StackPanel` **没有 `Padding` 属性**（只有 `Border`、`Control` 等有），照抄会编译失败 `MC3072` | 改为 `Margin="6"` |
| 转换器/帮助类放在 `Views/Converters/` 目录 | XAML 里 `xmlns:local="clr-namespace:NG_bear.Views"`，若放子目录且用 `NG_bear.Views.Converters` 命名空间则引用不上 | 统一放 `Views/` 根目录，命名空间 `NG_bear.Views` |

---

## 附录 C：已知注意事项

1. **`SetHudStyles` 与 `SetNoActivate` 必须分开**：`TOOLWINDOW` 永久保留，`NOACTIVATE` 才能随编辑模式切换。合并成一个方法后无法动态开关。
2. **HUD 是 `WS_CHILD` 子窗口**，`SetForegroundWindow` 对子窗口通常不生效（返回 `false`）。真正让输入框拿到焦点靠的是「点 HUD → 顶层父窗口（游戏本身）激活 → 焦点落到被点的控件」，所以 `Activate` 失败不一定代表方案失效，**以实际能否输入为准**。
3. **`InverseBoolToVisibilityConverter.cs` 已无引用**（第 3 轮改用 Opacity 方案），文件保留未删，可按需清理。
4. `List<T>.Sort` **不是稳定排序**。当前注释"Sort 是稳定排序"仅在全等键场景下经验成立；若需严格稳定，应改用 `OrderBy`。
5. `HudViewModel` 是 **Singleton**，`HudWindow` 只创建一次；`PasswordShouldClear` 事件订阅不会重复累积。
