using NG_bear.core.Scripting;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Dialogs
{
    /// <summary>
    /// 分类 + 搜索的积木选择窗口：直接以 <see cref="ScriptCatalog.Blocks"/> 为数据源，
    /// 在窗口内完成筛选，返回选中的 Kind，由调用方调用 ScriptBlockListViewModel.Add。
    /// 不在这里修改脚本数据。
    /// </summary>
    public partial class ScriptBlockPickerWindow : FluentWindow
    {
        private string _category = ScriptCatalog.CategoryAction;
        private ScriptBlockSpec? _selected;

        public ScriptBlockPickerWindow()
        {
            InitializeComponent();

            var categories = new List<string> { "全部" };
            categories.AddRange(ScriptCatalog.Categories);
            CategoryList.ItemsSource = categories;
            CategoryList.SelectedIndex = 1; // 默认「游戏操作」

            RefreshBlocks();
        }

        /// <summary>用户选中的积木 Kind；取消时返回 null。</summary>
        public string? SelectedKind { get; private set; }

        private void RefreshBlocks()
        {
            string query = SearchBox?.Text?.Trim() ?? "";

            IEnumerable<ScriptBlockSpec> blocks = ScriptCatalog.Blocks;
            if (_category != "全部")
                blocks = blocks.Where(b => b.Category == _category);

            if (!string.IsNullOrWhiteSpace(query))
            {
                blocks = blocks.Where(b =>
                    b.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || b.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            BlockList.ItemsSource = blocks.ToList();
            AddButton.IsEnabled = BlockList.Items.Count > 0;
            _selected = null;
        }

        private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
        {
            _category = CategoryList.SelectedItem as string ?? "全部";
            RefreshBlocks();
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshBlocks();

        private void OnBlockDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (BlockList.SelectedItem is ScriptBlockSpec spec)
            {
                _selected = spec;
                Confirm();
            }
        }

        private void OnAddClick(object sender, RoutedEventArgs e)
        {
            if (BlockList.SelectedItem is ScriptBlockSpec spec)
                _selected = spec;
            else if (BlockList.Items.Count > 0)
                _selected = BlockList.Items[0] as ScriptBlockSpec;

            Confirm();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Confirm()
        {
            if (_selected == null)
            {
                DialogResult = false;
                return;
            }

            SelectedKind = _selected.Kind;
            DialogResult = true;
        }
    }
}
