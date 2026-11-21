using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 热键服务：边沿触发（按一下只回调一次）、组合键需全部按住、门控拒绝后需松开重按。
    /// 用假按键状态直接驱动 PollOnce，不依赖真实键盘或消息循环。
    /// </summary>
    public class HotkeyServiceTests
    {
        private sealed class FakeKeyboard
        {
            private readonly HashSet<int> _down = new();

            public void Press(params int[] keys)
            {
                foreach (int key in keys) _down.Add(key);
            }

            public void Release(params int[] keys)
            {
                foreach (int key in keys) _down.Remove(key);
            }

            public bool IsDown(int key) => _down.Contains(key);
        }

        [Fact]
        public void KeyPress_TriggersOncePerPress()
        {
            var keyboard = new FakeKeyboard();
            using var service = new HotkeyService(keyboard.IsDown);
            int presses = 0;
            service.Register(new[] { VirtualKeys.F9 }, () => presses++);

            keyboard.Press(VirtualKeys.F9);
            service.PollOnce();
            service.PollOnce();          // 仍按住，不应重复触发
            Assert.Equal(1, presses);

            keyboard.Release(VirtualKeys.F9);
            service.PollOnce();
            keyboard.Press(VirtualKeys.F9);
            service.PollOnce();
            Assert.Equal(2, presses);
        }

        [Fact]
        public void Combo_RequiresAllKeysHeld()
        {
            var keyboard = new FakeKeyboard();
            using var service = new HotkeyService(keyboard.IsDown);
            int presses = 0;
            service.Register(
                new[] { VirtualKeys.Control, VirtualKeys.Shift, VirtualKeys.D },
                () => presses++);

            keyboard.Press(VirtualKeys.Control, VirtualKeys.Shift);
            service.PollOnce();
            Assert.Equal(0, presses);    // 缺 D

            keyboard.Press(VirtualKeys.D);
            service.PollOnce();
            Assert.Equal(1, presses);
        }

        [Fact]
        public void CanHandleFalse_BlocksAndRequiresRelease()
        {
            var keyboard = new FakeKeyboard();
            using var service = new HotkeyService(keyboard.IsDown);
            bool allowed = false;
            int presses = 0;
            service.Register(new[] { VirtualKeys.F9 }, () => presses++, () => allowed);

            keyboard.Press(VirtualKeys.F9);
            service.PollOnce();          // 门控拒绝
            Assert.Equal(0, presses);

            allowed = true;
            service.PollOnce();          // 仍按住：不能补触发
            Assert.Equal(0, presses);

            keyboard.Release(VirtualKeys.F9);
            service.PollOnce();
            keyboard.Press(VirtualKeys.F9);
            service.PollOnce();
            Assert.Equal(1, presses);
        }

        [Fact]
        public void Unregister_StopsTriggering()
        {
            var keyboard = new FakeKeyboard();
            using var service = new HotkeyService(keyboard.IsDown);
            int presses = 0;
            IDisposable registration = service.Register(new[] { VirtualKeys.F9 }, () => presses++);

            registration.Dispose();

            keyboard.Press(VirtualKeys.F9);
            service.PollOnce();
            Assert.Equal(0, presses);
        }

        [Fact]
        public void CallbackException_DoesNotBreakOtherHotkeys()
        {
            var keyboard = new FakeKeyboard();
            using var service = new HotkeyService(keyboard.IsDown);
            int secondPresses = 0;
            service.Register(new[] { VirtualKeys.F6 }, () => throw new InvalidOperationException("坏了"));
            service.Register(new[] { VirtualKeys.F9 }, () => secondPresses++);

            keyboard.Press(VirtualKeys.F6, VirtualKeys.F9);
            service.PollOnce();

            Assert.Equal(1, secondPresses);
        }

        [Fact]
        public void Dispose_StopsPolling()
        {
            var keyboard = new FakeKeyboard();
            var service = new HotkeyService(keyboard.IsDown);
            int presses = 0;
            service.Register(new[] { VirtualKeys.F9 }, () => presses++);

            service.Dispose();
            keyboard.Press(VirtualKeys.F9);
            service.PollOnce();

            Assert.Equal(0, presses);
        }
    }
}
