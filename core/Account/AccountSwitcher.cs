using NG_bear.core.Capture;
using NG_bear.core.Input;
using NG_bear.core.Logging;
using NG_bear.core.Recognition;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Linq;
using System.Threading;

namespace NG_bear.core.Account
{
    public class AccountSwitcher : IAccountSwitcher, IDisposable
    {
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly IOcrEngine _ocrEngine;
        private readonly IInputSimulator _inputSimulator;
        private readonly ILogService _logService;

        private readonly Mat _usernameTemplate;
        private readonly Mat _passwordTemplate;

        public AccountSwitcher(
            IWindowManager windowManager,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            IOcrEngine ocrEngine,
            IInputSimulator inputSimulator,
            ILogService logService,
            string usernameTemplatePath,
            string passwordTemplatePath)
        {
            _windowManager = windowManager;
            _capture = capture;
            _matcher = matcher;
            _ocrEngine = ocrEngine;
            _inputSimulator = inputSimulator;
            _logService = logService;

            // 模板图只在构造时加载一次，之后每次切换都复用这两个 Mat。
            // 为空说明路径不对或文件损坏，直接抛异常，避免后面拿着空 Mat 去做匹配。
            _usernameTemplate = Cv2.ImRead(usernameTemplatePath);
            _passwordTemplate = Cv2.ImRead(passwordTemplatePath);
            if (_usernameTemplate.Empty() || _passwordTemplate.Empty())
                throw new InvalidOperationException("模板图加载失败，检查路径");
        }

        public bool SwitchTo(Account account)
        {
            // 日志只留最终结果：中途的 ROI / OCR / 模板匹配细节一律不写。
            // 名字用列表里显示的那个（备注名优先，为空时用脱敏账号名）
            string name = DisplayNameOf(account);

            // 1. 找游戏窗口
            var hwnd = _windowManager.FindWindow("netcraft.exe");
            if (hwnd == IntPtr.Zero)
                return Fail(name, "未找到游戏进程 (netcraft.exe)");

            // 2. 激活窗口
            _windowManager.Activate(hwnd);
            Thread.Sleep(500);

            // 3. 客户区屏幕矩形
            var clientRect = _windowManager.GetClientScreenRect(hwnd);
            if (clientRect.Width <= 0 || clientRect.Height <= 0)
                return Fail(name, "客户区尺寸无效");

            // 客户区水平中心 X（用户名框和密码框共用）
            int clientCenterX = clientRect.Width / 2;

            // ===== 用户名输入框 =====
            using (var bigImage = _capture.Capture(hwnd))
            {
                if (bigImage.Empty()) return Fail(name, "截图失败");

                int? usernameY = LocateInputY(bigImage, _usernameTemplate,
                    "账号（由6-12位的数字，英文或下划线组成）");
                if (usernameY == null) return Fail(name, "未定位到账号输入框");

                int screenX = clientRect.X + clientCenterX;
                int screenY = clientRect.Y + usernameY.Value;

                _inputSimulator.MoveMouseTo(screenX, screenY);
                _inputSimulator.LeftDoubleClick();
                Thread.Sleep(100);
                _inputSimulator.PressKey(0x08);
                Thread.Sleep(100);
                _inputSimulator.TypeText(account.AccountName);
                Thread.Sleep(300);
            }

            // ===== 未设置密码：跳过密码框的所有操作 =====
            if (string.IsNullOrEmpty(account.Password))
            {
                return Success(name);
            }

            // ===== 密码输入框 =====
            using (var bigImage = _capture.Capture(hwnd))
            {
                if (bigImage.Empty()) return Fail(name, "截图失败");

                int? passwordY = LocateInputY(bigImage, _passwordTemplate,
                    "密码（由6-12位的数字或英文组成）");
                if (passwordY == null) return Fail(name, "未定位到密码输入框");

                int screenX = clientRect.X + clientCenterX;
                int screenY = clientRect.Y + passwordY.Value;

                _inputSimulator.MoveMouseTo(screenX, screenY);
                _inputSimulator.LeftDoubleClick();
                Thread.Sleep(100);
                _inputSimulator.PressKey(0x08);
                Thread.Sleep(100);
                _inputSimulator.TypeText(account.Password);
                Thread.Sleep(300);
            }

            return Success(name);
        }

        /// <summary>切换成功：只写一条最终结果日志</summary>
        private bool Success(string name)
        {
            _logService.Action("账号切换", $"{name} 成功切换");
            return true;
        }

        /// <summary>切换失败：只写一条最终结果日志（带失败原因）</summary>
        private bool Fail(string name, string reason)
        {
            _logService.Error("账号切换", $"{name} 切换失败：{reason}");
            return false;
        }

        /// <summary>日志里用的账号名，跟列表显示保持一致：备注名优先，为空时用脱敏账号名</summary>
        private static string DisplayNameOf(Account account)
        {
            if (!string.IsNullOrEmpty(account.DisplayName)) return account.DisplayName;

            var name = account.AccountName;
            if (string.IsNullOrEmpty(name)) return "(未命名)";
            return name.Length <= 4 ? "****" : name.Substring(0, 2) + "***" + name.Substring(name.Length - 2);
        }

        /// <summary>
        /// 定位输入框 Y 坐标（客户区坐标系）。
        /// 先把大图裁成「客户区中心向外各扩 20%（ROI 宽高各占 40%）」的 ROI，
        /// 再在 ROI 上跑 OCR / 模板匹配，最后把坐标转回客户区坐标系。
        /// 中间的匹配细节不写日志，整个切换过程只由 SwitchTo 记一条最终结果。
        /// </summary>
        private int? LocateInputY(Mat bigImage, Mat template, string placeholder)
        {
            // 1. 计算 ROI：中心各向外扩 20% → ROI 宽高各占 40%
            int roiX = (int)(bigImage.Width * 0.3);
            int roiY = (int)(bigImage.Height * 0.3);
            int roiW = (int)(bigImage.Width * 0.4);
            int roiH = (int)(bigImage.Height * 0.4);

            // 边界保护
            roiX = Math.Max(0, roiX);
            roiY = Math.Max(0, roiY);
            roiW = Math.Min(bigImage.Width - roiX, roiW);
            roiH = Math.Min(bigImage.Height - roiY, roiH);

            if (roiW <= 0 || roiH <= 0)
                return null;

            // 2. 裁剪 ROI（视图 Mat，不复制像素，用 using 确保释放）
            using var roi = new Mat(bigImage, new Rect(roiX, roiY, roiW, roiH));

            // 3. OCR 优先：识别占位符文字
            var ocrResult = _ocrEngine.Recognize(roi);
            var block = ocrResult.Blocks.FirstOrDefault(b => b.Text.Contains(placeholder));
            if (block != null)
            {
                int y = roiY + block.Y;   // 转回客户区坐标
                return y;
            }

            // 4. 模板兜底
            var match = _matcher.Find(roi, template);
            if (match.IsFound)
            {
                int y = roiY + match.Y + template.Height / 2;   // 转回客户区坐标
                return y;
            }

            return null;
        }

        public void Dispose()
        {
            _usernameTemplate?.Dispose();
            _passwordTemplate?.Dispose();
        }
    }
}
