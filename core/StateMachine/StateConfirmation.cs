namespace NG_bear.core.StateMachine
{
    /// <summary>
    /// 状态确认/迟滞：状态机连续多轮看到同一个新状态才真正切换。
    ///
    /// 之前状态机「单帧取最高置信度、全不中即 Unknown」，登录界面加载动画或画面一次抖动
    /// 就会让状态在 Login / Unknown 之间反复跳（真实日志里出现过数秒内多次切换），
    /// 能力门控随之瞬间失能、账号 HUD 闪隐。
    /// 现在把「观察值 → 稳定状态」抽成这个纯类，可单测、不依赖计时器。
    /// </summary>
    public sealed class StateConfirmation
    {
        private readonly int _enterFrames;
        private readonly int _exitFrames;
        private GameState _current;
        private GameState _candidate;
        private int _candidateFrames;

        /// <param name="enterFrames">连续观察到多少次同一个新状态才切换（至少 2）。</param>
        /// <param name="exitFrames">退出到 Unknown 需要多少轮（默认与进入相同）。</param>
        public StateConfirmation(int enterFrames = 2, int? exitFrames = null)
        {
            _enterFrames = Math.Max(2, enterFrames);
            _exitFrames = Math.Max(_enterFrames, exitFrames ?? enterFrames);
            _current = GameState.Unknown;
            _candidate = GameState.Unknown;
        }

        /// <summary>当前已确认的状态。</summary>
        public GameState Current => _current;

        /// <summary>
        /// 喂入一轮长线观察结果。
        /// 返回需要发布的新状态；返回 null 表示维持现状（还没攒够确认帧）。
        /// </summary>
        public GameState? Observe(GameState observed)
        {
            if (observed == _current)
            {
                // 回到已确认状态：候选清零，避免「A、B、A、A」把 A 的旧计数算进去
                _candidate = _current;
                _candidateFrames = 0;
                return null;
            }

            if (observed != _candidate)
            {
                _candidate = observed;
                _candidateFrames = 1;
            }
            else
            {
                _candidateFrames++;
            }

            // 退出到 Unknown 给更长宽限，避免界面切换/短暂遮挡把状态打掉
            int requiredFrames = observed == GameState.Unknown && _current != GameState.Unknown
                ? _exitFrames
                : _enterFrames;

            if (_candidateFrames < requiredFrames)
                return null;

            _current = observed;
            _candidateFrames = 0;
            return observed;
        }

        /// <summary>启动 / 停止时复位到指定状态（通常是 Unknown），不产生切换事件。</summary>
        public void Reset(GameState state = GameState.Unknown)
        {
            _current = state;
            _candidate = state;
            _candidateFrames = 0;
        }
    }
}
