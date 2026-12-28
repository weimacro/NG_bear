using NG_bear.core.Logging;
using NG_bear.core.Scripting;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 脚本模型 / 清单 / 仓储：锁住「脚本文件格式稳定、示例只生成一次、改名不丢文件」。
    /// 执行器涉及真实取帧与输入，不在这里跑。
    /// </summary>
    public class ScriptModelTests : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "ngbear_scripts_" + Guid.NewGuid().ToString("N"));

        public ScriptModelTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch { /* 测试清理失败不影响断言 */ }
        }

        [Fact]
        public void Roi_RoundTrips()
        {
            var roi = new ScriptRoi(0.4f, 0.4f, 0.2f, 0.22f);

            Assert.True(ScriptRoi.TryParse(roi.ToString(), out ScriptRoi parsed));
            Assert.Equal(roi.X, parsed.X, 3);
            Assert.Equal(roi.Y, parsed.Y, 3);
            Assert.Equal(roi.Width, parsed.Width, 3);
            Assert.Equal(roi.Height, parsed.Height, 3);
        }

        [Fact]
        public void Roi_RejectsInvalidText()
        {
            Assert.False(ScriptRoi.TryParse("", out _));
            Assert.False(ScriptRoi.TryParse("0.1,0.2", out _));
            Assert.False(ScriptRoi.TryParse("0.1,0.2,0,0.3", out _));
            Assert.False(ScriptRoi.TryParse("a,b,c,d", out _));
        }

        [Fact]
        public void Catalog_ConditionalBlocks_GetDefaultCondition()
        {
            ScriptNode waitUntil = ScriptCatalog.CreateBlock(ScriptCatalog.WaitUntil);

            Assert.NotNull(waitUntil.Condition);
            Assert.Equal(ScriptCatalog.TemplateCondition, waitUntil.Condition!.Kind);
            Assert.Equal("20000", waitUntil.Get("timeoutMs"));
            Assert.Equal("fail", waitUntil.Get("onTimeout"));
        }

        [Fact]
        public void Catalog_EveryBlockHasTitleAndSummary()
        {
            foreach (ScriptBlockSpec spec in ScriptCatalog.Blocks)
            {
                ScriptNode node = ScriptCatalog.CreateBlock(spec.Kind);

                Assert.False(string.IsNullOrWhiteSpace(ScriptCatalog.BlockTitle(spec.Kind)));
                Assert.False(string.IsNullOrWhiteSpace(ScriptCatalog.Describe(node)), spec.Kind);

                if (spec.HasCondition)
                    Assert.NotNull(node.Condition);
            }
        }

        [Fact]
        public void Store_SeedsExampleOnlyOnce()
        {
            var store = new ScriptStore(_root, new NullLogService());

            var first = store.LoadAll();
            Assert.Single(first);
            Assert.Contains(first, d => d.Blocks.Count > 0);
            Assert.True(File.Exists(Path.Combine(_root, ".seeded")));

            var second = new ScriptStore(_root, new NullLogService()).LoadAll();
            Assert.Single(second);
        }

        [Fact]
        public void Store_SaveAndLoad_RoundTripsBlocks()
        {
            var store = new ScriptStore(_root, new NullLogService());
            ScriptDocument document = ScriptStore.CreateEmpty("测试脚本");

            ScriptNode loop = ScriptCatalog.CreateBlock(ScriptCatalog.Loop);
            loop.Children.Add(ScriptCatalog.CreateBlock(ScriptCatalog.Wait));
            document.Blocks.Add(loop);

            Assert.True(store.Save(document, out string? error), error);

            var loaded = new ScriptStore(_root, new NullLogService()).LoadAll();
            ScriptDocument? reloaded = loaded.FirstOrDefault(d => d.Name == "测试脚本");

            Assert.NotNull(reloaded);
            Assert.Single(reloaded!.Blocks);
            Assert.Equal(ScriptCatalog.Loop, reloaded.Blocks[0].Kind);
            Assert.Single(reloaded.Blocks[0].Children);
            Assert.Equal(ScriptCatalog.Wait, reloaded.Blocks[0].Children[0].Kind);
        }

        [Fact]
        public void Store_Rename_MovesFileAndKeepsContent()
        {
            var store = new ScriptStore(_root, new NullLogService());
            ScriptDocument document = ScriptStore.CreateEmpty("旧名字");
            document.Blocks.Add(ScriptCatalog.CreateBlock(ScriptCatalog.Wait));

            Assert.True(store.Save(document, out _));
            Assert.True(File.Exists(Path.Combine(_root, "旧名字.json")));

            document.Name = "新名字";
            Assert.True(store.Save(document, out _));

            Assert.False(File.Exists(Path.Combine(_root, "旧名字.json")));
            Assert.True(File.Exists(Path.Combine(_root, "新名字.json")));

            // 反复保存同一份脚本不会再生出「(2)」「(3)」
            Assert.True(store.Save(document, out _));
            Assert.Single(Directory.GetFiles(_root, "*.json"));
        }

        [Fact]
        public void Sample_UsesPrayerFlowBlocks()
        {
            ScriptDocument sample = ScriptSample.CreateFishingSample();

            Assert.True(sample.Blocks.Count >= 6);
            Assert.Contains(sample.Blocks, b => b.Kind == ScriptCatalog.Mouse);
            Assert.Contains(sample.Blocks, b => b.Kind == ScriptCatalog.Baseline);
            Assert.Contains(sample.Blocks, b => b.Kind == ScriptCatalog.Loop);

            // 循环里要有「红竿松手」的条件分支，否则收杆逻辑等于没写
            ScriptNode loop = sample.Blocks.First(b => b.Kind == ScriptCatalog.Loop);
            Assert.Contains(loop.Children, b => b.Kind == ScriptCatalog.If);
            Assert.Equal("收杆耗时", loop.Get("resultVar"));
        }

        [Fact]
        public void Compare_FollowsOperator()
        {
            Assert.True(ScriptVision.Compare(2, "gt", 1));
            Assert.False(ScriptVision.Compare(1, "gt", 1));
            Assert.True(ScriptVision.Compare(1, "gte", 1));
            Assert.True(ScriptVision.Compare(0, "lt", 1));
            Assert.True(ScriptVision.Compare(1, "lte", 1));
            Assert.False(ScriptVision.Compare(1, "unknown", 0));
        }

        private sealed class NullLogService : ILogService
        {
            public ObservableCollection<LogEntry> Logs { get; } = new();

            public event Action? LogAdded
            {
                add { }
                remove { }
            }

            public void Log(LogLevel level, string module, string message) { }

            public void Info(string module, string message) { }

            public void Action(string module, string message) { }

            public void Warning(string module, string message) { }

            public void Error(string module, string message) { }

            public void Detail(string module, string message) { }
        }
    }
}
