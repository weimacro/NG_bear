using NG_bear.core.Scripting;
using NG_bear.ViewModels;
using NG_bear.Views.Dialogs;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 块编辑器：按 <see cref="ScriptCatalog"/> 的清单生成参数控件，块可以无限嵌套。
    /// 普通参数默认展示、高级参数收进「更多设置」；排序靠拖动块头；
    /// 添加 / 插入步骤走分类选择窗口。
    /// </summary>
    public partial class ScriptBlockEditor : UserControl
    {
        private Point _dragStart;
        private ScriptBlockViewModel? _dragBlock;

        public ScriptBlockEditor()
        {
            InitializeComponent();
        }

        /// <summary>用户点了「框选」，宿主负责打开 ROI 选择层并写回参数。</summary>
        public event EventHandler<ScriptParameterViewModel>? RoiPickRequested;

        /// <summary>用户点了「选择按键」，宿主窗口负责抓下一次键盘输入并写回参数。</summary>
        public event EventHandler<ScriptParameterViewModel>? KeyCaptureRequested;

        /// <summary>用户点了「从游戏画面截取」，宿主负责截图 + 框选 + 命名并写回参数。</summary>
        public event EventHandler<ScriptParameterViewModel>? TemplateCaptureRequested;

        /// <summary>用户点了「模板目录」，宿主负责打开文件夹。</summary>
        public event EventHandler? TemplateFolderRequested;

        private ScriptEditorViewModel? ViewModel => DataContext as ScriptEditorViewModel;

        // ===== 添加 / 插入步骤 =====

        private void OnAddBlockClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: ScriptBlockListViewModel list }) return;

            OpenPickerAndAdd(list, list.Items.Count);
        }

        private void OnInsertBlockClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: ScriptBlockViewModel block }) return;

            int index = block.Owner.IndexOf(block) + 1;
            OpenPickerAndAdd(block.Owner, index);
        }

        private void OpenPickerAndAdd(ScriptBlockListViewModel list, int index)
        {
            var picker = new ScriptBlockPickerWindow
            {
                Owner = Window.GetWindow(this),
            };

            if (picker.ShowDialog() != true || picker.SelectedKind == null) return;

            ScriptBlockViewModel block = list.Add(picker.SelectedKind, index);
            block.IsExpanded = true;
            ViewModel?.SaveCurrent();
            ScrollBlockIntoView(block);
        }

        private void ScrollBlockIntoView(ScriptBlockViewModel block)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                DependencyObject? visual = FindByDataContext(this, block);
                (visual as FrameworkElement)?.BringIntoView();
            }), DispatcherPriority.Loaded);
        }

        private static DependencyObject? FindByDataContext(DependencyObject root, object dataContext)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement element && ReferenceEquals(element.DataContext, dataContext))
                    return element;

                DependencyObject? result = FindByDataContext(child, dataContext);
                if (result != null) return result;
            }

            return null;
        }

        // ===== 块：删除 / 展开 / 高级设置 =====

        private void OnDeleteBlockClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: ScriptBlockViewModel block }) return;

            block.Owner.Remove(block);
            ViewModel?.SaveCurrent();
        }

        private void OnToggleBlockClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: ScriptBlockViewModel block }) return;

            block.IsExpanded = !block.IsExpanded;
        }

        private void OnToggleAdvancedClick(object sender, RoutedEventArgs e)
        {
            switch (sender)
            {
                case FrameworkElement { Tag: ScriptConditionViewModel condition }:
                    condition.IsAdvancedExpanded = !condition.IsAdvancedExpanded;
                    break;

                case FrameworkElement { Tag: ScriptBlockViewModel block }:
                    block.IsAdvancedExpanded = !block.IsAdvancedExpanded;
                    break;
            }
        }

        // ===== 块：按住块头拖动排序 =====

        private void OnBlockHeaderMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ScriptBlockViewModel block }) return;

            // 点在右侧按钮上时不进入拖动
            if (IsInside<Button>(e.OriginalSource as DependencyObject))
            {
                _dragBlock = null;
                return;
            }

            _dragStart = e.GetPosition(null);
            _dragBlock = block;
        }

        private void OnBlockHeaderMouseUp(object sender, MouseButtonEventArgs e) => _dragBlock = null;

        private void OnBlockHeaderMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragBlock == null || e.LeftButton != MouseButtonState.Pressed) return;

            Point current = e.GetPosition(null);
            if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            ScriptBlockViewModel block = _dragBlock;
            _dragBlock = null;

            DragDrop.DoDragDrop((DependencyObject)sender, block, DragDropEffects.Move);
        }

        private void OnBlockDragOver(object sender, DragEventArgs e)
        {
            e.Effects = CanDrop(e, sender) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnBlockDrop(object sender, DragEventArgs e)
        {
            if (!CanDrop(e, sender)) return;

            if (e.Data.GetData(typeof(ScriptBlockViewModel)) is not ScriptBlockViewModel drag) return;
            if (sender is not FrameworkElement { DataContext: ScriptBlockViewModel target }) return;

            int delta = drag.Owner.IndexOf(target) - drag.Owner.IndexOf(drag);
            if (delta == 0) return;

            drag.Owner.Move(drag, delta);
            ViewModel?.SaveCurrent();
            e.Handled = true;
        }

        private static bool CanDrop(DragEventArgs e, object sender)
            => e.Data.GetData(typeof(ScriptBlockViewModel)) is ScriptBlockViewModel drag
               && sender is FrameworkElement { DataContext: ScriptBlockViewModel target }
               && !ReferenceEquals(drag, target)
               && ReferenceEquals(drag.Owner, target.Owner);

        private static bool IsInside<T>(DependencyObject? source) where T : DependencyObject
        {
            while (source != null)
            {
                if (source is T) return true;
                source = VisualTreeHelper.GetParent(source);
            }

            return false;
        }

        // ===== 参数上的按钮 =====

        private void OnRefreshTemplatesClick(object sender, RoutedEventArgs e)
        {
            ViewModel?.RefreshTemplates();
        }

        private void OnPickRoiClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ScriptParameterViewModel parameter })
                RoiPickRequested?.Invoke(this, parameter);
        }

        private void OnResetRoiClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ScriptParameterViewModel parameter })
                parameter.Value = ScriptRoi.Full.ToString();
        }

        private void OnCaptureTemplateClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ScriptParameterViewModel parameter })
                TemplateCaptureRequested?.Invoke(this, parameter);
        }

        private void OnCaptureKeyClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ScriptParameterViewModel parameter })
                KeyCaptureRequested?.Invoke(this, parameter);
        }

        private void OnClearKeyClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ScriptParameterViewModel parameter })
                parameter.Value = "";
        }

        private void OnOpenTemplateFolderClick(object sender, RoutedEventArgs e)
        {
            TemplateFolderRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
