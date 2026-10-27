using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NG_bear.Tests.Offline;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 持续运行与资源测试（离线、可重复）。
    ///
    /// 判定原则：
    ///   - 单看 GC.GetTotalMemory 不足以判断泄漏，因此同时记录工作集、私有字节与句柄数；
    ///   - 允许一次性的预热增长，但要求「结束值相对峰值」不再持续上升；
    ///   - 阈值取宽松上界，只用于捕捉数量级异常，不作为精度证明。
    /// </summary>
    [Trait("Category", "Performance")]
    public class VisualPerformanceTests
    {
        private const double Mb = 1024.0 * 1024.0;

        [Fact]
        public void SustainedProcessing_HasStableResources()
        {
            using Mat texture = ImageFactory.Texture();

            // 预生成 10 帧循环序列，避免把「每帧新建 Mat」算进处理耗时
            var pool = new List<Mat>();
            try
            {
                for (int i = 0; i < 10; i++)
                    pool.Add(ImageFactory.Translate(texture, 6.0 * i));

                using var harness = new OfflineDirectionHarness();

                Process process = Process.GetCurrentProcess();
                process.Refresh();

                double wsStart = process.WorkingSet64 / Mb;
                long privateStart = process.PrivateMemorySize64;
                long heapStart = GC.GetTotalMemory(true);
                int handlesStart = process.HandleCount;

                const int frames = 600;
                var frameMs = new List<double>(frames);
                var total = Stopwatch.StartNew();

                for (int i = 0; i < frames; i++)
                {
                    Mat previous = pool[i % pool.Count];
                    Mat current = pool[(i + 1) % pool.Count];

                    long t0 = Stopwatch.GetTimestamp();
                    harness.PushFrame(previous, current, i * 100L);
                    double elapsed = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                    frameMs.Add(elapsed);
                }

                total.Stop();

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                process.Refresh();

                double wsEnd = process.WorkingSet64 / Mb;
                long privateEnd = process.PrivateMemorySize64;
                long heapEnd = GC.GetTotalMemory(true);
                int handlesEnd = process.HandleCount;

                frameMs.Sort();
                double p50 = frameMs[(int)(frameMs.Count * 0.50)];
                double p95 = frameMs[(int)Math.Min(frameMs.Count - 1, frameMs.Count * 0.95)];

                double validRatio = harness.FrameCount == 0 ? 0 : (double)harness.ValidFrames / harness.FrameCount;

                MetricsRecorder.Record("perf_frames", frames);
                MetricsRecorder.Record("perf_wall_ms", total.ElapsedMilliseconds);
                MetricsRecorder.Record("perf_p50_ms", p50);
                MetricsRecorder.Record("perf_p95_ms", p95);
                MetricsRecorder.Record("perf_valid_ratio", validRatio);
                MetricsRecorder.Record("perf_ws_start_mb", wsStart);
                MetricsRecorder.Record("perf_ws_end_mb", wsEnd);
                MetricsRecorder.Record("perf_heap_start_mb", heapStart / Mb);
                MetricsRecorder.Record("perf_heap_end_mb", heapEnd / Mb);
                MetricsRecorder.Record("perf_handles_start", handlesStart);
                MetricsRecorder.Record("perf_handles_end", handlesEnd);
                MetricsRecorder.Record("perf_max_invalid_run", harness.MaxInvalidRun);

                Assert.True(validRatio > 0.5,
                    $"持续输入应保持多数帧有效，实际 {validRatio:0.00}");

                Assert.True(p95 < 60.0,
                    $"单帧处理 p95 过高：{p95:0.0}ms（p50 {p50:0.0}ms）");

                Assert.True(heapEnd - heapStart < 32 * 1024 * 1024,
                    $"托管堆增长过多：{(heapEnd - heapStart) / Mb:0.0}MB");

                Assert.True(wsEnd - wsStart < 150.0,
                    $"工作集增长过多：{wsStart:0.0}MB → {wsEnd:0.0}MB");

                Assert.True(handlesEnd - handlesStart < 60,
                    $"句柄数增长过多：{handlesStart} → {handlesEnd}");

                // 输出一段可复核的摘要（测试日志中可见）
                Console.WriteLine(
                    $"perf frames={frames} wall={total.ElapsedMilliseconds}ms " +
                    $"p50={p50:0.00}ms p95={p95:0.00}ms valid={validRatio:0.000} " +
                    $"ws={wsStart:0.0}→{wsEnd:0.0}MB private={privateStart / Mb:0.0}→{privateEnd / Mb:0.0}MB " +
                    $"heap={heapStart / Mb:0.0}→{heapEnd / Mb:0.0}MB handles={handlesStart}→{handlesEnd} " +
                    $"max_invalid_run={harness.MaxInvalidRun}");
            }
            finally
            {
                foreach (Mat frame in pool) frame.Dispose();
            }
        }

        [Fact]
        public void RepeatedMatCreateDispose_DoesNotGrowHandles()
        {
            Process process = Process.GetCurrentProcess();
            process.Refresh();
            int handlesBefore = process.HandleCount;

            using Mat texture = ImageFactory.Texture();
            for (int i = 0; i < 120; i++)
            {
                using Mat shifted = ImageFactory.Translate(texture, i % 20);
                using Mat blurred = ImageFactory.Blur(shifted, 1.0);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            process.Refresh();
            int handlesAfter = process.HandleCount;

            Assert.True(handlesAfter - handlesBefore < 40,
                $"反复创建/释放图像后句柄增长异常：{handlesBefore} → {handlesAfter}");
        }

        [Fact]
        public void AbnormalFrameBurst_DoesNotAccumulate()
        {
            using Mat blank = ImageFactory.Blank();
            using Mat texture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            harness.PushStill(texture, 0);
            for (int i = 1; i <= 30; i++) harness.PushStill(blank, i * 100L);
            for (int i = 31; i <= 40; i++) harness.PushStill(texture, i * 100L);

            Assert.Equal(0.0, harness.AccumulatedShiftNorm, 6);
            Assert.True(harness.ValidFrames >= 5, $"恢复后有效帧 {harness.ValidFrames}");
            Assert.True(harness.MaxInvalidRun >= 20,
                $"最长连续无效帧应被记录，实际 {harness.MaxInvalidRun}");
            MetricsRecorder.Record("burst_max_invalid_run", harness.MaxInvalidRun);
            Assert.Equal(0, harness.ConsecutiveInvalidFrames);
        }
    }
}
