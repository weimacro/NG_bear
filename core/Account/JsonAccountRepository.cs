using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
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

                // 过滤掉列表里的 null 脏数据（JSON 里出现 null 元素时会这样）
                list = list.Where(a => a != null).ToList();

                // 按 Order 排序。
                // List<T>.Sort 是内省排序，不保证稳定；
                // 这里用 LINQ 的 OrderBy（稳定排序），老数据 Order 全为 0 时保持原有顺序。
                return list.OrderBy(a => a.Order).ToList();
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

                // WriteIndented = true 让 JSON 好看一点，方便手动查看；
                // Encoder 换成宽松模式，中文原样写出而不是 \uXXXX 转义
                string json = JsonSerializer.Serialize(accounts, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

                File.WriteAllText(_filePath, json);
            }
            catch
            {
                // 写失败（没有写权限、磁盘满等）：不让程序崩溃
            }
        }
    }
}
