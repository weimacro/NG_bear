using NG_bear.core.Platform;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace NG_bear.core.Launch
{
    /// <summary>启动页「同时启动游戏」相关设置，持久化到 config/game_launch.json。</summary>
    public sealed class GameLaunchSettings
    {
        private readonly string _settingsPath;
        private bool _launchWithGame;
        private string _gameExePath = "";
        private bool _autoCloseAnnouncement;

        public GameLaunchSettings(string settingsPath)
        {
            _settingsPath = settingsPath;
            Load();
            if (string.IsNullOrEmpty(_gameExePath) || !GameLocator.IsValidExe(_gameExePath))
            {
                string? detected = GameLocator.Detect(_gameExePath);
                if (!string.IsNullOrEmpty(detected))
                {
                    _gameExePath = detected!;
                    Save();
                }
            }
        }

        public bool LaunchWithGame => _launchWithGame;
        public string GameExePath => _gameExePath;
        public bool AutoCloseAnnouncement => _autoCloseAnnouncement;

        public event Action? Changed;

        public void SetLaunchWithGame(bool value)
        {
            if (_launchWithGame == value) return;
            _launchWithGame = value;
            if (value && !GameLocator.IsValidExe(_gameExePath))
                ResolveGameExePath(redetect: true, raiseChanged: false);
            Save();
            Changed?.Invoke();
        }

        public void SetAutoCloseAnnouncement(bool value)
        {
            if (_autoCloseAnnouncement == value) return;
            _autoCloseAnnouncement = value;
            Save();
            Changed?.Invoke();
        }

        public void SetGameExePath(string? path)
        {
            string normalized = GameLocator.NormalizeCandidate(path) ?? (path ?? "").Trim();
            if (string.Equals(_gameExePath, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _gameExePath = normalized;
            Save();
            Changed?.Invoke();
        }

        /// <summary>解析游戏 exe：优先已保存路径，无效时自动识别并保存。</summary>
        public string? ResolveGameExePath(bool redetect = false, bool raiseChanged = true)
        {
            if (!redetect && GameLocator.IsValidExe(_gameExePath))
                return _gameExePath;

            string? detected = GameLocator.Detect(redetect ? null : _gameExePath);
            if (!string.IsNullOrEmpty(detected) &&
                !string.Equals(_gameExePath, detected, StringComparison.OrdinalIgnoreCase))
            {
                _gameExePath = detected!;
                Save();
                if (raiseChanged) Changed?.Invoke();
            }
            return detected;
        }

        private void Load()
        {
            GameLaunchSettingsData? data = JsonFile.Load<GameLaunchSettingsData>(_settingsPath, out _, out _);
            if (data == null) return;
            _launchWithGame = data.LaunchWithGame;
            _gameExePath = data.GameExePath ?? "";
            _autoCloseAnnouncement = data.AutoCloseAnnouncement;
        }

        private void Save()
        {
            JsonFile.Save(_settingsPath, new GameLaunchSettingsData
            {
                LaunchWithGame = _launchWithGame,
                GameExePath = _gameExePath,
                AutoCloseAnnouncement = _autoCloseAnnouncement,
            }, out _, out _);
        }

        private sealed class GameLaunchSettingsData
        {
            public bool LaunchWithGame { get; set; }
            public string? GameExePath { get; set; }
            public bool AutoCloseAnnouncement { get; set; }
        }
    }

    /// <summary>自动识别游戏 netcraft.exe 安装位置。</summary>
    public static class GameLocator
    {
        private const string ExeName = "netcraft.exe";

        public static bool IsValidExe(string? path)
            => !string.IsNullOrEmpty(path) && File.Exists(path) &&
               string.Equals(Path.GetFileName(path), ExeName, StringComparison.OrdinalIgnoreCase);

        /// <summary>把用户选的 exe / 目录规范成 netcraft.exe 完整路径；无效返回 null。</summary>
        public static string? NormalizeCandidate(string? path)
        {
            string input = (path ?? "").Trim().Trim('"');
            if (input.Length == 0) return null;

            try
            {
                if (File.Exists(input))
                {
                    string full = Path.GetFullPath(input);
                    return string.Equals(Path.GetFileName(full), ExeName, StringComparison.OrdinalIgnoreCase)
                        ? full
                        : null;
                }

                if (Directory.Exists(input))
                {
                    string dir = Path.GetFullPath(input);
                    string[] relatives =
                    {
                        ExeName,
                        Path.Combine("bin", ExeName),
                        Path.Combine("netcraft", "bin", ExeName),
                        Path.Combine("Games", "netcraft", "bin", ExeName),
                    };
                    foreach (string rel in relatives)
                    {
                        string candidate = Path.Combine(dir, rel);
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch
            {
                // 路径格式非法时按未识别处理
            }
            return null;
        }

        /// <summary>自动识别游戏 exe：已运行进程 → 卸载注册表 → 启动器数据 → 常见安装目录。</summary>
        public static string? Detect(string? preferred = null)
        {
            if (NormalizeCandidate(preferred) is string normalized) return normalized;

            string? fromProcess = DetectFromProcess();
            if (fromProcess != null) return fromProcess;

            string? fromRegistry = DetectFromRegistry();
            if (fromRegistry != null) return fromRegistry;

            string? fromLauncherData = DetectFromLauncherData();
            if (fromLauncherData != null) return fromLauncherData;

            return DetectFromCommonPaths();
        }

        private static string? DetectFromProcess()
        {
            string name = ExeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? ExeName[..^4]
                : ExeName;
            Process[] processes = Process.GetProcessesByName(name);
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;
                        if (IsValidExe(path)) return Path.GetFullPath(path!);
                    }
                    catch
                    {
                        // 进程权限不足或已退出
                    }
                }
            }
            finally
            {
                foreach (Process process in processes) process.Dispose();
            }
            return null;
        }

        private static string? DetectFromRegistry()
        {
            string[] roots =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            };
            RegistryHive[] hives = { RegistryHive.CurrentUser, RegistryHive.LocalMachine };

            foreach (RegistryHive hive in hives)
            {
                foreach (string subPath in roots)
                {
                    try
                    {
                        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                        using RegistryKey? uninstall = baseKey.OpenSubKey(subPath);
                        if (uninstall == null) continue;

                        foreach (string name in uninstall.GetSubKeyNames())
                        {
                            try
                            {
                                using RegistryKey? item = uninstall.OpenSubKey(name);
                                if (item == null) continue;
                                string displayName = item.GetValue("DisplayName") as string ?? "";
                                if (!IsGameDisplayName(displayName)) continue;

                                foreach (string valueName in new[] { "InstallLocation", "DisplayIcon", "UninstallString" })
                                {
                                    string value = (item.GetValue(valueName) as string ?? "").Trim().Trim('"');
                                    if (value.Length == 0) continue;

                                    string? candidate = NormalizeCandidate(value);
                                    if (candidate != null) return candidate;

                                    string? fromDir = TryRelativeFromRoot(value);
                                    if (fromDir != null) return fromDir;
                                }
                            }
                            catch
                            {
                                // 单个注册表项读取失败不影响其它项
                            }
                        }
                    }
                    catch
                    {
                        // 注册表不可访问
                    }
                }
            }
            return null;
        }

        private static bool IsGameDisplayName(string name)
            => !string.IsNullOrEmpty(name) &&
               (name.Contains("奶块", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Netcraft", StringComparison.OrdinalIgnoreCase));

        private static string? TryRelativeFromRoot(string rootPath)
        {
            string input = rootPath.Trim().Trim('"');
            if (input.Length == 0) return null;

            // DisplayIcon / UninstallString 可能带参数
            int comma = input.IndexOf(',');
            if (comma > 0) input = input[..comma].Trim().Trim('"');

            string? dir = null;
            try
            {
                if (File.Exists(input)) dir = Path.GetDirectoryName(input);
                else if (Directory.Exists(input)) dir = input;
            }
            catch
            {
                return null;
            }
            if (string.IsNullOrEmpty(dir)) return null;

            string[] relatives =
            {
                Path.Combine("bin", "Games", "netcraft", "bin", ExeName),
                Path.Combine("Games", "netcraft", "bin", ExeName),
                Path.Combine("netcraft", "bin", ExeName),
                ExeName,
                Path.Combine("bin", ExeName),
            };
            foreach (string rel in relatives)
            {
                try
                {
                    string candidate = Path.Combine(dir!, rel);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                catch
                {
                    // 忽略非法路径
                }
            }
            return null;
        }

        private static string? DetectFromLauncherData()
        {
            foreach (string binDir in CandidateLauncherBinDirs())
            {
                string installDirFile = Path.Combine(binDir, "launcher_data", "install_dir.txt");
                try
                {
                    if (!File.Exists(installDirFile)) continue;
                    string installDir = File.ReadAllText(installDirFile).Trim();
                    if (installDir.Length == 0) continue;

                    string[] candidates =
                    {
                        Path.Combine(binDir, installDir, "netcraft", "bin", ExeName),
                        Path.Combine(binDir, "Games", installDir, "netcraft", "bin", ExeName),
                        Path.Combine(binDir, installDir, ExeName),
                        Path.Combine(binDir, "Games", "netcraft", "bin", ExeName),
                    };
                    foreach (string candidate in candidates)
                    {
                        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                    }
                }
                catch
                {
                    // 忽略读取失败
                }
            }
            return null;
        }

        private static IEnumerable<string> CandidateLauncherBinDirs()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string driveRoot in FixedDriveRoots())
            {
                string[] relatives =
                {
                    Path.Combine("app", "nk", "bin"),
                    Path.Combine("nk", "bin"),
                    Path.Combine("Program Files", "Netcraft", "bin"),
                    Path.Combine("Program Files (x86)", "Netcraft", "bin"),
                    Path.Combine("Netcraft", "bin"),
                    "bin",
                };
                foreach (string rel in relatives)
                {
                    string dir = Path.Combine(driveRoot, rel);
                    if (seen.Add(dir)) yield return dir;
                }
            }
        }

        private static string? DetectFromCommonPaths()
        {
            foreach (string driveRoot in FixedDriveRoots())
            {
                string[] relatives =
                {
                    Path.Combine("app", "nk", "bin", "Games", "netcraft", "bin", ExeName),
                    Path.Combine("nk", "bin", "Games", "netcraft", "bin", ExeName),
                    Path.Combine("Games", "netcraft", "bin", ExeName),
                    Path.Combine("netcraft", "bin", ExeName),
                    Path.Combine("Program Files", "netcraft", "bin", ExeName),
                    Path.Combine("Program Files (x86)", "netcraft", "bin", ExeName),
                    Path.Combine("Program Files", "Netcraft", "Games", "netcraft", "bin", ExeName),
                };
                foreach (string rel in relatives)
                {
                    try
                    {
                        string candidate = Path.Combine(driveRoot, rel);
                        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                    }
                    catch
                    {
                        // 忽略非法路径
                    }
                }
            }
            return null;
        }

        private static IEnumerable<string> FixedDriveRoots()
        {
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch { yield break; }

            foreach (DriveInfo drive in drives)
            {
                string root;
                try
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    root = drive.RootDirectory.FullName;
                }
                catch
                {
                    continue;
                }
                yield return root;
            }
        }
    }
}
