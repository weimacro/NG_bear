using System.Windows;
using System.Windows.Controls;

using Wpf.Ui.Controls;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 统一功能卡片行：左侧图标、中间标题与说明、右侧操作区。
    /// 外观由 Components.xaml 中的隐式样式统一提供，页面只负责填内容。
    /// </summary>
    public class AppCardRow : ContentControl
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon),
            typeof(SymbolRegular),
            typeof(AppCardRow),
            new PropertyMetadata(SymbolRegular.Circle24));

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title),
            typeof(string),
            typeof(AppCardRow),
            new PropertyMetadata(""));

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description),
            typeof(string),
            typeof(AppCardRow),
            new PropertyMetadata(""));

        public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
            nameof(Detail),
            typeof(string),
            typeof(AppCardRow),
            new PropertyMetadata(""));

        /// <summary>左侧图标。</summary>
        public SymbolRegular Icon
        {
            get => (SymbolRegular)GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        /// <summary>卡片标题。</summary>
        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        /// <summary>标题下方的说明文字；留空时不占位。</summary>
        public string Description
        {
            get => (string)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        /// <summary>可选的第三行补充信息（例如插件文件名）；留空时不占位。</summary>
        public string Detail
        {
            get => (string)GetValue(DetailProperty);
            set => SetValue(DetailProperty, value);
        }
    }
}
