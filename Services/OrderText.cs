using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 报价、工单共用的「摘要口径」和「日期口径」。
    /// 落库一律绝对日期（yyyy-MM-dd HH:mm），显示层再转成「今天 14:30」这类人话，
    /// 这样跨年排序、按日期筛选都不会错。
    /// </summary>
    public static class OrderText
    {
        public const string DateTimeStoreFormat = "yyyy-MM-dd HH:mm";
        public const string DateStoreFormat = "yyyy-MM-dd";

        // ── 落库 ──
        public static string StoreDateTime(DateTime value) =>
            value.ToString(DateTimeStoreFormat, CultureInfo.InvariantCulture);

        public static string StoreDate(DateTime value) =>
            value.ToString(DateStoreFormat, CultureInfo.InvariantCulture);

        /// <summary>
        /// 落库前兜底：老数据 / 老代码留下的「MM-dd」「MM-dd HH:mm」先补成绝对日期再写库，
        /// 已经是绝对日期的原样返回。写库路径都过这一层，防止旧格式再被写回去。
        /// </summary>
        public static string EnsureAbsolute(string stored, bool dateOnly = false)
        {
            if (string.IsNullOrWhiteSpace(stored)) return stored ?? "";
            string text = stored.Trim();
            if (!TryParse(text, out DateTime value)) return text;
            return dateOnly ? StoreDate(value) : StoreDateTime(value);
        }

        /// <summary>
        /// 明细摘要：一行就是「项目 规格」，多行是「共 N 项 · A、B」。
        /// 报价和工单共用同一口径，避免同一批明细在两边描述不一样。
        /// </summary>
        public static string BuildOrderDescription(IReadOnlyList<OrderLineV2> lines)
        {
            if (lines == null || lines.Count == 0) return "";

            string One(OrderLineV2 l)
            {
                string item = (l.Item ?? "").Trim();
                string spec = (l.Spec ?? "").Trim();
                if (item.Length == 0) return spec;
                return spec.Length == 0 ? item : item + " " + spec;
            }

            if (lines.Count == 1) return One(lines[0]);
            return "共 " + lines.Count + " 项 · " + string.Join("、", lines.Select(One));
        }

        // ── 显示 ──
        /// <summary>读回库里存的日期（兼容老的无年份写法），供「是否过期」这类判断用。</summary>
        public static bool TryRead(string stored, out DateTime value) => TryParse(stored, out value);

        /// <summary>交期显示：今天/明天用相对说法，跨年补年份。</summary>
        public static string ShowDelivery(string stored)
        {
            if (!TryParse(stored, out DateTime at)) return stored ?? "";
            if (at.Date == DateTime.Today) return "今天 " + at.ToString("HH:mm");
            if (at.Date == DateTime.Today.AddDays(1)) return "明天 " + at.ToString("HH:mm");
            if (at.Year != DateTime.Today.Year) return at.ToString("yyyy-MM-dd HH:mm");
            return at.ToString("MM-dd HH:mm");
        }

        /// <summary>日期显示（有效期等）：当年省年份，跨年补上。</summary>
        public static string ShowDate(string stored)
        {
            if (!TryParse(stored, out DateTime at)) return stored ?? "";
            return at.Year == DateTime.Today.Year ? at.ToString("MM-dd") : at.ToString("yyyy-MM-dd");
        }

        /// <summary>兼容老数据：库里可能还留着 "12-06 13:43" 这种无年份字符串。</summary>
        private static bool TryParse(string text, out DateTime value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();

            string[] formats =
            {
                "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
                "yyyy/MM/dd HH:mm", "yyyy/MM/dd"
            };
            if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out value)) return true;

            // 老写法：MM-dd / MM-dd HH:mm，没有年份。默认按今年补，但补出来的日期如果
            // 晚于今天（典型是去年 12 月的单在今年 1 月打开），说明是去年的，退一年，
            // 免得「去年 12-06」显示成「今年 12-06」，排序和筛选都跟着错。
            string[] legacy = { "MM-dd HH:mm:ss", "MM-dd HH:mm", "MM-dd" };
            if (DateTime.TryParseExact(text, legacy, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime partial))
            {
                var today = DateTime.Today;
                var candidate = new DateTime(today.Year, partial.Month, partial.Day,
                    partial.Hour, partial.Minute, 0);
                if (candidate > today.AddDays(1)) candidate = candidate.AddYears(-1);
                value = candidate;
                return true;
            }
            return false;
        }
    }
}