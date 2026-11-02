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
    /// 角度约定与 AngleMath 完全一致，生产者必须遵守：
    ///   - HeadingDegrees 归一化到 [0,360)，北=0° / 东=90° / 南=180° / 西=270°，
    ///     统一调用 AngleMath.Normalize360，不要各自写取模；
    ///   - UncertaintyDegrees 是「±多少度内可信」，范围 [0,180]；180 表示完全未知，
    ///     不可用状态下必须给 180，不能用 0 冒充「完全确定」；
    ///   - Source 必须真实反映数据来源：HudLabelSector 只能给出 90° 粗区间，
    ///     CalibratedRelative 才是「绝对基准 + 已标定相对旋转」。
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
