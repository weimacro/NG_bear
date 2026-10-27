namespace NG_bear.core.Direction
{
    /// <summary>
    /// 相对视角旋转的只读提供者。
    ///
    /// 职责边界（刻意保持最小）：
    ///   - 只提供当前相对旋转状态与观测数据；
    ///   - 不负责地图显示、路径规划、仓库整理、游戏控制或任何业务逻辑；
    ///   - 不依赖任何 ViewModel、UI 或业务服务。
    ///
    /// 调用方拿到的是「相对基线」的变化量，不是绝对朝向。
    /// </summary>
    public interface IRelativeViewRotationProvider
    {
        /// <summary>最近一帧更新后的不可变快照；模块未启动时为 Empty。</summary>
        RelativeViewRotationSnapshot CurrentRotation { get; }
    }
}
