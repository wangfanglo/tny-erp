using System;
using System.Collections.Generic;
using System.Globalization;

namespace TNYERP.Services
{
    /// <summary>
    /// 单据号纯函数：前缀 + 日期段（如 yyMM）+ 流水。
    /// 日期段随传入日期变化，跨月自动换新段并从起始号重新起算。
    /// </summary>
    public static class DocNoRule
    {
        public static string BuildPrefix(string prefix, string dateFormat, DateTime date)
        {
            string p = (prefix ?? string.Empty).Trim();
            string dateText = string.IsNullOrWhiteSpace(dateFormat) ? "" : date.ToString(dateFormat, CultureInfo.InvariantCulture);
            return p + (dateText.Length > 0 ? "-" + dateText : "") + "-";
        }

        public static string Next(string prefix, string dateFormat, DateTime date, int seqWidth, int startAt,
            IEnumerable<string> existing)
        {
            string head = BuildPrefix(prefix, dateFormat, date);
            int width = Math.Max(1, Math.Min(8, seqWidth));
            int start = Math.Max(1, startAt);
            int max = start - 1;
            if (existing != null)
            {
                foreach (string no in existing)
                {
                    if (no == null || !no.StartsWith(head, StringComparison.Ordinal)) continue;
                    string tail = no.Substring(head.Length);
                    if (int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > max)
                        max = n;
                }
            }
            return head + (max + 1).ToString("D" + width, CultureInfo.InvariantCulture);
        }
    }
}
