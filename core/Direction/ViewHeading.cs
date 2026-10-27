namespace NG_bear.core.Direction
{
    /// <summary>绝对朝向的数据来源。None 表示当前不可用。</summary>
    public enum ViewHeadingSource
    {
        None,

        /// <summary>仅由 HUD 标签推出的 90° 粗区间（不是精确角度）</summary>
        HudLabelSector,

        /// <summary>绝对基准 + 已标定的相对旋转</summary>
        CalibratedRelative
    }

    /// <summary>
    /// 绝对朝向的轻量数据契约（0°=北，顺时针）。
    ///
    /// 当前阶段**只定义契约，不实现生产者**：
    ///   - 绝对朝向需要可靠的初始参考或独立绝对观测，现有证据不足以产出它；
    ///   - 相对旋转（RelativeViewRotationSnapshot）与绝对朝向不是同一个概念，
    ///     不能互相替代，也不能把相对累计量当成绝对角。
    /// 未来接入时由新的融合实现填充，本结构不包含任何业务字段。
    /// </summary>
    public readonly record struct ViewHeading(
        double? HeadingDegrees,
        double UncertaintyDegrees,
        ViewHeadingSource Source)
    {
        public bool IsAvailable => HeadingDegrees.HasValue && Source != ViewHeadingSource.None;

        public static ViewHeading Unavailable { get; } = new(null, 180.0, ViewHeadingSource.None);
    }
}
