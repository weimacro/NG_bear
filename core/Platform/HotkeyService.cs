using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using NG_bear.core.Logging;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 轮询式全局热键服务：单键 / 组合键统一在这里判定，边沿触发（按一下只回调一次）。
    ///
    /// 为什么不用 RegisterHotKey：游戏窗口长期占前台，RegisterHotKey 会抢走按键、改变游戏输入；
    /// 为什么不用低层键盘钩子做通用热键：钩子只服务「控制台打开期间吞键」这一特殊场景。
    /// 全项目只允许存在这一个热键轮询定时器（UI 线程，40ms）。
    /// </summary>
    public sealed class HotkeyService : IDisposable
    {
        public const int PollIntervalMs = 40;

        private readonly DispatcherTimer _timer;
        private readonly Dispatcher _dispatcher;
        private readonly List<Binding> _bindings = new();
        private readonly Func<int, bool>? _isKeyDown;
        private readonly ILogService? _log;
        private bool _disposed;

        // 诊断计数：只用于低频心跳和轮询延迟告警，不参与热键判定
        private long _tickCount;
        private long _lastTickAt;

        /// <param name="isKeyDown">按键状态来源；测试可注入假实现，运行期用 GetAsyncKeyState。</param>
        /// <param name="logService">诊断日志：只记录启动、边沿、门控拒绝和异常，不记录每次轮询。</param>
        public HotkeyService(Func<int, bool>? isKeyDown = null, ILogService? logService = null)
        {
            _isKeyDown = isKeyDown;
            _log = logService;
            _dispatcher = Dispatcher.CurrentDispatcher;

            // 显式绑定创建时的 Dispatcher：热键轮询必须跑在 UI 消息循环所在线程
            _timer = new DispatcherTimer(DispatcherPriority.Input, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(PollIntervalMs),
            };
            _timer.Tick += OnTimerTick;

            _log?.Detail("热键",
                $"热键服务创建：调用线程 {Environment.CurrentManagedThreadId}，Dispatcher 线程 {_dispatcher.Thread.ManagedThreadId}");
        }

        public void Start()
        {
            if (_disposed) return;

            // DispatcherTimer 必须在自己的 Dispatcher 线程上启动；Start 被后台线程调用时切回去，
            // 避免出现「服务创建了但定时器从未 Tick」的无日志失效
            if (!_dispatcher.CheckAccess())
            {
                _log?.Warning("热键",
                    $"热键轮询启动请求来自非 UI 线程 {Environment.CurrentManagedThreadId}，已切回 Dispatcher 线程 {_dispatcher.Thread.ManagedThreadId}");
                _dispatcher.BeginInvoke(new Action(Start));
                return;
            }

            if (_timer.IsEnabled)
            {
                _log?.Detail("热键", "热键轮询已在运行，忽略重复 Start");
                return;
            }

            _timer.Start();
            _log?.Detail("热键",
                $"热键轮询启动：间隔 {PollIntervalMs} ms，已注册 {_bindings.Count} 个热键"
                + (_bindings.Count == 0
                    ? ""
                    : $"（{string.Join(" / ", _bindings.Select(b => HotkeySettings.DescribeKeys(b.Keys)))}）"));
        }

        public void Stop()
        {
            bool wasEnabled = _timer.IsEnabled;
            _timer.Stop();

            if (wasEnabled)
                _log?.Detail("热键", "热键轮询已停止");
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            long now = Environment.TickCount64;
            _tickCount++;

            if (_tickCount == 1)
            {
                _log?.Detail("热键",
                    $"轮询定时器首次触发：线程 {Environment.CurrentManagedThreadId}，已注册 {_bindings.Count} 个热键");
            }
            else if (_lastTickAt != 0)
            {
                long delta = now - _lastTickAt;
                // 40ms 定时器被 UI 线程长时间占用时，按住状态仍能在下一帧补上；
                // 但持续大间隔会导致短按只能靠低位锁存，必须在日志里留下证据
                if (delta > PollIntervalMs * 5)
                {
                    _log?.Warning("热键",
                        $"热键轮询延迟：本次 Tick 距上次 {delta} ms（UI 线程可能被占用，低位置位会兜底短按）");
                }
            }

            _lastTickAt = now;

            if (_tickCount % 1500 == 0)
            {
                _log?.Detail("热键",
                    $"轮询心跳：已执行 {_tickCount} 次（约 {(long)_tickCount * PollIntervalMs / 1000} 秒），Timer 启用={_timer.IsEnabled}");
            }

            PollOnce();
        }

        /// <summary>
        /// 注册一个热键。keys 全部按住才触发；canHandle 返回 false 时本次按键被忽略（需松开再按）。
        /// 返回值 Dispose 后注销。
        /// </summary>
        public IDisposable Register(int[] keys, Action onPressed, Func<bool>? canHandle = null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var binding = new Binding(keys, onPressed, canHandle);
            _bindings.Add(binding);

            _log?.Detail("热键",
                $"注册热键 {HotkeySettings.DescribeKeys(keys)}（当前共 {_bindings.Count} 个绑定）");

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
                try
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

                    string description = HotkeySettings.DescribeKeys(binding.Keys);

                    if (binding.CanHandle != null && !binding.CanHandle())
                    {
                        // 记录门控拒绝：用户反馈「热键没反应」时能区分是没读到键还是场景不允许
                        _log?.Detail("热键",
                            $"{description} 已按下，但当前场景门控不响应（松开后重按才会再次判定）");
                        continue;
                    }

                    _log?.Detail("热键", $"触发 {description}");
                    binding.OnPressed();
                }
                catch (Exception ex)
                {
                    // 单个热键的读取 / 回调异常不能中断整个轮询
                    string description;
                    try { description = HotkeySettings.DescribeKeys(binding.Keys); }
                    catch { description = "热键"; }

                    _log?.Error("热键",
                        $"{description} 处理异常（轮询继续）：{ex.GetType().Name}: {ex.Message}");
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

        /// <summary>读取一次按键状态：高位=当前按住，低位=自上次查询以来按下过。</summary>
        private bool IsKeyDown(int virtualKey)
        {
            if (_isKeyDown != null)
                return _isKeyDown(virtualKey);

            short state = NativeMethods.GetAsyncKeyState(virtualKey);
            bool held = (state & 0x8000) != 0;
            bool pressedSinceLastPoll = (state & 0x0001) != 0;

            // 高位没有、只有低位：说明按下和抬起都发生在两次轮询之间（短按），
            // 或者低位被别的 GetAsyncKeyState 调用提前消费。两种情况都值得留痕。
            if (pressedSinceLastPoll && !held)
            {
                _log?.Detail("热键",
                    $"VK 0x{virtualKey:X2} 仅低位置位（两帧之间的短按，或状态被其它轮询消费）");
            }

            return held || pressedSinceLastPoll;
        }

        private void Unregister(Binding binding)
        {
            if (!_bindings.Remove(binding)) return;

            _log?.Detail("热键",
                $"注销热键 {HotkeySettings.DescribeKeys(binding.Keys)}（剩余 {_bindings.Count} 个绑定）");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _bindings.Clear();

            _log?.Detail("热键", "热键服务已释放");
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
