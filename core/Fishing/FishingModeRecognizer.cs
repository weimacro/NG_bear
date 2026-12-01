using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using System.Drawing;
using System.IO;

namespace NG_bear.core.Fishing
{
    /// <summary>钓鱼模式识别结果。Unknown 表示画面证据不足，不能当作进入或退出。</summary>
    public enum FishingModeState
    {
        Unknown,
        Normal,
        Fishing,
    }

    /// <summary>
    /// 钓鱼模式识别器：只回答「现在是正常世界 HUD 还是钓鱼 HUD」，不掺任何钓鱼业务。
    ///
    /// 三个独立观察区域（全部来自正常游戏画面，钓鱼时游戏会隐藏前两块）：
    ///   1. 右下角地图快捷图标（world_hud）——主证据；
    ///   2. 左下角聊天按钮（chat_closed / chat_open）——交叉验证；
    ///   3. 左上角 fps/ping 亮字——世界内常驻，只用于排除登录 / 加载 / 黑屏等“不在世界内”的画面。
    ///
    /// 判定规则：
    ///   - 地图 + 聊天都命中 → Normal 候选；
    ///   - 两者都未命中，且 fps/ping 可见 → Fishing 候选；
    ///   - 其余（区域互相矛盾 / 不在世界内）→ Unknown。
    /// 单帧不改变结论：候选要连续保持 400ms（进钓鱼）/ 500ms（回正常）才确认；
    /// Unknown 不推进确认计数，也不能在没见过 Normal 的情况下直接进入 Fishing。
    ///
    /// 线程约定：只在一个钓鱼循环线程里使用。
    /// </summary>
    public sealed class FishingModeRecognizer : IDisposable
    {
        // 模式识别降频执行：上钩 / 鱼竿识别的响应优先级更高，不能每 30ms 都做模板匹配。
        private const int SampleIntervalMs = 150;
        private const int EnterConfirmMs = 400;
        private const int ExitConfirmMs = 500;

        // 右下角地图快捷图标（world_hud）：ROI 先按方案放大，保证图标完整落在区域内。
        // 实机核对每 1s 的 [钓鱼识别] 日志里的命中分；定位不准时用调试裁剪校准 ROI，不要直接降阈值。
        private static readonly RectangleF WorldHudRoi = new(0.82f, 0.70f, 0.18f, 0.30f);
        private const double WorldHudThreshold = 0.8;

        // 有限多尺度：覆盖不同分辨率 / UI 缩放；1.0 是模板原尺寸。
        private static readonly double[] WorldHudScales = { 0.8, 1.0, 1.25 };

        // 左下角聊天按钮：与状态机使用同一块 ROI（聊天按钮所在的下方区域）。
        private static readonly RectangleF ChatRoi = new(0f, 0.80f, 0.35f, 0.20f);
        private const double ChatThreshold = 0.8;

        // 左上角 fps/ping 亮字：与状态机的 fps_ping 像素探针同参数（实测亮像素占比 7~10%）。
        private static readonly RectangleF FpsRoi = new(0f, 0f, 0.08f, 0.02f);
        private const double FpsMinBrightRatio = 0.03;
        private const double FpsBrightness = 190;

        private readonly ITemplateMatcher _matcher;
        private readonly TemplateProbe _mapProbe;
        private readonly Mat _chatClosed;
        private readonly Mat _chatOpen;

        private long _lastSampleAt;
        private FishingModeState _candidate = FishingModeState.Unknown;
        private long _candidateSince;
        private bool _seenNormal;
        private bool _disposed;

        public FishingModeRecognizer(
            ITemplateMatcher matcher,
            TemplateStore templateStore,
            string worldHudTemplatePath,
            string chatClosedTemplatePath,
            string chatOpenTemplatePath)
        {
            _matcher = matcher;
            _chatClosed = templateStore.Get(chatClosedTemplatePath);
            _chatOpen = templateStore.Get(chatOpenTemplatePath);
            _mapProbe = new TemplateProbe(new TemplateProbeConfig
            {
                Image = templateStore.Get(worldHudTemplatePath),
                Roi = WorldHudRoi,
                Threshold = WorldHudThreshold,
                Scales = WorldHudScales,
                AdaptiveSearchScale = 3,
                AdaptiveResetMisses = 1,
            });
        }

        /// <summary>已连续确认的稳定结论。</summary>
        public FishingModeState State { get; private set; } = FishingModeState.Unknown;

        /// <summary>最近一次采样的原始候选（未经连续确认），只用于日志与状态文字。</summary>
        public FishingModeState Candidate { get; private set; } = FishingModeState.Unknown;

        /// <summary>最近一次采样的各区域证据。</summary>
        public FishingModeEvidence Evidence { get; private set; }

        /// <summary>是否确认过正常世界画面（进入 Fishing 的前置条件）。</summary>
        public bool HasSeenNormal => _seenNormal;

        /// <summary>
        /// 喂一帧并返回稳定结论。内部按 <see cref="SampleIntervalMs"/> 降频，
        /// 未到采样间隔时直接返回上次结论。
        /// </summary>
        public FishingModeState Tick(Mat frame, long now)
        {
            if (frame.Empty()) return State;
            if (_lastSampleAt != 0 && now - _lastSampleAt < SampleIntervalMs) return State;
            _lastSampleAt = now;

            _mapProbe.Tick(frame, _matcher);
            MatchResult chatClosed = RoiMatcher.Find(frame, _chatClosed, ChatRoi, ChatThreshold, _matcher);
            MatchResult chatOpen = RoiMatcher.Find(frame, _chatOpen, ChatRoi, ChatThreshold, _matcher);

            double brightRatio = BrightRatio(frame);
            bool inWorld = brightRatio >= FpsMinBrightRatio;
            bool mapHit = _mapProbe.IsHit;
            bool chatHit = chatClosed.IsFound || chatOpen.IsFound;

            Evidence = new FishingModeEvidence(
                InWorld: inWorld,
                BrightRatio: brightRatio,
                MapHit: mapHit,
                MapScore: _mapProbe.Last.Confidence,
                MapX: _mapProbe.LastBounds.X,
                MapY: _mapProbe.LastBounds.Y,
                ChatHit: chatHit,
                ChatScore: Math.Max(chatClosed.Confidence, chatOpen.Confidence),
                ChatSource: chatClosed.IsFound ? "关闭态" : chatOpen.IsFound ? "打开态" : "无");

            Candidate = Classify(Evidence);

            if (Candidate != _candidate)
            {
                _candidate = Candidate;
                _candidateSince = now;
            }

            switch (_candidate)
            {
                case FishingModeState.Normal:
                    if (now - _candidateSince >= ExitConfirmMs)
                    {
                        State = FishingModeState.Normal;
                        _seenNormal = true;
                    }
                    break;

                case FishingModeState.Fishing:
                    // 必须先确认过 Normal：程序刚启动 / 模板全缺失时不能直接认定在钓鱼。
                    if (_seenNormal && now - _candidateSince >= EnterConfirmMs)
                        State = FishingModeState.Fishing;
                    break;

                // Unknown：保持上一次确认结果，不推进任何确认计时
            }

            return State;
        }

        /// <summary>清空结论与连续确认状态（启动 / 画面中断恢复时调用）。</summary>
        public void Reset()
        {
            State = FishingModeState.Unknown;
            Candidate = FishingModeState.Unknown;
            Evidence = default;
            _candidate = FishingModeState.Unknown;
            _candidateSince = 0;
            _lastSampleAt = 0;
            _seenNormal = false;
            _mapProbe.Reset();
        }

        /// <summary>一行诊断文本：各区域命中情况与分数。</summary>
        public string Describe() => $"模式 {State}（候选 {Candidate}）：{Evidence.Describe()}";

        /// <summary>
        /// 退出确认超时等异常时把整帧和三个识别区域裁剪落盘，便于校准 ROI / 模板。
        /// 只在异常路径调用，不会每帧写盘。
        /// </summary>
        public string? SaveDebugCrops(Mat frame, string directory)
        {
            if (frame.Empty()) return null;

            try
            {
                Directory.CreateDirectory(directory);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");

                Cv2.ImWrite(Path.Combine(directory, $"fishing_frame_{stamp}.png"), frame);
                SaveRoi(frame, WorldHudRoi, Path.Combine(directory, $"fishing_map_{stamp}.png"));
                SaveRoi(frame, ChatRoi, Path.Combine(directory, $"fishing_chat_{stamp}.png"));
                SaveRoi(frame, FpsRoi, Path.Combine(directory, $"fishing_fps_{stamp}.png"));

                return directory;
            }
            catch
            {
                return null;
            }
        }

        private static FishingModeState Classify(in FishingModeEvidence evidence)
        {
            if (!evidence.InWorld) return FishingModeState.Unknown;
            if (evidence.MapHit && evidence.ChatHit) return FishingModeState.Normal;
            if (!evidence.MapHit && !evidence.ChatHit) return FishingModeState.Fishing;
            return FishingModeState.Unknown; // 视觉证据冲突
        }

        /// <summary>固定 ROI 内亮度 ≥ 阈值的像素占比（fps/ping 白色文字）。</summary>
        private static double BrightRatio(Mat frame)
        {
            int x = Math.Clamp((int)(FpsRoi.X * frame.Width), 0, frame.Width - 1);
            int y = Math.Clamp((int)(FpsRoi.Y * frame.Height), 0, frame.Height - 1);
            int w = Math.Min(Math.Max(1, (int)(FpsRoi.Width * frame.Width)), frame.Width - x);
            int h = Math.Min(Math.Max(1, (int)(FpsRoi.Height * frame.Height)), frame.Height - y);

            using var sub = new Mat(frame, new Rect(x, y, w, h));
            using var gray = new Mat();
            Cv2.CvtColor(sub, gray, ColorConversionCodes.BGR2GRAY);
            using var mask = new Mat();
            Cv2.Threshold(gray, mask, FpsBrightness, 255, ThresholdTypes.Binary);

            return Cv2.CountNonZero(mask) / (double)(w * h);
        }

        private static void SaveRoi(Mat frame, RectangleF ratio, string path)
        {
            using Mat? roi = RoiMatcher.Crop(frame, ratio, out _, out _);
            if (roi != null && !roi.Empty())
                Cv2.ImWrite(path, roi);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 模板图归 TemplateStore 持有，这里只释放自建的多尺度副本。
            _mapProbe.Dispose();
        }
    }

    /// <summary>一次模式采样看到的原始证据。</summary>
    public readonly record struct FishingModeEvidence(
        bool InWorld,
        double BrightRatio,
        bool MapHit,
        double MapScore,
        int MapX,
        int MapY,
        bool ChatHit,
        double ChatScore,
        string ChatSource)
    {
        public string Describe()
        {
            string map = MapHit
                ? $"命中 {MapScore:F2} @({MapX},{MapY})"
                : $"未命中（最佳 {MapScore:F2}）";
            string chat = ChatHit ? $"命中 {ChatScore:F2}（{ChatSource}）" : $"未命中（最佳 {ChatScore:F2}）";
            string fps = InWorld ? $"可见 {BrightRatio:P1}" : $"不可见 {BrightRatio:P1}";
            return $"地图图标 {map} / 聊天按钮 {chat} / fps常驻字 {fps}";
        }
    }
}
