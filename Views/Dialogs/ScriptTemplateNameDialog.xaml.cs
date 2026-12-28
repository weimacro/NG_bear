using System;
using System.Windows;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Dialogs
{
    /// <summary>输入新截取目标图案名称的小对话框。</summary>
    public partial class ScriptTemplateNameDialog : FluentWindow
    {
        public ScriptTemplateNameDialog()
        {
            InitializeComponent();
            Loaded += (_, _) =>
            {
                NameBox.Focus();
                NameBox.SelectAll();
            };
        }

        /// <summary>用户输入的名称；取消时返回 null。</summary>
        public string? TemplateName { get; private set; }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            string name = NameBox.Text?.Trim() ?? "";
            if (name.Length == 0) return;

            TemplateName = name;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
