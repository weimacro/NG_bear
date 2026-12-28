using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NG_bear.core.Scripting
{
    /// <summary>
    /// 脚本仓储：scripts\*.json 的读写，一份脚本一个文件。
    ///
    /// 文件名取脚本名（便于用户直接看 / 备份），改名时同步挪文件；
    /// 首次运行且目录为空时，生成一份「自动钓鱼」示例，让用户打开就能看懂块怎么拼。
    /// </summary>
    public sealed class ScriptStore
    {
        private const string SeedMarkerName = ".seeded";

        private readonly string _directory;
        private readonly ILogService _log;
        private readonly Dictionary<string, string> _pathById = new(StringComparer.Ordinal);

        public ScriptStore(string directory, ILogService log)
        {
            _directory = directory;
            _log = log;
        }

        public string DirectoryPath => _directory;

        /// <summary>读取全部脚本：跳过损坏文件并写日志，不让单个坏文件拖垮整个列表。</summary>
        public IReadOnlyList<ScriptDocument> LoadAll()
        {
            var list = new List<ScriptDocument>();
            _pathById.Clear();

            try
            {
                Directory.CreateDirectory(_directory);
            }
            catch (Exception ex)
            {
                _log.Error("脚本", $"创建脚本目录失败（{_directory}）：{ex.Message}");
                return list;
            }

            foreach (string path in Directory.EnumerateFiles(_directory, "*.json").OrderBy(p => p))
            {
                ScriptDocument? document = JsonFile.Load<ScriptDocument>(path, out _, out string? error);

                if (error != null)
                {
                    _log.Warning("脚本", $"脚本读取失败（{Path.GetFileName(path)}）：{error}");
                    continue;
                }

                if (document == null) continue;

                if (string.IsNullOrWhiteSpace(document.Id)) document.Id = ScriptNode.NewId();
                list.Add(document);
                _pathById[document.Id] = path;
            }

            if (list.Count == 0 && !File.Exists(Path.Combine(_directory, SeedMarkerName)))
            {
                ScriptDocument? sample = SeedExample();
                if (sample != null) list.Add(sample);
            }

            return list;
        }

        /// <summary>保存脚本（按名字取文件名），改名时把旧文件挪走。</summary>
        public bool Save(ScriptDocument document, out string? error)
        {
            error = null;
            document.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            string target = ResolveTargetPath(document.Name, document.Id);

            if (!JsonFile.Save(target, document, out _, out error))
                return false;

            if (_pathById.TryGetValue(document.Id, out string? previous)
                && !string.Equals(previous, target, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(previous);
            }

            _pathById[document.Id] = target;
            return true;
        }

        public bool Delete(ScriptDocument document, out string? error)
        {
            error = null;

            if (!_pathById.TryGetValue(document.Id, out string? path))
            {
                path = Path.Combine(_directory, Sanitize(document.Name) + ".json");
            }

            try
            {
                if (File.Exists(path)) File.Delete(path);
                _pathById.Remove(document.Id);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>建一份空脚本（不落盘，用户点保存时才写）。</summary>
        public static ScriptDocument CreateEmpty(string name)
            => new() { Name = name, Description = "" };

        private string ResolveTargetPath(string name, string id)
        {
            string desired = Path.Combine(_directory, Sanitize(name) + ".json");

            if (!_pathById.TryGetValue(id, out string? current))
                return File.Exists(desired) ? CollisionPath(desired) : desired;

            // 名字没变：继续用当前文件，不再找新名字（否则每次保存都会生成「(2)」「(3)」）
            if (string.Equals(Path.GetFileName(current), Path.GetFileName(desired), StringComparison.OrdinalIgnoreCase))
                return current;

            // 改名：目标已被别的脚本占用时加序号
            if (File.Exists(desired) && !string.Equals(current, desired, StringComparison.OrdinalIgnoreCase))
                return CollisionPath(desired);

            return desired;
        }

        private string CollisionPath(string desired)
        {
            string stem = Path.GetFileNameWithoutExtension(desired);
            string directory = Path.GetDirectoryName(desired) ?? _directory;

            for (int index = 2; index < 100; index++)
            {
                string candidate = Path.Combine(directory, $"{stem} ({index}).json");
                if (!File.Exists(candidate)) return candidate;
            }

            return Path.Combine(directory, $"{stem}-{Guid.NewGuid():N}.json");
        }

        private static string Sanitize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "未命名脚本";

            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? "未命名脚本" : cleaned;
        }

        private void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                _log.Warning("脚本", $"删除旧脚本文件失败（{path}）：{ex.Message}");
            }
        }

        private ScriptDocument? SeedExample()
        {
            try
            {
                ScriptDocument sample = ScriptSample.CreateFishingSample();
                if (!Save(sample, out string? error))
                {
                    _log.Warning("脚本", $"写入示例脚本失败：{error}");
                    return null;
                }

                File.WriteAllText(Path.Combine(_directory, SeedMarkerName), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                _log.Info("脚本", "已生成示例脚本「自动钓鱼」");
                return sample;
            }
            catch (Exception ex)
            {
                _log.Warning("脚本", $"生成示例脚本失败：{ex.Message}");
                return null;
            }
        }
    }
}
