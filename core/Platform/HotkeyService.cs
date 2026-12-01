using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 轮询式全局热键服务：单键 / 组合键统一在这里判定，边沿触发（按一下只回调一次）。
    ///
    /// 为什么不用 RegisterHotKey：游戏窗口长期占前台，RegisterHotKey 会抢走按键、改变游戏输入；
    /// 为什么不用低层键盘钩子做通用热键：钩子只服务「控制台打开期间吞键」这一特殊场景。
    /// 全项目只允许存在这一个热键轮询定时器（UI 线程，100ms）。
    /// </summary>
    public sealed class HotkeyService : IDisposable
    {
        public const int PollIntervalMs = 40;

        private readonly DispatcherTimer _timer;
        private readonly List<Binding> _bindings = new();
        private readonly Func<int, bool> _isKeyDown;
        private bool _disposed;

        /// <param name="isKeyDown">按键状态来源；测试可注入假实现，运行期用 GetAsyncKeyState。</param>
        public HotkeyService(Func<int, bool>? isKeyDown = null)
        {
            _isKeyDown = isKeyDown ?? (vk =>
            {
                short state = NativeMethods.GetAsyncKeyState(vk);
                // 高位 = 当前按住；低位 = 自上次查询以来按下过。
                // 40ms 轮询下，低位可以捕获两帧之间完成的短按，避免漏热键。
                return (state & 0x8000) != 0 || (state & 0x0001) != 0;
            });
            _timer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(PollIntervalMs),
            };
            _timer.Tick += (_, _) => PollOnce();
        }

        public void Start()
        {
            if (_disposed) return;
            _timer.Start();
        }

        public void Stop() => _timer.Stop();

        /// <summary>
        /// 注册一个热键。keys 全部按住才触发；canHandle 返回 false 时本次按键被忽略（需松开再按）。
        /// 返回值 Dispose 后注销。
        /// </summary>
        public IDisposable Register(int[] keys, Action onPressed, Func<bool>? canHandle = null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var binding = new Binding(keys, onPressed, canHandle);
            _bindings.Add(binding);
            return new Registration(this, binding);
        }

        /// <summary>执行一轮轮询；DispatcherTimer 每次 Tick 调用，测试可直接调用。</summary>
        public void PollOnce()
        {
            if (_disposed) return;
            // 同一轮里每个键只查询一次：GetAsyncKeyState 的低位查询即清除，
            // 多个绑定共用 Ctrl/Shift 时重复查询会丢掉短按锁存。
            var states = new Dictionary<int, bool>();

            // 快照：回调里可能注销自己 / 注册新热键
            foreach (Binding binding in _bindings.ToArray())
            {
                bool down = true;
                foreach (int key in binding.Keys)
                {
                    if (!states.TryGetValue(key, out bool keyDown))
                    {
                        keyDown = IsKeyDown(key);
                        states[key] = keyDown;
                    }

                    if (!keyDown)
                    {
                        down = false;
                        break;
                    }
                }

                bool pressed = down && !binding.WasDown;
                binding.WasDown = down;

                if (!pressed) continue;
                if (binding.CanHandle?.Invoke() == false) continue;

                try
                {
                    binding.OnPressed();
                }
                catch
                {
                    // 热键回调异常不能打断整个轮询
                }
            }
        }

        /// <summary>
        /// 告诉服务「这次按键已被别的路径处理过」（例如低层键盘钩子已经吞掉并处理了 F6），
        /// 把对应绑定标成「按住中」，必须松开再按才会再次触发。
        /// 用于轮询 + 钩子双通道共存时避免同一次按键触发两次。
        /// </summary>
        public void SuppressUntilRelease(int virtualKey)
        {
            if (_disposed) return;

            foreach (Binding binding in _bindings)
            {
                if (binding.Keys.Contains(virtualKey))
                    binding.WasDown = true;
            }
        }

        private bool IsKeyDown(int virtualKey) => _isKeyDown(virtualKey);

        private void Unregister(Binding binding) => _bindings.Remove(binding);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _bindings.Clear();
        }

        private sealed class Binding
        {
            public Binding(int[] keys, Action onPressed, Func<bool>? canHandle)
            {
                Keys = keys;
                OnPressed = onPressed;
                CanHandle = canHandle;
            }

            public int[] Keys { get; }
            public Action OnPressed { get; }
            public Func<bool>? CanHandle { get; }
            public bool WasDown { get; set; }
        }

        private sealed class Registration : IDisposable
        {
            private readonly HotkeyService _owner;
            private Binding? _binding;

            public Registration(HotkeyService owner, Binding binding)
            {
                _owner = owner;
                _binding = binding;
            }

            public void Dispose()
            {
                Binding? binding = _binding;
                if (binding == null) return;
                _binding = null;
                _owner.Unregister(binding);
            }
        }
    }
}
