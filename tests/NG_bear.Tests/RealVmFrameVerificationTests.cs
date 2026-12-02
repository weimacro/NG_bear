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
        private const string LoginFrame = "console_shot_20261202_063115_267.png";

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

        [RealFrameFact]
        public void RealVm1771_Stage4_MigratesOnlyScaleAffectedTemplates()
        {
            string frameDir = RealFrameFactAttribute.GetFrameDir();
            string tempDir = Path.Combine(Path.GetTempPath(), "ngbear_stage4_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                string loginPath = Path.Combine(tempDir, "login.png");
                string closedPath = Path.Combine(tempDir, "closed.png");
                File.Copy(Path.Combine(frameDir, LoginFrame), loginPath, overwrite: true);
                File.Copy(Path.Combine(frameDir, ClosedFrame), closedPath, overwrite: true);

                string loginTemplateDir = Path.Combine(
                    AppContext.BaseDirectory, "Assets", "Templates", "login_flow");
                string inWorldTemplateDir = Path.Combine(
                    AppContext.BaseDirectory, "Assets", "Templates", "in_world");

                using var login = Cv2.ImRead(loginPath);
                using var closed = Cv2.ImRead(closedPath);
                using var loginButton = Cv2.ImRead(Path.Combine(loginTemplateDir, "login_button_template.png"));
                using var username = Cv2.ImRead(Path.Combine(loginTemplateDir, "username_template.png"));
                using var password = Cv2.ImRead(Path.Combine(loginTemplateDir, "password_template.png"));
                using var worldHud = Cv2.ImRead(Path.Combine(inWorldTemplateDir, "world_hud_template.png"));

                var matcher = new OpenCvTemplateMatcher();
                double scale = ViewportMetrics.FromFrame(login).PrimaryScale;
                Assert.InRange(scale, 0.92, 0.94);

                // 登录按钮：固定 1.0 不达标，运行时尺度达标（迁移为 Runtime）
                MatchResult loginFixed = RoiMatcher.Find(login, loginButton, null, 0.8, 1.0, matcher);
                MatchResult loginRuntime = RoiMatcher.Find(login, loginButton, null, 0.8, scale, matcher);
                Assert.False(loginFixed.IsFound);
                Assert.True(loginRuntime.IsFound);
                Assert.InRange(loginRuntime.Confidence, 0.85, 0.91);

                // 用户名 / 密码竖条：固定 1.0 满分，动态尺度反而低于 0.9（保持 Fixed）
                var inputRoi = new RectangleF(0.30f, 0.30f, 0.40f, 0.40f);
                MatchResult userFixed = RoiMatcher.Find(login, username, inputRoi, 0.9, 1.0, matcher);
                MatchResult passFixed = RoiMatcher.Find(login, password, inputRoi, 0.9, 1.0, matcher);
                MatchResult userRuntime = RoiMatcher.Find(login, username, inputRoi, 0.9, scale, matcher);
                MatchResult passRuntime = RoiMatcher.Find(login, password, inputRoi, 0.9, scale, matcher);
                Assert.True(userFixed.IsFound);
                Assert.True(passFixed.IsFound);
                Assert.False(userRuntime.IsFound);
                Assert.False(passRuntime.IsFound);

                // world_hud：固定 1.0 不达标；新宽 ROI + 归一化达标（迁移为 Normalized）
                var worldRoi = new RectangleF(0.82f, 0.70f, 0.18f, 0.30f);
                MatchResult hudFixed = RoiMatcher.Find(closed, worldHud, worldRoi, 0.80, 1.0, matcher);
                MatchResult hudNormalized = RoiMatcher.FindNormalized(closed, worldHud, worldRoi, 0.80, scale, matcher);
                Assert.False(hudFixed.IsFound);
                Assert.True(hudNormalized.IsFound);
                Assert.InRange(hudNormalized.Confidence, 0.79, 0.85);

                // 登录界面不得误命中 world_hud
                MatchResult hudOnLogin = RoiMatcher.FindNormalized(login, worldHud, worldRoi, 0.80, scale, matcher);
                Assert.False(hudOnLogin.IsFound);
                Assert.True(hudOnLogin.Confidence < 0.30);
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
            string root = Path.Combine(
                RealVmFrameVerificationTests.FindRepoRoot(), "tests", "虚拟机测试情况");

            // 新版测试数据优先放在 v2/debug；没有截图时回退到旧目录
            string v2 = Path.Combine(root, "v2", "debug");
            if (Directory.Exists(v2) &&
                Directory.GetFiles(v2, "console_shot_*.png").Length > 0)
                return v2;

            string legacy = Path.Combine(root, "debug");
            if (Directory.Exists(legacy))
                return legacy;

            return v2;
        }
    }
}
