NG_bear v0.1.0 使用说明（初版测试）
====================================

一、运行环境
------------
- Windows 10 / 11，64 位（x64）。
- 安装包已包含 .NET 8 运行时，无需另外安装 .NET SDK 或 Desktop Runtime。
- 需要 Microsoft Visual C++ 2015-2022 运行库（x64）。绝大多数 Windows 已自带；
  如提示缺少 vcruntime140.dll / msvcp140.dll，请先安装：
  https://aka.ms/vs/17/release/vc_redist.x64.exe

二、安装
--------
1. 双击 NG_bear_Setup_v0.1.0_x64.exe。
2. 默认安装到当前用户目录：%LocalAppData%\Programs\NG_bear，可自行修改。
3. 安装程序不要求管理员权限；可选创建桌面快捷方式。
4. 安装完成后可直接启动 NG_bear。

三、首次启动
------------
- NG_bear 默认以普通权限启动，不再强制弹出 UAC。
- 只有使用插件（输入兼容 / 注入）时才需要管理员权限：程序检测到插件安装后会提示
  “以管理员身份重启”。若游戏本身以管理员运行，普通权限下 F6 / F12 热键和后台输入
  可能失效，此时也请以管理员身份重新启动 NG_bear。
- 安装程序不会请求管理员权限，也不会修改系统的全局设置。

四、使用流程
------------
1. 先通过奶块官方启动器（NetcraftLauncher / updater.exe）进入游戏世界。
2. 再启动 NG_bear，主界面会自动挂载已经进入游戏的 netcraft.exe 窗口。
3. 游戏内按 F6 打开 NG_bear 控制台，按 F9 打开主界面；热键可在主窗口「快捷键」页修改。
4. 详细功能见主界面与 HUD 控制台中的提示。

五、卸载
--------
- 开始菜单 → NG_bear → 卸载 NG_bear；或 Windows“设置 → 应用”中卸载。
- 卸载会删除安装目录、程序 DLL、Assets、快捷方式。
- 不会删除 %AppData%\NG_bear 下的用户数据（见下一节）。

六、用户数据位置
----------------
%AppData%\NG_bear\
  config\                  配置（按文件区分）
    hotkeys.json           自定义快捷键
    capture_settings.json  图像捕获设置
    overlay_layout.json    HUD 布局
    realtime_tasks.json    实时功能启用开关
    notification_duration.txt  顶部提示秒数
    plugin_enabled.txt     插件开关
  data\
    accounts.json          账号列表（密码为明文，仅保存在本机）
    waypoint_paths.json    标点路径
  icons\                   用户上传的标点图标
  logs\                    运行日志（保留 7 天）
  plugins\                 用户自行安装的可选插件
  debug\                   截图与识别调试文件

旧版直接放在 %AppData%\NG_bear 根目录的配置文件会在首次启动时自动迁移到 config\ / data\，
新位置已有同名文件时保留新文件，不覆盖、不删除。

安装目录 Assets\ 下随程序存放标点数据：
  waypoints.json           地图标点
  waypoint_folders.json    标点文件夹

安装目录其余部分只存放程序文件；覆盖升级不会影响 %AppData% 下的用户数据。

七、安全提示（重要）
--------------------
1. 账号密码目前以明文保存在本机 accounts.json 中，没有加密。
   初版测试请只使用专门的测试账号，不要使用重要账号，也不要复用其他服务的密码。
2. 自动化和按键模拟可能违反游戏用户协议，存在账号被封禁的风险。
   请在了解风险的前提下自行决定是否使用；本项目不对账号损失负责。
3. 程序需要读取游戏窗口画面并发送键鼠输入，请从可信来源获取安装包。

八、问题反馈
------------
- 反馈时请附上 %AppData%\NG_bear\logs 下对应日期的日志。
- 识别问题可先使用 HUD 控制台的“截图到 debug”按钮，截图会保存到
  %AppData%\NG_bear\debug。
- 项目地址：https://github.com/weimacro/NG_bear
