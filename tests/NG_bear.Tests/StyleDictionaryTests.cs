using System;
using System.Threading;
using System.Windows;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 样式字典路径校验：WPF 的 pack URI 错误只会在运行期暴露，
    /// 这里在 STA 线程里实际加载每个字典，防止整理目录后出现「编译通过但界面起不来」。
    /// </summary>
    public class StyleDictionaryTests
    {
        [Theory]
        [InlineData("Views/Styles/App/DesignTokens.xaml")]
        [InlineData("Views/Styles/App/Controls.xaml")]
        [InlineData("Views/Styles/App/Components.xaml")]
        [InlineData("Views/Styles/Hud/HudTokens.xaml")]
        [InlineData("Views/Styles/Hud/HudTheme.xaml")]
        [InlineData("Views/Styles/Overlay/OverlayPanelStyles.xaml")]
        public void ResourceDictionary_CanBeLoaded(string relativePath)
        {
            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            var counts = new System.Collections.Concurrent.ConcurrentBag<int>();

            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.ResourceAssembly == null)
                        Application.ResourceAssembly = typeof(NG_bear.App).Assembly;

                    var dictionary = new ResourceDictionary
                    {
                        Source = new Uri(
                            $"pack://application:,,,/NG_bear;component/{relativePath}",
                            UriKind.Absolute),
                    };
                    counts.Add(dictionary.Count);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(10));

            Assert.False(thread.IsAlive, "加载样式字典超时");
            Assert.Empty(errors);
            Assert.True(counts.TryPeek(out int count) && count > 0, "样式字典没有加载出任何资源");
        }
    }
}
