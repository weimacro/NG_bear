using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core;
using NG_bear.core.Account;
using NG_bear.core.Hud;
using NG_bear.core.Window;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace NG_bear.ViewModels
{
    /// <summary>
    /// 主窗口「账号管理」页的数据管家（表格模式）。
    ///
    /// 显示层只负责把 <see cref="Rows"/> 铺成表格；编辑、增删、切号都走这里，
    /// 账号数据统一由 <see cref="AccountStore"/> 读写，HUD 账号面板会同步刷新。
    /// </summary>
    public partial class AccountManagerViewModel : ObservableObject
    {
        private readonly AccountStore _accountStore;
        private readonly IAccountSwitcher _switcher;
        private readonly NotificationService _notificationService;
        private readonly IWindowManager _windowManager;

        public AccountManagerViewModel(
            AccountStore accountStore,
            IAccountSwitcher switcher,
            NotificationService notificationService,
            IWindowManager windowManager)
        {
            _accountStore = accountStore;
            _switcher = switcher;
            _notificationService = notificationService;
            _windowManager = windowManager;

            _accountStore.Changed += OnAccountStoreChanged;
            ReloadRows();
        }

        public ObservableCollection<AccountRowViewModel> Rows { get; } = new();

        [ObservableProperty]
        private bool isAdding;

        [ObservableProperty]
        private string newAccountName = "";

        [ObservableProperty]
        private string newPassword = "";

        [ObservableProperty]
        private string newDisplayName = "";

        [ObservableProperty]
        private string statusMessage = "双击表格行可编辑；勾选后可批量删除";

        public int SelectedCount => Rows.Count(r => r.IsSelected);

        public bool HasSelection => SelectedCount > 0;

        public string DeleteSelectedText =>
            SelectedCount > 0 ? $"删除选中（{SelectedCount}）" : "删除选中";

        public bool HasRows => Rows.Count > 0;

        [ObservableProperty]
        private bool isLaunchingMulti;

        public string MultiLaunchText =>
            IsLaunchingMulti
                ? "启动中…"
                : SelectedCount > 0 ? $"多开启动（{SelectedCount}）" : "多开启动";

        public bool CanMultiLaunch => HasSelection && !IsLaunchingMulti;

        partial void OnIsLaunchingMultiChanged(bool value)
        {
            OnPropertyChanged(nameof(MultiLaunchText));
            OnPropertyChanged(nameof(CanMultiLaunch));
        }

        /// <summary>页面层弹确认框；返回 true 才开始多开。</summary>
        public Func<int, bool>? MultiLaunchConfirmationRequested { get; set; }

        /// <summary>页面层弹确认框；返回 true 才真正删除。未设置时按取消处理。</summary>
        public Func<string, bool>? DeleteConfirmationRequested { get; set; }

        // ========== 行编辑 ==========

        /// <summary>双击进入编辑：同一时间只允许一行处于编辑态。</summary>
        public void BeginEdit(AccountRowViewModel row)
        {
            if (row.IsEditing) return;

            foreach (AccountRowViewModel other in Rows)
            {
                if (!other.IsEditing) continue;
                other.EndEdit();
            }

            CancelAdd();
            row.BeginEdit();
            StatusMessage = "编辑中：保存后写盘，取消恢复原内容";
        }

        public void SaveEdit(AccountRowViewModel row)
        {
            if (string.IsNullOrWhiteSpace(row.EditAccountName))
            {
                StatusMessage = "账号不能为空";
                return;
            }

            // 没点「清空密码」时传 null，保留原密码；点了才写入新值（可以为空）
            string? password = row.PasswordCleared ? row.EditPassword : null;
            if (!_accountStore.Update(
                    row.Raw.Id, row.EditDisplayName, row.EditAccountName, password))
            {
                StatusMessage = "账号已不存在，请刷新列表";
                return;
            }

            StatusMessage = "已保存";
        }

        public void CancelEdit(AccountRowViewModel row)
        {
            row.EndEdit();
            StatusMessage = "已取消修改";
        }

        /// <summary>确认清空后调用，密码编辑框才会出现。</summary>
        public void ClearPasswordForEdit(AccountRowViewModel row)
        {
            row.ClearPasswordForEdit();
            StatusMessage = "密码已清空，输入新密码后点「保存」";
        }

        // ========== 切换账号 ==========

        /// <summary>把指定行的账号填进游戏登录界面（后台输入，不抢焦点）。</summary>
        public async Task SwitchAsync(AccountRowViewModel row)
        {
            var account = row.Raw;
            var name = row.ListDisplayName;
            StatusMessage = $"正在填写 {name}（后台消息输入，不抢焦点）…";

            bool ok = await Task.Run(() => _switcher.SwitchTo(account));
            StatusMessage = ok
                ? $"已填写 {name}，请在游戏里点击登录"
                : BuildSwitchFailure(name);

            _notificationService.Show(StatusMessage);
        }

        private string BuildSwitchFailure(string name)
        {
            var reason = _switcher.LastFailureReason;
            if (string.IsNullOrWhiteSpace(reason))
                return $"填写 {name} 失败，详见日志";

            if (reason.Contains("输入框", StringComparison.Ordinal))
                return $"填写 {name} 失败：请先停在游戏登录界面";

            return $"填写 {name} 失败：{reason}";
        }

        // ========== 批量删除 ==========

        public void DeleteSelected()
        {
            var selected = Rows.Where(r => r.IsSelected).ToList();
            if (selected.Count == 0)
            {
                StatusMessage = "先勾选要删除的账号";
                return;
            }

            if (DeleteConfirmationRequested != null &&
                !DeleteConfirmationRequested(
                    $"确定删除选中的 {selected.Count} 个账号？此操作不可恢复。"))
            {
                return;
            }

            foreach (AccountRowViewModel row in selected)
                _accountStore.Delete(row.Raw.Id);

            StatusMessage = $"已删除 {selected.Count} 个账号";
        }

        // ========== 多开启动 ==========

        /// <summary>
        /// 为每个勾选的账号启动一个游戏客户端，并在窗口出现后依次切到前台填写账号。
        /// 客户端路径取自当前正在运行的游戏进程，避免再维护一份安装路径配置。
        /// </summary>
        public async Task MultiLaunchSelectedAsync()
        {
            if (IsLaunchingMulti) return;

            var accounts = Rows.Where(r => r.IsSelected).Select(r => r.Raw).ToList();
            if (accounts.Count == 0)
            {
                StatusMessage = "先勾选要打开的账号";
                return;
            }

            string? exePath = FindGameExecutablePath();
            if (exePath == null)
            {
                StatusMessage = "请先手动打开一个游戏窗口，多开启动需要从运行中的客户端获取安装路径";
                return;
            }

            if (MultiLaunchConfirmationRequested != null &&
                !MultiLaunchConfirmationRequested(accounts.Count))
            {
                return;
            }

            var knownWindows = new HashSet<IntPtr>(_windowManager.GetAllGameWindows());
            var startedAccounts = new List<Account>();
            IsLaunchingMulti = true;

            try
            {
                // 先把窗口都拉起来，尽量做到同时打开
                foreach (Account account in accounts)
                {
                    try
                    {
                        using Process? process = Process.Start(new ProcessStartInfo(exePath)
                        {
                            UseShellExecute = true,
                            WorkingDirectory = Path.GetDirectoryName(exePath)
                                ?? AppContext.BaseDirectory,
                        });

                        if (process != null)
                        {
                            startedAccounts.Add(account);
                        }
                        else
                        {
                            StatusMessage = $"启动失败：{DisplayNameOf(account)}";
                        }
                    }
                    catch (Exception ex)
                    {
                        StatusMessage = $"启动 {DisplayNameOf(account)} 失败：{ex.Message}";
                    }
                }

                if (startedAccounts.Count == 0)
                {
                    StatusMessage = "没有成功启动任何游戏窗口";
                    return;
                }

                // 再按出现顺序逐个填表：新窗口 → 前台 → 登录界面就绪后写入账号
                int index = 0;
                foreach (Account account in startedAccounts)
                {
                    index++;
                    StatusMessage = $"多开 {index}/{startedAccounts.Count}：等待窗口…";

                    IntPtr hwnd = await WaitForNewGameWindowAsync(
                        knownWindows, TimeSpan.FromSeconds(30));
                    if (hwnd == IntPtr.Zero)
                    {
                        StatusMessage = $"多开 {index}/{startedAccounts.Count}：窗口未出现，跳过";
                        continue;
                    }

                    knownWindows.Add(hwnd);
                    _windowManager.Activate(hwnd);
                    await Task.Delay(1500);

                    bool ok = await Task.Run(() => _switcher.SwitchTo(account));
                    StatusMessage = ok
                        ? $"多开 {index}/{startedAccounts.Count}：已填写 {DisplayNameOf(account)}"
                        : $"多开 {index}/{startedAccounts.Count}：窗口已打开，但填表失败";
                }

                StatusMessage = $"多开启动完成：{startedAccounts.Count} 个窗口";
            }
            finally
            {
                IsLaunchingMulti = false;
            }
        }

        private static string DisplayNameOf(Account account)
            => string.IsNullOrWhiteSpace(account.DisplayName)
                ? account.AccountName
                : account.DisplayName;

        /// <summary>从正在运行的游戏进程取客户端 exe 路径；没有运行中的客户端就返回 null。</summary>
        private static string? FindGameExecutablePath()
        {
            string processName = Path.GetFileNameWithoutExtension(GameProfile.ProcessName);
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                try
                {
                    string? path = process.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                        return path;
                }
                catch
                {
                    // 32/64 位不一致或权限不足时读不到路径，继续看下一个进程
                }
                finally
                {
                    process.Dispose();
                }
            }

            return null;
        }

        /// <summary>轮询等待一个不在已知集合里的新游戏窗口。</summary>
        private async Task<IntPtr> WaitForNewGameWindowAsync(
            HashSet<IntPtr> knownWindows, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                foreach (IntPtr hwnd in _windowManager.GetAllGameWindows())
                {
                    if (!knownWindows.Contains(hwnd))
                        return hwnd;
                }

                await Task.Delay(500);
            }

            return IntPtr.Zero;
        }

        // ========== 新增账号 ==========

        public void BeginAdd()
        {
            foreach (AccountRowViewModel row in Rows)
                row.EndEdit();

            NewAccountName = "";
            NewPassword = "";
            NewDisplayName = "";
            IsAdding = true;
            StatusMessage = "在底部输入账号、密码和备注后点「保存」";
        }

        public void CancelAdd()
        {
            if (!IsAdding) return;

            IsAdding = false;
            NewAccountName = "";
            NewPassword = "";
            NewDisplayName = "";
        }

        public void SaveNew()
        {
            if (string.IsNullOrWhiteSpace(NewAccountName))
            {
                StatusMessage = "账号不能为空";
                return;
            }

            _accountStore.Add(NewDisplayName, NewAccountName, NewPassword);
            IsAdding = false;
            NewAccountName = "";
            NewPassword = "";
            NewDisplayName = "";
            StatusMessage = "已添加账号";
        }

        // ========== 列表同步 ==========

        private void OnAccountStoreChanged()
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(ReloadRows));
                return;
            }

            ReloadRows();
        }

        private void ReloadRows()
        {
            foreach (AccountRowViewModel row in Rows)
                row.PropertyChanged -= OnRowPropertyChanged;

            Rows.Clear();
            foreach (Account account in _accountStore.Accounts)
            {
                var row = new AccountRowViewModel(account);
                row.PropertyChanged += OnRowPropertyChanged;
                Rows.Add(row);
            }

            OnPropertyChanged(nameof(HasRows));
            NotifySelectionChanged();
        }

        private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AccountRowViewModel.IsSelected))
                NotifySelectionChanged();
        }

        private void NotifySelectionChanged()
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(DeleteSelectedText));
            OnPropertyChanged(nameof(MultiLaunchText));
            OnPropertyChanged(nameof(CanMultiLaunch));
        }
    }
}
