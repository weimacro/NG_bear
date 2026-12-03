using System;
using System.Windows.Controls;
using System.Windows.Input;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 数字输入框：右侧带上下微调箭头，支持直接输入、回车提交、失焦校正。
    /// 用于独立任务页的数量 / 超时参数。
    /// </summary>
    public partial class NumberSpinner : UserControl
    {
        public NumberSpinner()
        {
            InitializeComponent();
        }

        public int Minimum { get; set; } = 1;

        public int Maximum { get; set; } = 999;

        public int Step { get; set; } = 1;

        /// <summary>当前值；读取时会把输入框内容规范化到 [Minimum, Maximum]。</summary>
        public int Value
        {
            get => ReadValue();
            set => ApplyValue(value);
        }

        private int ReadValue()
        {
            return int.TryParse(ValueBox.Text.Trim(), out int value)
                ? Math.Clamp(value, Minimum, Maximum)
                : Minimum;
        }

        private void ApplyValue(int value)
        {
            ValueBox.Text = Math.Clamp(value, Minimum, Maximum).ToString();
        }

        private void OnUpClick(object sender, System.Windows.RoutedEventArgs e)
            => ApplyValue(ReadValue() + Step);

        private void OnDownClick(object sender, System.Windows.RoutedEventArgs e)
            => ApplyValue(ReadValue() - Step);

        private void OnValueLostFocus(object sender, System.Windows.RoutedEventArgs e)
            => ApplyValue(ReadValue());

        private void OnValueKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            ApplyValue(ReadValue());
            e.Handled = true;
        }
    }
}
