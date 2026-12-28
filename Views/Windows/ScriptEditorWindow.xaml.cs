using NG_bear.core.MultiInstance;
using NG_bear.core.Platform;
using NG_bear.core.Scripting;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using NG_bear.Views.Dialogs;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 专用脚本编辑窗口：主窗口只负责展示与配置，块的增删改都在这里做。
    /// 与主窗口共享同一个 ScriptEditorViewModel，所以保存 / 运行状态两边一致。
    /// </summary>
    public partial class ScriptEditorWindow : FluentWindow
    {
        private readonly ScriptEditorViewModel _viewModel;
        private readonly IWindowManager _windowManager;
        private readonly GameInstanceManager _instanceManager;
        private readonly IFrameProvider _frames;

        /// <summary>正在等待用户按键的参数；为空表示没有在录制按键。</summary>
        private ScriptParameterViewModel? _captureTarget;

        public ScriptEditorWindow(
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
            BlockEditor.RoiPickRequested += OnRoiPickRequested;
            BlockEditor.KeyCaptureRequested += OnKeyCaptureRequested;
            BlockEditor.TemplateCaptureRequested += OnTemplateCaptureRequested;
            BlockEditor.TemplateFolderRequested += OnTemplateFolderRequested;

            Loaded += OnLoaded;
            Closed += OnClosed;

            SyncRunState();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _viewModel.RunnerStateChanged -= OnRunnerStateChanged;
            _viewModel.RunnerStateChanged += OnRunnerStateChanged;
            SyncRunState();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _viewModel.RunnerStateChanged -= OnRunnerStateChanged;
            _viewModel.SaveCurrent();
        }

        private void OnRunnerStateChanged() => Dispatcher.BeginInvoke(new Action(SyncRunState));

        private void SyncRunState()
        {
            RunButton.Content = _viewModel.IsRunning ? "停止" : "运行";
            RunButton.IsEnabled = _viewModel.IsRunning || _viewModel.Selected != null;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e) => _viewModel.SaveCurrent();

        private void OnRunClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel.IsRunning)
            {
                _viewModel.Stop();
                return;
            }

            IntPtr target = GameTargetPicker.Resolve(this, _windowManager, _instanceManager);
            if (target == IntPtr.Zero)
            {
                MessageDialog.Show(this, "没有找到游戏窗口",
                    "请先通过官方启动器进入游戏，再运行脚本。",
                    MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                return;
            }

            if (!_viewModel.Start(target))
            {
                MessageDialog.Show(this, "无法启动脚本",
                    "当前没有选中的脚本，或已有脚本正在运行。",
                    MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                return;
            }

            _windowManager.Activate(target);
            _instanceManager.SetActiveInstance(target);
            SyncRunState();
        }

        private void OnRoiPickRequested(object? sender, ScriptParameterViewModel parameter)
        {
            IntPtr target = GameTargetPicker.Resolve(this, _windowManager, _instanceManager);
            if (target == IntPtr.Zero) return;

            System.Drawing.RectangleF? picked = RoiPickerWindow.Pick(this, target);
            if (picked is not { } roi) return;

            parameter.Value = new ScriptRoi(roi.X, roi.Y, roi.Width, roi.Height).ToString();
        }

        // ===== 从游戏画面截取目标图案 =====

        private void OnTemplateCaptureRequested(object? sender, ScriptParameterViewModel parameter)
        {
            IntPtr target = GameTargetPicker.Resolve(this, _windowManager, _instanceManager);
            if (target == IntPtr.Zero)
            {
                MessageDialog.Show(this, "没有找到游戏窗口",
                    "请先通过官方启动器进入游戏，再截取目标图案。",
                    MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                return;
            }

            // 激活游戏窗口并设为活动实例，让截图总线产出该窗口的帧
            _windowManager.Activate(target);
            _instanceManager.SetActiveInstance(target);

            Mat? clone = null;
            try
            {
                FrameLease lease = default;
                bool gotFrame = false;

                for (int waited = 0; waited < 3000; waited += 100)
                {
                    Thread.Sleep(100);
                    lease = _frames.Acquire(300);
                    if (lease.IsValid && lease.Hwnd == target)
                    {
                        gotFrame = true;
                        break;
                    }

                    lease.Dispose();
                }

                if (!gotFrame)
                {
                    MessageDialog.Show(this, "截图不可用",
                        "没有拿到目标游戏窗口的画面。请先在启动页启动辅助，并把游戏窗口保持在前台。",
                        MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                    return;
                }

                // 必须在释放租约前克隆，不能持有 FrameHub 管理的 Mat
                clone = lease.Image.Clone();
                lease.Dispose();
            }
            catch (Exception ex)
            {
                clone?.Dispose();
                MessageDialog.Show(this, "截图失败", ex.Message, MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                return;
            }

            // 在游戏画面上框选目标区域
            System.Drawing.RectangleF? picked = RoiPickerWindow.Pick(this, target);
            if (picked is not { } roi)
            {
                clone.Dispose();
                return;
            }

            try
            {
                int width = clone.Width;
                int height = clone.Height;
                int x = (int)Math.Round(roi.X * width);
                int y = (int)Math.Round(roi.Y * height);
                int w = (int)Math.Round(roi.Width * width);
                int h = (int)Math.Round(roi.Height * height);

                x = Math.Clamp(x, 0, Math.Max(0, width - 1));
                y = Math.Clamp(y, 0, Math.Max(0, height - 1));
                w = Math.Clamp(w, 1, width - x);
                h = Math.Clamp(h, 1, height - y);

                if (w < 4 || h < 4)
                {
                    MessageDialog.Show(this, "选择区域太小",
                        "请重新框选更大的区域。", MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                    return;
                }

                using var crop = new Mat(clone, new OpenCvSharp.Rect(x, y, w, h));
                Cv2.ImEncode(".png", crop, out byte[] png);

                var nameDialog = new ScriptTemplateNameDialog { Owner = this };
                if (nameDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(nameDialog.TemplateName))
                    return;

                string? key = _viewModel.SaveUserTemplate(nameDialog.TemplateName, png, out string? error);
                if (key == null)
                {
                    MessageDialog.Show(this, "保存图案失败",
                        error ?? "未知错误", MessageDialogButtons.Ok, MessageDialogIcon.Warning);
                    return;
                }

                parameter.Value = key;
                _viewModel.RefreshTemplates();
                _viewModel.SaveCurrent();
            }
            finally
            {
                clone.Dispose();
            }
        }

        // ===== 按键录制 =====

        private void OnKeyCaptureRequested(object? sender, ScriptParameterViewModel parameter)
        {
            _captureTarget = parameter;
            CaptureHint.Visibility = Visibility.Visible;

            Activate();
            Focus();
            Keyboard.Focus(this);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (_captureTarget == null)
            {
                base.OnPreviewKeyDown(e);
                return;
            }

            e.Handled = true;

            if (e.Key == Key.Escape)
            {
                EndCapture();
                return;
            }

            string? name = KeyName(e.Key == Key.System ? e.SystemKey : e.Key);
            if (name == null) return;

            _captureTarget.Value = name;
            EndCapture();
        }

        private void EndCapture()
        {
            _captureTarget = null;
            CaptureHint.Visibility = Visibility.Collapsed;
        }

        /// <summary>WPF 按键 → 脚本里存的按键名（与 VirtualKeys.Resolve 对应）。</summary>
        private static string? KeyName(Key key) => key switch
        {
            Key.Space => "SPACE",
            Key.Enter => "ENTER",
            Key.Tab => "TAB",
            Key.Back => "BACKSPACE",
            Key.Delete => "DELETE",
            Key.Insert => "INSERT",
            Key.Home => "HOME",
            Key.End => "END",
            Key.PageUp => "PAGEUP",
            Key.PageDown => "PAGEDOWN",
            Key.Left => "LEFT",
            Key.Up => "UP",
            Key.Right => "RIGHT",
            Key.Down => "DOWN",
            Key.LeftShift or Key.RightShift => "SHIFT",
            Key.LeftCtrl or Key.RightCtrl => "CTRL",
            Key.LeftAlt or Key.RightAlt => "ALT",
            >= Key.F1 and <= Key.F12 => key.ToString(),
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((int)(key - Key.NumPad0)).ToString(),
            _ => null,
        };

        // ===== 模板目录 =====

        private void OnTemplateFolderRequested(object? sender, EventArgs e)
        {
            string? directory = ScriptTemplateLibrary.AmbientUserDirectory;
            if (string.IsNullOrWhiteSpace(directory)) return;

            try
            {
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "打开模板目录失败", ex.Message,
                    MessageDialogButtons.Ok, MessageDialogIcon.Warning);
            }
        }
    }
}
