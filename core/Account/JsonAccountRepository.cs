using NG_bear.core.Platform;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Account
{
    // 只做一件事：把账号列表读写到指定路径的文件。
    // 路径由外部决定（在 DI 注册时算好传进来），这个类不关心路径从哪来。
    //
    // 读写统一走 DataStore：原子保存 + 读取失败隔离。
    // 以前 File.WriteAllText + catch 返回空列表，会在文件半截 / 被占用时把「空列表」写回，
    // 导致账号和密码被静默清空；现在失败会保留旧数据、损坏文件另存为 .corrupt-*。
    public class JsonAccountRepository : IAccountRepository
    {
        private readonly DataStore<List<Account>> _store;

        public JsonAccountRepository(string filePath)
        {
            _store = new DataStore<List<Account>>(filePath);
        }

        public List<Account> Load()
        {
            // 允许用户/外部工具直接改文件：每次读取前从磁盘刷新一次，失败时 DataStore 保留上一次的好数据
            _store.Load(quarantineOnError: false);

            var accounts = _store.Value;
            if (accounts == null) return new List<Account>();

            // 过滤掉列表里的 null 脏数据（JSON 里出现 null 元素时会这样）。
            // 用 LINQ 的 OrderBy（稳定排序），老数据 Order 全为 0 时保持原有顺序。
            return accounts.Where(a => a != null).OrderBy(a => a.Order).ToList();
        }

        public void Save(List<Account> accounts)
        {
            _store.Save(accounts);
        }
    }
}
