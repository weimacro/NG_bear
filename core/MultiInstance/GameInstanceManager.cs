using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Overlay;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// 多开实例总管：发现窗口、维护实例字典、决定谁在前台。
    ///
    /// 职责边界：
    ///   - 只做「哪个窗口对应哪个实例」和前后台状态，不碰 HUD 布局与识别逻辑；
    ///   - 每个实例的数据（MapData / FlowTracker / Preview）都在 GameInstance 内部隔离；
    ///   - 扫描与状态切换都在 UI 线程（创建 MapViewModel、改动绑定属性）。
    ///
    /// 前台判定由扫描定时器周期性执行：
    ///   任意实例窗口成为系统前台窗口 → 它成为 ActiveInstance，其余实例降级为后台并停止光流。
    /// </summary>
    public partial class GameInstanceManager : ObservableObject, IDisposable
    {
        private const int ScanIntervalMs = 2000;

        private readonly Dictionary<IntPtr, GameInstance> _instances = new();
        private readonly IWindowManager _windowManager;
        private readonly IGameInputService _inputService;
        private readonly IScreenCapture _capture;
        private readonly ILogService _logService;
        private readonly OverlayLayoutStore _overlayLayoutStore;
        private readonly GameStateMachine _stateMachine;

        private DispatcherTimer? _scanTimer;
        private bool _previewActive;
        private int _previewFps = 5;

        // 光流默认关闭：平时不截图、不跑光流，只有需要方向数据的任务才主动打开。
        // 当前状态是否允许采样，由光流执行循环在每次计算前查询
        private bool _trackingEnabled;

        public GameInstanceManager(
            IWindowManager windowManager,
            IGameInputService inputService,
            IScreenCapture capture,
            ILogService logService,
            OverlayLayoutStore overlayLayoutStore,
            GameStateMachine stateMachine)
        {
            _windowManager = windowManager;
            _inputService = inputService;
            _capture = capture;
            _logService = logService;
            _overlayLayoutStore = overlayLayoutStore;
            _stateMachine = stateMachine;
        }

        /// <summary>供主控台列表绑定；顺序按发现顺序</summary>
        public ObservableCollection<GameInstance> AllInstances { get; } = new();

        /// <summary>当前前台实例；没有游戏在前台时保留上一次的实例，但 IsForeground 为 false</summary>
        [ObservableProperty] private GameInstance? activeInstance;

        /// <summary>开始扫描游戏窗口（UI 线程调用；重复调用无害）</summary>
        public void Start()
        {
            if (_scanTimer != null) return;

            ScanAndAddWindows();
            SyncForegroundState();

            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                // 没有 UI 线程（单元测试 / 控制台宿主）：只做一次扫描
                return;
            }

            _scanTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(ScanIntervalMs)
            };
            _scanTimer.Tick += (_, _) =>
            {
                ScanAndAddWindows();
                SyncForegroundState();
            };
            _scanTimer.Start();
        }

        /// <summary>
        /// 光流采样总开关，默认关闭。
        /// 由需要方向数据的任务成对调用（开始 true / 停止 false）；
        /// 关闭时所有实例立即停止并重置，重新打开后从新的锚点开始计算。
        /// </summary>
        public void SetTrackingEnabled(bool enabled)
        {
            if (_trackingEnabled == enabled)
                return;

            _trackingEnabled = enabled;

            foreach (GameInstance instance in _instances.Values)
                instance.SetTrackingEnabled(enabled);
        }

        /// <summary>停止扫描、关闭所有预览并释放实例（UI 线程调用）</summary>
        public void Stop()
        {
            if (_scanTimer != null)
            {
                _scanTimer.Stop();
                _scanTimer = null;
            }

            SetPreviewAll(false);

            foreach (GameInstance instance in _instances.Values)
                instance.Dispose();

            _instances.Clear();
            AllInstances.Clear();
            ActiveInstance = null;
        }

        /// <summary>
        /// 枚举当前所有游戏主窗口：新窗口建实例，消失的窗口销毁实例。
        /// 必须在 UI 线程调用（会创建 MapViewModel 并改动 ObservableCollection）。
        /// </summary>
        public void ScanAndAddWindows()
        {
            IReadOnlyList<IntPtr> hwnds = _windowManager.GetAllGameWindows();
            var alive = new HashSet<IntPtr>(hwnds);

            // 先补新窗口：顺序扫描结果，保证 AllInstances 稳定
            foreach (IntPtr hwnd in hwnds)
            {
                if (_instances.ContainsKey(hwnd)) continue;

                var flow = new OpticalFlowTracker(
                    hwnd, _windowManager, _capture, _logService, _overlayLayoutStore, _stateMachine);

                var instance = new GameInstance(
                    hwnd, _inputService, flow, _capture, _windowManager, _logService);

                // 新发现的窗口也要继承当前总开关：登录页不采样
                instance.SetTrackingEnabled(_trackingEnabled);

                _instances[hwnd] = instance;
                AllInstances.Add(instance);

                // 主控台开着时，新发现的窗口也要立刻有预览
                if (_previewActive) instance.SetPreviewActive(true, _previewFps);

                _logService.Detail("多开", $"发现游戏窗口 0x{hwnd.ToInt64():X}，当前实例数 {_instances.Count}");
            }

            // 再清理已经关掉的窗口
            foreach (KeyValuePair<IntPtr, GameInstance> pair in _instances
                         .Where(p => !alive.Contains(p.Key)).ToList())
            {
                bool wasActive = ReferenceEquals(pair.Value, ActiveInstance);
                _instances.Remove(pair.Key);
                AllInstances.Remove(pair.Value);
                pair.Value.Dispose();

                if (wasActive) ActiveInstance = null;

                _logService.Detail("多开", $"游戏窗口 0x{pair.Key.ToInt64():X} 已关闭，当前实例数 {_instances.Count}");
            }
        }

        /// <summary>
        /// 按系统前台窗口刷新各实例的 IsForeground，并把前台窗口设为 ActiveInstance。
        /// 没有任何游戏在前台时，只把各实例降级，不改变 ActiveInstance
        /// （否则 HUD 的 DataContext 会在切到桌面的瞬间被清空）。
        /// </summary>
        public void SyncForegroundState()
        {
            GameInstance? foreground = null;

            foreach (GameInstance instance in AllInstances)
            {
                bool isForeground = _windowManager.IsForeground(instance.Hwnd);
                if (instance.IsForeground != isForeground)
                    instance.IsForeground = isForeground;

                if (isForeground) foreground ??= instance;
            }

            if (foreground != null)
                SetActiveInstance(foreground.Hwnd);
        }

        /// <summary>切换前台实例：旧实例降级（自动停光流），新实例升为前台（自动起光流）</summary>
        public void SetActiveInstance(IntPtr hwnd)
        {
            if (!_instances.TryGetValue(hwnd, out GameInstance? instance)) return;
            if (ReferenceEquals(ActiveInstance, instance)) return;

            if (ActiveInstance != null)
            {
                ActiveInstance.IsForeground = false;
                ActiveInstance.FlowTracker.Reset();
            }

            ActiveInstance = instance;
            instance.IsForeground = true;

            _logService.Detail("多开", $"前台实例切换为 0x{hwnd.ToInt64():X}");
        }

        /// <summary>
        /// 主控台开关联动：打开时所有实例开始低帧率预览，关闭时全部停止并释放最后一帧。
        /// </summary>
        public void SetPreviewAll(bool active, int fps = 5)
        {
            _previewActive = active;
            _previewFps = Math.Clamp(fps, 1, 30);

            foreach (GameInstance instance in AllInstances)
                instance.SetPreviewActive(active, _previewFps);
        }

        public void Dispose() => Stop();
    }
}
