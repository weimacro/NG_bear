using System;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 方向估计模块的全部可调参数集中在这里，避免阈值散落在多个文件里。
    ///
    /// 标注「待实测」的参数来自对游戏规则的观察和假设，尚未经过实机验证：
    /// 在得到真实样本之前，不能把它们当成精确游戏规则，更不能据此宣称精度达标。
    /// </summary>
    public static class DirectionSettings
    {
        // ===== 角度约定（与地图坐标、箭头显示保持一致）=====
        // 北 0°、东 90°、南 180°、西 270°，顺时针为正。
        public const double NorthAngleDeg = 0.0;
        public const double EastAngleDeg = 90.0;
        public const double SouthAngleDeg = 180.0;
        public const double WestAngleDeg = 270.0;

        // ===== 方向 HUD 识别 =====
        // HUD 方向标签位于右上角坐标行最左侧（实测 1904x1067：x≈1514..1532，y≈29..48）。
        // 整行右对齐，标签 x 会随坐标文本宽度水平漂移，所以 ROI 取宽一点，
        // 再由红色像素定位真正的标签位置；不依赖坐标 OCR 的白色文字掩码。
        public const double HudRoiLeftRatio = 0.70;
        public const double HudRoiRightRatio = 0.94;
        public const double HudRoiTopRatio = 0.0;

        // ROI 高度比例：只覆盖顶部状态条。实测标签最高点 y≈11，64px 足够。
        public const double HudRoiBottomRatio = 0.065;
        public const int HudRoiMinHeight = 64;

        // 方向标签 OCR 周期：HUD 本身变化不快，200ms 足够，同时减少与坐标 OCR 的锁竞争。
        public const int HudOcrIntervalMs = 200;

        // 红色标签像素阈值。实测标签平均颜色约 RGB(160,68,76)：
        // R 明显高于 G/B，用「亮度 + 两个通道差」三条同时成立来排除普通 UI 的橙色/棕色。
        public const int RedMinValue = 110;
        public const int RedMinDeltaRG = 40;
        public const int RedMinDeltaRB = 25;

        // 标签连通域尺寸过滤：单个汉字约 19x20，上方红色三角只有 10x6，靠高度即可排除。
        public const int LabelMinWidth = 8;
        public const int LabelMaxWidth = 40;
        public const int LabelMinHeight = 12;
        public const int LabelMaxHeight = 40;

        // 红色掩码膨胀核：把汉字断开的笔画连成一个连通域，同时不会把三角和文字粘在一起。
        public const int LabelMaskDilateSize = 5;
        public const int LabelCropPadding = 6;

        // 标签 OCR 置信度下限：低于此值视为本帧识别失败，交给下一帧
        public const float MinHudOcrConfidence = 0.60f;

        // 连续同标签确认次数：单次 OCR 误读不允许改变方向。
        public const int HudLabelConfirmFrames = 2;

        // 待确认标签的最长等待时间：超过说明两次观测不连续，前一次不能算「切换瞬间」。
        public const int HudLabelPendingTimeoutMs = 1200;

        // 连续 OCR 失败达到该次数后，丢弃待确认状态（防止一次误读 + 长时间失败把旧状态带坏）。
        public const int HudFailResetCount = 3;

        // ===== 四方向区间 =====
        // 相邻标签分界线相对标签中心的偏移（待实测）。当前假设每个标签占 90°，
        // 分界线落在 45°/135°/225°/315°；未实测前不能当成精确边界。
        public const double SectorBoundaryOffsetDeg = 45.0;

        // ===== 视觉相对转角（第三轮使用，本轮只定义参数）=====
        // 单帧相对转角超过此值视为跟踪异常或画面跳变，不累计。
        public const double VisualMaxFrameDeltaDeg = 30.0;

        // 相邻可用帧间隔超过此值视为不连续，必须重新定位。
        public const int VisualRelocalizeGapMs = 1000;

        // ===== 视觉运动分析（第三轮）=====
        // 采样周期：10fps。再快会明显挤占游戏与 OCR 的 CPU，也更难和 200ms 的 HUD 观测对齐。
        public const int VisualFrameIntervalMs = 100;

        // 处理分辨率宽度：原始客户区（1904 宽）缩到 480 再算光流，
        // 光流耗时与特征点数都随面积下降，而像素位移仍有亚像素精度。
        public const int VisualProcessWidth = 480;

        // 稀疏光流参数：角点数、质量、最小间距、窗口、金字塔层数、Lucas-Kanade 误差上限
        public const int VisualMaxCorners = 400;
        public const double VisualQualityLevel = 0.01;
        public const int VisualMinDistancePx = 8;
        public const int VisualLkWinSize = 21;
        public const int VisualLkMaxLevel = 3;
        public const double VisualMaxLkError = 20.0;

        // 可靠性下限：特征太少、内点比例太低、残差太大、位移太大都判为不可用
        public const int VisualMinFeatures = 24;
        public const double VisualMinInlierRatio = 0.45;
        public const double VisualMaxResidualPx = 3.0;
        public const double VisualMaxShiftRatio = 0.35;

        // 残差与离散度的「相对」上限：快速转向时前后景视差会让残差/离散度随位移一起变大，
        // 用固定像素阈值会把整段快速转动判成无效。这里改为「绝对下限 or 与位移成比例」取较大者。
        // 注意这不是单纯放宽：静止/小幅移动时仍然用原来的绝对阈值。
        public const double VisualResidualRatio = 0.5;
        public const double VisualSpreadRatio = 1.2;
        public const double VisualMaxSpreadPx = 3.0;

        // 反向运动比例上限：中位数位移为正时，仍有超过该比例的点在往反方向走，
        // 说明画面里存在多股运动（另一层 UI、水面、粒子），中位数不代表镜头转动。
        // 这是替代「离散度阈值」的主判据：视差只会让位移大小不同，不会让方向相反。
        public const double VisualMaxOppositeRatio = 0.25;

        // 判定反向运动时忽略的位移下限（像素）：接近 0 的抖动没有方向意义
        public const double VisualOppositeMinShiftPx = 1.5;

        // ===== 特征补充（third step 诊断修正）=====
        // 第一轮特征不足时，用更低的角点质量再检测一次（只影响「能不能找到点」，
        // 不改变 VisualMinFeatures / 内点比例等验收门槛）。
        public const double VisualFallbackQualityLevel = 0.005;
        public const int VisualFallbackMinDistancePx = 6;

        // ===== 转向分段报告（只用于日志可读性，不参与角度验收）=====
        // 位移比例低于此值视为「静止」：480 宽处理图下约 0.24 像素（待实测）。
        public const double VisualStillShiftNorm = 0.0005;

        // 离开静止、进入转向所需的位移（带滞回，避免在阈值附近来回跳）：
        // 约 0.72 像素 @480 宽（待实测）。
        public const double VisualTurnEnterShiftNorm = 0.0015;

        // 方向分类用的指数平滑系数：单帧噪声不会立刻翻转方向（待实测）。
        public const double VisualTurnEmaAlpha = 0.4;

        // 方向切换需要连续多少帧一致才生效（防止转向被切碎）。
        public const int VisualTurnConfirmFrames = 2;

        // 相邻有效帧间隔超过此值就认为转向中断，分段结束（待实测）。
        public const int VisualTurnGapTimeoutMs = 500;

        // 静止段太短不输出，避免每帧抖出一个「静止」段（待实测）。
        public const int VisualStillReportMinMs = 400;

        // 像素位移 → 角度的换算。两者都为 0 表示「未标定」：
        // 此时只输出像素位移，绝不编造度数。第四轮用 HUD 分界事件标定这个系数。
        //   VisualHorizontalFovDeg：游戏设置里的水平视场角（0=未知），按 rectilinear 模型换算；
        //   VisualDegreesPerWidthUnit：直接的「每整幅宽度对应多少度」标定值。
        public const double VisualHorizontalFovDeg = 0.0;
        public const double VisualDegreesPerWidthUnit = 0.0;

        // 位移本身的测量不确定度（像素，处理分辨率下）：用于给角度区间加误差，不是精度声明。
        public const double VisualShiftUncertaintyPx = 1.5;

        // ===== 视觉分析的固定 UI 遮罩（待实测）=====
        // 顶部状态条（方向 HUD、坐标）与底部快捷栏都是屏幕固定 UI：
        // 它们在两帧之间完全不动，会把「全图位移中位数」整体拉向 0，必须排除。
        public const double VisualTopBandRatio = 0.09;
        public const double VisualBottomBandRatio = 0.16;

        // 屏幕中心准星：固定 UI，且在旋转时几乎不动，同样排除
        public const int VisualCrosshairHalfSize = 10;

        // 悬浮面板（日志/地图）向外扩张的像素：阴影和圆角也要一起排除
        public const int VisualOverlayPaddingPx = 8;

        // 每帧都写日志会产生每秒 10 行噪声：按 1 秒窗口汇总输出
        public const int VisualPerfLogIntervalMs = 1000;

        // 诊断代码版本标记：每次调整诊断字段/口径就递增一次。
        // vis_start 日志会带 rev=...，用于确认「正在运行的程序」是否包含最新诊断代码，
        // 避免再拿旧构建产生的日志判断新功能是否存在。
        public const string DiagnosticsRevision = "diag-9";

        // 是否输出每帧明细（仅实机调试用）。默认关闭，只保留 1 秒汇总。
        public static bool VisualVerboseLog { get; set; }

        // ===== 第四步：像素→角度标定 =====
        // 每个标定样本 = 一次已确认的相邻方向标签切换（90°）+ 该区间内有效光流累计位移。
        // 标定值 k = 90 / |累计位移比例|，单位：度 / 每整幅宽度。
        // 下面的门槛只是「样本是否可用于标定」的准入条件，不参与光流本身的有效性判定。
        public const int CalibrationMinSamples = 5;

        // 样本间相对离散度（IQR/中位数）上限：超过说明尺度不稳定，不能宣布已标定。
        public const double CalibrationMaxRelativeSpread = 0.25;

        // 单个样本的累计位移比例下限/上限：太小信噪比差，太大说明跨了多次转动或丢帧。
        public const double CalibrationMinShiftNorm = 0.010;
        public const double CalibrationMaxShiftNorm = 0.60;

        // 标定样本要求区间内「零容忍」的拒绝类型（混合运动/大位移/高残差不得进入标定）。
        public const int CalibrationMaxMixedMotionFrames = 0;
        public const int CalibrationMaxLargeShiftFrames = 0;
        public const int CalibrationMaxResidualFrames = 0;

        // 其它无效帧（特征不足/内点不足等）的容忍比例：
        // 无效帧不参与累计，少量缺帧只会让样本略欠积分；比例过高则说明这一区间不完整。
        public const double CalibrationMaxInvalidRatio = 0.10;

        // 锚点两端必须「基本静止」：分界确认时刻距真实跨界有 HUD 延迟，
        // 若确认时镜头仍在转动，累计位移与 90° 之间会差出一段未计入的转动。
        // 该阈值是允许的残余位移比例（约 0.7 像素 @480 宽，待实测）。
        public const double CalibrationMaxAnchorShiftNorm = 0.0015;

        // 样本最少持续帧数与时长：只有几帧的快速甩动不作为比例标定依据（待实测）。
        public const int CalibrationMinFrames = 8;
        public const int CalibrationMinDurationMs = 600;

        // ===== 相对跟踪状态 =====
        // 连续无效帧达到该数量后，相对跟踪判为「已中断」，不再输出可用角度。
        public const int TrackingLostAfterInvalidFrames = 5;

        // ===== 调试 =====
        // 识别失败时落盘方向 ROI / 掩码 / OCR 输入，便于实机核对 ROI 是否漂移。
        // 运行时可关闭，避免正式发布时持续写盘。
        public static bool EnableDebugDump { get; set; } = true;
        public const int DebugDumpIntervalMs = 2000;

        public static string DebugDirectory => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NG_bear", "debug");
    }
}
