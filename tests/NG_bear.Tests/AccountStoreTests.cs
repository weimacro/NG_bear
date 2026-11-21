using NG_bear.core.Account;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 账号数据唯一入口：增删改会写盘并触发变更通知、删除后 Order 连续、改密码支持「不改 / 清空」两种语义。
    /// </summary>
    public class AccountStoreTests
    {
        [Fact]
        public void Add_AppendsAndNotifies()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            int changes = 0;
            store.Changed += () => changes++;

            Account created = store.Add("主号", "user1", "pass1");

            Assert.Equal(1, changes);
            Assert.Single(store.Accounts);
            Assert.Equal("user1", created.AccountName);
            Assert.Equal(0, created.Order);
            Assert.Single(repository.Saved);
        }

        [Fact]
        public void Update_PasswordNull_KeepsOldPassword()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            Account account = store.Add("", "user1", "old");

            Assert.True(store.Update(account.Id, "备注", "user2"));
            Assert.Equal("old", store.Find(account.Id)!.Password);
            Assert.Equal("备注", store.Find(account.Id)!.DisplayName);
        }

        [Fact]
        public void Update_PasswordEmpty_ClearsPassword()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            Account account = store.Add("", "user1", "old");

            Assert.True(store.Update(account.Id, "", "user1", password: ""));
            Assert.Equal("", store.Find(account.Id)!.Password);
        }

        [Fact]
        public void ClearPassword_Works()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            Account account = store.Add("", "user1", "old");

            Assert.True(store.ClearPassword(account.Id));
            Assert.Equal("", store.Find(account.Id)!.Password);
        }

        [Fact]
        public void Delete_RemovesAndRenumbersOrder()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            Account a = store.Add("A", "a", "");
            Account b = store.Add("B", "b", "");
            Account c = store.Add("C", "c", "");

            Assert.True(store.Delete(b.Id));

            Assert.Equal(new[] { a.Id, c.Id }, store.Accounts.Select(x => x.Id));
            Assert.Equal(new[] { 0, 1 }, store.Accounts.Select(x => x.Order));
        }

        [Fact]
        public void Reorder_AppliesGivenOrder()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            Account a = store.Add("A", "a", "");
            Account b = store.Add("B", "b", "");

            store.Reorder(new[] { b.Id, a.Id });

            Assert.Equal(new[] { b.Id, a.Id }, store.Accounts.Select(x => x.Id));
        }

        [Fact]
        public void Reload_PicksUpExternalChanges()
        {
            var repository = new InMemoryRepository();
            var store = new AccountStore(repository);
            store.Add("A", "a", "");

            repository.Saved = new List<Account>
            {
                new() { AccountName = "外部账号", Order = 0 },
            };
            store.Reload();

            Assert.Single(store.Accounts);
            Assert.Equal("外部账号", store.Accounts[0].AccountName);
        }

        private sealed class InMemoryRepository : IAccountRepository
        {
            public List<Account> Saved { get; set; } = new();

            public List<Account> Load() => Saved.ToList();

            public void Save(List<Account> accounts) => Saved = accounts.ToList();
        }
    }
}
