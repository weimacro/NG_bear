using NG_bear.core.Hud;
using NG_bear.core.Logging;
using NG_bear.core.MultiInstance;
using NG_bear.core.Platform;
using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NG_bear.core.Scripting
{
    /// <summary>脚本结束方式。</summary>
    public enum ScriptOutcome
    {
        /// <summary>执行到末尾，没有显式判定成功/失败。</summary>
        Completed = 0,
        /// <summary>「停止脚本」块判定成功。</summary>
        Success,
        /// <summary>「停止脚本」块判定失败，或等待条件超时。</summary>
        Failed,
        /// <summary>用户停止。</summary>
        Stopped,
        /// <summary>执行异常。</summary>
        Error,
    }

    /// <summary>一次运行的最终结果。</summary>
    public sealed record ScriptRunResult(
        string ScriptName, ScriptOutcome Outcome, string Message, long ElapsedMs);

    /// <summary>
    /// 脚本执行器：把块树翻译成「取帧 → 判定 → 输入 → 等待」的真实动作。
    ///
    /// 约定与钓鱼 / 状态机一致：
    ///   · 画面只从 FrameHub 借，输入只走 ActionKit，不直接截图、不直接碰 IGameInputService；
    ///   · 单一后台线程顺序执行，没有并行分支：脚本里的「长线」就是条件循环；
    ///   · 每个等待都按 25ms 切片检查取消，Stop 最多等一次输入调用完成；
    ///   · 无论怎么结束，退出前都补抬左右键，避免把按键卡在按下状态。
    /// </summary>
    public sealed class ScriptRunner : IDisposable
    {
        private const int MaxFrameAgeMs = 300;
        private const int MaxDepth = 20;
        private const int OcrCacheMs = 300;
        private const int LoopDefaultIntervalMs = 10;

        private readonly IFrameProvider _frames;
        private readonly ITemplateMatcher _matcher;
        private readonly TemplateStore _templateStore;
        private readonly ScriptTemplateLibrary _templates;
        private readonly Automation.ActionKit _actions;
        private readonly IOcrEngine _ocr;
        private readonly ILogService _log;
        private readonly NotificationService _notify;

        private readonly object _sync = new();
        private CancellationTokenSource? _cts;
        private Task? _task;
        private volatile string _status = "未启动";
        private string _scriptName = "";

        public ScriptRunner(
            IFrameProvider frames,
            ITemplateMatcher matcher,
            TemplateStore templateStore,
            ScriptTemplateLibrary templates,
            Automation.ActionKit actions,
            IOcrEngine ocr,
            ILogService log,
            NotificationService notify)
        {
            _frames = frames;
            _matcher = matcher;
            _templateStore = templateStore;
            _templates = templates;
            _actions = actions;
            _ocr = ocr;
            _log = log;
            _notify = notify;
        }

        /// <summary>运行状态或状态文字变化（后台线程触发，界面自行切 UI 线程）。</summary>
        public event Action? StateChanged;

        /// <summary>一次运行结束（后台线程触发）。</summary>
        public event Action<ScriptRunResult>? Finished;

        public bool IsRunning
        {
            get { lock (_sync) return _task != null; }
        }

        public string StatusText => _status;

        public string CurrentScriptName => _scriptName;

        /// <summary>启动执行；已有任务在跑时返回 false。</summary>
        public bool Start(ScriptDocument document, IntPtr hwnd)
        {
            if (document == null) return false;

            if (hwnd == IntPtr.Zero)
            {
                SetStatus("没有找到游戏窗口");
                _log.Warning("脚本", "启动失败：没有找到游戏窗口");
                return false;
            }

            lock (_sync)
            {
                if (_task != null) return false;

                var cts = new CancellationTokenSource();
                _cts = cts;
                _scriptName = document.Name;
                SetStatus("准备中");

                // 执行期间用户可能继续在编辑器里改块：先拍一份快照，运行中的流程不再受界面改动影响
                ScriptDocument snapshot = Snapshot(document);
                _task = Task.Run(() => Run(snapshot, hwnd, cts.Token), CancellationToken.None);
            }

            _log.Info("脚本", $"开始执行「{document.Name}」（{document.CountBlocks()} 个块）");
            RaiseStateChanged();
            return true;
        }

        /// <summary>请求停止：立即生效，执行线程最多再完成一次正在进行的输入调用。</summary>
        public void Stop()
        {
            CancellationTokenSource? cts;
            lock (_sync) cts = _cts;

            if (cts == null) return;

            try
            {
                cts.Cancel();
                SetStatus("正在停止");
            }
            catch (ObjectDisposedException)
            {
                // 刚好在结束时释放，忽略
            }
        }

        /// <summary>深拷贝一份脚本：运行中的流程读快照，编辑器的改动不会与执行线程抢同一个字典。</summary>
        private static ScriptDocument Snapshot(ScriptDocument document)
        {
            try
            {
                string json = System.Text.Json.JsonSerializer.Serialize(document, Platform.JsonFile.Options);
                return System.Text.Json.JsonSerializer.Deserialize<ScriptDocument>(json, Platform.JsonFile.Options)
                    ?? document;
            }
            catch
            {
                return document;
            }
        }

        private void Run(ScriptDocument document, IntPtr hwnd, CancellationToken token)        {
            var watch = Stopwatch.StartNew();
            ScriptOutcome outcome;
            string message;

            SetStatus("运行中");

            try
            {
                var context = new ScriptContext(hwnd, token);
                StepResult result = ExecuteBlocks(document.Blocks, context, 0);

                outcome = result.Kind switch
                {
                    StepKind.Success => ScriptOutcome.Success,
                    StepKind.Failed => ScriptOutcome.Failed,
                    _ => ScriptOutcome.Completed,
                };
                message = result.Message ?? outcome switch
                {
                    ScriptOutcome.Success => "脚本执行成功",
                    ScriptOutcome.Failed => "脚本执行失败",
                    _ => "脚本执行完毕",
                };
            }
            catch (OperationCanceledException)
            {
                outcome = ScriptOutcome.Stopped;
                message = "已停止";
            }
            catch (Exception ex)
            {
                outcome = ScriptOutcome.Error;
                message = $"脚本异常：{ex.Message}";
                _log.Error("脚本", $"「{document.Name}」执行异常：{ex}");
            }
            finally
            {
                ReleaseMouseButtons(hwnd);
            }

            SetStatus(message);

            var runResult = new ScriptRunResult(document.Name, outcome, message, watch.ElapsedMilliseconds);
            _log.Info("脚本", $"「{document.Name}」结束：{message}（耗时 {runResult.ElapsedMs} 毫秒）");

            lock (_sync)
            {
                _cts?.Dispose();
                _cts = null;
                _task = null;
            }

            RaiseStateChanged();

            try
            {
                Finished?.Invoke(runResult);
            }
            catch (Exception ex)
            {
                _log.Warning("脚本", $"脚本结束回调异常：{ex.Message}");
            }
        }

        // ===== 块执行 =====

        private StepResult ExecuteBlocks(List<ScriptNode> nodes, ScriptContext context, int depth)
        {
            if (depth > MaxDepth)
            {
                _log.Error("脚本", $"块嵌套超过 {MaxDepth} 层，已中止执行");
                return StepResult.Failed("块嵌套层级过深");
            }

            foreach (ScriptNode node in nodes)
            {
                context.Token.ThrowIfCancellationRequested();

                StepResult result = ExecuteBlock(node, context, depth);
                if (result.Kind != StepKind.Continue) return result;
            }

            return StepResult.Continue;
        }

        private StepResult ExecuteBlock(ScriptNode node, ScriptContext context, int depth)
        {
            if (depth == 0)
                _log.Detail("脚本", $"执行块：{ScriptCatalog.BlockTitle(node.Kind)} · {ScriptCatalog.Describe(node)}");

            switch (node.Kind)
            {
                case ScriptCatalog.Wait:
                    return ExecuteWait(node, context);

                case ScriptCatalog.WaitUntil:
                    return ExecuteWaitUntil(node, context);

                case ScriptCatalog.If:
                    return ExecuteBlocks(Evaluate(node.Condition, context) ? node.Children : node.ElseChildren,
                        context, depth + 1);

                case ScriptCatalog.Loop:
                    return ExecuteLoop(node, context, depth);

                case ScriptCatalog.Mouse:
                    return ExecuteMouse(node, context);

                case ScriptCatalog.Key:
                    return ExecuteKey(node, context);

                case ScriptCatalog.Locate:
                    return ExecuteLocate(node, context);

                case ScriptCatalog.Baseline:
                    return ExecuteBaseline(node, context);

                case ScriptCatalog.Status:
                    return ExecuteStatus(node);

                case ScriptCatalog.Stop:
                    return ExecuteStop(node);

                default:
                    _log.Warning("脚本", $"未知块类型「{node.Kind}」，已跳过");
                    return StepResult.Continue;
            }
        }

        private StepResult ExecuteWait(ScriptNode node, ScriptContext context)
        {
            int min = Math.Max(0, node.GetInt("minMs", 0));
            int max = node.GetInt("maxMs", 0);
            int duration = max > min ? context.Random.Next(min, max + 1) : min;

            SleepInterruptible(duration, context.Token);
            return StepResult.Continue;
        }

        private StepResult ExecuteWaitUntil(ScriptNode node, ScriptContext context)
        {
            int interval = Math.Max(10, node.GetInt("intervalMs", 50));
            int timeout = node.GetInt("timeoutMs", 20000);
            bool failOnTimeout = !string.Equals(node.Get("onTimeout", "fail"), "continue", StringComparison.OrdinalIgnoreCase);

            long startedAt = Environment.TickCount64;

            while (true)
            {
                context.Token.ThrowIfCancellationRequested();

                if (Evaluate(node.Condition, context)) return StepResult.Continue;

                if (timeout > 0 && Environment.TickCount64 - startedAt >= timeout)
                {
                    string detail = ScriptCatalog.DescribeCondition(node.Condition);
                    _log.Detail("脚本", $"等待条件超时（{timeout} 毫秒）：{detail}");
                    return failOnTimeout ? StepResult.Failed($"等待超时：{detail}") : StepResult.Continue;
                }

                SleepInterruptible(interval, context.Token);
            }
        }

        private StepResult ExecuteLoop(ScriptNode node, ScriptContext context, int depth)
        {
            string mode = node.Get("mode", "count");
            int count = Math.Max(0, node.GetInt("count", 1));
            int durationMs = Math.Max(0, node.GetInt("durationMs", 0));
            int maxDurationMs = Math.Max(0, node.GetInt("maxDurationMs", 0));
            int interval = Math.Max(0, node.GetInt("intervalMs", LoopDefaultIntervalMs));
            string resultVar = node.Get("resultVar");

            long startedAt = Environment.TickCount64;
            int iterations = 0;

            while (true)
            {
                context.Token.ThrowIfCancellationRequested();

                long elapsed = Environment.TickCount64 - startedAt;

                if (maxDurationMs > 0 && elapsed >= maxDurationMs) break;

                switch (mode)
                {
                    case "count":
                        if (iterations >= count) goto Done;
                        break;

                    case "duration":
                        if (elapsed >= durationMs) goto Done;
                        break;

                    case "while":
                        if (!Evaluate(node.Condition, context)) goto Done;
                        break;

                    case "until":
                        if (Evaluate(node.Condition, context)) goto Done;
                        break;
                }

                StepResult result = ExecuteBlocks(node.Children, context, depth + 1);
                if (result.Kind != StepKind.Continue) return result;

                iterations++;

                if (interval > 0) SleepInterruptible(interval, context.Token);
            }

        Done:
            long total = Environment.TickCount64 - startedAt;

            if (!string.IsNullOrWhiteSpace(resultVar))
                context.Variables[resultVar] = total;

            _log.Detail("脚本", $"循环结束（{mode}，{iterations} 轮，{total} 毫秒）");
            return StepResult.Continue;
        }

        private StepResult ExecuteMouse(ScriptNode node, ScriptContext context)
        {
            string action = node.Get("action", "click");
            BackgroundMouseButton button = string.Equals(node.Get("button", "left"), "right", StringComparison.OrdinalIgnoreCase)
                ? BackgroundMouseButton.Right
                : BackgroundMouseButton.Left;
            bool system = !string.Equals(node.Get("mode", "system"), "background", StringComparison.OrdinalIgnoreCase);

            if (system)
            {
                // 真实按键默认作用于当前光标；指定了位置变量时先把光标移过去
                if (!string.IsNullOrWhiteSpace(node.Get("positionVar")))
                {
                    if (!TryGetVariablePosition(node, context, out int px, out int py))
                        return StepResult.Failed($"位置变量「{node.Get("positionVar")}」还没有值，请先用「查找模板」块查找");

                    MoveCursorToClient(context.Hwnd, px, py);
                }

                switch (action)
                {
                    case "down":
                        return _actions.SystemMouseDown(context.Hwnd, button)
                            ? StepResult.Continue
                            : StepResult.Failed("游戏不在前台，无法发送真实按键");

                    case "up":
                        _actions.SystemMouseUp(context.Hwnd, button);
                        return StepResult.Continue;

                    case "hold":
                        if (!_actions.SystemMouseDown(context.Hwnd, button))
                            return StepResult.Failed("游戏不在前台，无法发送真实按键");

                        SleepInterruptible(RandomDuration(node, context), context.Token);
                        _actions.SystemMouseUp(context.Hwnd, button);
                        return StepResult.Continue;

                    default:
                        if (!_actions.SystemMouseDown(context.Hwnd, button))
                            return StepResult.Failed("游戏不在前台，无法发送真实按键");

                        SleepInterruptible(80, context.Token);
                        _actions.SystemMouseUp(context.Hwnd, button);
                        return StepResult.Continue;
                }
            }

            if (!TryResolveClientPoint(node, context, out int x, out int y))
                return StepResult.Failed("没有可用画面，无法计算后台点击坐标");

            switch (action)
            {
                case "down":
                    _actions.MouseDown(context.Hwnd, button, x, y);
                    return StepResult.Continue;

                case "up":
                    _actions.MouseUp(context.Hwnd, button, x, y);
                    return StepResult.Continue;

                case "hold":
                    _actions.MouseDown(context.Hwnd, button, x, y);
                    SleepInterruptible(RandomDuration(node, context), context.Token);
                    _actions.MouseUp(context.Hwnd, button, x, y);
                    return StepResult.Continue;

                default:
                    _actions.Click(context.Hwnd, x, y);
                    return StepResult.Continue;
            }
        }

        private StepResult ExecuteKey(ScriptNode node, ScriptContext context)
        {
            string keyName = node.Get("key");

            if (string.IsNullOrWhiteSpace(keyName))
                return StepResult.Failed("「按键」块没有设置按键，请先在编辑器里获取按键");

            uint virtualKey = VirtualKeys.Resolve(keyName);
            string action = node.Get("action", "hold");

            if (string.Equals(action, "repeat", StringComparison.OrdinalIgnoreCase))
            {
                _actions.RepeatKey(context.Hwnd, virtualKey, Math.Max(1, node.GetInt("count", 3)));
                return StepResult.Continue;
            }

            if (string.Equals(action, "press", StringComparison.OrdinalIgnoreCase))
            {
                _actions.HoldKey(context.Hwnd, virtualKey, 45);
                return StepResult.Continue;
            }

            _actions.HoldKey(context.Hwnd, virtualKey, Math.Max(0, node.GetInt("holdMs", 500)));
            return StepResult.Continue;
        }

        /// <summary>查找模板并把命中位置（客户区中心像素）写进位置变量，供鼠标块点击。</summary>
        private StepResult ExecuteLocate(ScriptNode node, ScriptContext context)
        {
            string key = node.Get("template");
            string? path = _templates.Resolve(key);

            if (path == null)
            {
                LogConditionProblem(context, $"模板不存在：{key}");
                return MissResult(node);
            }

            Mat template;
            try
            {
                template = _templateStore.Get(path);
            }
            catch (Exception ex)
            {
                LogConditionProblem(context, $"模板加载失败：{ex.Message}");
                return MissResult(node);
            }

            using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);
            if (!lease.IsValid)
            {
                LogMissingFrame(context, "查找模板");
                return MissResult(node);
            }

            ScriptRoi roi = ScriptRoi.Parse(node.Get("roi"), ScriptRoi.Full);
            double threshold = Math.Clamp(node.GetDouble("threshold", 0.8), 0.3, 0.99);

            if (!ScriptVision.Match(lease.Image, template, roi, threshold, _matcher, out MatchResult result))
                return MissResult(node);

            string variable = node.Get("variable", "位置");
            var center = new System.Drawing.PointF(result.X + result.Width / 2f, result.Y + result.Height / 2f);
            context.Positions[variable] = center;

            _log.Detail("脚本", $"找到模板 {key}，写入位置变量 {variable} = ({center.X:0},{center.Y:0})");
            return StepResult.Continue;
        }

        private static StepResult MissResult(ScriptNode node)
            => string.Equals(node.Get("onMiss", "fail"), "continue", StringComparison.OrdinalIgnoreCase)
                ? StepResult.Continue
                : StepResult.Failed($"未找到模板：{node.Get("template")}");

        private StepResult ExecuteBaseline(ScriptNode node, ScriptContext context)
        {
            using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);
            if (!lease.IsValid)
            {
                LogMissingFrame(context, "记录像素基线");
                return StepResult.Failed("没有可用画面，无法记录像素基线");
            }

            string variable = node.Get("variable", "基线");
            ScriptRoi roi = ScriptRoi.Parse(node.Get("roi"), ScriptRoi.Full);
            double ratio = ScriptVision.MeasureRatio(lease.Image, roi, node.Get("color", "white"));

            context.Variables[variable] = ratio;
            _log.Detail("脚本", $"基线 {variable} = {ratio:P2}（区域 {roi}）");
            return StepResult.Continue;
        }

        private StepResult ExecuteStatus(ScriptNode node)
        {
            string text = node.Get("text");
            if (string.IsNullOrWhiteSpace(text)) return StepResult.Continue;

            SetStatus(text);
            _log.Info("脚本", text);

            if (node.GetBool("notify", true)) _notify.Show(text);
            return StepResult.Continue;
        }

        private StepResult ExecuteStop(ScriptNode node)
        {
            string text = node.Get("text");
            if (string.IsNullOrWhiteSpace(text)) text = "脚本已停止";

            return string.Equals(node.Get("result", "success"), "fail", StringComparison.OrdinalIgnoreCase)
                ? StepResult.Failed(text)
                : StepResult.Success(text);
        }

        // ===== 条件判定 =====

        private bool Evaluate(ScriptCondition? condition, ScriptContext context)
        {
            if (condition == null) return false;

            try
            {
                return condition.Kind switch
                {
                    ScriptCatalog.TemplateCondition => EvaluateTemplate(condition, context),
                    ScriptCatalog.PixelCondition => EvaluatePixel(condition, context),
                    ScriptCatalog.OcrCondition => EvaluateOcr(condition, context),
                    ScriptCatalog.VariableCondition => EvaluateVariable(condition, context),
                    _ => false,
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogMissingFrame(context, $"条件判定异常：{ex.Message}");
                return false;
            }
        }

        private bool EvaluateTemplate(ScriptCondition condition, ScriptContext context)
        {
            string key = condition.Get("template");
            string? path = _templates.Resolve(key);

            if (path == null)
            {
                LogConditionProblem(context, $"模板不存在：{key}");
                return false;
            }

            Mat template;
            try
            {
                template = _templateStore.Get(path);
            }
            catch (Exception ex)
            {
                LogConditionProblem(context, $"模板加载失败：{ex.Message}");
                return false;
            }

            ScriptRoi roi = ScriptRoi.Parse(condition.Get("roi"), ScriptRoi.Full);
            double threshold = Math.Clamp(condition.GetDouble("threshold", 0.8), 0.3, 0.99);
            int confirm = Math.Clamp(condition.GetInt("confirm", 1), 1, 10);

            for (int index = 0; index < confirm; index++)
            {
                context.Token.ThrowIfCancellationRequested();

                using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);
                if (!lease.IsValid)
                {
                    LogMissingFrame(context, "模板匹配");
                    return false;
                }

                if (!ScriptVision.Match(lease.Image, template, roi, threshold, _matcher, out _))
                    return false;

                if (index < confirm - 1) SleepInterruptible(50, context.Token);
            }

            return true;
        }

        private bool EvaluatePixel(ScriptCondition condition, ScriptContext context)
        {
            using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);
            if (!lease.IsValid)
            {
                LogMissingFrame(context, "像素判定");
                return false;
            }

            ScriptRoi roi = ScriptRoi.Parse(condition.Get("roi"), ScriptRoi.Full);
            double measured = ScriptVision.MeasureRatio(lease.Image, roi, condition.Get("color", "white"));

            double target;
            string variable = condition.Get("variable");

            if (!string.IsNullOrWhiteSpace(variable))
            {
                if (!context.Variables.TryGetValue(variable, out double baseline))
                {
                    LogConditionProblem(context, $"变量「{variable}」还没有值，请先用「记录像素基线」块记录");
                    return false;
                }

                target = baseline * condition.GetDouble("factor", 1) + condition.GetDouble("offset", 0);
            }
            else
            {
                target = condition.GetDouble("value", 0.05);
            }

            return ScriptVision.Compare(measured, condition.Get("op", "gt"), target);
        }

        private bool EvaluateOcr(ScriptCondition condition, ScriptContext context)
        {
            string expected = condition.Get("text");
            if (string.IsNullOrWhiteSpace(expected)) return false;

            long now = Environment.TickCount64;

            // OCR 单帧约几十毫秒，轮询间隔很短时复用最近一次结果，避免把线程顶满
            if (context.LastOcrText == null || now - context.LastOcrAt >= OcrCacheMs)
            {
                using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);
                if (!lease.IsValid)
                {
                    LogMissingFrame(context, "OCR 判定");
                    return false;
                }

                ScriptRoi roi = ScriptRoi.Parse(condition.Get("roi"), ScriptRoi.Full);
                using Mat? crop = RoiMatcher.Crop(lease.Image, roi.ToRectangleF(), out _, out _);
                if (crop == null || crop.Empty()) return false;

                OcrResult result = _ocr.Recognize(crop);
                context.LastOcrText = string.Join(" ",
                    result.Blocks.Select(b => b.Text?.Trim()).Where(t => !string.IsNullOrEmpty(t)));
                context.LastOcrAt = now;
            }

            return string.Equals(condition.Get("mode", "contains"), "equals", StringComparison.OrdinalIgnoreCase)
                ? string.Equals(context.LastOcrText, expected, StringComparison.Ordinal)
                : context.LastOcrText.Contains(expected, StringComparison.Ordinal);
        }

        private bool EvaluateVariable(ScriptCondition condition, ScriptContext context)
        {
            string name = condition.Get("variable");
            if (string.IsNullOrWhiteSpace(name)) return false;

            if (!context.Variables.TryGetValue(name, out double value))
            {
                LogConditionProblem(context, $"变量「{name}」还没有值");
                return false;
            }

            return ScriptVision.Compare(value, condition.Get("op", "gt"), condition.GetDouble("value", 0));
        }

        // ===== 辅助 =====

        private static int RandomDuration(ScriptNode node, ScriptContext context)
        {
            int min = Math.Max(0, node.GetInt("minMs", 1400));
            int max = node.GetInt("maxMs", 0);
            return max > min ? context.Random.Next(min, max + 1) : min;
        }

        private bool TryResolveClientPoint(ScriptNode node, ScriptContext context, out int x, out int y)
        {
            if (!string.IsNullOrWhiteSpace(node.Get("positionVar")))
                return TryGetVariablePosition(node, context, out x, out y);

            x = node.GetInt("x", -1);
            y = node.GetInt("y", -1);

            if (x >= 0 && y >= 0) return true;

            using FrameLease lease = _frames.Acquire(MaxFrameAgeMs);
            if (!lease.IsValid) return false;

            x = lease.Image.Width / 2;
            y = lease.Image.Height / 2;
            return true;
        }

        private static bool TryGetVariablePosition(ScriptNode node, ScriptContext context, out int x, out int y)
        {
            x = 0;
            y = 0;

            string name = node.Get("positionVar");
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (!context.Positions.TryGetValue(name, out System.Drawing.PointF point)) return false;

            x = (int)Math.Round(point.X);
            y = (int)Math.Round(point.Y);
            return true;
        }

        /// <summary>把系统光标移到客户区坐标（真实按键点击指定位置时用）。</summary>
        private static void MoveCursorToClient(IntPtr hwnd, int x, int y)
        {
            var point = new NativeMethods.POINT { X = x, Y = y };
            if (NativeMethods.ClientToScreenNative(hwnd, ref point))
                NativeMethods.SetCursorPos(point.X, point.Y);
        }

        private void ReleaseMouseButtons(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                _actions.SystemMouseUp(hwnd, BackgroundMouseButton.Left);
                _actions.SystemMouseUp(hwnd, BackgroundMouseButton.Right);
            }
            catch (Exception ex)
            {
                _log.Warning("脚本", $"补抬鼠标键失败：{ex.Message}");
            }
        }

        private static void SleepInterruptible(int milliseconds, CancellationToken token)
        {
            const int slice = 25;
            int remaining = milliseconds;

            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();

                int step = Math.Min(slice, remaining);
                Thread.Sleep(step);
                remaining -= step;
            }
        }

        private void LogMissingFrame(ScriptContext context, string scene)
        {
            long now = Environment.TickCount64;
            if (now - context.LastFrameLogAt < 2000) return;

            context.LastFrameLogAt = now;
            _log.Detail("脚本", $"{scene}：没有可用画面（游戏不在前台或窗口已最小化）");
        }

        private void LogConditionProblem(ScriptContext context, string message)
        {
            long now = Environment.TickCount64;
            if (now - context.LastConditionLogAt < 2000) return;

            context.LastConditionLogAt = now;
            _log.Warning("脚本", message);
        }

        private void SetStatus(string text) => _status = text;

        private void RaiseStateChanged()
        {
            try
            {
                StateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.Warning("脚本", $"状态回调异常：{ex.Message}");
            }
        }

        public void Dispose() => Stop();

        // ===== 运行时上下文 =====

        private enum StepKind
        {
            Continue = 0,
            Success,
            Failed,
        }

        private readonly struct StepResult
        {
            private StepResult(StepKind kind, string? message)
            {
                Kind = kind;
                Message = message;
            }

            public StepKind Kind { get; }
            public string? Message { get; }

            public static StepResult Continue => new(StepKind.Continue, null);

            public static StepResult Success(string? message) => new(StepKind.Success, message);

            public static StepResult Failed(string? message) => new(StepKind.Failed, message);
        }

        private sealed class ScriptContext
        {
            public ScriptContext(IntPtr hwnd, CancellationToken token)
            {
                Hwnd = hwnd;
                Token = token;
            }

            public IntPtr Hwnd { get; }
            public CancellationToken Token { get; }
            public Random Random { get; } = new();
            public Dictionary<string, double> Variables { get; } = new(StringComparer.Ordinal);

            /// <summary>「查找模板」写进来的客户区坐标，供鼠标块引用。</summary>
            public Dictionary<string, System.Drawing.PointF> Positions { get; } = new(StringComparer.Ordinal);

            public long LastFrameLogAt { get; set; }
            public long LastConditionLogAt { get; set; }
            public long LastOcrAt { get; set; }
            public string? LastOcrText { get; set; }
        }
    }
}
