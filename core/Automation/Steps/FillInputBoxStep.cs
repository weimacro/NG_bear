using OpenCvSharp;
using System;
using System.Drawing;
using System.Threading;

namespace NG_bear.core.Automation.Steps
{
    /// <summary>
    /// 填一个输入框并校验：点击 → 清空 → 输入 → 回读校验；失败换 WM_CHAR 策略再试一次。
    ///
    /// 这是账号切换拆出来的第一个可复用步骤：以后填任意「自绘输入框」（仓库搜索框、数量框）
    /// 都复用这个步骤，只要给出点击点和校验行矩形，不再各写一套「输入+轮询校验」。
    /// </summary>
    public sealed class FillInputBoxStep : IAutomationStep
    {
        // 校验参数：输入后最多等 2.5s，每 100ms 回读一次
        public const int VerifyTimeoutMs = 2500;
        public const int VerifyPollMs = 100;

        // 密码是掩码，读不回原文：变化像素数达到这个值算输入生效
        private const int ChangedPixelThreshold = 30;

        private const int TypeKeyDelayMs = 45;
        private const int RetryKeyDelayMs = 80;

        private readonly string _label;
        private readonly int _clickX;
        private readonly int _clickY;
        private readonly Rectangle _rowRect;
        private readonly string _text;
        private readonly bool _verifyByOcr;

        /// <param name="label">日志里的字段名（账号 / 密码）。</param>
        /// <param name="rowRect">校验时要截取的那一行（客户区坐标）。</param>
        /// <param name="verifyByOcr">true 用 OCR 回读明文；false 只比较像素变化（密码掩码）。</param>
        public FillInputBoxStep(string label, int clickX, int clickY, Rectangle rowRect,
            string text, bool verifyByOcr)
        {
            _label = label;
            _clickX = clickX;
            _clickY = clickY;
            _rowRect = rowRect;
            _text = text;
            _verifyByOcr = verifyByOcr;
        }

        public string Name => $"填写{_label}";

        public StepOutcome Execute(IAutomationContext context, CancellationToken token)
        {
            if (context.IsAborted) return StepOutcome.Aborted;

            // 1. 点进输入框 + 清空旧内容
            context.Actions.Click(context.Window, _clickX, _clickY);
            context.Actions.ClearText(context.Window);

            Mat? baseline = null;
            if (!_verifyByOcr)
            {
                // 密码掩码读不回原文：先拍一帧「空框基线」，输入后比像素变化
                baseline = context.Verifier.CaptureRegion(context.Window, _rowRect);
                if (baseline == null)
                    return StepOutcome.Failed;
            }

            try
            {
                // 2. 首次输入：按键消息（游戏自绘输入框认这个）
                context.Actions.TypeText(context.Window, _text, TypeKeyDelayMs, asKeyEvents: true);
                if (Verify(context, baseline)) return StepOutcome.Success;

                // 3. 没通过：清空后换 WM_CHAR 策略再试一次
                context.Log.Detail("账号切换", "按键输入校验未通过，改用 WM_CHAR 重试");
                context.Actions.ClearText(context.Window);
                context.Actions.TypeText(context.Window, _text, RetryKeyDelayMs,
                    asKeyEvents: false, settleMs: 200);
                if (Verify(context, baseline)) return StepOutcome.Success;

                // 4. 两次都失败：清空，避免界面上留着一个「半截账号」
                context.Actions.ClearText(context.Window);
                return StepOutcome.Failed;
            }
            finally
            {
                baseline?.Dispose();
            }
        }

        private bool Verify(IAutomationContext context, Mat? baseline)
        {
            return context.Verifier.WaitUntilVerified(
                () =>
                {
                    using Mat? current = context.Verifier.CaptureRegion(context.Window, _rowRect);
                    if (current == null) return false;

                    return _verifyByOcr
                        ? context.Verifier.OcrTextEquals(current, _text)
                        : Verifier.ChangedPixels(baseline!, current) >= ChangedPixelThreshold;
                },
                VerifyTimeoutMs,
                VerifyPollMs,
                () => context.IsAborted);
        }
    }
}
