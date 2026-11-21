using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 平台层持久化：原子写、损坏文件隔离、读取失败不清空数据。
    /// 这些是「账号被静默清空」类事故的防线，必须由测试锁住。
    /// </summary>
    public class DataStoreTests : IDisposable
    {
        private readonly string _dir =
            Path.Combine(Path.GetTempPath(), "ngbear_tests_" + Guid.NewGuid().ToString("N"));

        public DataStoreTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); }
            catch { /* 测试清理失败不影响断言 */ }
        }

        private string PathOf(string name) => Path.Combine(_dir, name);

        private sealed class Item
        {
            public string Name { get; set; } = "";
            public int Order { get; set; }
        }

        [Fact]
        public void SaveThenLoad_RoundTrips()
        {
            string path = PathOf("items.json");
            var items = new List<Item> { new() { Name = "账号", Order = 1 } };

            Assert.True(JsonFile.Save(path, items, out string? raw, out string? error), error);
            Assert.False(string.IsNullOrEmpty(raw));

            var loaded = JsonFile.Load<List<Item>>(path, out _, out error);
            Assert.Null(error);
            Assert.NotNull(loaded);
            Assert.Single(loaded!);
            Assert.Equal("账号", loaded![0].Name);
            Assert.Equal(1, loaded[0].Order);
        }

        [Fact]
        public void Save_LeavesNoTemporaryFile()
        {
            string path = PathOf("items.json");
            Assert.True(JsonFile.Save(path, new List<Item>(), out _, out _));

            Assert.False(File.Exists(path + ".tmp"));
            Assert.True(File.Exists(path));
        }

        [Fact]
        public void Load_CorruptFile_ReturnsErrorWithoutThrowing()
        {
            string path = PathOf("broken.json");
            File.WriteAllText(path, "{ 这不是合法 JSON ");

            var value = JsonFile.Load<List<Item>>(path, out _, out string? error);

            Assert.Null(value);
            Assert.NotNull(error);
            Assert.True(File.Exists(path)); // 读取不删原文件
        }

        [Fact]
        public void DataStore_CorruptFile_QuarantinesAndKeepsOldValue()
        {
            string path = PathOf("accounts.json");
            File.WriteAllText(path, "not json at all");

            var store = new DataStore<List<Item>>(path);

            Assert.True(store.LoadFailed);
            Assert.Null(store.Value);
            Assert.False(File.Exists(path));

            string[] backups = Directory.GetFiles(_dir, "accounts.json.corrupt-*");
            Assert.Single(backups);

            store.Dispose();
        }

        [Fact]
        public void DataStore_SaveUpdatesValueAndFile()
        {
            string path = PathOf("layout.json");
            var store = new DataStore<Dictionary<string, int>>(path);

            Assert.True(store.Save(new Dictionary<string, int> { ["a"] = 1 }));
            Assert.NotNull(store.Value);
            Assert.Equal(1, store.Value!["a"]);

            var reloaded = new DataStore<Dictionary<string, int>>(path);
            Assert.NotNull(reloaded.Value);
            Assert.Equal(1, reloaded.Value!["a"]);

            store.Dispose();
            reloaded.Dispose();
        }

        [Fact]
        public void DataStore_DoesNotOverwriteCorruptContentWithEmpty()
        {
            // 模拟旧事故：读取失败后写回空列表会把账号清空。
            // 现在读取失败会先隔离坏文件，空值只存在于内存，不会覆盖磁盘上的原始内容。
            string path = PathOf("accounts.json");
            const string original = "{ \"半截\": ";
            File.WriteAllText(path, original);

            var store = new DataStore<List<Item>>(path);

            string backup = Directory.GetFiles(_dir, "accounts.json.corrupt-*").Single();
            Assert.Equal(original, File.ReadAllText(backup));

            // 即使随后保存空列表，也只是产生一份新的合法文件，原始备份仍然可恢复
            Assert.True(store.Save(new List<Item>()));
            Assert.Equal(original, File.ReadAllText(backup));

            store.Dispose();
        }
    }
}
