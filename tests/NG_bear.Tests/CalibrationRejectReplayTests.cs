using System.Collections.Generic;
using System.Linq;
using NG_bear.core.Direction;
using NG_bear.Tests.Offline;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 2026-10-27 21:13–21:21 实机日志中 45 条 vis_cal_reject 的固定回放。
    ///
    /// 日志只包含：标签对、delta、区间帧数、无效/混合/大位移/高残差帧数、程序判定的原因。
    /// 不包含：锚点两端是否静止、真实区间时长（旧版本也没有输出正确时长）。
    /// 因此回放时：
    ///   - 时长按 frames × 100ms 重建（视觉循环 100ms 一帧）；
    ///   - steady 标志按 true 处理（这是乐观假设，日志无法证明）。
    /// 回放只验证状态机、拒绝原因与时间关系，不构成视觉算法精度验证。
    /// </summary>
    public class CalibrationRejectReplayTests
    {
        private sealed record ReplayRecord(
            string From,
            string To,
            double? Delta,
            int Frames,
            int Invalid,
            int Mixed,
            int Large,
            int Resid,
            CalibrationRejectReason LoggedReason);

        // 数据来自 日志.txt（rev=diag-6，2026-10-27 21:15:05 – 21:21 之间）
        private static readonly ReplayRecord[] Records =
        {
            new("南", "东", null, 903, 13, 3, 0, 1, CalibrationRejectReason.MissingShiftBaseline),
            new("东", "南", -0.1433, 72, 7, 0, 0, 4, CalibrationRejectReason.TooShort),
            new("南", "东", 0.0369, 144, 9, 1, 0, 8, CalibrationRejectReason.TooShort),
            new("东", "南", -0.0268, 74, 19, 0, 0, 10, CalibrationRejectReason.TooShort),
            new("南", "东", 0.0445, 31, 5, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("东", "南", -0.1654, 73, 11, 0, 0, 8, CalibrationRejectReason.TooShort),
            new("南", "东", 0.3292, 62, 5, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("东", "南", -0.1677, 85, 7, 0, 0, 0, CalibrationRejectReason.TooShort),
            new("南", "东", -0.1199, 86, 11, 0, 0, 5, CalibrationRejectReason.TooShort),
            new("东", "南", -0.2910, 18, 6, 0, 0, 4, CalibrationRejectReason.TooShort),
            new("南", "东", 0.2386, 18, 4, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("东", "南", -0.0789, 10, 3, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("南", "东", 0.1857, 23, 9, 0, 0, 4, CalibrationRejectReason.TooShort),
            new("东", "南", -0.3514, 11, 2, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("南", "西", -0.2729, 7, 4, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("西", "南", 0.1591, 12, 7, 0, 0, 6, CalibrationRejectReason.TooShort),
            new("南", "东", 0.1379, 6, 3, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("东", "南", -0.1433, 8, 5, 0, 0, 5, CalibrationRejectReason.TooShort),
            new("南", "西", -0.2098, 7, 4, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("西", "南", 0.3271, 13, 8, 0, 0, 7, CalibrationRejectReason.TooShort),
            new("南", "北", 0.0042, 5, 4, 0, 0, 3, CalibrationRejectReason.NotAdjacentLabels),
            new("北", "东", -0.0031, 5, 3, 0, 0, 1, CalibrationRejectReason.TooShort),
            new("东", "南", -0.2233, 5, 3, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("南", "西", -0.1202, 6, 4, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("西", "北", 0.1392, 15, 6, 0, 0, 5, CalibrationRejectReason.IntermediateLabels),
            new("北", "西", -0.3844, 10, 5, 0, 0, 3, CalibrationRejectReason.IntermediateLabels),
            new("西", "东", 0, 5, 4, 0, 0, 4, CalibrationRejectReason.NotAdjacentLabels),
            new("东", "南", -0.0886, 5, 3, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("南", "东", 0.0621, 32, 7, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("东", "北", -0.0501, 10, 4, 0, 0, 2, CalibrationRejectReason.IntermediateLabels),
            new("北", "西", 0, 5, 4, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("西", "南", 0.1534, 5, 3, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("南", "东", -0.0516, 6, 3, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("东", "西", 0, 5, 4, 0, 0, 3, CalibrationRejectReason.NotAdjacentLabels),
            new("西", "东", 0.0031, 7, 6, 0, 0, 4, CalibrationRejectReason.NotAdjacentLabels),
            new("东", "西", -0.0697, 13, 7, 0, 0, 7, CalibrationRejectReason.NotAdjacentLabels),
            new("西", "东", 0.2607, 8, 4, 0, 0, 2, CalibrationRejectReason.NotAdjacentLabels),
            new("东", "西", 0, 7, 5, 0, 0, 2, CalibrationRejectReason.NotAdjacentLabels),
            new("西", "东", 0.0598, 11, 4, 0, 0, 0, CalibrationRejectReason.NotAdjacentLabels),
            new("东", "南", -0.0077, 7, 4, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("南", "西", -0.2502, 13, 4, 0, 0, 4, CalibrationRejectReason.TooShort),
            new("西", "南", -0.0001, 8, 4, 0, 0, 3, CalibrationRejectReason.TooShort),
            new("南", "东", 0.0920, 7, 3, 0, 0, 2, CalibrationRejectReason.TooShort),
            new("东", "西", -0.1823, 11, 7, 0, 0, 4, CalibrationRejectReason.NotAdjacentLabels),
            new("西", "南", 0.3268, 12, 4, 0, 0, 3, CalibrationRejectReason.TooShort),
        };

        private static CompassLabel Label(string text) => text switch
        {
            "北" => CompassLabel.North,
            "东" => CompassLabel.East,
            "南" => CompassLabel.South,
            "西" => CompassLabel.West,
            _ => CompassLabel.Unknown
        };

        private static CalibrationWindow Window(ReplayRecord item)
            => new()
            {
                From = Label(item.From),
                To = Label(item.To),
                IntermediateLabelChanges =
                    item.LoggedReason == CalibrationRejectReason.IntermediateLabels ? 1 : 0,
                ShiftBefore = item.Delta.HasValue ? 0.0 : null,
                ShiftAfter = item.Delta,
                Frames = item.Frames,
                InvalidFrames = item.Invalid,
                MixedMotionFrames = item.Mixed,
                LargeShiftFrames = item.Large,
                HighResidualFrames = item.Resid,
                // 日志没有真实区间时长：用帧数 × 100ms 重建（视觉循环 100ms/帧）
                DurationMs = item.Frames * 100L,
                // 日志没有静止标志：按「两端静止」重建（乐观假设）
                SteadyBefore = true,
                SteadyAfter = true,
                ObservedAtMs = 1000
            };

        private static DirectionCalibrator Calibrator() => new(minSamples: 5);

        [Fact]
        public void NonAdjacentAndIntermediateAndMissingBaseline_KeepTheirReasons()
        {
            foreach (ReplayRecord record in Records.Where(r =>
                         r.LoggedReason is CalibrationRejectReason.NotAdjacentLabels
                             or CalibrationRejectReason.IntermediateLabels
                             or CalibrationRejectReason.MissingShiftBaseline))
            {
                CalibrationAttempt attempt = Calibrator().TryAdd(Window(record));

                Assert.False(attempt.Accepted);
                Assert.Equal(record.LoggedReason, attempt.Reason);
            }
        }

        [Fact]
        public void DurationSemantics_NoLongSampleIsReportedAsTooShort()
        {
            // 这是本轮修复的核心：frames>=8 的区间，时长至少 800ms，不可能因为「太短」被拒。
            int checkedLong = 0;

            foreach (ReplayRecord record in Records)
            {
                if (record.LoggedReason is CalibrationRejectReason.NotAdjacentLabels
                    or CalibrationRejectReason.IntermediateLabels
                    or CalibrationRejectReason.MissingShiftBaseline)
                {
                    continue;
                }

                CalibrationAttempt attempt = Calibrator().TryAdd(Window(record));

                if (record.Frames >= DirectionSettings.CalibrationMinFrames)
                {
                    checkedLong++;
                    Assert.NotEqual(CalibrationRejectReason.TooShort, attempt.Reason);
                    Assert.NotEqual("frames", attempt.Condition);
                    Assert.NotEqual("duration_ms", attempt.Condition);
                }
                else
                {
                    Assert.Equal(CalibrationRejectReason.TooShort, attempt.Reason);
                    Assert.Equal("frames", attempt.Condition);
                }
            }

            // 本次日志里 32 条 tooshort 中有 11 条区间 >=8 帧（曾被误判）
            Assert.True(checkedLong >= 10, $"应覆盖足够多的长区间样本，实际 {checkedLong}");
        }

        [Fact]
        public void RejectCarriesActionableValues()
        {
            ReplayRecord shortRecord = Records.First(r =>
                r.LoggedReason == CalibrationRejectReason.TooShort && r.Frames < 8);

            CalibrationAttempt attempt = Calibrator().TryAdd(Window(shortRecord));

            Assert.Equal(CalibrationRejectReason.TooShort, attempt.Reason);
            Assert.Equal("frames", attempt.Condition);
            Assert.Equal(shortRecord.Frames, attempt.ActualValue, 6);
            Assert.Equal(DirectionSettings.CalibrationMinFrames, attempt.Threshold, 6);
        }

        [Fact]
        public void CleanRecord_IsAcceptedWithExpectedScale()
        {
            // 东→南、85 帧、无混合/大位移/高残差、无效 7/85（8.2%）：
            // 按当前规则这是唯一一条「数据本身干净」的样本。
            ReplayRecord clean = Records.First(r => r.Frames == 85 && r.Resid == 0 && r.Mixed == 0);

            CalibrationAttempt attempt = Calibrator().TryAdd(Window(clean));

            Assert.True(attempt.Accepted,
                $"干净样本应被接受，实际 {attempt.Reason}/{attempt.Condition}");
            Assert.Equal(90.0 / 0.1677, attempt.Sample!.DegreesPerWidthUnit, 3);
        }

        [Fact]
        public void DirtyRecords_AreNeverAcceptedAndDoNotChangeScale()
        {
            var calibrator = Calibrator();
            double scaleBefore = calibrator.Result.DegreesPerWidthUnit;

            foreach (ReplayRecord record in Records.Where(r =>
                         r.Mixed > 0 || r.Large > 0 || r.Resid > 0 ||
                         (r.Frames > 0 && r.Invalid * 10 > r.Frames)))
            {
                CalibrationAttempt attempt = calibrator.TryAdd(Window(record));

                Assert.False(attempt.Accepted);
                Assert.Equal(scaleBefore, calibrator.Result.DegreesPerWidthUnit, 9);
                Assert.False(calibrator.Result.IsCalibrated);
            }
        }

        [Fact]
        public void ReplaySummary_IsRecorded()
        {
            var calibrator = Calibrator();
            int accepted = 0;
            var reasons = new Dictionary<string, int>();

            foreach (ReplayRecord record in Records)
            {
                CalibrationAttempt attempt = calibrator.TryAdd(Window(record));
                if (attempt.Accepted) accepted++;

                string key = attempt.Reason.ToString();
                reasons[key] = reasons.TryGetValue(key, out int count) ? count + 1 : 1;
            }

            MetricsRecorder.Record("replay_total", Records.Length);
            MetricsRecorder.Record("replay_accepted", accepted);
            MetricsRecorder.Record("replay_reason_kinds", reasons.Count);

            foreach (var pair in reasons)
                MetricsRecorder.Record("replay_reason_" + pair.Key, pair.Value);

            Assert.Equal(1, accepted);
            Assert.Equal(1, calibrator.Result.SampleCount);
        }
    }
}
