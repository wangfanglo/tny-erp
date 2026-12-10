using System;
using System.Reflection;

namespace TNYERP.Services
{
    /// <summary>
    /// 版本号的唯一来源：直接读程序集版本，界面不再各写一份 v0.x.y。
    /// 发版时只改 csproj 的 Version，标题栏 / 登录窗 / 关于页自动跟着变。
    /// </summary>
    public static class AppVersion
    {
        /// <summary>带 v 前缀的展示文本，例如 v0.9.76。</summary>
        public static string Display { get; } = Resolve();

        /// <summary>不带前缀的版本号，例如 0.9.76，供顶部标题与文件命名使用。</summary>
        public static string Number { get; } = Display.TrimStart('v', 'V');

        private static string Resolve()
        {
            try
            {
                var asm = typeof(AppVersion).Assembly;

                // InformationalVersion 在 .NET 8 上可能带 +commit 后缀，取加号前那段。
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(info))
                {
                    string text = info.Trim();
                    int plus = text.IndexOf('+');
                    if (plus > 0) text = text.Substring(0, plus);
                    if (text.Length > 0) return "v" + text;
                }

                var ver = asm.GetName().Version;
                if (ver != null)
                    return "v" + ver.Major + "." + ver.Minor + "." + Math.Max(ver.Build, 0);
            }
            catch
            {
                // 取不到版本不应该影响界面，退一个占位符即可。
            }

            return "v0.0.0";
        }
    }
}