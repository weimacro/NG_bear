using NG_bear.core.Window;
using System;
using System.Collections.Generic;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 启动时选择「最近打开的游戏窗口」：单开直接选、多开选最新、拿不到时间退化任意一个。
    /// </summary>
    public class GameWindowSelectorTests
    {
        private static (IntPtr, DateTime?) Window(int handle, DateTime? startedAt)
            => (new IntPtr(handle), startedAt);

        [Fact]
        public void EmptyList_ReturnsZero()
        {
            Assert.Equal(IntPtr.Zero,
                GameWindowSelector.PickMostRecent(Array.Empty<(IntPtr, DateTime?)>()));
        }

        [Fact]
        public void SingleWindow_IsSelected()
        {
            var windows = new List<(IntPtr, DateTime?)>
            {
                Window(11, new DateTime(2026, 1, 1, 8, 0, 0)),
            };

            Assert.Equal(new IntPtr(11), GameWindowSelector.PickMostRecent(windows));
        }

        [Fact]
        public void MultipleWindows_PicksMostRecentlyStarted()
        {
            var windows = new List<(IntPtr, DateTime?)>
            {
                Window(11, new DateTime(2026, 1, 1, 8, 0, 0)),
                Window(33, new DateTime(2026, 1, 1, 10, 30, 0)),   // 最新
                Window(22, new DateTime(2026, 1, 1, 9, 0, 0)),
            };

            Assert.Equal(new IntPtr(33), GameWindowSelector.PickMostRecent(windows));
        }

        [Fact]
        public void UnknownStartTimes_FallsBackToAnyWindow()
        {
            var windows = new List<(IntPtr, DateTime?)>
            {
                Window(11, null),
                Window(22, null),
                Window(33, null),
            };

            Assert.Equal(new IntPtr(11), GameWindowSelector.PickMostRecent(windows));
        }

        [Fact]
        public void MixedKnownAndUnknown_UsesTheLatestKnownOne()
        {
            var windows = new List<(IntPtr, DateTime?)>
            {
                Window(11, null),
                Window(22, new DateTime(2026, 1, 1, 9, 0, 0)),
                Window(33, new DateTime(2026, 1, 1, 8, 0, 0)),
            };

            Assert.Equal(new IntPtr(22), GameWindowSelector.PickMostRecent(windows));
        }

        [Fact]
        public void RequiresChoice_OnlyWhenMultipleWindows()
        {
            Assert.False(GameWindowSelector.RequiresChoice(0));
            Assert.False(GameWindowSelector.RequiresChoice(1));
            Assert.True(GameWindowSelector.RequiresChoice(2));
            Assert.True(GameWindowSelector.RequiresChoice(3));
        }

        [Fact]
        public void PickDefaultIndex_PrefersActiveInstance()
        {
            var windows = new[] { new IntPtr(11), new IntPtr(22), new IntPtr(33) };

            Assert.Equal(1, GameWindowSelector.PickDefaultIndex(windows, new IntPtr(22)));
        }

        [Fact]
        public void PickDefaultIndex_FallsBackToFirstWhenPreferredMissing()
        {
            var windows = new[] { new IntPtr(11), new IntPtr(22) };

            Assert.Equal(0, GameWindowSelector.PickDefaultIndex(windows, new IntPtr(99)));
            Assert.Equal(0, GameWindowSelector.PickDefaultIndex(windows, IntPtr.Zero));
        }

        [Fact]
        public void PickDefaultIndex_EmptyList_ReturnsMinusOne()
        {
            Assert.Equal(-1, GameWindowSelector.PickDefaultIndex(Array.Empty<IntPtr>(), new IntPtr(11)));
        }
    }
}
