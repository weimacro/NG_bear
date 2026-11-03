using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NG_bear.core.Account;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace NG_bear.ViewModels
{
    /// <summary>
    /// 主窗口「账号管理」页的数据管家。
    ///
    /// 和 HUD 里的账号列表互不相干：HUD 跟随登录界面显隐，这里是常驻管理入口。
    /// 两者都直接读写同一个 IAccountRepository，改动会在下次进入页面 / 重启 HUD 时生效。
    /// </summary>
    public partial class AccountManagerViewModel : ObservableObject
    {
        private readonly IAccountRepository _repository;
        private readonly IAccountSwitcher _switcher;

        public AccountManagerViewModel(IAccountRepository repository, IAccountSwitcher switcher)
        {
            _repository = repository;
            _switcher = switcher;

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

            var all = _repository.Load();

            if (IsAddingNew)
            {
                int maxOrder = all.Count > 0 ? all.Max(a => a.Order) : -1;
                var account = new Account
                {
                    DisplayName = EditDisplayName,
                    AccountName = EditAccountName,
                    Password = EditPassword,
                    Order = maxOrder + 1
                };
                all.Add(account);
                _repository.Save(all);

                IsAddingNew = false;
                LoadAndSelect(account.Id);
                StatusMessage = "已新建账号";
                return;
            }

            var selected = SelectedAccount;
            if (selected == null)
            {
                StatusMessage = "没有选中的账号";
                return;
            }

            var target = all.FirstOrDefault(a => a != null && a.Id == selected.Raw.Id);
            if (target == null)
            {
                StatusMessage = "账号已不存在，请刷新列表";
                return;
            }

            target.DisplayName = EditDisplayName;
            target.AccountName = EditAccountName;
            target.Password = EditPassword;
            _repository.Save(all);

            selected.Refresh();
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

            var id = selected.Raw.Id;
            var all = _repository.Load();
            var target = all.FirstOrDefault(a => a != null && a.Id == id);
            if (target != null)
            {
                all.Remove(target);
                // 重新编号 Order，保持连续
                for (int i = 0; i < all.Count; i++) all[i].Order = i;
                _repository.Save(all);
            }

            int index = Accounts.IndexOf(selected);
            Accounts.Remove(selected);

            var next = Accounts.Count == 0
                ? null
                : Accounts[Math.Min(index, Accounts.Count - 1)];

            SelectedAccount = next;
            if (next == null)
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
            StatusMessage = $"正在切换 {name}（会激活游戏窗口，但不再锁定鼠标）…";

            bool ok = await Task.Run(() => _switcher.SwitchTo(account));
            StatusMessage = ok
                ? $"已切换到 {name}"
                : $"切换 {name} 失败，详见日志";
        }

        // ========== 私有方法 ==========

        private void ReloadAccounts()
        {
            Accounts.Clear();
            foreach (var account in _repository.Load())
                Accounts.Add(new AccountViewModel(account, _ => { }));
        }

        private void LoadAndSelect(Guid id)
        {
            ReloadAccounts();
            SelectedAccount = Accounts.FirstOrDefault(a => a.Raw.Id == id);
        }

        private void LoadFields(AccountViewModel account)
        {
            EditDisplayName = account.Raw.DisplayName;
            EditAccountName = account.Raw.AccountName;
            EditPassword = account.Raw.Password;
        }
    }
}
