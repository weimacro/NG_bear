using System;
using System.Linq;
using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using NG_bear.Tests.Offline;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 离线视觉管线测试：合成画面序列驱动生产代码里的纯逻辑类。
    /// 覆盖静止稳定性、转向符号一致性、异常画面与过滤器恢复。
    /// 注意：合成平移只近似「镜头转动时的画面位移」，不能代替真实三维相机验证。
    /// </summary>
    public class OfflineVisualPipelineTests
    {
        [Fact]
        public void IdenticalFrames_DoNotDrift()
        {
            using Mat texture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            for (int i = 0; i < 30; i++)
                harness.PushStill(texture, i * 100L);

            harness.FlushTurns(3100);

            MetricsRecorder.Record("still_drift_norm", harness.AccumulatedShiftNorm);

            Assert.True(harness.ValidFrames >= 25, $"有效帧 {harness.ValidFrames}/30");
            Assert.True(Math.Abs(harness.AccumulatedShiftNorm) < 1e-6,
                $"静止时累计位移应接近 0，实际 {harness.AccumulatedShiftNorm}");
            Assert.DoesNotContain(harness.Turns,
                t => t.Direction != VisualTurnDirection.Still);
        }

        [Fact]
        public void NoisyStaticScene_DoesNotDriftOrFabricateTurns()
        {
            using Mat baseTexture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            Mat? previous = null;
            for (int i = 0; i < 30; i++)
            {
                Mat current = ImageFactory.AddNoise(baseTexture, 2.0, 900 + i);
                if (previous != null)
                    harness.PushFrame(previous, current, i * 100L);
                else
                    harness.PushStill(current, i * 100L);

                previous?.Dispose();
                previous = current;
            }

            previous?.Dispose();
            harness.FlushTurns(3000);

            MetricsRecorder.Record("noise_drift_norm", harness.AccumulatedShiftNorm);

            Assert.True(Math.Abs(harness.AccumulatedShiftNorm) < 0.02,
                $"噪声下累计漂移过大：{harness.AccumulatedShiftNorm}");
            Assert.DoesNotContain(harness.Turns,
                t => t.Direction != VisualTurnDirection.Still && Math.Abs(t.ShiftNormSum) > 0.01);
        }

        [Fact]
        public void LocalPatchAnimation_DoesNotProducePersistentTurn()
        {
            using Mat background = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            Mat? previous = null;
            for (int i = 0; i < 20; i++)
            {
                Mat current = ImageFactory.WithMovingPatch(background, 20 + i * 3, 80);
                if (previous != null) harness.PushFrame(previous, current, i * 100L);
                previous?.Dispose();
                previous = current;
            }

            previous?.Dispose();
            harness.FlushTurns(2100);

            Assert.True(Math.Abs(harness.AccumulatedShiftNorm) < 0.05,
                $"局部动画不应造成大累计：{harness.AccumulatedShiftNorm}");
            Assert.DoesNotContain(harness.Turns,
                t => t.Direction != VisualTurnDirection.Still && Math.Abs(t.ShiftNormSum) > 0.02);
        }

        [Fact]
        public void ContentMovingRight_IsReportedAsCameraTurningLeft()
        {
            using Mat previous = ImageFactory.Texture();

            using var harness = new OfflineDirectionHarness();
            harness.PushStill(previous, 0);   // 建立基准帧

            Mat last = ImageFactory.Translate(previous, 6);
            try
            {
                OfflineFrameResult first = harness.PushFrame(previous, last, 100);
                Assert.True(first.Valid, first.Reason);
                Assert.True(first.ShiftNorm > 0.005,
                    $"内容右移时位移应为正，实际 {first.ShiftNorm}");

                for (int k = 2; k <= 5; k++)
                {
                    Mat next = ImageFactory.Translate(previous, 6 * k);
                    harness.PushFrame(last, next, 100L * k);
                    last.Dispose();
                    last = next;
                }
            }
            finally
            {
                last.Dispose();
            }

            harness.FlushTurns(1000);

            VisualTurnSegment? left = harness.Turns.FirstOrDefault(t => t.Direction == VisualTurnDirection.Left);
            Assert.NotNull(left);
            Assert.True(left!.ShiftNormSum > 0,
                $"左转段累计位移必须为正，实际 {left.ShiftNormSum}");
        }

        [Fact]
        public void ContentMovingLeft_IsReportedAsCameraTurningRight()
        {
            using Mat previous = ImageFactory.Texture();
            using Mat first = ImageFactory.Translate(previous, -6);
            using Mat second = ImageFactory.Translate(previous, -12);

            using var harness = new OfflineDirectionHarness();
            harness.PushStill(previous, 0);
            OfflineFrameResult result = harness.PushFrame(previous, first, 100);

            Assert.True(result.Valid, result.Reason);
            Assert.True(result.ShiftNorm < -0.005);

            harness.PushFrame(first, second, 200);
            harness.FlushTurns(300);

            VisualTurnSegment? right = harness.Turns.FirstOrDefault(
                t => t.Direction == VisualTurnDirection.Right);
            Assert.NotNull(right);
            Assert.True(right!.ShiftNormSum < 0);
        }

        [Theory]
        [InlineData(2001)]
        [InlineData(2002)]
        [InlineData(2003)]
        public void RepeatedSlowTurns_HaveRepeatableMagnitude(int seed)
        {
            using Mat baseTexture = ImageFactory.Texture(seed: seed);
            using var harness = new OfflineDirectionHarness();

            Mat? previous = null;
            for (int k = 1; k <= 5; k++)
            {
                Mat current = ImageFactory.Translate(baseTexture, 6.0 * k);
                if (previous == null) harness.PushStill(current, 0);
                else harness.PushFrame(previous, current, 100L * k);

                previous?.Dispose();
                previous = current;
            }

            previous?.Dispose();

            Double magnitude = Math.Abs(harness.AccumulatedShiftNorm);
            // 同样的 30px 内容位移，不同纹理下累计量应落在同一量级（±25% 容差）
            Assert.InRange(magnitude, 0.030, 0.055);
        }

        [Fact]
        public void UnrelatedFrame_IsRejected_AndDoesNotAccumulate()
        {
            // 完全无关的一帧（相当于瞬移/切场景）：必须判无效，且不得把位置漂移累计进去。
            // 注意合成纹理无法可靠模拟「同一场景的大幅平移」，large_shift 的判定由门控单测覆盖。
            using Mat before = ImageFactory.Texture(seed: 11);
            using Mat after = ImageFactory.Texture(seed: 99);

            using var harness = new OfflineDirectionHarness();
            harness.PushStill(before, 0);

            OfflineFrameResult result = harness.PushFrame(before, after, 100);

            Assert.False(result.Valid);
            Assert.Equal(0.0, harness.AccumulatedShiftNorm, 6);
        }

        [Fact]
        public void AbnormalBurst_DoesNotHideErrorsInAccumulation()
        {
            using Mat first = ImageFactory.Texture(seed: 21);
            using Mat second = ImageFactory.Texture(seed: 22);

            using var harness = new OfflineDirectionHarness();
            harness.PushStill(first, 0);

            for (int i = 1; i <= 10; i++)
                harness.PushFrame(first, second, i * 100L);

            harness.FlushTurns(1100);

            Assert.Equal(0.0, harness.AccumulatedShiftNorm, 6);
            Assert.DoesNotContain(harness.Turns, t => t.Direction != VisualTurnDirection.Still);
            Assert.DoesNotContain("ok", harness.Reasons.Keys.Where(k => k != "baseline"));
        }

        [Fact]
        public void BlankScreen_IsRejected_ThenRecovers()
        {
            using Mat blank = ImageFactory.Blank();
            using Mat texture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            harness.PushStill(blank, 0);
            OfflineFrameResult blankResult = harness.PushStill(blank, 100);

            Assert.False(blankResult.Valid);
            Assert.Contains(blankResult.Reason, new[] { "few_features", "no_match", "no_inlier" });

            for (int i = 0; i < 4; i++)
                harness.PushStill(texture, 200 + i * 100L);

            Assert.True(harness.ValidFrames >= 4, $"恢复后有效帧 {harness.ValidFrames}");
            Assert.Equal(0, harness.ConsecutiveInvalidFrames);
        }

        [Fact]
        public void HeavyBlur_DoesNotThrowAndIsClassified()
        {
            using Mat texture = ImageFactory.Texture();
            using Mat blurred = ImageFactory.Blur(texture, 3.5);
            using var harness = new OfflineDirectionHarness();

            harness.PushStill(blurred, 0);
            OfflineFrameResult result = harness.PushStill(blurred, 100);

            Assert.Contains(result.Reason, new[]
            {
                "ok", "few_features", "no_match", "no_inlier", "low_inliers", "high_residual"
            });
        }

        [Fact]
        public void FrameGap_ResetsAccumulation()
        {
            using Mat texture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            for (int i = 0; i < 3; i++) harness.PushStill(texture, i * 100L);

            harness.PushStill(texture, 3000);

            Assert.Equal(0.0, harness.AccumulatedShiftNorm, 6);
        }

        [Fact]
        public void OppositeHalves_AreReportedAsMixedMotion()
        {
            using Mat previous = ImageFactory.Texture();
            using Mat current = ImageFactory.SplitMotion(previous, 6, -6);

            using var harness = new OfflineDirectionHarness();
            harness.PushStill(previous, 0);
            OfflineFrameResult result = harness.PushFrame(previous, current, 100);

            Assert.False(result.Valid);
            Assert.Equal("mixed_motion", result.Reason);
            Assert.Equal(0.0, harness.AccumulatedShiftNorm, 6);
        }

        [Fact]
        public void ConsecutiveInvalidFrames_RecoverAfterPictureReturns()
        {
            using Mat blank = ImageFactory.Blank();
            using Mat texture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            harness.PushStill(blank, 0);
            for (int i = 1; i <= 6; i++) harness.PushStill(blank, i * 100L);

            Assert.True(harness.ConsecutiveInvalidFrames >=
                        DirectionSettings.TrackingLostAfterInvalidFrames);

            for (int i = 0; i < 5; i++)
                harness.PushStill(texture, 1000 + i * 100L);

            Assert.Equal(0, harness.ConsecutiveInvalidFrames);
            Assert.True(harness.ValidFrames >= 4);
        }
    }
}
