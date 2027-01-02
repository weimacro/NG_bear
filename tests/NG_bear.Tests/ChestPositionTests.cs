using NG_bear.core.Plugins;
using System;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>插件箱子位置汇聚服务。</summary>
    public class ChestPositionTests
    {
        [Fact]
        public void Publish_ThenTryGetLatest_ReturnsFreshSample()
        {
            var service = new ChestPositionService();
            long now = Environment.TickCount64;

            service.Publish(new ChestPositionSample(18528, 6721, 6435, 8, now));

            Assert.True(service.TryGetLatest(now + 100, out ChestPositionSample sample));
            Assert.Equal(18528, sample.ProcessId);
            Assert.Equal(6721, sample.X);
            Assert.Equal(6435, sample.Y);
            Assert.Equal(8, sample.Z);
        }

        [Fact]
        public void TryGet_ExpiredSample_ReturnsFalse()
        {
            var service = new ChestPositionService();
            long now = Environment.TickCount64;

            service.Publish(new ChestPositionSample(18528, 6721, 6435, 8, now));

            Assert.False(service.TryGet(18528, now + 10_000, out _));
            Assert.False(service.TryGetLatest(now + 10_000, out _));
        }

        [Fact]
        public void ReRegisterSource_AfterStopAndGameRestart_RestoresWarehouseMode()
        {
            var service = new ChestPositionService();
            service.RegisterSource(40956);
            Assert.True(service.HasActiveSource);

            // 辅助停止 / 旧游戏退出
            service.UnregisterSource(40956);
            Assert.False(service.HasActiveSource);

            // 新游戏进程重新注入插件后必须再次登记来源
            service.RegisterSource(30064);
            Assert.True(service.HasActiveSource);
            service.UnregisterSource(30064);
            Assert.False(service.HasActiveSource);
        }

        [Fact]
        public void ClearLatest_RemovesOldChestSample_SoNextChestMustWaitForNewCoordinate()
        {
            var service = new ChestPositionService();
            long now = Environment.TickCount64;
            service.Publish(new ChestPositionSample(30064, 6721, 6430, 8, now));

            // 旧箱子关闭：清掉最新坐标，新箱子打开时不能直接复用旧坐标
            service.ClearLatest();
            Assert.False(service.TryGetLatest(now + 100, out _));

            service.Publish(new ChestPositionSample(30064, 6722, 6431, 8, now + 200));
            Assert.True(service.TryGetLatest(now + 300, out ChestPositionSample sample));
            Assert.Equal(6722, sample.X);
            Assert.Equal(6431, sample.Y);
        }

        [Fact]
        public void Clear_RemovesSample()
        {
            var service = new ChestPositionService();
            long now = Environment.TickCount64;

            service.Publish(new ChestPositionSample(18528, 6721, 6435, 8, now));
            service.Clear(18528);

            Assert.False(service.TryGetLatest(now, out _));
        }
    }
}
