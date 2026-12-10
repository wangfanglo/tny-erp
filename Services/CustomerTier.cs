using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>客户分级规则：累计消费达到阈值判高价值，超过 90 天未下单判沉睡。人工指定优先显示、但不参与规则口径统计。</summary>
    public static class CustomerTier
    {
        public const decimal HighValueThreshold = 20000m;
        public const int DormantDays = 90;

        public const string HighValue = "高价值";
        public const string Normal = "普通";
        public const string Dormant = "沉睡";

        public static string Compute(decimal spend, string lastOrder, DateTime? now = null)
        {
            DateTime today = (now ?? DateTime.Now).Date;
            DateTime? last = Parse(lastOrder);
            if (last.HasValue && (today - last.Value.Date).TotalDays > DormantDays) return Dormant;
            if (spend >= HighValueThreshold) return HighValue;
            return Normal;
        }

        public static string Compute(Customer customer, DateTime? now = null)
        {
            if (customer == null) return Normal;
            return Compute(customer.Spend, customer.LastOrder, now);
        }

        public static void Refresh(Customer customer, DateTime? now = null)
        {
            if (customer == null || customer.ManualTier) return;
            customer.Tier = Compute(customer, now);
        }

        public static void RefreshAll(IEnumerable<Customer> customers, DateTime? now = null)
        {
            if (customers == null) return;
            DateTime stamp = now ?? DateTime.Now;
            foreach (var c in customers) Refresh(c, stamp);
        }

        public static DateTime? Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text == "—") return null;
            if (DateTime.TryParse(text, out DateTime exact))
            {
                if (exact.Date > DateTime.Now.Date.AddDays(1)) exact = exact.AddYears(-1);
                return exact;
            }

            // 旧库可能是 MM-dd，没有年份；跨年时归到上一年，避免未来日期。
            if (DateTime.TryParseExact(text, "MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime md))
            {
                int year = DateTime.Now.Year;
                var candidate = new DateTime(year, md.Month, md.Day);
                if (candidate > DateTime.Now.Date.AddDays(1)) candidate = candidate.AddYears(-1);
                return candidate;
            }
            return null;
        }
    }
}
