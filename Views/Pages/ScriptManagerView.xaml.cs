using NG_bear.core.MultiInstance;
using NG_bear.core.Platform;
using NG_bear.core.Scripting;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using NG_bear.Views.Dialogs;
using NG_bear.Views.Windows;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NG_bear.Views.Pages
{
    /// <summary>
    /// 脚本页：只做展示与配置（列表、只读流程概览、运行/删除、进入编辑器、从示例创建）。
    /// 块编辑在独立的 <see cref="ScriptEditorWindow"/> 里，避免把复杂编辑器塞进主窗口。
    /// </summary>
    public partial class ScriptManagerView : UserControl
    {
        private readonly ScriptEditorViewModel _viewModel;
        private readonly IWindowManager _windowManager;
        private readonly GameInstanceManager _instanceManager;
        private readonly IFrameProvider _frames;

        public ScriptManagerView(
            ScriptEditorViewModel viewModel,
            IWindowManager windowManager,
            GameInstanceManager instanceManager,
            IFrameProvider frames)
        {
            InitializeComponent();

            _viewModel = viewModel;
            _windowManager = windowManager;
            _instanceManager = instanceManager;
            _frames = frames;

            DataContext = viewModel;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;

            SyncRunState();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _viewModel.RunnerStateChanged -= OnRunnerStateChanged;
            _viewModel.RunnerStateChanged += OnRunnerStateChanged;
            SyncRunState();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _viewModel.RunnerStateChanged -= OnRunnerStateChanged;
        }

        private void OnRunnerStateChanged() => Dispatcher.BeginInvoke(new Action(SyncRunState));

        private void SyncRunState()
        {
            RunButton.Content = _viewModel.IsRunning ? "停止" : "运行";
            RunButton.IsEnabled = _viewModel.IsRunning || _viewModel.Selected != null;
        }

        private void OnScriptSelectionChanged(object sender, SelectionChangedEventArgs e) => SyncRunState();

        private void OnNewScriptClick(object sender, RoutedEventArgs e)
        {
            ScriptListItem item = _viewModel.CreateScript();
            ScriptList.SelectedItem = item;
            ScriptList.ScrollIntoView(item);
            SyncRunState();
        }

        private void OnCreateFromSampleClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element) return;

            var menu = new ContextMenu
            {
                PlacementTarget = element,
                Placement = PlacementMode.Bottom,
                Style = (Style)FindResource("AppContextMenu"),
            };

            foreach (ScriptSampleDefinition sample in _viewModel.Samples)
            {
                menu.Items.Add(BuildSampleItem(sample, menu));
            }

            menu.IsOpen = true;
        }

        private Wpf.Ui.Controls.MenuItem BuildSampleItem(ScriptSampleDefinition sample, ContextMenu menu)
        {
            var header = new StackPanel { MaxWidth = 370 };
            header.Children.Add(new TextBlock
            {
                Text = sample.Advanced ? $"{sample.Name}（进阶）" : sample.Name,
                Style = (Style)FindResource("AppBodyText"),
                FontWeight = FontWeights.SemiBold,
            });
            header.Children.Add(new TextBlock
            {
                Text = sample.Description,
                Style = (Style)FindResource("AppCaptionText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            });

            var item = new Wpf.Ui.Controls.MenuItem
            {
                Header = header,
                Padding = new Thickness(10, 6, 10, 6),
            };
            item.Click += (_, _) =>
            {
                menu.IsOpen = false;
                CreateFromSample(sample);
            };
            return item;
        }

        private void CreateFromSample(ScriptSampleDefinition sample)
        {
            ScriptListItem item = _viewModel.CreateFromSample(sample);
            ScriptList.SelectedItem = item;
            ScriptList.ScrollIntoView(item);
            SyncRunState();
        }

        private void OnEditScriptClick(object sender, RoutedEventArgs e) => OpenEditor();

        private void OpenEditor()
        {
            if (_viewModel.Selected == null) return;

            _viewModel.SaveCurrent();

            var window = new ScriptEditorWindow(_viewModel, _windowManager, _instanceManager, _frames)
            {
                Owner = Window.GetWindow(this)
            };

            window.ShowDialog();

            // 编辑窗口里改过块结构，返回后刷新概览与列表里的块数
            _viewModel.RebuildView();
            SyncRunState();
        }

        private void OnDeleteScriptClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel.Selected == null) return;

            bool confirmed = MessageDialog.Show(
                Window.GetWindow(this),
                "删除脚本",
                $"确定删除「{_viewModel.Selected.Name}」吗？该操作不可撤销。",
                MessageDialogButtons.Confirm,
                MessageDialogIcon.Warning,
                "删除");

            if (!confirmed) return;

            _viewModel.DeleteSelected();
            SyncRunState();
        }

        private void OnRunClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel.IsRunning)
            {
                _viewModel.Stop();
                return;
            }

            IntPtr target = GameTargetPicker.Resolve(Window.GetWindow(this), _windowManager, _instanceManager);
            if (target == IntPtr.Zero)
            {
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "没有找到游戏窗口",
                    "请先通过官方启动器进入游戏，再运行脚本。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
                return;
            }

            if (!_viewModel.Start(target))
            {
                MessageDialog.Show(
                    Window.GetWindow(this),
                    "无法启动脚本",
                    "当前没有选中的脚本，或已有脚本正在运行。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
                return;
            }

            // 启动后回到游戏：取帧只在游戏前台产生，输入也要求窗口在前台
            _windowManager.Activate(target);
            _instanceManager.SetActiveInstance(target);
            SyncRunState();
        }
    }
}
