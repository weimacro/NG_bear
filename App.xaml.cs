using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NG_bear.core.Capture;//注册屏幕捕获服务
using NG_bear.core.Recognition;//注册模板匹配服务和 OCR 引擎服务
using NG_bear.core.Window;//注册窗口管理服务
using NG_bear.core.Input;//注册输入模拟服务
using NG_bear.core.Account;//注册账号仓储和账号切换服务
using NG_bear.core.Logging;//注册日志服务
using NG_bear.core.Overlay;//注册悬浮面板布局存储
using NG_bear.core.StateMachine;//注册登录状态机
using NG_bear.ViewModels;//注册 HUD 的 ViewModel
using NG_bear.core;//注册 HUD 总调度器
using System.Windows;

namespace NG_bear;

public partial class App : Application
{
    private IHost? _host;

    public App()
    {
        var builder = Host.CreateApplicationBuilder();

        // 注册服务
        builder.Services.AddSingleton<IScreenCapture, BitBltScreenCapture>();//注册屏幕捕获服务
        builder.Services.AddSingleton<ITemplateMatcher, OpenCvTemplateMatcher>();//注册模板匹配服务
        builder.Services.AddSingleton<IOcrEngine, PaddleOcrEngine>();//注册 OCR 引擎服务
        builder.Services.AddSingleton<IWindowManager, WindowManager>();//注册窗口管理服务
        builder.Services.AddSingleton<IInputSimulator, InputSimulator>();//注册输入模拟服务

        // 日志服务：单例。日志既给 HUD 显示，也按天落到 %AppData%\NG_bear\logs\，
        // 路径选择和账号仓储一样交给注册层决定，LogService 只负责读写。
        builder.Services.AddSingleton<ILogService>(sp =>
            new LogService(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "logs")));

        // 悬浮面板布局：key → 比例（相对游戏客户区），日志 HUD 以及以后的悬浮窗口共用
        builder.Services.AddSingleton(sp =>
            new OverlayLayoutStore(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "overlay_layout.json")));

        // 账号仓储：用 AddSingleton 的 lambda 形式，因为构造函数需要一个路径参数，
        // 不能直接 AddSingleton<T接口, T实现>()。路径先用「长期保存」的 %AppData%\NG_bear\accounts.json，
        // 以后在设置界面里改成可配置，JsonAccountRepository 本身不用动。
        builder.Services.AddSingleton<IAccountRepository>(sp =>
            new JsonAccountRepository(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "accounts.json")));

        // 账号切换：同样需要传两个模板图路径。模板图现在临时放在桌面，
        // 正式版本应改到程序目录的 Assets/Templates/ 下随程序一起发布。
        builder.Services.AddSingleton<IAccountSwitcher>(sp =>
            new AccountSwitcher(
                sp.GetRequiredService<IWindowManager>(),
                sp.GetRequiredService<IScreenCapture>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<IOcrEngine>(),
                sp.GetRequiredService<IInputSimulator>(),
                sp.GetRequiredService<ILogService>(),
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    "username_template.png"),
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    "password_template.png")));

        // 登录状态机：需要两张模板图路径，同样用 lambda 形式注册。
        // 构造函数里会把模板图读进内存，之后循环识别不再重复读盘。
        builder.Services.AddSingleton<ILoginStateMachine>(sp =>
            new LoginStateMachine(
                sp.GetRequiredService<IWindowManager>(),
                sp.GetRequiredService<IScreenCapture>(),
                sp.GetRequiredService<IOcrEngine>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<ILogService>(),
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    "username_template.png"),
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    "password_template.png")));

        // HUD 界面的数据管家：需要的两个服务都已注册，直接按类型注册即可
        builder.Services.AddSingleton<HudViewModel>();

        // HUD 总调度器：接管 HUD 生命周期，随游戏登录界面自动显示/隐藏
        builder.Services.AddSingleton<HudManager>();

        // 注册 MainWindow（它需要 HudManager 和 IWindowManager，所以必须注册）
        builder.Services.AddSingleton<MainWindow>();

        _host = builder.Build();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            await _host!.StartAsync();

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            mainWindow.Show();

            // 不再在这里强制启动：状态机与 HUD 的启停交给主界面的「启动辅助」按钮（MainWindow）
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"启动失败：\n{ex.Message}\n\n{ex.StackTrace}");
        }

        base.OnStartup(e);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        var hudManager = _host?.Services.GetService<HudManager>();
        hudManager?.Stop();

        await _host!.StopAsync();
        _host.Dispose();
        base.OnExit(e);
    }
}