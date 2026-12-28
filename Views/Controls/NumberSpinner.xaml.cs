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

        /// <summary>
        /// 有效值变化：微调、输入回车、失焦校正都会触发；值没变时不触发。
        /// 程序回填（<see cref="Value"/> setter）同样会触发，调用方需要自己屏蔽。
        /// </summary>
        public event EventHandler? ValueChanged;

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
            int clamped = Math.Clamp(value, Minimum, Maximum);

            // 输入框不是合法数字（空 / 超长）时也视为变化：会被规范化成范围内的值
            bool changed = !int.TryParse(ValueBox.Text.Trim(), out int current) || current != clamped;

            ValueBox.Text = clamped.ToString();

            if (changed)
                ValueChanged?.Invoke(this, EventArgs.Empty);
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
