using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;

namespace NG_bear.Views.Dev
{
    /// <summary>
    /// 内部样式目录（开发用）。
    ///
    /// 只做一件事：把生产资源字典里的设计变量解析成色块，连同文字 / 按钮 / 面板样式
    /// 一起展示出来。这里不定义任何样式，避免出现「演示一套、生产一套」。
    /// 打开方式：主窗口 Ctrl+Shift+D。
    /// </summary>
    public partial class StyleCatalogView : UserControl
    {
        // 主界面变量：与 DesignTokens.xaml 的语义键一一对应
        private static readonly (string Key, string Label)[] AppColorKeys =
        {
            ("AppWindowBackgroundBrush", "窗口背景"),
            ("AppSurfacePrimaryBrush", "一级表面（内容）"),
            ("AppSurfaceSecondaryBrush", "二级表面（卡片）"),
            ("AppSurfaceTertiaryBrush", "三级表面（控件）"),
            ("AppSurfaceElevatedBrush", "浮层表面"),
            ("AppSurfaceSunkenBrush", "凹陷表面"),
            ("AppTextPrimaryBrush", "主要文字"),
            ("AppTextSecondaryBrush", "次要文字"),
            ("AppTextTertiaryBrush", "辅助文字"),
            ("AppTextDisabledBrush", "禁用文字"),
            ("AppBorderBrush", "主要边框"),
            ("AppBorderSecondaryBrush", "次要边框"),
            ("AppSelectionBackgroundBrush", "选中背景"),
            ("AppAccentBrush", "主强调色"),
            ("AppAccentHoverBrush", "强调色悬停"),
            ("AppAccentPressedBrush", "强调色按下"),
            ("AppSuccessBrush", "成功"),
            ("AppWarningBrush", "警告"),
            ("AppErrorBrush", "错误"),
            ("AppInformationBrush", "信息"),
            ("AppHoverBrush", "悬停填充"),
            ("AppTagBackgroundBrush", "标签底色")
        };

        // HUD 变量：与 HudTokens.xaml 的键一一对应
        private static readonly (string Key, string Label)[] HudColorKeys =
        {
            ("HudPanelBackground", "浅色 HUD 面板"),
            ("HudOverlayPanelBackground", "浮层背景"),
            ("HudOverlayPanelBorderBrush", "浮层边框"),
            ("HudMapPanelBackground", "地图面板背景"),
            ("HudMapPanelBorderBrush", "地图面板边框"),
            ("HudOverlayAccentBorderBrush", "强调描边"),
            ("HudScrimBrush", "编辑遮罩"),
            ("HudDialogBackgroundBrush", "确认框背景"),
            ("HudTextPrimaryBrush", "HUD 主文字"),
            ("HudTextSecondaryBrush", "HUD 次要文字"),
            ("HudTextMutedBrush", "HUD 弱化文字"),
            ("HudAccentBrush", "HUD 强调色"),
            ("HudStatusBrush", "状态文字"),
            ("HudOverlayButtonBackground", "浮层按钮底"),
            ("HudDangerBrush", "HUD 危险色")
        };

        public StyleCatalogView()
        {
            InitializeComponent();

            AppColorList.ItemsSource = BuildSwatches(AppColorKeys);
            HudColorList.ItemsSource = BuildSwatches(HudColorKeys);
        }

        private List<Swatch> BuildSwatches(IEnumerable<(string Key, string Label)> keys)
        {
            return keys
                .Select(k => new Swatch(k.Key, k.Label, TryFindResource(k.Key) as Brush))
                .ToList();
        }

        /// <summary>一个色块：键名 + 中文说明 + 解析后的画笔</summary>
        public sealed record Swatch(string Key, string Label, Brush? Brush);
    }
}
