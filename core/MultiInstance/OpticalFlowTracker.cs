using NG_bear.core.Capture;
using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using NG_bear.core.Logging;
using NG_bear.core.Overlay;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using System;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// 单个游戏窗口的光流相对旋转跟踪器。
    ///
    /// 每个实例绑定自己的 hwnd，内部就是一套独立的 VisualRotationMonitor：
    /// 采样、累计、标定状态都互不共享。只有前台实例运行（SetForeground(true)），
    /// 切到后台立即 Stop 并清空跟踪状态，避免把切窗口前后的画面接成一次转动。
    ///
    /// 这里没有复制任何算法：光流估计、门控、累计全部复用 Direction/Visual 下的现有实现。
    /// </summary>
    public sealed class OpticalFlowTracker : IDisposable
    {
        private readonly VisualRotationMonitor _monitor;

        public OpticalFlowTracker(
            IntPtr hwnd,
            IWindowManager windowManager,
            IScreenCapture screenCapture,
            ILogService logService,
            OverlayLayoutStore overlayLayoutStore,
            GameStateMachine stateMachine)
        {
            Hwnd = hwnd;
            _monitor = new VisualRotationMonitor(
                windowManager, screenCapture, logService, overlayLayoutStore,
                stateMachine, hwnd, $"hwnd:{hwnd}");
        }

        public IntPtr Hwnd { get; }

        /// <summary>当前是否在采样（只剩前台实例为 true）</summary>
        public bool IsRunning { get; private set; }

        /// <summary>该窗口的相对旋转快照；停止时为 Empty</summary>
        public RelativeViewRotationSnapshot CurrentRotation => _monitor.CurrentRotation;

        /// <summary>前台切换：前台开始采样，后台停止并重置跟踪状态</summary>
        public void SetForeground(bool foreground)
        {
            if (foreground) Start();
            else Reset();
        }

        /// <summary>清空跟踪状态（切后台 / 重新绑定窗口时调用）</summary>
        public void Reset()
        {
            if (!IsRunning) return;
            _monitor.Stop();
            IsRunning = false;
        }

        /// <summary>HUD 标签切换事件：转给本实例的光流锚点/标定逻辑</summary>
        public void NoteHudTransition(HudTransitionEvent transition)
            => _monitor.NoteHudTransition(transition);

        private void Start()
        {
            if (IsRunning) return;
            _monitor.Start();
            IsRunning = true;
        }

        public void Dispose() => Reset();
    }
}
