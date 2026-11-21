namespace NG_bear.core.StateMachine
{
    /// <summary>
    /// 只读的游戏状态门控：识别器 / HUD 只需要「当前状态是什么」，不应该依赖整个状态机。
    /// 这样识别器可以和具体状态机实现解耦、用假实现单测，也避免「状态机持有 Monitor、Monitor 又持有状态机」的强耦合。
    /// </summary>
    public interface IGameStateGate
    {
        GameState CurrentState { get; }
    }
}
