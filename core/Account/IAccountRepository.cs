using System.Collections.Generic;

namespace NG_bear.core.Account
{
    public interface IAccountRepository
    {
        // 读取所有账号
        List<Account> Load();

        // 保存所有账号（覆盖式：传入的列表就是新的完整列表）
        void Save(List<Account> accounts);
    }
}
