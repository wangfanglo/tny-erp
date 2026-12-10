using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 开单录入手感记忆：最近用过的产品、累计使用次数。
    /// 只存产品键（经营主项 + 规格 + 计量单位），不存价格快照；下次打开弹窗仍按项目产品当前价格计算。
    /// 落 config\order-entry-usage.json，文件损坏时静默回到空记忆，不影响开单。
    /// </summary>
    public static class OrderEntryUsageStore
    {
        private static readonly string FilePath = Path.Combine(AppConfig.ConfigDir, "order-entry-usage.json");
        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static List<string> _recent = new();
        private static Dictionary<string, int> _counts = new();

        static OrderEntryUsageStore() => Load();

        public static string KeyOf(V2ProductPlan p) =>
            ((p?.Item ?? "").Trim() + "\u001f"
             + (p?.Spec ?? "").Trim() + "\u001f"
             + (p?.Unit ?? "").Trim()).ToLowerInvariant();

        public static int UseCount(V2ProductPlan p) => _counts.TryGetValue(KeyOf(p), out int n) ? n : 0;

        public static int RecentIndex(V2ProductPlan p)
        {
            string key = KeyOf(p);
            for (int i = 0; i < _recent.Count; i++)
                if (string.Equals(_recent[i], key, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>常用 / 最近优先，其余保持项目产品原顺序。</summary>
        public static List<V2ProductPlan> OrderForEntry(IEnumerable<V2ProductPlan> plans)
        {
            var all = (plans ?? Enumerable.Empty<V2ProductPlan>()).Where(p => p != null).ToList();
            var head = all
                .Where(p => UseCount(p) >= 2 || RecentIndex(p) >= 0)
                .OrderByDescending(UseCount)
                .ThenBy(p => RecentIndex(p) < 0 ? int.MaxValue : RecentIndex(p))
                .ThenBy(p => p.Item, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return head.Concat(all.Where(p => !head.Contains(p))).ToList();
        }

        public static string BadgeOf(V2ProductPlan p)
        {
            if (UseCount(p) >= 2) return "★ ";
            if (RecentIndex(p) >= 0) return "◷ ";
            return "";
        }

        public static void Record(V2ProductPlan p)
        {
            if (p == null) return;
            string key = KeyOf(p);
            if (string.IsNullOrWhiteSpace(key)) return;

            _counts[key] = (_counts.TryGetValue(key, out int n) ? n : 0) + 1;
            _recent.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, key);
            if (_recent.Count > 6) _recent.RemoveRange(6, _recent.Count - 6);
            Save();
        }

        private static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var data = JsonSerializer.Deserialize<UsageFile>(File.ReadAllText(FilePath, Encoding.UTF8), Json);
                _recent = data?.Recent?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList()
                          ?? new List<string>();
                _counts = data?.Counts?.Where(x => !string.IsNullOrWhiteSpace(x.Key) && x.Value > 0)
                    .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase)
                    ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                _recent = new List<string>();
                _counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(AppConfig.ConfigDir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(new UsageFile
                {
                    Recent = _recent,
                    Counts = _counts
                }, Json), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存开单产品使用记忆", ex);
            }
        }

        private sealed class UsageFile
        {
            public List<string> Recent { get; set; } = new();
            public Dictionary<string, int> Counts { get; set; } = new();
        }
    }
}
