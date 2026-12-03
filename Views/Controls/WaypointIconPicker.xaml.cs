using Microsoft.Win32;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using NG_bear.Views.Assets;
using NG_bear.Views.Dialogs;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 图标选择器：Emoji、内置图片和用户上传的图片混排。
    /// 选中结果统一通过 <see cref="SelectedIcon"/> 读取（Emoji 或图片文件名）。
    /// </summary>
    public partial class WaypointIconPicker : UserControl
    {
        private readonly List<WaypointIconOption> _options = new();

        public WaypointIconPicker()
        {
            InitializeComponent();
            ReloadIcons();
        }

        public string SelectedIcon
        {
            get => (IconList.SelectedItem as WaypointIconOption)?.Value ?? "";
            set => IconList.SelectedItem = _options.FirstOrDefault(o => o.Value == value) ?? _options.FirstOrDefault();
        }

        private void ReloadIcons()
        {
            string keep = SelectedIcon;

            _options.Clear();
            _options.AddRange(WaypointIcons.GetAll().Select(CreateOption));

            // 重置 ItemsSource 才会重新生成容器，上传后新图标立即出现
            IconList.ItemsSource = null;
            IconList.ItemsSource = _options;

            if (!string.IsNullOrEmpty(keep))
                SelectedIcon = keep;
            else
                IconList.SelectedItem = _options.FirstOrDefault();
        }

        private static WaypointIconOption CreateOption(string value)
        {
            // 主窗口只允许黑白灰：Emoji 也先渲染成灰度位图，统一按图片显示
            return new WaypointIconOption
            {
                Value = value,
                IsImage = true,
                Image = WaypointIcons.LoadIcon(value),
                Text = ""
            };
        }

        private void OnUploadClick(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择图标图片（可多选）",
                Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
                Multiselect = true
            };

            if (dialog.ShowDialog() != true) return;

            // 批量导入：选多少张就收多少张，最后选中第一张成功的
            string? firstImported = null;
            int failed = 0;

            foreach (var file in dialog.FileNames)
            {
                var fileName = WaypointIcons.ImportCustomIcon(file);
                if (fileName == null)
                {
                    failed++;
                    continue;
                }

                firstImported ??= fileName;
            }

            if (firstImported == null)
            {
                MessageDialog.Show(Window.GetWindow(this), "图标",
                    "无法导入选中的图片。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
                return;
            }

            ReloadIcons();
            SelectedIcon = firstImported;

            if (failed > 0)
            {
                MessageDialog.Show(Window.GetWindow(this), "图标",
                    $"有 {failed} 张图片导入失败（格式不支持或文件被占用）。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
            }
        }
    }

    /// <summary>图标选择器里的一项</summary>
    public sealed class WaypointIconOption
    {
        public string Value { get; init; } = "";
        public string Text { get; init; } = "";
        public bool IsImage { get; init; }
        public ImageSource? Image { get; init; }
    }
}
