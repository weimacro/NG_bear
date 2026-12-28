using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NG_bear.core.Scripting
{
    /// <summary>
    /// 脚本模板库：脚本里只记相对路径（例如 in_world/world_hud_template.png），
    /// 解析时先找用户模板目录、再找程序内置模板目录，用户可以用同名文件覆盖内置图。
    /// </summary>
    public sealed class ScriptTemplateLibrary
    {
        private readonly string _userDirectory;
        private readonly string _builtInDirectory;

        /// <summary>当前生效的实例（DI 单例）。界面上的缩略图转换器没有依赖注入入口，从这里取。</summary>
        private static ScriptTemplateLibrary? _current;

        public ScriptTemplateLibrary(string userDirectory, string builtInDirectory)
        {
            _userDirectory = userDirectory;
            _builtInDirectory = builtInDirectory;
            _current = this;
        }

        /// <summary>给界面层用的模板解析：脚本里的相对路径 → 绝对路径。</summary>
        public static string? ResolveAmbient(string key) => _current?.Resolve(key);

        /// <summary>给界面层用的模板目录（用于「打开模板目录」）。</summary>
        public static string? AmbientUserDirectory => _current?._userDirectory;

        public string UserDirectory => _userDirectory;

        public string BuiltInDirectory => _builtInDirectory;

        /// <summary>
        /// 保存用户从游戏画面截取的目标图案（PNG 字节）。
        /// 自动清理 Windows 非法字符并处理重名，绝不覆盖已有模板；返回脚本里要存的相对路径 Key。
        /// </summary>
        public string? SaveUserTemplate(string name, byte[] pngBytes, out string? error)
        {
            error = null;

            string stem = SanitizeName(name);
            if (string.IsNullOrWhiteSpace(stem)) stem = "未命名图案";

            try
            {
                Directory.CreateDirectory(_userDirectory);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }

            string fileName = $"{stem}.png";
            string path = Path.Combine(_userDirectory, fileName);
            for (int index = 2; index < 1000 && File.Exists(path); index++)
            {
                fileName = $"{stem} ({index}).png";
                path = Path.Combine(_userDirectory, fileName);
            }

            try
            {
                File.WriteAllBytes(path, pngBytes);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }

            // 用户模板直接放在用户目录根下，相对路径就是文件名
            return fileName;
        }

        /// <summary>清理模板名里的非法字符。</summary>
        private static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";

            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            return cleaned;
        }

        /// <summary>
        /// 可用模板的相对路径集合：内置在前、用户在后；同名时只保留用户那份。
        /// </summary>
        public IReadOnlyList<string> ListAll()
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string key in Enumerate(_userDirectory))
            {
                if (seen.Add(key)) result.Add(key);
            }

            foreach (string key in Enumerate(_builtInDirectory))
            {
                if (seen.Add(key)) result.Add(key);
            }

            return result;
        }

        /// <summary>把脚本里的相对路径解析成绝对路径；找不到返回 null。</summary>
        public string? Resolve(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;

            if (Path.IsPathRooted(key))
                return File.Exists(key) ? key : null;

            string normalized = key.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

            string userPath = Path.Combine(_userDirectory, normalized);
            if (File.Exists(userPath)) return userPath;

            string builtInPath = Path.Combine(_builtInDirectory, normalized);
            return File.Exists(builtInPath) ? builtInPath : null;
        }

        private static IEnumerable<string> Enumerate(string directory)
        {
            if (!Directory.Exists(directory)) yield break;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.png", SearchOption.AllDirectories).OrderBy(p => p);
            }
            catch
            {
                yield break;
            }

            foreach (string file in files)
            {
                yield return Path.GetRelativePath(directory, file).Replace('\\', '/');
            }
        }
    }
}
