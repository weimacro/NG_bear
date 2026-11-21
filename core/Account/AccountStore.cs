using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Account
{
    /// <summary>
    /// 账号数据的唯一业务入口：缓存 + 增删改查 + 写盘 + 变更通知。
    ///
    /// 以前 HUD 账号面板和主界面「账号管理」页各写一套「Load → 改 → Save」，
    /// 两边改动互不通知（在主页改完，HUD 要重启才看得到）。现在两边都只和本类打交道：
    /// 任何一处修改都会写盘并触发 <see cref="Changed"/>，另一处自动重载。
    /// </summary>
    public sealed class AccountStore
    {
        private readonly IAccountRepository _repository;
        private readonly object _lock = new();
        private List<Account> _accounts = new();

        public AccountStore(IAccountRepository repository)
        {
            _repository = repository;
            Reload();
        }

        /// <summary>账号列表变化（增删改 / 排序 / 外部重载）后触发。</summary>
        public event Action? Changed;

        /// <summary>当前账号列表的只读快照（元素是共享引用，改字段请走 Update）。</summary>
        public IReadOnlyList<Account> Accounts
        {
            get { lock (_lock) return _accounts; }
        }

        public Account? Find(Guid id)
        {
            lock (_lock) return _accounts.FirstOrDefault(a => a.Id == id);
        }

        /// <summary>从文件重新读取（外部改了 accounts.json 时用）。</summary>
        public void Reload()
        {
            List<Account> loaded;
            lock (_lock)
            {
                loaded = _repository.Load() ?? new List<Account>();
                _accounts = loaded.Where(a => a != null).OrderBy(a => a.Order).ToList();
            }

            Changed?.Invoke();
        }

        /// <summary>新建账号，追加到末尾。</summary>
        public Account Add(string displayName, string accountName, string password)
        {
            string name = (accountName ?? "").Trim();
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("账号不能为空", nameof(accountName));

            Account created;
            lock (_lock)
            {
                created = new Account
                {
                    DisplayName = displayName ?? "",
                    AccountName = name,
                    Password = password ?? "",
                    Order = _accounts.Count == 0 ? 0 : _accounts.Max(a => a.Order) + 1,
                };
                _accounts = _accounts.Append(created).ToList();
                PersistLocked();
            }

            Changed?.Invoke();
            return created;
        }

        /// <summary>
        /// 更新账号字段。password 传 null 表示不改密码；传 "" 表示清空密码。
        /// </summary>
        public bool Update(Guid id, string displayName, string accountName,
            string? password = null)
        {
            bool changed;
            lock (_lock)
            {
                Account? target = _accounts.FirstOrDefault(a => a.Id == id);
                if (target == null) return false;

                target.DisplayName = displayName ?? "";
                target.AccountName = (accountName ?? "").Trim();
                if (password != null) target.Password = password;

                _accounts = _accounts.OrderBy(a => a.Order).ToList();
                PersistLocked();
                changed = true;
            }

            if (changed) Changed?.Invoke();
            return changed;
        }

        /// <summary>清空密码（改密前的二次确认由界面负责）。</summary>
        public bool ClearPassword(Guid id)
        {
            bool changed;
            lock (_lock)
            {
                Account? target = _accounts.FirstOrDefault(a => a.Id == id);
                if (target == null) return false;

                target.Password = "";
                PersistLocked();
                changed = true;
            }

            if (changed) Changed?.Invoke();
            return changed;
        }

        /// <summary>删除账号并重排 Order。</summary>
        public bool Delete(Guid id)
        {
            bool changed;
            lock (_lock)
            {
                Account? target = _accounts.FirstOrDefault(a => a.Id == id);
                if (target == null) return false;

                _accounts = _accounts.Where(a => a.Id != id).ToList();
                RenumberLocked();
                PersistLocked();
                changed = true;
            }

            if (changed) Changed?.Invoke();
            return changed;
        }

        /// <summary>按给定 Id 顺序重排（拖动排序结束后调用）。</summary>
        public void Reorder(IEnumerable<Guid> orderedIds)
        {
            var order = orderedIds.ToList();
            lock (_lock)
            {
                for (int i = 0; i < order.Count; i++)
                {
                    Account? target = _accounts.FirstOrDefault(a => a.Id == order[i]);
                    if (target != null) target.Order = i;
                }

                _accounts = _accounts.OrderBy(a => a.Order).ToList();
                PersistLocked();
            }

            Changed?.Invoke();
        }

        private void RenumberLocked()
        {
            for (int i = 0; i < _accounts.Count; i++)
                _accounts[i].Order = i;
        }

        private void PersistLocked()
        {
            _repository.Save(_accounts.ToList());
        }
    }
}
