using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 单据号规则：工单 / 报价 / 采购请购 / 外协四类统一取号。
    /// 规则为「前缀 + yyMM + 流水」，流水取同前缀现存最大号 +1；修改只影响新单据。
    /// 规则落 data\tnyerp.db；旧 numbering.json 只做首次升级导入。
    /// </summary>
    public static class NumberingRules
    {
        public static ObservableCollection<NumberRule> Rules { get; } = new();

        static NumberingRules() => Load();

        public static void Load()
        {
            Rules.Clear();
            var defaults = Defaults();
            try
            {
                SettingsDb.Initialize();
                var saved = SettingsDb.LoadNumberingRules();
                if (saved.Count == 0)
                {
                    var legacy = AppConfig.ReadLegacy<List<NumberRule>>("numbering.json");
                    if (legacy != null) Merge(defaults, legacy);
                    SettingsDb.SaveNumberingRules(defaults);
                    AppConfig.ArchiveLegacy("numbering.json");
                }
                else
                {
                    Merge(defaults, saved);
                    bool missing = saved.Count != defaults.Count
                        || defaults.Any(d => !saved.Any(x => x.Key == d.Key));
                    if (missing) SettingsDb.SaveNumberingRules(defaults);
                    AppConfig.ArchiveLegacy("numbering.json");
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取单据号规则", ex);
                var legacy = AppConfig.ReadLegacy<List<NumberRule>>("numbering.json");
                if (legacy != null) Merge(defaults, legacy);
            }
            foreach (var item in defaults) Rules.Add(item);
        }

        public static void Save()
        {
            try
            {
                SettingsDb.SaveNumberingRules(Rules);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存单据号规则", ex);
            }
        }

        public static void ResetDefaults()
        {
            Rules.Clear();
            foreach (var item in Defaults()) Rules.Add(item);
            Save();
        }

        public static NumberRule Find(string key) => Rules.FirstOrDefault(x => x.Key == key);

        public static string RulePattern(string key)
        {
            var rule = Find(key);
            if (rule == null) return "—";
            string head = DocNoRule.BuildPrefix(rule.Prefix, rule.DateFormat, DateTime.Now);
            return head + new string('0', Math.Max(1, rule.SeqWidth));
        }

        public static string Peek(string key)
        {
            var rule = Find(key);
            if (rule == null) return "—";
            return NextNo(key);
        }

        public static int DocCount(string key) => Existing(key).Count();

        public static string NextNo(string key)
        {
            var rule = Find(key);
            if (rule == null) return "";
            return DocNoRule.Next(rule.Prefix, rule.DateFormat, DateTime.Now, rule.SeqWidth, rule.StartAt, Existing(key));
        }

        private static IEnumerable<string> Existing(string key)
        {
            switch (key)
            {
                case "job": return TnyerpDb.OrderNumbers();
                case "quote": return TnyerpDb.QuoteNumbers();
                case "purchase": return TnyerpDb.PurchaseNumbers();
                case "outsource": return TnyerpDb.OutsourceNumbers();
                default: return Enumerable.Empty<string>();
            }
        }

        private static void Merge(List<NumberRule> defaults, IEnumerable<NumberRule> saved)
        {
            foreach (var item in defaults)
            {
                var hit = saved.FirstOrDefault(x => x.Key == item.Key);
                if (hit == null) continue;
                item.Prefix = hit.Prefix;
                item.SeqWidth = Math.Max(1, Math.Min(8, hit.SeqWidth));
                item.StartAt = Math.Max(1, hit.StartAt);
                item.DateFormat = string.IsNullOrWhiteSpace(hit.DateFormat) ? "yyMM" : hit.DateFormat;
            }
        }

        private static List<NumberRule> Defaults() => new()
        {
            new NumberRule { Key = "job",       Name = "工单",       Prefix = "WO", SeqWidth = 4 },
            new NumberRule { Key = "quote",     Name = "报价单",     Prefix = "BJ", SeqWidth = 4 },
            new NumberRule { Key = "purchase",  Name = "采购请购单", Prefix = "PR", SeqWidth = 4 },
            new NumberRule { Key = "outsource", Name = "外协单",     Prefix = "WX", SeqWidth = 4 }
        };
    }
}
