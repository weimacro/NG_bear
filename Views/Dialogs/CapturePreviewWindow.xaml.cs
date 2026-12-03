using System.Windows.Media.Imaging;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace NG_bear.Views.Dialogs
{
    /// <summary>测试图像捕获的结果预览：只读显示，不修改任何截图数据。</summary>
    public partial class CapturePreviewWindow : FluentWindow
    {
        public CapturePreviewWindow(BitmapSource image, string windowTitle,
            int width, int height)
        {
            InitializeComponent();

            PreviewImage.Source = image;
            InfoText.Text = $"{width} × {height} · {windowTitle}";
        }

        private void OnCloseClick(object sender, System.Windows.RoutedEventArgs e) => Close();
    }
}
