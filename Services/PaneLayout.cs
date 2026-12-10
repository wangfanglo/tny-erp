using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TNYERP.Services
{
    /// <summary>
    /// 分栏比例记忆：按「用户 + 分栏标识」存到 layouts\&lt;用户&gt;\panes.json，
    /// 与列宽布局同目录、同备份范围；文件坏了回默认比例，不影响页面打开。
    /// </summary>
    public static class PaneLayout
    {
        private static Dictionary<string, double> _ratios;
        private static readonly object Gate = new();

        private static string FilePath()
        {
            string user = Safe(Environment.UserName);
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TNYERP", "layouts", user);
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "panes.json");
        }

        private static string Safe(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return string.IsNullOrWhiteSpace(s) ? "user" : s;
        }

        private static void EnsureLoaded()
        {
            if (_ratios != null) return;
            lock (Gate)
            {
                if (_ratios != null) return;
                _ratios = new Dictionary<string, double>();
                try
                {
                    string file = FilePath();
                    if (File.Exists(file))
                    {
                        var saved = JsonSerializer.Deserialize<Dictionary<string, double>>(
                            File.ReadAllText(file, System.Text.Encoding.UTF8));
                        if (saved != null)
                        {
                            foreach (var kv in saved)
                            {
                                if (!double.IsNaN(kv.Value) && !double.IsInfinity(kv.Value))
                                    _ratios[kv.Key] = Clamp(kv.Value);
                            }
                        }
                    }
                }
                catch { /* 坏文件回默认比例 */ }
            }
        }

        public static double Get(string id, double fallback)
        {
            EnsureLoaded();
            lock (Gate)
                return _ratios.TryGetValue(id, out double ratio) ? Clamp(ratio) : Clamp(fallback);
        }

        public static void Set(string id, double ratio)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            EnsureLoaded();
            lock (Gate)
            {
                _ratios[id] = Clamp(ratio);
                try
                {
                    string file = FilePath();
                    string tmp = file + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(_ratios, new JsonSerializerOptions { WriteIndented = true }),
                        new System.Text.UTF8Encoding(false));
                    File.Move(tmp, file, true);
                }
                catch (Exception ex)
                {
                    // 布局记忆失败不影响主流程，但要留可查记录。
                    StorageAlert.Report("保存分栏比例", ex);
                }
            }
        }

        private static double Clamp(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 0.5;
            return Math.Max(0.15, Math.Min(0.85, value));
        }
    }
}
