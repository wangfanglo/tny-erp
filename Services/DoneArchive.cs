using System;
using System.Collections.Generic;

namespace TNYERP.Services
{
    /// <summary>
    /// 已完成单的归档口径（v0.9.44）：看板「已完成」泳道只留最近结单的几张，
    /// 更早的折叠成一行，避免做了三年后泳道被历史单淹没。
    /// 判据只有结单时间 done_at 一个：老数据没有这个字段（空串/解析不了）一律按「更早」折叠。
    /// </summary>
    public static class DoneArchive
    {
        /// <summary>看板保留天数：结单在 N 天以内（含今天）算「近期」。</summary>
        public const int KeepDays = 7;

        /// <summary>这张单算不算「最近结单」。doneAt 为空或不是日期 → 老数据，算更早。</summary>
        public static bool IsRecent(string doneAt, DateTime today, int keepDays = KeepDays)
        {
            if (string.IsNullOrWhiteSpace(doneAt)) return false;
            if (!DateTime.TryParse(doneAt.Trim(), out var at)) return false;
            return (today.Date - at.Date).TotalDays < keepDays;
        }

        /// <summary>把已完成卡片按「近期 / 更早」拆开，顺序保持原样（看板按单号倒序传进来）。</summary>
        public static void Split<T>(IEnumerable<T> items, Func<T, string> doneAtOf,
            DateTime today, out List<T> recent, out List<T> older, int keepDays = KeepDays)
        {
            recent = new List<T>();
            older = new List<T>();
            if (items == null) return;

            foreach (var item in items)
            {
                if (IsRecent(doneAtOf == null ? "" : doneAtOf(item), today, keepDays)) recent.Add(item);
                else older.Add(item);
            }
        }

        /// <summary>折叠行 / 计数用的文案：保留天数说清楚，免得用户以为丢单。</summary>
        public static string HintText(int keepDays = KeepDays) => "已完成只显示近 " + keepDays + " 天结单的";
    }
}