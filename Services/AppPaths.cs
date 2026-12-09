using System;
using System.IO;

namespace TNYERP.Services
{
    /// <summary>
    /// 本地账套路径。独立于 AppConfig，避免数据库层初始化时反向触发配置静态构造。
    /// 可用环境变量 TNYERP_HOME 指向另一个目录（多账套 / 首装验证时不碰真账套）。
    /// </summary>
    public static class AppPaths
    {
        public static readonly string RootDir = ResolveRoot();
        public static readonly string ConfigDir = Path.Combine(RootDir, "config");
        public static readonly string DataDir = Path.Combine(RootDir, "data");
        public static readonly string DbPath = Path.Combine(DataDir, "tnyerp.db");
        public static readonly string AuditDir = Path.Combine(RootDir, "audit");
        /// <summary>日志目录。装到 Program Files 后 exe 旁边不可写，日志一律落在账套根下。</summary>
        public static readonly string LogDir = Path.Combine(RootDir, "logs");

        /// <summary>
        /// 取日志文件路径。写日志的前置动作（建目录）失败时退到 %TEMP%，
        /// 绝不再抛异常——否则排障信息会连同调用方一起丢掉。
        /// </summary>
        public static string LogPath(string fileName)
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                return Path.Combine(LogDir, fileName);
            }
            catch
            {
                return Path.Combine(Path.GetTempPath(), fileName);
            }
        }

        private static string ResolveRoot()
        {
            string custom = Environment.GetEnvironmentVariable("TNYERP_HOME");
            if (!string.IsNullOrWhiteSpace(custom)) return Path.GetFullPath(custom.Trim());
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TNYERP");
        }
    }
}