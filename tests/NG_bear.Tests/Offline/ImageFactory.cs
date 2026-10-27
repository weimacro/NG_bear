using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace NG_bear.Tests.Offline
{
    /// <summary>
    /// 合成画面工厂：所有离线测试都用它生成确定性图像，
    /// 不依赖游戏、截图或人工标注。
    /// </summary>
    public static class ImageFactory
    {
        /// <summary>高纹理画面（随机矩形 + 细线），保证角点充足。</summary>
        public static Mat Texture(int width = 480, int height = 270, int seed = 1234)
        {
            var rng = new Random(seed);
            var image = new Mat(new Size(width, height), MatType.CV_8UC1, Scalar.All(28));

            for (int i = 0; i < 220; i++)
            {
                int w = rng.Next(6, 40);
                int h = rng.Next(6, 40);
                int x = rng.Next(0, Math.Max(1, width - w));
                int y = rng.Next(0, Math.Max(1, height - h));
                byte value = (byte)rng.Next(70, 250);

                Cv2.Rectangle(image, new Rect(x, y, w, h), Scalar.All(value), -1);
            }

            for (int i = 0; i < 60; i++)
            {
                var p1 = new Point(rng.Next(width), rng.Next(height));
                var p2 = new Point(rng.Next(width), rng.Next(height));
                Cv2.Line(image, p1, p2, Scalar.All((byte)rng.Next(150, 256)), 1);
            }

            return image;
        }

        /// <summary>整幅平移（模拟镜头转动时画面内容的水平移动）。</summary>
        public static Mat Translate(Mat source, double dx, double dy = 0.0)
        {
            using var matrix = new Mat(2, 3, MatType.CV_64F, Scalar.All(0));
            matrix.Set(0, 0, 1.0);
            matrix.Set(1, 1, 1.0);
            matrix.Set(0, 2, dx);
            matrix.Set(1, 2, dy);

            var result = new Mat();
            Cv2.WarpAffine(source, result, matrix, source.Size(),
                InterpolationFlags.Linear, BorderTypes.Replicate);
            return result;
        }

        /// <summary>在静态背景上叠加一块独立移动的前景（模拟 NPC / 粒子 / 动画）。</summary>
        public static Mat WithMovingPatch(Mat background, int patchX, int patchY, int patchSize = 60)
        {
            Mat result = background.Clone();

            var rect = new Rect(
                Math.Clamp(patchX, 0, background.Width - patchSize),
                Math.Clamp(patchY, 0, background.Height - patchSize),
                patchSize,
                patchSize);

            Cv2.Rectangle(result, rect, Scalar.All(235), -1);
            Cv2.Rectangle(result, rect, Scalar.All(20), 2);
            Cv2.Line(result,
                new Point(rect.X, rect.Y),
                new Point(rect.Right, rect.Bottom),
                Scalar.All(15), 2);

            return result;
        }

        /// <summary>左右两半反向平移：典型的「多股运动」。</summary>
        public static Mat SplitMotion(Mat source, double leftDx, double rightDx)
        {
            using Mat left = Translate(source, leftDx);
            using Mat right = Translate(source, rightDx);
            Mat result = left.Clone();

            var rightHalf = new Rect(source.Width / 2, 0, source.Width - source.Width / 2, source.Height);
            using (var src = new Mat(right, rightHalf))
            using (var dst = new Mat(result, rightHalf))
            {
                src.CopyTo(dst);
            }

            return result;
        }

        public static Mat Blur(Mat source, double sigma)
        {
            var result = new Mat();
            int kernel = Math.Max(3, (int)(sigma * 6) | 1);
            Cv2.GaussianBlur(source, result, new Size(kernel, kernel), sigma);
            return result;
        }

        /// <summary>纯色画面（无特征）。</summary>
        public static Mat Blank(int width = 480, int height = 270, byte value = 0)
            => new(new Size(width, height), MatType.CV_8UC1, Scalar.All(value));

        /// <summary>叠加零均值噪声（用于静止稳定性测试）；固定种子，保证可重复。</summary>
        public static Mat AddNoise(Mat source, double sigma, int seed)
        {
            source.GetArray(out byte[] pixels);
            var noisy = (byte[])pixels.Clone();
            var rng = new Random(seed);

            for (int i = 0; i < noisy.Length; i++)
            {
                double offset = (rng.NextDouble() * 2.0 - 1.0) * sigma;
                int value = noisy[i] + (int)Math.Round(offset);
                noisy[i] = (byte)Math.Clamp(value, 0, 255);
            }

            Mat result = new(source.Size(), source.Type());
            result.SetArray(noisy);
            return result;
        }

        /// <summary>批量释放，避免测试里反复写 using 嵌套。</summary>
        public static void DisposeAll(params Mat?[] items)
        {
            foreach (Mat? item in items) item?.Dispose();
        }

        public static IEnumerable<int> Seeds(int count, int start = 1000)
        {
            for (int i = 0; i < count; i++) yield return start + i;
        }
    }
}
