using NG_bear.core.Scripting;
using NG_bear.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 按参数类型挑编辑器模板：文本 / 数字 / 下拉 / 勾选 / ROI / 模板图 / 按键。
    /// 模板都在 ScriptManagerView.xaml 里，这里只负责选。
    /// </summary>
    public sealed class ScriptParameterTemplateSelector : DataTemplateSelector
    {
        public DataTemplate? Text { get; set; }

        public DataTemplate? Number { get; set; }

        public DataTemplate? Duration { get; set; }

        public DataTemplate? Choice { get; set; }

        public DataTemplate? Bool { get; set; }

        public DataTemplate? Roi { get; set; }

        public DataTemplate? Template { get; set; }

        public DataTemplate? Key { get; set; }

        public override DataTemplate? SelectTemplate(object item, DependencyObject container)
        {
            if (item is not ScriptParameterViewModel parameter) return base.SelectTemplate(item, container);

            return parameter.Kind switch
            {
                ScriptParamKind.Number => Number,
                ScriptParamKind.Duration => Duration,
                ScriptParamKind.Choice => Choice,
                ScriptParamKind.Bool => Bool,
                ScriptParamKind.Roi => Roi,
                ScriptParamKind.Template => Template,
                ScriptParamKind.Key => Key,
                _ => Text,
            };
        }
    }
}
