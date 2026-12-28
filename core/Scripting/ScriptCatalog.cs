using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NG_bear.core.Scripting
{
    /// <summary>脚本块的参数控件类型（编辑器据此选控件，执行器只认字符串值）。</summary>
    public enum ScriptParamKind
    {
        Text = 0,
        Number,
        Choice,
        Bool,
        Roi,
        Template,
        Key,

        /// <summary>毫秒时长：编辑器里按「秒」显示，存储仍是毫秒字符串，与旧脚本兼容。</summary>
        Duration,
    }

    /// <summary>下拉选项：Value 存进脚本，Label 显示给人看。</summary>
    public sealed record ScriptChoice(string Value, string Label);

    /// <summary>一个参数的定义。</summary>
    public sealed class ScriptParamSpec
    {
        public required string Key { get; init; }

        public required string Label { get; init; }

        public ScriptParamKind Kind { get; init; } = ScriptParamKind.Text;

        public string Default { get; init; } = "";

        public string Hint { get; init; } = "";

        public IReadOnlyList<ScriptChoice> Choices { get; init; } = Array.Empty<ScriptChoice>();

        /// <summary>高级参数：默认收进「更多设置」，不打扰普通用户。</summary>
        public bool IsAdvanced { get; init; }

        /// <summary>可选的显示条件：另一个参数等于某个值时本参数才出现。</summary>
        public string? VisibleWhenKey { get; init; }

        /// <summary>期望值，可用 | 分隔多个；为 null 表示「该参数为空时显示」。</summary>
        public string? VisibleWhenValue { get; init; }

        /// <summary>为 true 时表示「VisibleWhenKey 有值就显示」。</summary>
        public bool VisibleWhenFilled { get; init; }

        /// <summary>另一个参数有值时隐藏本参数（用于「位置变量填了就隐藏坐标」这类互斥）。</summary>
        public string? HiddenWhenFilledKey { get; init; }

        public bool IsVisibleFor(Func<string, string> readKey)
        {
            if (VisibleWhenKey != null)
            {
                string actual = readKey(VisibleWhenKey);

                if (VisibleWhenFilled)
                {
                    if (string.IsNullOrWhiteSpace(actual)) return false;
                }
                else if (VisibleWhenValue == null)
                {
                    if (!string.IsNullOrWhiteSpace(actual)) return false;
                }
                else
                {
                    bool matched = VisibleWhenValue
                        .Split('|')
                        .Any(value => string.Equals(actual, value, StringComparison.OrdinalIgnoreCase));

                    if (!matched) return false;
                }
            }

            if (HiddenWhenFilledKey != null && !string.IsNullOrWhiteSpace(readKey(HiddenWhenFilledKey)))
                return false;

            return true;
        }
    }

    /// <summary>一个块的定义。</summary>
    public sealed class ScriptBlockSpec
    {
        public required string Kind { get; init; }

        public required string Title { get; init; }

        /// <summary>给普通用户看的一句说明，用于积木选择窗口。</summary>
        public string Description { get; init; } = "";

        /// <summary>所属分类（游戏操作 / 画面识别 / 流程控制 / 提示与结束）。</summary>
        public string Category { get; init; } = ScriptCatalog.CategoryFlow;

        /// <summary>进阶积木：在选择窗口里放到次要位置（如「记录颜色基准」）。</summary>
        public bool IsAdvanced { get; init; }

        /// <summary>WPF-UI 的 SymbolRegular 名称（编辑器用）。</summary>
        public string Icon { get; init; } = "Code24";

        public IReadOnlyList<ScriptParamSpec> Parameters { get; init; } = Array.Empty<ScriptParamSpec>();

        /// <summary>是否有「真分支 / 循环体」子块。</summary>
        public bool HasChildren { get; init; }

        /// <summary>是否有「假分支」子块。</summary>
        public bool HasElseChildren { get; init; }

        /// <summary>是否需要配置条件。</summary>
        public bool HasCondition { get; init; }

        /// <summary>参与条件判定的条件类型限制（空 = 任意）。</summary>
        public IReadOnlyList<string> ConditionKinds { get; init; } = Array.Empty<string>();

        /// <summary>供无障碍/自动化读取的显示名。</summary>
        public override string ToString() => Title;
    }

    /// <summary>一个条件的定义。</summary>
    public sealed class ScriptConditionSpec
    {
        public required string Kind { get; init; }

        public required string Title { get; init; }

        /// <summary>给普通用户看的一句用途说明。</summary>
        public string Description { get; init; } = "";

        /// <summary>进阶条件：整体归入高级，例如「数值比较」。</summary>
        public bool IsAdvanced { get; init; }

        public IReadOnlyList<ScriptParamSpec> Parameters { get; init; } = Array.Empty<ScriptParamSpec>();

        /// <summary>供无障碍/自动化读取的显示名。</summary>
        public override string ToString() => Title;
    }

    /// <summary>
    /// 脚本能力面：块与条件的唯一清单。
    ///
    /// 编辑器从这里生成参数控件，执行器从这里取默认值，两边不各写一份参数名。
    /// 新增一个块 = 加一条清单 + 在执行器里加一个分支，脚本文件格式不变。
    /// 普通 / 高级参数只影响编辑器展示，不改脚本 JSON 含义。
    /// </summary>
    public static class ScriptCatalog
    {
        // ===== 块类型（Kind 字符串保持不变，旧脚本兼容） =====
        public const string Wait = "wait";
        public const string WaitUntil = "waitUntil";
        public const string If = "if";
        public const string Loop = "loop";
        public const string Mouse = "mouse";
        public const string Key = "key";
        public const string Locate = "locate";
        public const string Baseline = "baseline";
        public const string Status = "status";
        public const string Stop = "stop";

        // ===== 条件类型 =====
        public const string TemplateCondition = "template";
        public const string PixelCondition = "pixel";
        public const string OcrCondition = "ocr";
        public const string VariableCondition = "variable";

        // ===== 分类（只影响编辑器展示） =====
        public const string CategoryAction = "游戏操作";
        public const string CategoryVision = "画面识别";
        public const string CategoryFlow = "流程控制";
        public const string CategoryEnd = "提示与结束";

        /// <summary>分类显示顺序（选择窗口左侧导航）。</summary>
        public static readonly IReadOnlyList<string> Categories = new[]
        {
            CategoryAction, CategoryVision, CategoryFlow, CategoryEnd,
        };

        // ===== 颜色 =====
        public static readonly IReadOnlyList<ScriptChoice> Colors = new[]
        {
            new ScriptChoice("white", "白色（水面 / 气泡）"),
            new ScriptChoice("lightblue", "浅蓝色（水花）"),
            new ScriptChoice("red", "红色（红竿 / 红色提示）"),
            new ScriptChoice("green", "绿色"),
        };

        // ===== 比较符 =====
        public static readonly IReadOnlyList<ScriptChoice> Operators = new[]
        {
            new ScriptChoice("gt", "大于 >"),
            new ScriptChoice("gte", "大于等于 ≥"),
            new ScriptChoice("lt", "小于 <"),
            new ScriptChoice("lte", "小于等于 ≤"),
        };

        /// <summary>全部块定义，顺序就是编辑器「添加块」里的顺序。</summary>
        public static readonly IReadOnlyList<ScriptBlockSpec> Blocks = new[]
        {
            new ScriptBlockSpec
            {
                Kind = Wait,
                Title = "等待一段时间",
                Description = "暂停后续操作一段时间。",
                Category = CategoryFlow,
                Icon = "Timer24",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "minMs", Label = "等待时长", Kind = ScriptParamKind.Duration, Default = "500",
                        Hint = "以秒为单位，例如 0.5 表示半秒",
                    },
                    new ScriptParamSpec
                    {
                        Key = "maxMs", Label = "随机时长上限", Kind = ScriptParamKind.Duration, Default = "0",
                        Hint = "秒；设置后会在起始时长和上限之间随机等待，0 表示固定时长", IsAdvanced = true,
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = WaitUntil,
                Title = "等待画面条件",
                Description = "等待指定图案、文字或画面条件出现后继续。",
                Category = CategoryFlow,
                Icon = "Search24",
                HasCondition = true,
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "timeoutMs", Label = "最多等待", Kind = ScriptParamKind.Duration, Default = "20000",
                        Hint = "以秒为单位；0 表示一直等",
                    },
                    new ScriptParamSpec
                    {
                        Key = "intervalMs", Label = "检测间隔", Kind = ScriptParamKind.Number, Default = "50",
                        Hint = "毫秒；检测得越频繁越灵敏，但也越耗资源", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "onTimeout", Label = "超时后", Kind = ScriptParamKind.Choice, Default = "fail",
                        Choices = new[]
                        {
                            new ScriptChoice("fail", "判定失败并停止脚本"),
                            new ScriptChoice("continue", "跳过，继续执行"),
                        },
                        IsAdvanced = true,
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = If,
                Title = "如果满足条件",
                Description = "条件满足时执行里面的步骤，否则执行「否则」里的步骤。",
                Category = CategoryFlow,
                Icon = "Branch24",
                HasCondition = true,
                HasChildren = true,
                HasElseChildren = true,
            },
            new ScriptBlockSpec
            {
                Kind = Loop,
                Title = "重复执行",
                Description = "按指定次数、时长或条件重复里面的步骤。",
                Category = CategoryFlow,
                Icon = "ArrowRepeatAll24",
                HasCondition = true,
                HasChildren = true,
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "mode", Label = "重复方式", Kind = ScriptParamKind.Choice, Default = "count",
                        Choices = new[]
                        {
                            new ScriptChoice("count", "重复指定次数"),
                            new ScriptChoice("duration", "持续一段时间"),
                            new ScriptChoice("while", "条件成立期间重复"),
                            new ScriptChoice("until", "重复直到条件成立"),
                        },
                    },
                    new ScriptParamSpec
                    {
                        Key = "count", Label = "重复次数", Kind = ScriptParamKind.Number, Default = "3",
                        VisibleWhenKey = "mode", VisibleWhenValue = "count",
                    },
                    new ScriptParamSpec
                    {
                        Key = "durationMs", Label = "持续时间", Kind = ScriptParamKind.Duration, Default = "60000",
                        Hint = "秒", VisibleWhenKey = "mode", VisibleWhenValue = "duration",
                    },
                    new ScriptParamSpec
                    {
                        Key = "intervalMs", Label = "每轮间隔", Kind = ScriptParamKind.Number, Default = "10",
                        Hint = "毫秒", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "maxDurationMs", Label = "最长运行", Kind = ScriptParamKind.Duration, Default = "0",
                        Hint = "秒；0 表示不限。按条件循环时建议填写，防止一直等下去",
                        VisibleWhenKey = "mode", VisibleWhenValue = "while|until", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "resultVar", Label = "记录耗时到变量", Kind = ScriptParamKind.Text, Default = "",
                        Hint = "可留空；填变量名后，实际循环耗时（毫秒）写入该变量", IsAdvanced = true,
                    },
                },
                ConditionKinds = new[] { TemplateCondition, PixelCondition, OcrCondition, VariableCondition },
            },
            new ScriptBlockSpec
            {
                Kind = Mouse,
                Title = "鼠标操作",
                Description = "单击、按住或释放鼠标按键。",
                Category = CategoryAction,
                Icon = "Cursor24",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "action", Label = "操作", Kind = ScriptParamKind.Choice, Default = "click",
                        Choices = new[]
                        {
                            new ScriptChoice("click", "单击"),
                            new ScriptChoice("down", "按下并保持"),
                            new ScriptChoice("up", "抬起"),
                            new ScriptChoice("hold", "长按"),
                        },
                    },
                    new ScriptParamSpec
                    {
                        Key = "button", Label = "鼠标按键", Kind = ScriptParamKind.Choice, Default = "left",
                        Choices = new[] { new ScriptChoice("left", "左键"), new ScriptChoice("right", "右键") },
                    },
                    new ScriptParamSpec
                    {
                        Key = "minMs", Label = "长按时长", Kind = ScriptParamKind.Duration, Default = "1400",
                        Hint = "秒", VisibleWhenKey = "action", VisibleWhenValue = "hold",
                    },
                    new ScriptParamSpec
                    {
                        Key = "maxMs", Label = "随机长按上限", Kind = ScriptParamKind.Duration, Default = "2000",
                        Hint = "秒；0 表示固定时长", VisibleWhenKey = "action", VisibleWhenValue = "hold", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "mode", Label = "输入方式", Kind = ScriptParamKind.Choice, Default = "system",
                        Choices = new[]
                        {
                            new ScriptChoice("system", "前台操作"),
                            new ScriptChoice("background", "后台操作"),
                        },
                        Hint = "前台操作需游戏窗口在前台；后台操作尝试不切换焦点发送窗口消息，部分游戏可能不支持",
                        IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "positionVar", Label = "使用上一步找到的位置", Kind = ScriptParamKind.Text, Default = "",
                        Hint = "留空则用当前光标 / 下面的坐标；填写后点击该位置（配合「查找画面目标」块）",
                        IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "x", Label = "X 坐标", Kind = ScriptParamKind.Number, Default = "-1",
                        Hint = "客户区像素；-1 表示画面中心",
                        VisibleWhenKey = "mode", VisibleWhenValue = "background",
                        HiddenWhenFilledKey = "positionVar", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "y", Label = "Y 坐标", Kind = ScriptParamKind.Number, Default = "-1",
                        Hint = "客户区像素；-1 表示画面中心",
                        VisibleWhenKey = "mode", VisibleWhenValue = "background",
                        HiddenWhenFilledKey = "positionVar", IsAdvanced = true,
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = Key,
                Title = "键盘操作",
                Description = "按下、按住或连续触发一个键盘按键。",
                Category = CategoryAction,
                Icon = "Keyboard24",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "key", Label = "按键", Kind = ScriptParamKind.Key, Default = "SPACE",
                        Hint = "点击后按下键盘上的目标按键",
                    },
                    new ScriptParamSpec
                    {
                        Key = "action", Label = "操作", Kind = ScriptParamKind.Choice, Default = "hold",
                        Choices = new[]
                        {
                            new ScriptChoice("hold", "按住"),
                            new ScriptChoice("press", "单击"),
                            new ScriptChoice("repeat", "连按"),
                        },
                    },
                    new ScriptParamSpec
                    {
                        Key = "holdMs", Label = "按住时长", Kind = ScriptParamKind.Duration, Default = "500",
                        Hint = "秒", VisibleWhenKey = "action", VisibleWhenValue = "hold",
                    },
                    new ScriptParamSpec
                    {
                        Key = "count", Label = "连按次数", Kind = ScriptParamKind.Number, Default = "3",
                        VisibleWhenKey = "action", VisibleWhenValue = "repeat",
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = Locate,
                Title = "查找画面目标",
                Description = "在游戏画面中寻找指定图案，并记住它的位置。",
                Category = CategoryVision,
                Icon = "Search24",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "template", Label = "目标图案", Kind = ScriptParamKind.Template, Default = "",
                        Hint = "从已有图案选择，或点「从游戏画面截取」新建",
                    },
                    new ScriptParamSpec
                    {
                        Key = "roi", Label = "检测范围", Kind = ScriptParamKind.Roi, Default = "0,0,1,1",
                    },
                    new ScriptParamSpec
                    {
                        Key = "threshold", Label = "识别灵敏度", Kind = ScriptParamKind.Number, Default = "0.8",
                        Hint = "0.5 ~ 0.99，越高越严格", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "variable", Label = "位置记录名称", Kind = ScriptParamKind.Text, Default = "位置",
                        Hint = "命中后把坐标写入该名称，供「鼠标操作」的「使用上一步找到的位置」引用", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "onMiss", Label = "未找到时", Kind = ScriptParamKind.Choice, Default = "fail",
                        Choices = new[]
                        {
                            new ScriptChoice("fail", "判定失败并停止脚本"),
                            new ScriptChoice("continue", "跳过，继续执行"),
                        },
                        IsAdvanced = true,
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = Baseline,
                Title = "记录颜色基准",
                Description = "记录指定区域当前的颜色情况，供后续比较。属于进阶识别能力。",
                Category = CategoryVision,
                IsAdvanced = true,
                Icon = "ColorBackground24",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "roi", Label = "记录区域", Kind = ScriptParamKind.Roi, Default = "0,0,1,1",
                    },
                    new ScriptParamSpec
                    {
                        Key = "color", Label = "观察颜色", Kind = ScriptParamKind.Choice, Default = "white", Choices = Colors,
                    },
                    new ScriptParamSpec
                    {
                        Key = "variable", Label = "基准名称", Kind = ScriptParamKind.Text, Default = "基线",
                        Hint = "后续「指定区域的颜色达到条件」里引用这个名字", IsAdvanced = true,
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = Status,
                Title = "显示提示",
                Description = "在 NG_bear 中显示一条运行提示。",
                Category = CategoryEnd,
                Icon = "Info24",
                Parameters = new[]
                {
                    new ScriptParamSpec { Key = "text", Label = "提示内容", Kind = ScriptParamKind.Text, Default = "操作完成" },
                    new ScriptParamSpec
                    {
                        Key = "notify", Label = "同时显示弹出提示", Kind = ScriptParamKind.Bool, Default = "true", IsAdvanced = true,
                    },
                },
            },
            new ScriptBlockSpec
            {
                Kind = Stop,
                Title = "结束脚本",
                Description = "主动结束当前脚本，并标记成功或失败。",
                Category = CategoryEnd,
                Icon = "Stop24",
                Parameters = new[]
                {
                    new ScriptParamSpec { Key = "text", Label = "结束说明", Kind = ScriptParamKind.Text, Default = "操作完成" },
                    new ScriptParamSpec
                    {
                        Key = "result", Label = "结束结果", Kind = ScriptParamKind.Choice, Default = "success",
                        Choices = new[] { new ScriptChoice("success", "成功"), new ScriptChoice("fail", "失败") },
                    },
                },
            },
        };

        /// <summary>全部条件定义。</summary>
        public static readonly IReadOnlyList<ScriptConditionSpec> Conditions = new[]
        {
            new ScriptConditionSpec
            {
                Kind = TemplateCondition,
                Title = "画面中出现指定图案",
                Description = "判断游戏画面中是否出现用户选择的图案。",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "template", Label = "目标图案", Kind = ScriptParamKind.Template, Default = "",
                    },
                    new ScriptParamSpec
                    {
                        Key = "roi", Label = "检测范围", Kind = ScriptParamKind.Roi, Default = "0,0,1,1",
                    },
                    new ScriptParamSpec
                    {
                        Key = "threshold", Label = "识别灵敏度", Kind = ScriptParamKind.Number, Default = "0.8",
                        Hint = "0.5 ~ 0.99", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "confirm", Label = "连续确认次数", Kind = ScriptParamKind.Number, Default = "1",
                        Hint = "连续多少帧命中才判定成立；用于防抖", IsAdvanced = true,
                    },
                },
            },
            new ScriptConditionSpec
            {
                Kind = PixelCondition,
                Title = "指定区域的颜色达到条件",
                Description = "判断指定区域内某种颜色的占比是否达到要求。",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "roi", Label = "检测范围", Kind = ScriptParamKind.Roi, Default = "0,0,1,1",
                    },
                    new ScriptParamSpec
                    {
                        Key = "color", Label = "颜色", Kind = ScriptParamKind.Choice, Default = "white", Choices = Colors,
                    },
                    new ScriptParamSpec
                    {
                        Key = "op", Label = "比较关系", Kind = ScriptParamKind.Choice, Default = "gt", Choices = Operators,
                    },
                    new ScriptParamSpec
                    {
                        Key = "value", Label = "目标值", Kind = ScriptParamKind.Number, Default = "0.05",
                        Hint = "0~1 的比例，例如 0.05 表示 5%", VisibleWhenKey = "variable", VisibleWhenValue = null,
                    },
                    new ScriptParamSpec
                    {
                        Key = "variable", Label = "基准记录引用", Kind = ScriptParamKind.Text, Default = "",
                        Hint = "留空则用上面的固定目标值；填写后与「记录颜色基准」的基准比较", IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "factor", Label = "系数", Kind = ScriptParamKind.Number, Default = "1",
                        Hint = "目标值 = 基准 × 系数 + 偏移", VisibleWhenKey = "variable", VisibleWhenFilled = true, IsAdvanced = true,
                    },
                    new ScriptParamSpec
                    {
                        Key = "offset", Label = "偏移", Kind = ScriptParamKind.Number, Default = "0",
                        VisibleWhenKey = "variable", VisibleWhenFilled = true, IsAdvanced = true,
                    },
                },
            },
            new ScriptConditionSpec
            {
                Kind = OcrCondition,
                Title = "画面中出现指定文字",
                Description = "判断游戏画面中是否出现输入的文字。",
                Parameters = new[]
                {
                    new ScriptParamSpec
                    {
                        Key = "roi", Label = "检测范围", Kind = ScriptParamKind.Roi, Default = "0,0,1,1",
                    },
                    new ScriptParamSpec { Key = "text", Label = "要查找的文字", Kind = ScriptParamKind.Text, Default = "" },
                    new ScriptParamSpec
                    {
                        Key = "mode", Label = "匹配方式", Kind = ScriptParamKind.Choice, Default = "contains",
                        Choices = new[] { new ScriptChoice("contains", "包含"), new ScriptChoice("equals", "完全一致") },
                    },
                },
            },
            new ScriptConditionSpec
            {
                Kind = VariableCondition,
                Title = "数值比较（高级）",
                Description = "对脚本内部记录的数值进行比较。",
                IsAdvanced = true,
                Parameters = new[]
                {
                    new ScriptParamSpec { Key = "variable", Label = "变量名", Kind = ScriptParamKind.Text, Default = "", IsAdvanced = true },
                    new ScriptParamSpec { Key = "op", Label = "比较", Kind = ScriptParamKind.Choice, Default = "gt", Choices = Operators, IsAdvanced = true },
                    new ScriptParamSpec { Key = "value", Label = "数值", Kind = ScriptParamKind.Number, Default = "0", IsAdvanced = true },
                },
            },
        };

        public static ScriptBlockSpec? FindBlock(string kind)
            => Blocks.FirstOrDefault(b => string.Equals(b.Kind, kind, StringComparison.Ordinal));

        public static ScriptConditionSpec? FindCondition(string kind)
            => Conditions.FirstOrDefault(c => string.Equals(c.Kind, kind, StringComparison.Ordinal));

        public static string BlockTitle(string kind) => FindBlock(kind)?.Title ?? kind;

        public static string ConditionTitle(string kind) => FindCondition(kind)?.Title ?? kind;

        /// <summary>按清单里的默认值新建一个块。</summary>
        public static ScriptNode CreateBlock(string kind)
        {
            ScriptBlockSpec? spec = FindBlock(kind);
            var node = new ScriptNode { Kind = kind };

            if (spec != null)
            {
                foreach (ScriptParamSpec parameter in spec.Parameters)
                {
                    if (!string.IsNullOrEmpty(parameter.Default))
                        node.Set(parameter.Key, parameter.Default);
                }

                if (spec.HasCondition)
                    node.Condition = CreateCondition(DefaultConditionKind(spec));
            }

            return node;
        }

        public static ScriptCondition CreateCondition(string kind)
        {
            ScriptConditionSpec? spec = FindCondition(kind);
            var condition = new ScriptCondition { Kind = kind };

            if (spec != null)
            {
                foreach (ScriptParamSpec parameter in spec.Parameters)
                {
                    if (!string.IsNullOrEmpty(parameter.Default))
                        condition.Set(parameter.Key, parameter.Default);
                }
            }

            return condition;
        }

        /// <summary>块摘要：卡片折叠时显示的一行自然语言说明。</summary>
        public static string Describe(ScriptNode node)
        {
            ScriptBlockSpec? spec = FindBlock(node.Kind);
            if (spec == null) return node.Kind;

            switch (node.Kind)
            {
                case Wait:
                    return $"等待 {FormatMs(node.GetInt("minMs", 500))}";

                case WaitUntil:
                {
                    int timeout = node.GetInt("timeoutMs", 20000);
                    string limit = timeout <= 0 ? "不限时" : $"最多等待 {FormatMs(timeout)}";
                    return $"等待{DescribeCondition(node.Condition)}，{limit}";
                }

                case If:
                    return $"如果{DescribeCondition(node.Condition)}";

                case Loop:
                {
                    string mode = node.Get("mode", "count");
                    return mode switch
                    {
                        "count" => $"重复 {node.GetInt("count", 3)} 次",
                        "duration" => $"持续 {FormatMs(node.GetInt("durationMs", 30000))}",
                        "while" => $"当{DescribeCondition(node.Condition)}时重复",
                        "until" => $"直到{DescribeCondition(node.Condition)}",
                        _ => mode,
                    };
                }

                case Mouse:
                {
                    string button = node.Get("button", "left") == "right" ? "右键" : "左键";
                    string action = node.Get("action", "click");
                    bool usePosition = !string.IsNullOrWhiteSpace(node.Get("positionVar"));

                    return action switch
                    {
                        "down" => $"按下{button}并保持",
                        "up" => $"抬起{button}",
                        "hold" => $"长按{button} {FormatMs(node.GetInt("minMs", 1400))}",
                        _ => usePosition ? "点击刚才找到的目标" : $"单击{button}",
                    };
                }

                case Locate:
                {
                    string template = node.Get("template");
                    return string.IsNullOrWhiteSpace(template)
                        ? "寻找目标图案（尚未选择）"
                        : $"寻找「{TemplateDisplayName(template)}」并记住位置";
                }

                case Key:
                {
                    string key = node.Get("key");
                    if (string.IsNullOrWhiteSpace(key)) return "（尚未选择按键）";

                    return node.Get("action", "hold") switch
                    {
                        "repeat" => $"连续按{KeyDisplayName(key)} {node.GetInt("count", 3)} 次",
                        "press" => $"单击{KeyDisplayName(key)}",
                        _ => $"按住 {KeyDisplayName(key)} {FormatMs(node.GetInt("holdMs", 500))}",
                    };
                }

                case Baseline:
                    return $"记录指定区域的{ColorLabel(node.Get("color", "white"))}基准";

                case Status:
                    return string.IsNullOrWhiteSpace(node.Get("text"))
                        ? "显示提示"
                        : $"显示提示「{node.Get("text")}」";

                case Stop:
                    return $"结束脚本：{node.Get("text")}（{node.Get("result", "success") switch { "success" => "成功", _ => "失败" }}）";

                default:
                    return spec.Title;
            }
        }

        public static string DescribeCondition(ScriptCondition? condition)
        {
            if (condition == null) return "（未设置条件）";

            switch (condition.Kind)
            {
                case TemplateCondition:
                {
                    string template = condition.Get("template");
                    return string.IsNullOrWhiteSpace(template)
                        ? "画面出现指定图案（尚未选择）"
                        : $"画面出现「{TemplateDisplayName(template)}」";
                }

                case PixelCondition:
                {
                    string variable = condition.Get("variable");
                    string target = string.IsNullOrWhiteSpace(variable)
                        ? FormatRatio(condition.GetDouble("value", 0.05))
                        : $"{variable}×{condition.GetDouble("factor", 1).ToString("0.###", CultureInfo.InvariantCulture)}"
                          + (Math.Abs(condition.GetDouble("offset", 0)) > 1e-9
                              ? $"+{condition.GetDouble("offset", 0).ToString("0.###", CultureInfo.InvariantCulture)}"
                              : "");
                    return $"{ColorLabel(condition.Get("color", "white"))}占比 {OperatorLabel(condition.Get("op", "gt"))} {target}";
                }

                case OcrCondition:
                {
                    string text = condition.Get("text");
                    if (string.IsNullOrWhiteSpace(text)) return "画面出现指定文字（尚未填写）";
                    return condition.Get("mode", "contains") switch
                    {
                        "equals" => $"画面文字等于「{text}」",
                        _ => $"画面出现「{text}」",
                    };
                }

                case VariableCondition:
                    return $"{condition.Get("variable")} {OperatorLabel(condition.Get("op", "gt"))} "
                        + condition.GetDouble("value", 0).ToString("0.###", CultureInfo.InvariantCulture);

                default:
                    return ConditionTitle(condition.Kind);
            }
        }

        public static string OperatorLabel(string op) => op switch
        {
            "gt" => ">",
            "gte" => "≥",
            "lt" => "<",
            "lte" => "≤",
            _ => op,
        };

        public static string ColorLabel(string color)
        {
            foreach (ScriptChoice choice in Colors)
            {
                if (choice.Value == color) return choice.Label.Split('（')[0];
            }

            return color;
        }

        /// <summary>模板相对路径 → 友好显示名（去掉目录和扩展名）。</summary>
        public static string TemplateDisplayName(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return key;

            string normalized = key.Replace('\\', '/');
            string fileName = normalized[(normalized.LastIndexOf('/') + 1)..];
            int dot = fileName.LastIndexOf('.');
            return dot > 0 ? fileName[..dot] : fileName;
        }

        /// <summary>脚本里存的按键名 → 友好显示名。</summary>
        public static string KeyDisplayName(string key) => key switch
        {
            "SPACE" => "空格",
            "ENTER" => "回车",
            "ESC" => "Esc",
            "BACKSPACE" => "退格",
            "DELETE" => "删除",
            "INSERT" => "插入",
            "HOME" => "Home",
            "END" => "End",
            "PAGEUP" => "上翻页",
            "PAGEDOWN" => "下翻页",
            "TAB" => "Tab",
            "SHIFT" => "Shift",
            "CTRL" => "Ctrl",
            "ALT" => "Alt",
            "LEFT" => "左方向键",
            "RIGHT" => "右方向键",
            "UP" => "上方向键",
            "DOWN" => "下方向键",
            _ when key.Length == 1 => key + " 键",
            _ when key.Length == 2 && key[0] == 'F' && char.IsDigit(key[1]) => key + " 键",
            _ => key,
        };

        /// <summary>毫秒 → 可读时长（秒 / 分钟）。</summary>
        public static string FormatMs(int milliseconds)
        {
            if (milliseconds <= 0) return "0 秒";
            if (milliseconds < 1000) return $"{milliseconds} 毫秒";
            if (milliseconds < 60000)
                return $"{milliseconds / 1000.0:0.#} 秒";

            return $"{milliseconds / 60000.0:0.#} 分钟";
        }

        private static string FormatRatio(double ratio)
            => $"{ratio * 100:0.#}%";

        private static string DefaultConditionKind(ScriptBlockSpec spec)
            => spec.ConditionKinds.Count > 0 ? spec.ConditionKinds[0] : TemplateCondition;
    }
}
