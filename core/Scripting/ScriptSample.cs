namespace NG_bear.core.Scripting
{
    /// <summary>一条示例的定义：名字、一句说明、是否进阶、如何生成。</summary>
    public sealed record ScriptSampleDefinition(
        string Name, string Description, bool Advanced, System.Func<ScriptDocument> Factory);

    /// <summary>
    /// 内置示例脚本：用块把「钓鱼」整轮流程拼出来。
    ///
    /// 它同时是脚本能力的验收用例：如果这份脚本能在块编辑器里读懂、能按预期跑起来，
    /// 说明能力面（取帧 / 模板 / 像素 / 输入 / 等待 / 上报）是够用的。
    /// 自动钓鱼属于进阶示例；另外提供三个入门示例，让没有编程经验的玩家先看懂「步骤顺序」。
    /// </summary>
    public static class ScriptSample
    {
        /// <summary>「从示例创建」的候选列表：入门示例在前，进阶示例在后。</summary>
        public static System.Collections.Generic.IReadOnlyList<ScriptSampleDefinition> List()
            => new[]
            {
                new ScriptSampleDefinition("等待并提示", "等待一小段时间，然后显示一条提示。用于认识步骤顺序和等待。", false, CreateWaitAndNotifySample),
                new ScriptSampleDefinition("键盘操作", "按下一个按键，再等待并提示。运行前请确认目标按键不会误触发游戏操作。", false, CreateKeySample),
                new ScriptSampleDefinition("找到目标后点击", "查找目标图案，再点击刚才找到的位置。演示识别结果如何交给下一步。", false, CreateLocateAndClickSample),
                new ScriptSampleDefinition("自动钓鱼（进阶）", "抛竿 → 等上钩 → 长按收杆的完整钓鱼流程。", true, CreateFishingSample),
            };

        /// <summary>入门示例 1：等待 + 提示。</summary>
        public static ScriptDocument CreateWaitAndNotifySample()
        {
            var document = new ScriptDocument
            {
                Name = "等待并提示",
                Description = "最简单的流程：等待一秒，再显示提示。可自行修改等待时长。",
            };

            document.Blocks.Add(Wait(1000));
            document.Blocks.Add(Status("操作完成", notify: true));

            return document;
        }

        /// <summary>入门示例 2：按键 + 提示。</summary>
        public static ScriptDocument CreateKeySample()
        {
            var document = new ScriptDocument
            {
                Name = "键盘操作",
                Description = "按下 W 键，再等待并提示。运行前请确认目标按键，避免误触发游戏操作。",
            };

            var key = new ScriptNode { Kind = ScriptCatalog.Key };
            key.Set("key", "W");
            key.Set("action", "press");
            key.Set("holdMs", 500);
            key.Set("count", 3);
            document.Blocks.Add(key);

            document.Blocks.Add(Wait(500));
            document.Blocks.Add(Status("按键已按下", notify: true));

            return document;
        }

        /// <summary>入门示例 3：查找目标 + 点击找到的位置。</summary>
        public static ScriptDocument CreateLocateAndClickSample()
        {
            var document = new ScriptDocument
            {
                Name = "找到目标后点击",
                Description = "查找目标图案并记住位置，再点击刚才找到的位置。需要先选择一个目标图案。",
            };

            var locate = new ScriptNode { Kind = ScriptCatalog.Locate };
            locate.Set("template", "");
            locate.Set("roi", "0,0,1,1");
            locate.Set("threshold", 0.8);
            locate.Set("variable", "位置");
            locate.Set("onMiss", "fail");
            document.Blocks.Add(locate);

            var click = new ScriptNode { Kind = ScriptCatalog.Mouse };
            click.Set("action", "click");
            click.Set("button", "left");
            click.Set("mode", "system");
            click.Set("positionVar", "位置");
            document.Blocks.Add(click);

            document.Blocks.Add(Status("已点击目标", notify: true));

            return document;
        }

        // 右下角快捷栏（world_hud）：世界内常驻，钓鱼开始时消失、结束时回来
        private static readonly ScriptRoi WorldRoi = new(0.82f, 0.70f, 0.18f, 0.30f);
        // 准星附近水面：上钩时白色气泡在这里突增
        private static readonly ScriptRoi WaterRoi = new(0.40f, 0.40f, 0.20f, 0.22f);
        // 右侧鱼竿：红竿时强红像素占比抬升
        private static readonly ScriptRoi RodRoi = new(0.68f, 0.12f, 0.32f, 0.88f);

        private const string WorldHudTemplate = "in_world/world_hud_template.png";

        public static ScriptDocument CreateFishingSample()
        {
            var document = new ScriptDocument
            {
                Name = "示例-自动钓鱼",
                Description = "抛竿 → 等上钩 → 长按收杆，鱼竿变红就松手、恢复后继续；收杆超过 3 秒判定成功。"
                    + "运行前请先在启动页启动辅助，并保证游戏窗口在前台。",
            };

            document.Blocks.Add(WaitUntil(
                Template(WorldHudTemplate, WorldRoi, 0.8, 3),
                intervalMs: 200, timeoutMs: 120000, onTimeout: "fail"));

            document.Blocks.Add(MouseHold("right", 1400, 2000));

            document.Blocks.Add(Wait(1500));

            document.Blocks.Add(Baseline("水面白色", WaterRoi, "white"));

            document.Blocks.Add(WaitUntil(
                Pixel(WaterRoi, "white", "gt", variable: "水面白色", factor: 1.2, offset: 0),
                intervalMs: 50, timeoutMs: 20000, onTimeout: "fail"));

            document.Blocks.Add(Baseline("鱼竿红色", RodRoi, "red"));

            document.Blocks.Add(Mouse("down", "left"));

            var reel = new ScriptNode { Kind = ScriptCatalog.Loop };
            reel.Set("mode", "until");
            reel.Set("maxDurationMs", 60000);
            reel.Set("resultVar", "收杆耗时");
            reel.Set("intervalMs", 0);
            reel.Condition = Template(WorldHudTemplate, WorldRoi, 0.8, 1);

            var redCheck = new ScriptNode { Kind = ScriptCatalog.If };
            redCheck.Condition = Pixel(RodRoi, "red", "gt", variable: "鱼竿红色", factor: 1, offset: 0.02);
            redCheck.Children.Add(Mouse("up", "left"));
            redCheck.Children.Add(WaitUntil(
                Pixel(RodRoi, "red", "lte", variable: "鱼竿红色", factor: 1, offset: 0.02),
                intervalMs: 50, timeoutMs: 5000, onTimeout: "continue"));
            redCheck.Children.Add(Mouse("down", "left"));
            reel.Children.Add(redCheck);
            reel.Children.Add(Wait(30));
            document.Blocks.Add(reel);

            document.Blocks.Add(Mouse("up", "left"));

            var success = new ScriptNode { Kind = ScriptCatalog.If };
            success.Condition = Variable("收杆耗时", "gt", 3000);
            success.Children.Add(Status("钓鱼成功", notify: true));
            success.Children.Add(Stop("钓鱼成功", success: true));
            success.ElseChildren.Add(Status("钓鱼失败", notify: true));
            success.ElseChildren.Add(Stop("收杆时长不足 3 秒", success: false));
            document.Blocks.Add(success);

            return document;
        }

        private static ScriptNode Wait(int milliseconds)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.Wait };
            node.Set("minMs", milliseconds);
            node.Set("maxMs", 0);
            return node;
        }

        private static ScriptNode WaitUntil(ScriptCondition condition, int intervalMs, int timeoutMs, string onTimeout)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.WaitUntil, Condition = condition };
            node.Set("intervalMs", intervalMs);
            node.Set("timeoutMs", timeoutMs);
            node.Set("onTimeout", onTimeout);
            return node;
        }

        private static ScriptNode Mouse(string action, string button)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.Mouse };
            node.Set("action", action);
            node.Set("button", button);
            node.Set("mode", "system");
            return node;
        }

        private static ScriptNode MouseHold(string button, int minMs, int maxMs)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.Mouse };
            node.Set("action", "hold");
            node.Set("button", button);
            node.Set("mode", "system");
            node.Set("minMs", minMs);
            node.Set("maxMs", maxMs);
            return node;
        }

        private static ScriptNode Baseline(string variable, ScriptRoi roi, string color)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.Baseline };
            node.Set("variable", variable);
            node.Set("roi", roi.ToString());
            node.Set("color", color);
            return node;
        }

        private static ScriptNode Status(string text, bool notify)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.Status };
            node.Set("text", text);
            node.Set("notify", notify);
            return node;
        }

        private static ScriptNode Stop(string text, bool success)
        {
            var node = new ScriptNode { Kind = ScriptCatalog.Stop };
            node.Set("text", text);
            node.Set("result", success ? "success" : "fail");
            return node;
        }

        private static ScriptCondition Template(string template, ScriptRoi roi, double threshold, int confirm)
        {
            var condition = new ScriptCondition { Kind = ScriptCatalog.TemplateCondition };
            condition.Set("template", template);
            condition.Set("roi", roi.ToString());
            condition.Set("threshold", threshold.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            condition.Set("confirm", confirm.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return condition;
        }

        private static ScriptCondition Pixel(ScriptRoi roi, string color, string op,
            string variable, double factor, double offset)
        {
            var condition = new ScriptCondition { Kind = ScriptCatalog.PixelCondition };
            condition.Set("roi", roi.ToString());
            condition.Set("color", color);
            condition.Set("op", op);
            condition.Set("variable", variable);
            condition.Set("factor", factor.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            condition.Set("offset", offset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            condition.Set("value", "0.05");
            return condition;
        }

        private static ScriptCondition Variable(string name, string op, double value)
        {
            var condition = new ScriptCondition { Kind = ScriptCatalog.VariableCondition };
            condition.Set("variable", name);
            condition.Set("op", op);
            condition.Set("value", value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            return condition;
        }
    }
}
