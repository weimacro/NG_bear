using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Account;

namespace NG_bear.ViewModels
{
    /// <summary>
    /// 账号表格里的一行：显示字段直接读 <see cref="Raw"/>，
    /// 编辑字段只在进入编辑态时初始化，避免未保存的输入污染列表。
    /// </summary>
    public partial class AccountRowViewModel : ObservableObject
    {
        public AccountRowViewModel(Account account)
        {
            Raw = account;
        }

        public Account Raw { get; }

        public string AccountName => Raw.AccountName;

        public string ListDisplayName =>
            string.IsNullOrWhiteSpace(Raw.DisplayName) ? "—" : Raw.DisplayName;

        public string PasswordMask =>
            string.IsNullOrEmpty(Raw.Password) ? "—" : "••••••";

        public bool HasPassword => !string.IsNullOrEmpty(Raw.Password);

        [ObservableProperty]
        private bool isSelected;

        [ObservableProperty]
        private bool isEditing;

        [ObservableProperty]
        private string editAccountName = "";

        [ObservableProperty]
        private string editDisplayName = "";

        [ObservableProperty]
        private string editPassword = "";

        /// <summary>本次编辑是否已经执行过「清空密码」。</summary>
        [ObservableProperty]
        private bool passwordCleared;

        /// <summary>编辑态下是否存在未保存的修改</summary>
        public bool HasUnsavedChanges =>
            EditAccountName != Raw.AccountName ||
            EditDisplayName != Raw.DisplayName ||
            PasswordCleared ||
            !string.IsNullOrEmpty(EditPassword);

        public void BeginEdit()
        {
            EditAccountName = Raw.AccountName;
            EditDisplayName = Raw.DisplayName;
            EditPassword = "";
            PasswordCleared = false;
            IsEditing = true;
        }

        public void EndEdit()
        {
            IsEditing = false;
            PasswordCleared = false;
            EditPassword = "";
        }

        /// <summary>确认清空后调用：编辑框变为可输入的新密码，保存时才写盘。</summary>
        public void ClearPasswordForEdit()
        {
            EditPassword = "";
            PasswordCleared = true;
        }
    }
}
