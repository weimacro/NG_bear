using NG_bear.core.Map;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 短时历史帧缓存 + 打开前目标观察构建（任务书第一阶段）。
    ///
    /// 只由物品识别服务现有的检测循环喂帧（复用 FrameHub 截图，不新建截图线程）：
    /// 仅在画面中没有背包 / 储物箱界面时，把每个新帧压成两份很小的灰度特征：
    ///   · 准星目标区域 16×16（默认取屏幕中心 24% 边长区域，准星所指方块就在其中）；
    ///   · 周围场景 32×18 缩略。
    /// 容量上限 64 帧 / 2.5 秒，单帧约 0.9 KB，总内存约 60 KB。
    ///
    /// 检测到储物箱界面打开的瞬间，用「打开前 0.06~1.2 秒」的历史帧生成一次 <see cref="ChestTargetObservation"/>：
    /// 参考帧取窗口内最近一帧，置信度 = 窗口内与参考帧目标区域一致的帧占比（衡量打开瞬间目标是否稳定）。
    /// 不依赖打开前最后一帧，也绝不伪造拿不到的数据（相机朝向恒为空、坐标缺失则 HasPlayerPosition=false）。
    /// </summary>
    public sealed class FrameHistoryBuffer
    {
        public const int MaxSamples = 64;
        public const long MaxAgeMs = 2500;
        /// <summary>打开前观察窗口（毫秒）。</summary>
        public const long ObservationWindowMs = 1200;
        /// <summary>打开前排除的最近时间段（毫秒）：这段可能已经进入界面开启过渡。</summary>
        public const long ObservationExcludeRecentMs = 60;
        public const int MinObservationSamples = 2;
        /// <summary>历史帧目标区域与参考帧一致的 NCC 门槛（用于统计置信度）。</summary>
        public const double StablePatchSimilarity = 0.90;
        /// <summary>准星目标区域边长占画面短边比例（以准星为中心的正方形 ROI）。</summary>
        public const double TargetRoiSideRatio = 0.24;

        private const int TargetSide = 16;
        private const int SceneCols = 32;
        private const int SceneRows = 18;

        private readonly object _sync = new();
        private readonly List<FrameHistorySample> _samples = new();
        private long _lastSequence = -1;

        public int Count
        {
            get { lock (_sync) return _samples.Count; }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _samples.Clear();
                _lastSequence = -1;
            }
        }

        /// <summary>压入一帧纯场景画面；同一帧（Sequence 相同）只采样一次。</summary>
        public bool Push(Mat frame, long sequence, long tickMs)
        {
            if (frame == null || frame.Empty()) return false;

            lock (_sync)
            {
                if (sequence == _lastSequence) return false;
            }

            FrameHistorySample? sample = Extract(frame, sequence, tickMs);
            if (sample == null) return false;

            lock (_sync)
            {
                _lastSequence = sequence;
                _samples.Add(sample);
                long cutoff = tickMs - MaxAgeMs;
                int remove = 0;
                while (remove < _samples.Count
                       && (_samples.Count - remove > MaxSamples || _samples[remove].TickMs < cutoff))
                {
                    remove++;
                }
                if (remove > 0) _samples.RemoveRange(0, remove);
            }
            return true;
        }

        /// <summary>
        /// 用打开前历史帧构建目标观察。
        /// openTickMs = 检测到储物箱界面的时刻（Environment.TickCount64）。
        /// </summary>
        public ChestTargetObservation BuildObservation(string observationId, DateTime timestamp, long openTickMs, PlayerCoordinateSnapshot? player)
        {
            var observation = new ChestTargetObservation
            {
                ObservationId = observationId,
                Timestamp = timestamp,
            };

            if (player != null)
            {
                observation.HasPlayerPosition = true;
                observation.PlayerWorld = player.World;
                observation.PlayerX = player.X;
                observation.PlayerY = player.Y;
                observation.PlayerZ = player.Z;
            }

            var window = new List<FrameHistorySample>();
            lock (_sync)
            {
                long from = openTickMs - ObservationWindowMs;
                long to = openTickMs - ObservationExcludeRecentMs;
                foreach (FrameHistorySample sample in _samples)
                {
                    if (sample.TickMs >= from && sample.TickMs <= to) window.Add(sample);
                }
            }

            observation.SampleFrames = window.Count;
            if (window.Count == 0)
            {
                observation.FailureReason = "InsufficientHistoryFrames";
                return observation;
            }

            FrameHistorySample reference = window[window.Count - 1];
            FillFeatures(observation, reference);

            if (window.Count < MinObservationSamples)
            {
                observation.FailureReason = "InsufficientHistoryFrames";
                observation.Confidence = 0;
                return observation;
            }

            int stable = 0;
            foreach (FrameHistorySample sample in window)
            {
                if (ChestIdentityMatcher.PatchSimilarity(sample.TargetPatch, reference.TargetPatch) >= StablePatchSimilarity)
                    stable++;
            }
            observation.Confidence = (double)stable / window.Count;
            if (observation.Confidence < ChestIdentityMatcher.MinObservationConfidence)
                observation.FailureReason = "TargetNotStable";

            return observation;
        }

        private static void FillFeatures(ChestTargetObservation observation, FrameHistorySample sample)
        {
            observation.FrameWidth = sample.FrameWidth;
            observation.FrameHeight = sample.FrameHeight;
            observation.RegionX = sample.RegionX;
            observation.RegionY = sample.RegionY;
            observation.RegionWidth = sample.RegionWidth;
            observation.RegionHeight = sample.RegionHeight;
            observation.TargetFeatures = Convert.ToBase64String(sample.TargetPatch);
            observation.SurroundingFeatures = Convert.ToBase64String(sample.SceneThumb);
        }

        private static FrameHistorySample? Extract(Mat frame, long sequence, long tickMs)
        {
            try
            {
                using var gray = new Mat();
                MatType type = frame.Type();
                if (type == MatType.CV_8UC3) Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                else if (type == MatType.CV_8UC4) Cv2.CvtColor(frame, gray, ColorConversionCodes.BGRA2GRAY);
                else if (type == MatType.CV_8UC1) frame.CopyTo(gray);
                else return null;

                using var scene = new Mat();
                Cv2.Resize(gray, scene, new Size(SceneCols, SceneRows), 0, 0, InterpolationFlags.Area);
                var sceneBytes = new byte[SceneCols * SceneRows];
                Marshal.Copy(scene.Data, sceneBytes, 0, sceneBytes.Length);

                int side = (int)Math.Round(Math.Min(frame.Cols, frame.Rows) * TargetRoiSideRatio);
                side = Math.Clamp(side, TargetSide, Math.Min(frame.Cols, frame.Rows));
                int rx = Math.Clamp((frame.Cols - side) / 2, 0, Math.Max(0, frame.Cols - side));
                int ry = Math.Clamp((frame.Rows - side) / 2, 0, Math.Max(0, frame.Rows - side));

                using var roi = new Mat(gray, new Rect(rx, ry, side, side));
                using var patch = new Mat();
                Cv2.Resize(roi, patch, new Size(TargetSide, TargetSide), 0, 0, InterpolationFlags.Area);
                var patchBytes = new byte[TargetSide * TargetSide];
                Marshal.Copy(patch.Data, patchBytes, 0, patchBytes.Length);

                return new FrameHistorySample
                {
                    TickMs = tickMs,
                    Sequence = sequence,
                    FrameWidth = frame.Cols,
                    FrameHeight = frame.Rows,
                    RegionX = rx,
                    RegionY = ry,
                    RegionWidth = side,
                    RegionHeight = side,
                    TargetPatch = patchBytes,
                    SceneThumb = sceneBytes,
                };
            }
            catch
            {
                return null;
            }
        }

        private sealed class FrameHistorySample
        {
            public long TickMs;
            public long Sequence;
            public int FrameWidth;
            public int FrameHeight;
            public int RegionX;
            public int RegionY;
            public int RegionWidth;
            public int RegionHeight;
            public byte[] TargetPatch = Array.Empty<byte>();
            public byte[] SceneThumb = Array.Empty<byte>();
        }
    }
}
