using System;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>
    /// 一帧视觉运动的原始测量值。位移单位是「处理分辨率」（见 DirectionSettings.VisualProcessWidth），
    /// ShiftNorm 是位移占处理宽度的比例，换分辨率时语义不变。
    ///
    /// 三个计数口径必须分清（本轮修正的核心）：
    ///   FeatureCount —— goodFeaturesToTrack 检测到的角点数，用于最低特征数检查；
    ///   MatchedCount —— 通过 LK 状态与误差筛选、真正参与位移估计的匹配点数；
    ///   InlierCount  —— 经 MAD 外点剔除后留下的内点数。
    /// InlierRatio 的分母是 MatchedCount，不是 FeatureCount。
    /// </summary>
    public readonly record struct VisualMotionSample(
        int FeatureCount,
        int MatchedCount,
        int InlierCount,
        double ResidualPx,
        double ShiftNorm,
        long GapMs,
        double SpreadPx = 0.0,
        double OppositeRatio = 0.0)
    {
        /// <summary>内点比例 = InlierCount / MatchedCount；分母为 0 或非法计数时返回 0，不除零。</summary>
        public double InlierRatio
        {
            get
            {
                int matched = Math.Max(0, MatchedCount);
                int inliers = Math.Min(Math.Max(0, InlierCount), matched);
                return matched > 0 ? (double)inliers / matched : 0.0;
            }
        }
    }

    /// <summary>可用性判定结果。</summary>
    public readonly record struct VisualMotionDecision(bool IsValid, string Reason);

    /// <summary>
    /// 视觉位移的可用性判定（纯逻辑）。
    ///
    /// 为什么要拒绝而不是勉强使用：
    ///   画面被遮挡、加载、切场景、大面积 UI 弹出时，光流仍然会给出数字，
    ///   但这些数字没有方向意义。把它们当成 0° 或小角度累计，等于编造镜头没动。
    ///   因此宁可判为不可用，由累计器把不确定度置为完全未知。
    ///
    /// 检查顺序（职责明确、互不重叠）：
    ///   1. 帧间隔 → 两帧是否连续；
    ///   2. 计数合法性；
    ///   3. 检测到的角点数 → 画面是否可跟踪；
    ///   4. 匹配数 → 光流是否跟到了点；
    ///   5. 位移幅度 → 是否发生跳变（先判，避免被后面的一致性检查抢先归因成残差异常）；
    ///   6. 内点比例（分母 = 匹配数）；
    ///   7. 反向运动比例 → 是否有多股运动（视差不会让方向相反）；
    ///   8. 残差 / 离散度 → 绝对阈值与「随位移放大的相对阈值」取较大者。
    /// </summary>
    public static class VisualMotionGate
    {
        public static VisualMotionDecision Evaluate(in VisualMotionSample sample)
        {
            // 间隔过长：两帧之间可能发生了任何事，单帧位移已不代表连续转动
            if (sample.GapMs > DirectionSettings.VisualRelocalizeGapMs)
                return new VisualMotionDecision(false, "frame_gap");

            // 计数非法（负数）：说明调用方字段错位或上游计算异常，直接拒绝
            if (sample.FeatureCount < 0 || sample.MatchedCount < 0 || sample.InlierCount < 0)
                return new VisualMotionDecision(false, "invalid_count");

            if (sample.FeatureCount < DirectionSettings.VisualMinFeatures)
                return new VisualMotionDecision(false, "few_features");

            if (sample.MatchedCount <= 0)
                return new VisualMotionDecision(false, "no_match");

            // 大位移保护：先于残差/离散度判定。
            // 快速甩动时位移本身很大，残差和离散度也会跟着变大；
            // 如果先判残差，就会被误记成「残差异常」，掩盖真正的原因。
            if (!double.IsFinite(sample.ShiftNorm) ||
                Math.Abs(sample.ShiftNorm) > DirectionSettings.VisualMaxShiftRatio)
                return new VisualMotionDecision(false, "large_shift");

            if (sample.InlierRatio < DirectionSettings.VisualMinInlierRatio)
                return new VisualMotionDecision(false, "low_inliers");

            double shiftPx = Math.Abs(sample.ShiftNorm) * DirectionSettings.VisualProcessWidth;

            // 多股运动：有相当比例的点在往反方向走。视差只改变大小、不改变方向。
            if (!double.IsFinite(sample.OppositeRatio) ||
                sample.OppositeRatio > DirectionSettings.VisualMaxOppositeRatio)
                return new VisualMotionDecision(false, "mixed_motion");

            // 残差 / 离散度：快速转向时两者都会随位移增大，因此上限取「绝对下限」与
            // 「位移的固定比例」中的较大者。静止与小位移仍按原绝对阈值判定。
            double residualLimit = Math.Max(
                DirectionSettings.VisualMaxResidualPx, shiftPx * DirectionSettings.VisualResidualRatio);
            if (!double.IsFinite(sample.ResidualPx) || sample.ResidualPx > residualLimit)
                return new VisualMotionDecision(false, "high_residual");

            double spreadLimit = Math.Max(
                DirectionSettings.VisualMaxSpreadPx, shiftPx * DirectionSettings.VisualSpreadRatio);
            if (!double.IsFinite(sample.SpreadPx) || sample.SpreadPx > spreadLimit)
                return new VisualMotionDecision(false, "high_spread");

            return new VisualMotionDecision(true, "ok");
        }
    }

    /// <summary>
    /// 像素位移 → 相对转角的换算（纯逻辑）。
    ///
    /// 符号约定：镜头向右（顺时针，俯视图）转时，画面内容向左移动，
    /// 即 ShiftNorm 为负、返回角度为正。该符号必须在实机确认，未确认前只影响正负号。
    ///
    /// 未标定（两个参数都为 0）时返回 null：本模块绝不把像素位移伪造成度数。
    /// 标定来源有两个，都独立于「鼠标灵敏度」：
    ///   - 游戏设置里的水平视场角（rectilinear 近似）；
    ///   - 第四轮用 HUD 分界事件反推的「每幅宽度对应多少度」。
    /// </summary>
    public sealed class VisualAngleConverter
    {
        private readonly double _horizontalFovDeg;
        private readonly double _degreesPerWidthUnit;

        public VisualAngleConverter(
            double horizontalFovDeg = DirectionSettings.VisualHorizontalFovDeg,
            double degreesPerWidthUnit = DirectionSettings.VisualDegreesPerWidthUnit)
        {
            _horizontalFovDeg = Math.Max(0.0, horizontalFovDeg);
            _degreesPerWidthUnit = Math.Max(0.0, degreesPerWidthUnit);
        }

        public bool IsCalibrated => _degreesPerWidthUnit > 0.0 || _horizontalFovDeg > 0.0;

        /// <summary>换算系数是否来自 FOV 模型（否则来自直接标定）</summary>
        public bool UsesFovModel => _degreesPerWidthUnit <= 0.0 && _horizontalFovDeg > 0.0;

        /// <summary>位移比例 → 相对转角（度，顺时针为正）。未标定返回 null。</summary>
        public double? ToRelativeDegrees(double shiftNorm)
        {
            if (!IsCalibrated) return null;
            if (!double.IsFinite(shiftNorm)) return null;

            if (_degreesPerWidthUnit > 0.0)
                return -shiftNorm * _degreesPerWidthUnit;

            // rectilinear 单针孔近似：dx = f * tan(θ)，f = (w/2) / tan(hfov/2)
            double halfFovRad = _horizontalFovDeg * Math.PI / 360.0;
            double ratio = 2.0 * shiftNorm * Math.Tan(halfFovRad);
            double deg = -Math.Atan(ratio) * 180.0 / Math.PI;
            return deg;
        }

        /// <summary>把位移的测量不确定度换算成角度不确定度（取绝对值）。</summary>
        public double ToUncertaintyDegrees(double shiftNormUncertainty)
        {
            double? deg = ToRelativeDegrees(Math.Abs(shiftNormUncertainty));
            return deg.HasValue ? Math.Abs(deg.Value) : 0.0;
        }
    }
}
