using System.Windows;
using System.Windows.Controls;

namespace NG_bear.Helpers
{
    // PasswordBox 的 Password 不是依赖属性，不能直接绑定。
    // 这里用一个附加属性把密码接到 ViewModel 上。
    public static class PasswordBoxHelper
    {
        public static readonly DependencyProperty BoundPasswordProperty =
            DependencyProperty.RegisterAttached(
                "BoundPassword",
                typeof(string),
                typeof(PasswordBoxHelper),
                new FrameworkPropertyMetadata(
                    "",
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    OnBoundPasswordChanged));

        public static string GetBoundPassword(DependencyObject obj)
            => (string)obj.GetValue(BoundPasswordProperty);

        public static void SetBoundPassword(DependencyObject obj, string value)
            => obj.SetValue(BoundPasswordProperty, value);

        // ViewModel → 界面：把新密码写进 PasswordBox
        private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is PasswordBox box)
            {
                box.PasswordChanged -= OnPasswordChanged;
                box.Password = (string)(e.NewValue ?? "");
                box.PasswordChanged += OnPasswordChanged;
            }
        }

        // 界面 → ViewModel：用户输入时回写附加属性
        private static void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            if (sender is PasswordBox box)
                SetBoundPassword(box, box.Password);
        }
    }
}
