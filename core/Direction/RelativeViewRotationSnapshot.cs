namespace NG_bear.core.Direction
{
    /// <summary>相对旋转的即时趋势（只描述当前片段，不表示绝对朝向）。</summary>
    public enum ViewRotationTrend
    {
        Unknown,
        Left,
        Right,
        Still
    }

    /// <summary>相对旋转跟踪状态。</summary>
    public enum ViewRotationTrackingState
    {
        /// <summary>模块未启动</summary>
        Stopped,

        /// <summary>游戏不在前台，暂停观测</summary>
        Paused,

        /// <summary>刚建立/刚重建视觉基线，尚无有效相对量</summary>
        Baseline,

        /// <summary>正常跟踪中</summary>
        Tracking,

        /// <summary>连续无效帧过多，跟踪已中断</summary>
        Degraded
    }

    /// <summary>
    /// 相对视角旋转的只读数据契约（不可变）。
    ///
    /// 重要语义：
    ///   - AccumulatedShiftNorm 是**原始视觉量**（画面内容位移累计，单位＝处理宽度比例），
    ///     不是角度，两者绝不共用字段；
    ///   - RelativeDegrees 只有在标定完成且跟踪连续时才有值，否则必须为 null，
    ///     不能拿 0° 冒充「有效但为零」；
    ///   - 所有角度都相对 BaselineId 对应的视觉基线，不是绝对朝向；
    ///   - UncertaintyDegrees 只在有依据时给出，未标定/中断时为 180（完全未知）。
    ///
    /// 本契约不包含任何地图、仓库、战斗等业务含义。
    /// </summary>
    public readonly record struct RelativeViewRotationSnapshot(
        long Sequence,
        long TimestampMs,
        int BaselineId,
        double AccumulatedShiftNorm,
        double? RelativeDegrees,
        double UncertaintyDegrees,
        bool IsCalibrated,
        bool IsContinuous,
        int ConsecutiveInvalidFrames,
        double ObservationQuality,
        ViewRotationTrend Trend,
        ViewRotationTrackingState TrackingState)
    {
        /// <summary>相对角度是否可用于消费（已标定 + 连续 + 未判为中断）</summary>
        public bool HasRelativeDegrees =>
            IsCalibrated &&
            IsContinuous &&
            RelativeDegrees.HasValue &&
            TrackingState == ViewRotationTrackingState.Tracking;

        /// <summary>尚未启动时的空值。</summary>
        public static RelativeViewRotationSnapshot Empty { get; } = new(
            Sequence: 0,
            TimestampMs: 0,
            BaselineId: 0,
            AccumulatedShiftNorm: 0.0,
            RelativeDegrees: null,
            UncertaintyDegrees: 180.0,
            IsCalibrated: false,
            IsContinuous: false,
            ConsecutiveInvalidFrames: 0,
            ObservationQuality: 0.0,
            Trend: ViewRotationTrend.Unknown,
            TrackingState: ViewRotationTrackingState.Stopped);
    }
}
