using NG_bear.core.Plugins;
using NG_bear.ViewModels;
using System;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>插件相机视角汇聚与地图 HUD 回退规则。</summary>
    public class CameraViewTests
    {
        [Fact]
        public void Publish_ThenTryGet_ReturnsFreshSample()
        {
            var service = new CameraViewService();
            long now = Environment.TickCount64;

            service.Publish(new CameraViewSample(1234, 45.5, -3.2, 1, 2, 3, now));

            Assert.True(service.TryGet(1234, now + 100, out CameraViewSample sample));
            Assert.Equal(45.5, sample.YawDegrees);
            Assert.Equal(1234, sample.ProcessId);
        }

        [Fact]
        public void TryGet_ExpiredSample_ReturnsFalse()
        {
            var service = new CameraViewService();
            long now = Environment.TickCount64;

            service.Publish(new CameraViewSample(1234, 45.5, 0, 0, 0, 0, now));

            Assert.False(service.TryGet(1234, now + 10_000, out _));
        }

        [Fact]
        public void TryGetLatest_PicksNewestFreshSample()
        {
            var service = new CameraViewService();
            long now = Environment.TickCount64;

            service.Publish(new CameraViewSample(1, 10, 0, 0, 0, 0, now - 100));
            service.Publish(new CameraViewSample(2, 20, 0, 0, 0, 0, now));

            Assert.True(service.TryGetLatest(now, out CameraViewSample sample));
            Assert.Equal(2, sample.ProcessId);
            Assert.Equal(20, sample.YawDegrees);
        }

        [Fact]
        public void Clear_RemovesSampleAndRaisesChanged()
        {
            var service = new CameraViewService();
            long now = Environment.TickCount64;
            int changed = 0;
            service.Changed += () => changed++;

            service.Publish(new CameraViewSample(1, 10, 0, 0, 0, 0, now));
            service.Clear(1);

            Assert.False(service.TryGet(1, now, out _));
            Assert.Equal(2, changed);
        }

        [Fact]
        public void MapViewModel_CameraViewOverridesMovementDirectionAndFallsBack()
        {
            var vm = new MapViewModel { FacingAngle = 120 };

            Assert.Equal(120, vm.DisplayAngle);

            vm.SetCameraView(35);
            Assert.Equal(35, vm.DisplayAngle);

            vm.SetCameraView(null);
            Assert.Equal(120, vm.DisplayAngle);
        }
    }
}
