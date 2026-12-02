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
    /// 钓鱼模式识别的真实尺度/ROI 行为：
    ///   - 1771×993 下地图图标必须走归一化 ROI（缩放模板只有 0.7911）；
    ///   - chat_open 真实位置在客户区 (0.243, 0.666)，必须由独立的打开态 ROI 覆盖；
    ///   - 1904×1067 参考尺寸不回归。
    /// 合成图标按真实帧的 bbox 放置，模板与背景使用不同纹理，避免互相误命中。
    /// </summary>
    public class FishingModeRecognizerTests
    {
        private const int VmWidth = 1771;
        private const int VmHeight = 993;
        private const int DevWidth = 1904;
        private const int DevHeight = 1067;

        [Fact]
        public void Vm1771_WorldHudAndChatClosed_ConfirmsNormal()
        {
            using var fixture = new Fixture();
            using var frame = fixture.CreateFrame(VmWidth, VmHeight);
            fixture.PlaceScaled(frame, fixture.WorldHud, 1707, 817, 0.9301);
            fixture.PlaceScaled(frame, fixture.ChatClosed, 20, 931, 0.9301);

            FishingModeState state = fixture.TickUntilStable(frame);

            Assert.Equal(FishingModeState.Normal, state);
            Assert.True(fixture.Recognizer.Evidence.MapHit);
            Assert.True(fixture.Recognizer.Evidence.MapScore >= 0.8);
            Assert.True(fixture.Recognizer.Evidence.ChatHit);
            Assert.Equal("关闭态", fixture.Recognizer.Evidence.ChatSource);
        }

        [Fact]
        public void Vm1771_ChatOpenInsideNewRoi_ConfirmsNormal()
        {
            using var fixture = new Fixture();
            using var frame = fixture.CreateFrame(VmWidth, VmHeight);
            fixture.PlaceScaled(frame, fixture.WorldHud, 1707, 817, 0.9301);
            fixture.PlaceScaled(frame, fixture.ChatOpen, 431, 661, 0.9301);

            FishingModeState state = fixture.TickUntilStable(frame);

            Assert.Equal(FishingModeState.Normal, state);
            Assert.True(fixture.Recognizer.Evidence.ChatHit);
            Assert.Equal("打开态", fixture.Recognizer.Evidence.ChatSource);
        }

        [Fact]
        public void Vm1771_ChatOpenOutsideNewRoi_IsNotUsedAsEvidence()
        {
            using var fixture = new Fixture();
            using var frame = fixture.CreateFrame(VmWidth, VmHeight);
            fixture.PlaceScaled(frame, fixture.WorldHud, 1707, 817, 0.9301);
            // 旧左下聊天 ROI 内、但不在新的打开态 ROI（x 0.18~0.32 / y 0.60~0.74）内
            fixture.PlaceScaled(frame, fixture.ChatOpen, 100, 900, 0.9301);

            fixture.Recognizer.Tick(frame, 0);

            Assert.False(fixture.Recognizer.Evidence.ChatHit);
            Assert.True(fixture.Recognizer.Evidence.MapHit);
            Assert.Equal(FishingModeState.Unknown, fixture.Recognizer.Candidate);
        }

        [Fact]
        public void Dev1904_WorldHudAndChatClosed_ConfirmsNormal()
        {
            using var fixture = new Fixture();
            using var frame = fixture.CreateFrame(DevWidth, DevHeight);
            fixture.PlaceScaled(frame, fixture.WorldHud, 1836, 880, 1.0);
            fixture.PlaceScaled(frame, fixture.ChatClosed, 21, 1001, 1.0);

            FishingModeState state = fixture.TickUntilStable(frame);

            Assert.Equal(FishingModeState.Normal, state);
            Assert.True(fixture.Recognizer.Evidence.MapHit);
            Assert.True(fixture.Recognizer.Evidence.ChatHit);
        }

        private sealed class Fixture : IDisposable
        {
            private readonly string _dir;
            private readonly TemplateStore _store;

            public Mat WorldHud { get; }
            public Mat ChatClosed { get; }
            public Mat ChatOpen { get; }
            public FishingModeRecognizer Recognizer { get; }

            public Fixture()
            {
                _dir = Path.Combine(Path.GetTempPath(), "ngbear_fishing_tests_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_dir);

                WorldHud = CreatePattern(38, 42, seed: 11);
                ChatClosed = CreatePattern(38, 30, seed: 22);
                ChatOpen = CreatePattern(19, 19, seed: 33);

                string worldHudPath = Path.Combine(_dir, "world_hud.png");
                string chatClosedPath = Path.Combine(_dir, "chat_closed.png");
                string chatOpenPath = Path.Combine(_dir, "chat_open.png");
                Cv2.ImWrite(worldHudPath, WorldHud);
                Cv2.ImWrite(chatClosedPath, ChatClosed);
                Cv2.ImWrite(chatOpenPath, ChatOpen);

                _store = new TemplateStore();
                Recognizer = new FishingModeRecognizer(
                    new OpenCvTemplateMatcher(),
                    _store,
                    worldHudPath,
                    chatClosedPath,
                    chatOpenPath);
            }

            public Mat CreateFrame(int width, int height)
            {
                var frame = new Mat(height, width, MatType.CV_8UC3);
                Cv2.Randn(frame, new Scalar(90, 90, 90), new Scalar(8, 8, 8));

                // 左上 fps/ping 亮字：亮像素占比必须 ≥3%，否则模式识别会判为不在世界内
                Cv2.Rectangle(frame, new Rect(10, 5, 40, 8), Scalar.All(255), -1);
                return frame;
            }

            public void PlaceScaled(Mat frame, Mat template, int x, int y, double scale)
            {
                var size = new OpenCvSharp.Size(
                    Math.Max(1, (int)Math.Round(template.Width * scale)),
                    Math.Max(1, (int)Math.Round(template.Height * scale)));
                using var icon = new Mat();
                Cv2.Resize(template, icon, size, 0, 0, InterpolationFlags.Linear);
                using var target = new Mat(frame, new Rect(x, y, icon.Width, icon.Height));
                icon.CopyTo(target);
            }

            public FishingModeState TickUntilStable(Mat frame)
            {
                Recognizer.Tick(frame, 0);
                Recognizer.Tick(frame, 200);
                Recognizer.Tick(frame, 400);
                return Recognizer.Tick(frame, 600);
            }

            private static Mat CreatePattern(int width, int height, int seed)
            {
                var mat = new Mat(height, width, MatType.CV_8UC3);
                var random = new Random(seed);

                for (int y = 0; y < height; y += 2)
                {
                    for (int x = 0; x < width; x += 2)
                    {
                        var color = new Scalar(
                            random.Next(0, 256), random.Next(0, 256), random.Next(0, 256));
                        Cv2.Rectangle(mat, new Rect(x, y, 2, 2), color, -1);
                    }
                }

                return mat;
            }

            public void Dispose()
            {
                Recognizer.Dispose();
                _store.Dispose();
                WorldHud.Dispose();
                ChatClosed.Dispose();
                ChatOpen.Dispose();

                try
                {
                    Directory.Delete(_dir, recursive: true);
                }
                catch
                {
                    // 测试临时目录清理失败不影响断言
                }
            }
        }
    }
}
