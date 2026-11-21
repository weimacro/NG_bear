using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 本地 JSON 读写的唯一入口。
    ///
    /// 写：先写临时文件再替换（同卷 Move），进程被中断 / 磁盘满也不会留下半截 JSON；
    /// 读：返回是否成功，失败时保留磁盘原文件，可选把损坏文件另存为 .corrupt-*，
    ///     绝不把「读取失败」当成「没有数据」直接覆盖用户数据。
    /// </summary>
    public static class JsonFile
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            // 中文原样写出，不转义成 \uXXXX，方便手动查看
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>读取 JSON；文件不存在返回 default 且 error 为 null。</summary>
        public static T? Load<T>(string path, out string? raw, out string? error)
        {
            raw = null;
            error = null;

            try
            {
                if (!File.Exists(path)) return default;

                raw = File.ReadAllText(path);
                return JsonSerializer.Deserialize<T>(raw, Options);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return default;
            }
        }

        /// <summary>原子保存 JSON；成功时把写出的原始文本回传（用于「自己刚保存」判定）。</summary>
        public static bool Save<T>(string path, T value, out string? raw, out string? error)
        {
            raw = null;
            error = null;
            string? tmp = null;

            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                raw = JsonSerializer.Serialize(value, Options);
                tmp = path + ".tmp";
                File.WriteAllText(tmp, raw);

                // 同目录替换是原子的：读方要么看到旧文件，要么看到新文件，不会看到半截
                File.Move(tmp, path, overwrite: true);
                tmp = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (tmp != null) TryDelete(tmp);
            }
        }

        /// <summary>
        /// 把损坏的文件另存为 .corrupt-yyyyMMddHHmmss 并返回备份路径。
        /// 调用方负责决定是否要这么处理（热重载路径上不隔离，避免误伤正在被外部写入的正常文件）。
        /// </summary>
        public static string? Quarantine(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;

                string backup = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(path, backup, overwrite: true);
                return backup;
            }
            catch
            {
                return null;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 临时文件删不掉不影响本次保存结果
            }
        }
    }
}
