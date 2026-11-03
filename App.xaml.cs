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
using NG_bear.core.Map;//注册坐标识别器
using NG_bear.core.Direction;//注册方向 HUD 识别与监控
using NG_bear.core.Direction.Visual;//注册视觉相对转角监控
using NG_bear.core.MultiInstance;//注册多开实例与统一输入服务
using NG_bear.ViewModels;//注册 HUD 的 ViewModel
using NG_bear.core;//注册 HUD 总调度器
using System.Windows;

namespace NG_bear;

public partial class App : Application
{
    private IHost? _host;

    public App()
    {
        // 默认的 OnLastWindowClose 会把 HUD 悬浮窗也算作「还没关完的窗口」：
        // 关掉主窗口后进程和游戏内 HUD 都会留在原地。HUD 是 ShowInTaskbar=false 的附庸窗口，
        // 生命周期必须跟主窗口走，主窗口一关就整个进程退出（OnExit 里会 CloseHud）
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        var builder = Host.CreateApplicationBuilder();

        // 匹配模板图：随程序发布在输出目录的 Assets/Templates/ 下（见 csproj 的 Content 复制规则），
        // 不再依赖桌面上的临时文件。用 BaseDirectory 而不是当前工作目录，快捷方式启动也能找到。
        string templateDir = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Templates");
        string usernameTemplatePath = System.IO.Path.Combine(templateDir, "username_template.png");
        string passwordTemplatePath = System.IO.Path.Combine(templateDir, "password_template.png");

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

        // 账号切换：输入走前台物理输入（奶块忽略窗口消息），但不再锁定鼠标。
        // 同样需要传两个模板图路径（随程序发布，见上面的 templateDir）
        builder.Services.AddSingleton<IAccountSwitcher>(sp =>
            new AccountSwitcher(
                sp.GetRequiredService<IWindowManager>(),
                sp.GetRequiredService<IScreenCapture>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<IOcrEngine>(),
                sp.GetRequiredService<IInputSimulator>(),
                sp.GetRequiredService<ILogService>(),
                usernameTemplatePath,
                passwordTemplatePath));

        // 登录状态机：需要两张模板图路径，同样用 lambda 形式注册。
        // 构造函数里会把模板图读进内存，之后循环识别不再重复读盘。
        builder.Services.AddSingleton<ILoginStateMachine>(sp =>
            new LoginStateMachine(
                sp.GetRequiredService<IWindowManager>(),
                sp.GetRequiredService<IScreenCapture>(),
                sp.GetRequiredService<IOcrEngine>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<ILogService>(),
                usernameTemplatePath,
                passwordTemplatePath));

        // HUD 界面的数据管家：需要的两个服务都已注册，直接按类型注册即可
        builder.Services.AddSingleton<HudViewModel>();

        // 主窗口「账号管理」页的数据管家（与 HUD 共用同一个账号仓储）
        builder.Services.AddSingleton<AccountManagerViewModel>();

        // 地图数据管家：视口、轨迹、朝向和坐标映射，供地图 HUD 绑定
        builder.Services.AddSingleton<MapViewModel>();

        // 坐标识别器：截图 + OCR 解析游戏内坐标，后续给地图 HUD 用
        builder.Services.AddSingleton<CoordinateRecognizer>();

        // 标点仓储：手动标注的地图点，按世界隔离存到 %AppData%\NG_bear\waypoints.json，
        // 和账号 / 日志一样放在 AppData，程序升级或换路径都不会丢
        builder.Services.AddSingleton(sp =>
            new WaypointService(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "waypoints.json")));

        // 标点路径：HUD 录制出来的行走轨迹，一个标点一条，存 waypoint_paths.json
        builder.Services.AddSingleton(sp =>
            new WaypointPathService(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "waypoint_paths.json")));

        // 方向 HUD：独立 ROI + 现有 OCR 实例，只做标签观测与结构化日志。
        // 第二轮不改变地图箭头的数据源，绝对方向由后续的校准/视觉模块负责。
        builder.Services.AddSingleton<DirectionHudRecognizer>();
        builder.Services.AddSingleton<DirectionHudMonitor>();

        // 视觉相对转角：不再作为全局单例。每个游戏窗口由 GameInstance 各持一个
        // OpticalFlowTracker（内部复用 VisualRotationMonitor），只有前台实例在采样。
        // 多开实例总管：枚举窗口、维护实例字典、决定前台实例、联动预览
        builder.Services.AddSingleton<IGameInputService, GameInputService>();
        builder.Services.AddSingleton<GameInstanceManager>();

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