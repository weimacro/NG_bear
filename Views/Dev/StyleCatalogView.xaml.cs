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
        // 主界面变量：与 DesignTokens.xaml 的键一一对应
        private static readonly (string Key, string Label)[] AppColorKeys =
        {
            ("AppBackgroundBrush", "侧边导航背景"),
            ("AppSurfaceBackgroundBrush", "内容区背景"),
            ("AppCardBackgroundBrush", "卡片 / 列表底"),
            ("AppControlBackgroundBrush", "抬升控件底"),
            ("AppBorderBrush", "边框"),
            ("AppHoverBrush", "悬停高亮"),
            ("AppTextPrimaryBrush", "主文字"),
            ("AppTextSecondaryBrush", "次要文字"),
            ("AppTextMutedBrush", "弱化文字"),
            ("AppAccentBrush", "强调色"),
            ("AppAccentAltBrush", "辅助强调色"),
            ("AppSuccessBrush", "成功"),
            ("AppWarningBrush", "警告"),
            ("AppErrorBrush", "错误"),
            ("AppDangerBrush", "危险操作")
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
