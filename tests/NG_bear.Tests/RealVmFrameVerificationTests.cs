using NG_bear.core.Fishing;
using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using System.Drawing;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 用虚拟机真实 1771×993 帧跑生产匹配路径。
    /// 帧目录是本地测试产物（.gitignore 已忽略），不存在时跳过，不影响其他环境。
    /// </summary>
    public class RealVmFrameVerificationTests
    {
        private const string ClosedFrame = "console_shot_20261202_064750_273.png";
        private const string OpenFrame = "console_shot_20261202_064757_180.png";

        [RealFrameFact]
        public void RealVm1771_Frames_MatchExpectedScoresAndNormalState()
        {
            string frameDir = RealFrameFactAttribute.GetFrameDir();

            string tempDir = Path.Combine(Path.GetTempPath(), "ngbear_realframe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                string closedPath = Path.Combine(tempDir, "closed.png");
                string openPath = Path.Combine(tempDir, "open.png");
                File.Copy(Path.Combine(frameDir, ClosedFrame), closedPath, overwrite: true);
                File.Copy(Path.Combine(frameDir, OpenFrame), openPath, overwrite: true);

                string templateDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Templates", "in_world");
                string worldHudPath = Path.Combine(templateDir, "world_hud_template.png");
                string chatClosedPath = Path.Combine(templateDir, "chat_closed_template.png");
                string chatOpenPath = Path.Combine(templateDir, "chat_open_template.png");

                using var closed = Cv2.ImRead(closedPath);
                using var open = Cv2.ImRead(openPath);
                using var worldHud = Cv2.ImRead(worldHudPath);
                using var chatClosed = Cv2.ImRead(chatClosedPath);
                using var chatOpen = Cv2.ImRead(chatOpenPath);

                Assert.Equal(1771, closed.Width);
                Assert.Equal(993, closed.Height);

                var matcher = new OpenCvTemplateMatcher();
                double scale = ViewportMetrics.FromFrame(closed).PrimaryScale;
                Assert.InRange(scale, 0.92, 0.94);

                var closedRoi = new RectangleF(0f, 0.80f, 0.35f, 0.20f);
                var openRoi = new RectangleF(0.18f, 0.60f, 0.14f, 0.14f);
                var mapRoi = new RectangleF(0.82f, 0.70f, 0.18f, 0.30f);

                MatchResult closedHit = RoiMatcher.Find(closed, chatClosed, closedRoi, 0.8, scale, matcher);
                Assert.True(closedHit.IsFound);
                Assert.InRange(closedHit.Confidence, 0.85, 0.91);

                MatchResult openFixed = RoiMatcher.Find(open, chatOpen, openRoi, 0.8, 1.0, matcher);
                Assert.True(openFixed.IsFound);
                Assert.InRange(openFixed.Confidence, 0.82, 0.88);

                MatchResult openDynamic = RoiMatcher.Find(open, chatOpen, openRoi, 0.8, scale, matcher);
                Assert.True(openDynamic.IsFound);
                Assert.InRange(openDynamic.Confidence, 0.79, 0.85);

                MatchResult mapClosed = RoiMatcher.FindNormalized(closed, worldHud, mapRoi, 0.8, scale, matcher);
                Assert.True(mapClosed.IsFound);
                Assert.InRange(mapClosed.Confidence, 0.79, 0.85);

                MatchResult mapOpen = RoiMatcher.FindNormalized(open, worldHud, mapRoi, 0.8, scale, matcher);
                Assert.True(mapOpen.IsFound);
                Assert.InRange(mapOpen.Confidence, 0.79, 0.85);

                using var store = new TemplateStore();
                using var recognizer = new FishingModeRecognizer(
                    matcher, store, worldHudPath, chatClosedPath, chatOpenPath);

                Assert.Equal(FishingModeState.Normal, TickUntilStable(recognizer, closed));
                Assert.True(recognizer.Evidence.MapHit);
                Assert.True(recognizer.Evidence.MapScore >= 0.8);
                Assert.True(recognizer.Evidence.ChatScore >= 0.8);
                Assert.Equal("关闭态", recognizer.Evidence.ChatSource);

                recognizer.Reset();
                Assert.Equal(FishingModeState.Normal, TickUntilStable(recognizer, open));
                Assert.True(recognizer.Evidence.MapHit);
                Assert.True(recognizer.Evidence.MapScore >= 0.8);
                Assert.True(recognizer.Evidence.ChatScore >= 0.8);
                Assert.Equal("打开态", recognizer.Evidence.ChatSource);
            }
            finally
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // 临时目录清理失败不影响验证
                }
            }
        }

        private static FishingModeState TickUntilStable(FishingModeRecognizer recognizer, Mat frame)
        {
            recognizer.Tick(frame, 0);
            recognizer.Tick(frame, 200);
            recognizer.Tick(frame, 400);
            return recognizer.Tick(frame, 600);
        }

        internal static string FindRepoRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);

            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "NG_bear.csproj")))
                    return directory.FullName;

                directory = directory.Parent;
            }

            return AppContext.BaseDirectory;
        }
    }

    /// <summary>本地真实帧不存在时自动跳过，避免其他机器/CI 因缺少忽略产物而失败。</summary>
    public sealed class RealFrameFactAttribute : FactAttribute
    {
        public RealFrameFactAttribute()
        {
            if (!Directory.Exists(GetFrameDir()))
                Skip = "本地缺少 tests/虚拟机测试情况 真实帧";
        }

        internal static string GetFrameDir()
        {
            return Path.Combine(
                RealVmFrameVerificationTests.FindRepoRoot(), "tests", "虚拟机测试情况", "debug");
        }
    }
}
