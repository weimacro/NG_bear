using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NG_bear.core.Capture;//注册屏幕捕获服务
using NG_bear.core.Recognition;//注册模板匹配服务和 OCR 引擎服务
using NG_bear.core.Window;//注册窗口管理服务
using NG_bear.core.Account;//注册账号仓储和账号切换服务
using NG_bear.core.Automation;//自动化三件套：动作 / 校验 / 配方
using NG_bear.core.Logging;//注册日志服务
using NG_bear.core.Overlay;//注册悬浮面板布局存储
using NG_bear.core.StateMachine;//注册游戏状态与能力中心
using NG_bear.core.Map;//注册坐标识别器
using NG_bear.core.MultiInstance;//注册多开实例与统一输入服务
using NG_bear.core.Plugins;//可选插件宿主（主程序自身不注入游戏进程）
using NG_bear.core.Platform;//单帧总线与窗口目标等基础设施
using NG_bear.core.Fishing;//钓鱼单轮托管
using NG_bear.core.Vision;//模板图仓库与通用探测器
using NG_bear.ViewModels;//注册 HUD 的 ViewModel
using NG_bear.Views.Windows;//主窗口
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
        // 子目录按状态归属组织：login_flow（登录流程）/ in_world（世界内），文件按界面用途命名。
        string templateDir = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Templates");
        string loginFlowTemplateDir = System.IO.Path.Combine(templateDir, "login_flow");
        string inWorldTemplateDir = System.IO.Path.Combine(templateDir, "in_world");

        // 账号切换使用的账号 / 密码输入框模板
        string usernameTemplatePath = System.IO.Path.Combine(loginFlowTemplateDir, "username_template.png");
        string passwordTemplatePath = System.IO.Path.Combine(loginFlowTemplateDir, "password_template.png");
        // 登录状态模板：登录按钮与流程锚点（左上角「更换」，选服务器 / 选角色界面共用）
        string loginButtonTemplatePath = System.IO.Path.Combine(loginFlowTemplateDir, "login_button_template.png");
        string loginAnchorTemplatePath = System.IO.Path.Combine(loginFlowTemplateDir, "login_anchor_template.png");
        // 登录状态内部细节：选服务器 / 选角色界面的标题模板
        string serverSelectTemplatePath = System.IO.Path.Combine(loginFlowTemplateDir, "server_select_template.png");
        string characterLoginTemplatePath = System.IO.Path.Combine(loginFlowTemplateDir, "character_login_template.png");

        // 世界内长线锚点：聊天窗口打开态 / 关闭态各一张，任一命中即可确定世界内状态；
        // world_hud 是右下角快捷栏（游戏快捷按钮）的稳定模板，世界内必现、登录界面不出现
        string chatOpenTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "chat_open_template.png");
        string chatClosedTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "chat_closed_template.png");
        string worldHudTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "world_hud_template.png");
        // 世界内状态内部界面：地图 / 背包 / 容器（储物箱 / 熔炉靠标题文字区分）
        string mapOpenTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "map_open_template.png");
        string bagOpenTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "bag_open_template.png");
        string chestTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "chest_template.png");
        string furnaceTemplatePath = System.IO.Path.Combine(inWorldTemplateDir, "furnace_template.png");

        // 模板图仓库：同一张 PNG 全程序只解码一次，状态机 / 登录识别 / 聊天识别共享只读 Mat
        var templateStore = new TemplateStore();
        builder.Services.AddSingleton(templateStore);

        // 注册服务
        // 截图运行参数：模式与间隔，持久化到 %AppData%\NG_bear\capture_settings.json
        builder.Services.AddSingleton(sp =>
            new CaptureSettings(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "capture_settings.json")));
        builder.Services.AddSingleton<IScreenCapture>(sp =>
            new BitBltScreenCapture(
                sp.GetRequiredService<IWindowManager>(),
                sp.GetRequiredService<CaptureSettings>()));//注册屏幕捕获服务
        builder.Services.AddSingleton<ITemplateMatcher, OpenCvTemplateMatcher>();//注册模板匹配服务
        builder.Services.AddSingleton<IOcrEngine, PaddleOcrEngine>();//注册 OCR 引擎服务
        builder.Services.AddSingleton<IWindowManager, WindowManager>();//注册窗口管理服务
        // 「现在操作哪个游戏窗口」的唯一出口：跟踪窗口 → 前台实例 → 按进程名兜底
        builder.Services.AddSingleton<IWindowTarget, WindowTarget>();
        // 单帧总线：唯一截图的地方，识别器统一从这里借帧
        builder.Services.AddSingleton<FrameHub>();
        builder.Services.AddSingleton<IFrameProvider>(sp => sp.GetRequiredService<FrameHub>());
        // 全局热键：全程序唯一的轮询定时器（F9 / F6 / Alt+V / Ctrl+Shift+D 都走它）
        builder.Services.AddSingleton<HotkeyService>();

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

        // 账号数据统一入口：HUD 账号面板与主界面账号管理页共享同一份缓存与变更通知
        builder.Services.AddSingleton<AccountStore>();

        // 账号切换：全程消息级输入（点击 + WM_CHAR + 退格），不抢焦点、不移动光标。
        // 后台切换要求登录界面在游戏失焦时仍处理消息（可选插件启用时最稳）。
        // 同样需要传两个模板图路径（随程序发布，见上面的 templateDir）
        builder.Services.AddSingleton<IAccountSwitcher>(sp =>
            new AccountSwitcher(
                sp.GetRequiredService<IWindowManager>(),
                sp.GetRequiredService<IWindowTarget>(),
                sp.GetRequiredService<IScreenCapture>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<ILogService>(),
                sp.GetRequiredService<ActionKit>(),
                sp.GetRequiredService<Verifier>(),
                sp.GetRequiredService<StepRunner>(),
                usernameTemplatePath,
                passwordTemplatePath));

        // 状态模板只描述「图像 → 状态 / 状态内细节」，不再创建主 / 副识别器。
        // 长线从全部状态模板定位状态；短线复用这些模板并附加当前状态需要快速跟踪的界面。
        // 登录按钮 25×25：1771×993 固定 1.0 仅 0.5615，按运行时尺度 0.930 提升到 0.8767
        var accountLogin = new StateTemplate(
            "account_login", templateStore.Get(loginButtonTemplatePath),
            scaleMode: TemplateScaleMode.Runtime);
        // 账号 / 密码输入框模板：登录界面稳定存在，作为长线识别登录状态的补充证据。
        // ROI 与 AccountSwitcher 定位输入框的区域保持一致（画面中间偏上的 40% × 40%）；
        // 模板只有 17px 宽的竖条，长线判定用更高阈值避免误命中世界内 UI
        var usernameBox = new StateTemplate(
            "username_box", templateStore.Get(usernameTemplatePath),
            new System.Drawing.RectangleF(0.30f, 0.30f, 0.40f, 0.40f), threshold: 0.9);
        var passwordBox = new StateTemplate(
            "password_box", templateStore.Get(passwordTemplatePath),
            new System.Drawing.RectangleF(0.30f, 0.30f, 0.40f, 0.40f), threshold: 0.9);
        var loginAnchor = new StateTemplate(
            "login_anchor", templateStore.Get(loginAnchorTemplatePath),
            new System.Drawing.RectangleF(0f, 0f, 0.20f, 0.15f));
        var serverSelect = new StateTemplate(
            "server_select", templateStore.Get(serverSelectTemplatePath),
            new System.Drawing.RectangleF(0f, 0f, 0.40f, 0.25f));
        var characterLogin = new StateTemplate(
            "character_login", templateStore.Get(characterLoginTemplatePath),
            new System.Drawing.RectangleF(0.25f, 0.05f, 0.50f, 0.25f));

        // 聊天按钮在游戏客户区「左下角」（F3 图标），旧配置写在右下角导致世界内状态永远识别不到。
        // 关闭态：左下 35% 宽 × 底部 20% 高，覆盖不同分辨率下的聊天按钮位置。
        var chatClosedRoi = new System.Drawing.RectangleF(0f, 0.80f, 0.35f, 0.20f);

        // 打开态：聊天窗标签栏图标实测在客户区 (0.243, 0.666)（1771×993 真帧），
        // 左下 ROI 覆盖不到；独立 ROI 覆盖实测位置并留余量。
        var chatOpenRoi = new System.Drawing.RectangleF(0.18f, 0.60f, 0.14f, 0.14f);

        var chatOpen = new StateTemplate(
            "chat_open", templateStore.Get(chatOpenTemplatePath), chatOpenRoi);
        var chatClosed = new StateTemplate(
            "chat_closed", templateStore.Get(chatClosedTemplatePath), chatClosedRoi);
        // 右下快捷栏图标（地图 M 按钮）：世界内稳定存在，作为 fps/ping 失效时的备用证据。
        // 1771×993 实测：固定 1.0 为 0.5626，归一化后 0.8180（登录界面误命中 0.187），
        // 因此改用归一化 ROI + 宽 ROI，阈值取 0.80（与钓鱼识别一致）。
        var worldHud = new StateTemplate(
            "world_hud", templateStore.Get(worldHudTemplatePath),
            new System.Drawing.RectangleF(0.82f, 0.70f, 0.18f, 0.30f), threshold: 0.80,
            scaleMode: TemplateScaleMode.Normalized);



        var mapOpen = new StateTemplate(
            "map_open", templateStore.Get(mapOpenTemplatePath), threshold: 0.7);
        var bagOpen = new StateTemplate(
            "bag_open", templateStore.Get(bagOpenTemplatePath));
        var chestOpen = new StateTemplate(
            "chest_open", templateStore.Get(chestTemplatePath),
            new System.Drawing.RectangleF(0.30f, 0.04f, 0.40f, 0.22f));
        var furnaceOpen = new StateTemplate(
            "furnace_open", templateStore.Get(furnaceTemplatePath),
            new System.Drawing.RectangleF(0.30f, 0.04f, 0.40f, 0.22f));

        // InWorld 主证据是左上角 fps/ping 标签：它们在世界内常驻，不随地图/背包/钓鱼等界面隐藏；
        // 右下快捷栏作为备用。聊天/地图/背包/容器模板不再参与长线状态判定，只在短路做界面细节。
        // 稳定确认由状态机内部的连续帧确认器完成（2 × 300ms）。
        builder.Services.AddSingleton(new StateDefinition(
            GameState.Login,
            longLine: new[] { accountLogin, loginAnchor, serverSelect, characterLogin, usernameBox, passwordBox },
            shortLine: new[] { accountLogin, serverSelect, characterLogin }));
        builder.Services.AddSingleton(new StateDefinition(
            GameState.InWorld,
            longLine: new[] { worldHud },
            shortLine: new[] { chatOpen, chatClosed, mapOpen, bagOpen, chestOpen, furnaceOpen },
            GameCapability.Coordinates)
        {
            // 左上角 fps/ping 常驻文字：小模板+背景变化不稳定，改用像素探针做主证据
            LongLinePixels = new[]
            {
                new StatePixelProbe("fps_ping", new System.Drawing.RectangleF(0f, 0f, 0.08f, 0.02f)),
            },
        });

        // 唯一状态与能力中心：没有状态事件，也没有主 / 副识别器注册
        builder.Services.AddSingleton<GameStateMachine>();

        // 登录界面识别：独立于状态机与 HUD，50ms 刷新，同时匹配全部登录界面模板。
        // 状态机只决定它能不能运行（非登录状态直接停跑），显隐判定由它自己完成。
        builder.Services.AddSingleton(sp =>
            new LoginScreenMonitor(
                sp.GetRequiredService<IFrameProvider>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<ILogService>(),
                sp.GetRequiredService<GameStateMachine>(),
                sp.GetRequiredService<TemplateStore>(),
                new[]
                {
                    new LoginScreenTemplate("username", usernameTemplatePath),
                    new LoginScreenTemplate("password", passwordTemplatePath),
                    // 登录按钮需要运行时尺度：1771×993 固定 1.0 为 0.5615，动态尺度为 0.8767
                    new LoginScreenTemplate("login_button", loginButtonTemplatePath, UseRuntimeScale: true),
                    new LoginScreenTemplate("login_anchor", loginAnchorTemplatePath),
                    new LoginScreenTemplate("server_select", serverSelectTemplatePath),
                    new LoginScreenTemplate("character_login", characterLoginTemplatePath),
                }));

        // 日志 HUD 的独立聊天识别器：复用状态机里的同一份聊天模板配置（同一张图、同一套 ROI/阈值），
        // 不再单独 new 一套 StateTemplate；显隐直接由它的实时结果驱动，不经过状态机。
        builder.Services.AddSingleton(sp =>
            new ChatWindowMonitor(
                chatOpen,
                chatClosed,
                sp.GetRequiredService<IFrameProvider>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<ILogService>()));

        // HUD 界面的数据管家：需要的两个服务都已注册，直接按类型注册即可
        builder.Services.AddSingleton<HudViewModel>();
        // 主窗口「账号管理」页的数据管家（与 HUD 共用同一个账号仓储）
        builder.Services.AddSingleton<AccountManagerViewModel>();

        // 地图数据管家：视口、轨迹、朝向和坐标映射，供地图 HUD 绑定
        builder.Services.AddSingleton<MapViewModel>();

        // 坐标识别器：截图 + OCR 解析游戏内坐标，后续给地图 HUD 用
        builder.Services.AddSingleton<CoordinateRecognizer>();

        // 标点仓储：手动标注的地图点，数据文件随项目维护（Assets/waypoints.json），
        // 构建时复制到输出目录，运行期读写输出目录里的这份
        builder.Services.AddSingleton(sp =>
            new WaypointService(System.IO.Path.Combine(
                AppContext.BaseDirectory,
                "Assets",
                "waypoints.json")));

        // 标点路径：HUD 录制出来的行走轨迹，一个标点一条，存 waypoint_paths.json
        builder.Services.AddSingleton(sp =>
            new WaypointPathService(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "waypoint_paths.json")));

        // 多开实例总管：枚举窗口、维护实例字典、决定前台实例、联动预览
        builder.Services.AddSingleton<IGameInputService, GameInputService>();

        // 自动化三件套：原子动作 / 断言校验 / 配方执行。账号切换是第一个 Recipe，
        // 后续材料循环直接组合这些模块，不再手写动作与轮询。
        builder.Services.AddSingleton(sp =>
            new ActionKit(sp.GetRequiredService<IGameInputService>(), sp.GetRequiredService<ILogService>()));
        builder.Services.AddSingleton(sp =>
            new Verifier(sp.GetRequiredService<IScreenCapture>(), sp.GetRequiredService<IOcrEngine>()));
        builder.Services.AddSingleton<StepRunner>();

        // 钓鱼：单轮托管（抛竿 → 等待上钩 → 收杆）。画面从 FrameHub 借，
        // 输入走 ActionKit；world_hud 模板用来确认钓鱼模式进出。
        builder.Services.AddSingleton(sp =>
        {
            // 钓鱼期间打开这些界面就立即松手停止，避免继续对着界面发鼠标
            var interference = new[]
            {
                new FishingInterferenceTemplate("地图", mapOpenTemplatePath, null, 0.7),
                new FishingInterferenceTemplate("背包", bagOpenTemplatePath, null),
                new FishingInterferenceTemplate("聊天", chatOpenTemplatePath,
                    new System.Drawing.RectangleF(0.18f, 0.60f, 0.14f, 0.14f)),
                new FishingInterferenceTemplate("容器", chestTemplatePath,
                    new System.Drawing.RectangleF(0.30f, 0.04f, 0.40f, 0.22f)),
                new FishingInterferenceTemplate("熔炉", furnaceTemplatePath,
                    new System.Drawing.RectangleF(0.30f, 0.04f, 0.40f, 0.22f)),
            };

            return new FishingController(
                sp.GetRequiredService<FrameHub>(),
                sp.GetRequiredService<ITemplateMatcher>(),
                sp.GetRequiredService<ActionKit>(),
                sp.GetRequiredService<ILogService>(),
                sp.GetRequiredService<TemplateStore>(),
                interference,
                worldHudTemplatePath,
                chatClosedTemplatePath,
                chatOpenTemplatePath);
        });

        // 实时功能启用配置：只保存用户开关，不保存任务运行状态；
        // 辅助停止 / 重启程序都不会重置这里的状态。
        builder.Services.AddSingleton(sp =>
            new RealtimeTaskSettings(
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NG_bear",
                    "realtime_tasks.json"),
                sp.GetRequiredService<ILogService>()));

        // 实时任务协调器：把启用配置翻译成辅助生命周期内的半自动任务启停
        builder.Services.AddSingleton(sp =>
            new RealtimeTaskCoordinator(
                sp.GetRequiredService<FishingController>(),
                sp.GetRequiredService<RealtimeTaskSettings>(),
                sp.GetRequiredService<ILogService>()));

        // 可选插件宿主：主程序遵守项目规则，不注入、不 hook；
        // 需要后台导航的用户自行安装 %AppData%\NG_bear\plugins\compat.dll，缺失时相关入口自动隐藏。
        builder.Services.AddSingleton<PluginHost>();

        // 插件已安装时自动注入并启用：用户不需要手动点「注入」
        builder.Services.AddSingleton(sp =>
            new InputCompatService(
                sp.GetRequiredService<PluginHost>(),
                sp.GetRequiredService<ILogService>(),
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NG_bear",
                    "plugin_enabled.txt")));

        builder.Services.AddSingleton<GameInstanceManager>();

        // 顶部功能运行提示 HUD：显示时长持久化到 %AppData%\NG_bear\notification_duration.txt，
        // 默认 3 秒，设置里可调 1~30 秒；各功能模块通过它的 Show() 把提示推到主 HUD 顶部
        builder.Services.AddSingleton(sp =>
            new NG_bear.core.Hud.NotificationService(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear",
                "notification_duration.txt")));

        // HUD 总调度器：接管 HUD 生命周期；功能模块自行查询状态能力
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

            // 默认以普通权限运行；只有使用插件 / 跨进程注入时才需要管理员权限。
            // 注意：GetAsyncKeyState 按桌面读取按键状态，普通权限下通常可用；
            // 但游戏以管理员身份运行并处于前台时，UIPI 可能使普通权限进程读取失败（返回 0）。
            // 这与「后台窗口消息 / 跨进程注入」受限是两个独立通道，不能互相推断。
            var startupLog = _host.Services.GetRequiredService<ILogService>();
            var selfPermission = ProcessPermissionInfo.Current();
            startupLog.Info("启动", selfPermission.Elevated == true
                ? $"以管理员身份运行（完整性级别 {selfPermission.IntegrityLevel}）"
                : $"以普通权限运行（完整性级别 {selfPermission.IntegrityLevel}）；只有插件 / 注入类功能才需要管理员");
            startupLog.Detail("启动",
                "输入通道独立判断：通用热键=GetAsyncKeyState 轮询（普通权限可用；前台为更高完整性进程时可能被 UIPI 拦截）；"
                + "控制台按键拦截=WH_KEYBOARD_LL 钩子（安装结果见「控制台」日志）；"
                + "后台消息 / 注入=按目标进程权限单独检查");

            LogGameProcessPermissions(startupLog, "启动");

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            mainWindow.Show();

            // 游戏已经开着时，启动工具后直接把游戏窗口切到前台；
            // 多开时选最近打开的窗口（拿不到启动时间则任意一个）。
            // 放到 ApplicationIdle：等主窗口真正显示完再切前台，避免被系统前台锁拒绝。
            _ = mainWindow.Dispatcher.BeginInvoke(
                new Action(ActivateExistingGameWindow),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            // 热键轮询是 UI 线程定时器：主窗口建好之后再启动
            _host.Services.GetRequiredService<HotkeyService>().Start();

            // 不再在这里强制启动：状态机与 HUD 的启停交给主界面的「启动辅助」按钮（MainWindow）
        }
        catch (Exception ex)
        {
            try
            {
                _host?.Services.GetService<ILogService>()
                    ?.Error("启动", $"启动失败：{ex.GetType().Name}：{ex.Message}\n{ex.StackTrace}");
            }
            catch
            {
                // 日志服务不可用时不要阻断错误提示
            }

            NG_bear.Views.Dialogs.MessageDialog.Show(
                null,
                "启动失败",
                $"启动失败：\n{ex.Message}\n\n{ex.StackTrace}",
                NG_bear.Views.Dialogs.MessageDialogButtons.Ok,
                NG_bear.Views.Dialogs.MessageDialogIcon.Warning);
        }

        base.OnStartup(e);
    }

    /// <summary>
    /// 启动时把「已经打开的游戏窗口」拉到前台：
    /// 单开直接打开；多开选最近打开的；一个都没开（或拿不到窗口信息）就只记日志，不打扰用户。
    /// </summary>
    private void ActivateExistingGameWindow()
    {
        try
        {
            var windowManager = _host!.Services.GetRequiredService<IWindowManager>();
            var log = _host!.Services.GetRequiredService<ILogService>();

            IntPtr hwnd = GameWindowSelector.FindMostRecentOpenWindow(windowManager);
            if (hwnd == IntPtr.Zero)
            {
                log.Info("窗口", "启动时未发现已打开的游戏窗口");
                return;
            }

            bool activated = windowManager.Activate(hwnd);
            log.Info("窗口", $"启动时打开游戏窗口 0x{hwnd.ToInt64():X}" +
                             (activated ? "（已切到前台）" : "（切换失败，可能被系统前台锁拒绝）"));

            LogGameProcessPermissions(log, "激活游戏窗口后：");
        }
        catch (Exception ex)
        {
            _host?.Services.GetService<ILogService>()
                ?.Warning("窗口", $"启动时打开游戏窗口失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 记录游戏进程的权限快照：和本程序权限分开记录，支持多开逐个实例。
    /// 游戏未启动时只写细节日志，挂载游戏窗口时 HudManager 会再记录一次。
    /// </summary>
    private static void LogGameProcessPermissions(ILogService log, string scene)
    {
        try
        {
            var snapshots = ProcessPermissionInfo.FindAllByName(GameProfile.ProcessName);
            if (snapshots.Count == 0)
            {
                log.Detail("权限", $"{scene}未检测到游戏进程（{GameProfile.ProcessName}），游戏权限待启动后再记录");
                return;
            }

            bool gameElevated = false;
            foreach (var snapshot in snapshots)
            {
                log.Info("权限", $"{scene}{ProcessPermissionInfo.Describe(snapshot)}");
                if (snapshot.Elevated == true) gameElevated = true;
            }

            if (gameElevated)
            {
                var self = ProcessPermissionInfo.Current();
                if (self.Elevated == false)
                {
                    log.Warning("权限",
                        "检测到游戏以管理员身份运行，而本程序是普通权限：游戏在前台时 UIPI 可能使 "
                        + "GetAsyncKeyState / 低级键盘钩子读不到按键，F6 / F9 / F12 等热键可能失效；"
                        + "需要热键时可单独以管理员身份重启本程序（不强制启动方式）");
                }
            }
        }
        catch (Exception ex)
        {
            // 权限诊断失败不能影响启动流程
            log.Warning("权限", $"{scene}读取进程权限失败：{ex.Message}");
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        var hudManager = _host?.Services.GetService<HudManager>();
        hudManager?.Stop();

        // 模板图由 TemplateStore 统一持有；它是外部创建后注册的单例，容器不会替我们释放
        _host?.Services.GetService<TemplateStore>()?.Dispose();

        await _host!.StopAsync();
        _host.Dispose();
        base.OnExit(e);
    }
}