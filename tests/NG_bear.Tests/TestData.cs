using NG_bear.core.Direction;

namespace NG_bear.Tests
{
    /// <summary>测试用观测数据构造器，避免每个测试文件重复写 init 属性。</summary>
    internal static class TestData
    {
        public static HudDirectionObservation Obs(CompassLabel label, long timeMs, bool found = true)
            => new()
            {
                IsFound = found,
                Label = found ? label : CompassLabel.Unknown,
                Confidence = found ? 0.95f : 0.0f,
                CapturedAtMs = timeMs,
                ObservedAtMs = timeMs
            };

        public static HudDirectionObservation Fail(long timeMs)
            => new()
            {
                IsFound = false,
                Label = CompassLabel.Unknown,
                CapturedAtMs = timeMs,
                ObservedAtMs = timeMs,
                FailReason = "test_failure"
            };
    }
}
