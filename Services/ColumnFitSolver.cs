using System;
using System.Collections.Generic;
using System.Linq;

namespace TNYERP.Services
{
    /// <summary>参与排宽的一列（纯数据，方便单测，不依赖 UI）。</summary>
    public sealed class FitColumn
    {
        public string Header = "";

        /// <summary>基准宽度：文本列是「表头与数据行的最大渲染宽度 + 内边距」，固定列/自定义单元格列是当前宽度。</summary>
        public double Intrinsic;

        /// <summary>最小宽度：压到这个宽度就停，再窄就上省略号。</summary>
        public double Min;

        /// <summary>富余分配权重。</summary>
        public double Grow;

        /// <summary>溢出收缩权重，0 表示不参与收缩。</summary>
        public double Shrink;

        /// <summary>固定列：单号/编码/状态/操作这类，既不收缩也不分配富余。</summary>
        public bool Fixed;

        /// <summary>用户拖过：宽度原样保留。</summary>
        public bool Locked;

        /// <summary>计算结果。</summary>
        public double Width;
    }

    /// <summary>
    /// 列宽三段策略的纯算部分：① 按内容定基准 → ② 富余按权重铺满 → ③ 溢出按优先级收缩。
    /// 与 WinUI 解耦，TNYERP.Tests 直接引这个文件做单元测试。
    /// </summary>
    public static class ColumnFitSolver
    {
        public static void Solve(IReadOnlyList<FitColumn> columns, double available)
        {
            if (columns is null || columns.Count == 0) return;

            foreach (var column in columns)
            {
                column.Width = Math.Max(column.Intrinsic, column.Min);
            }

            double sum = columns.Sum(c => c.Width);

            if (sum < available - 0.5)
            {
                Grow(columns, available - sum, sum, available);
            }
            else if (sum > available + 0.5)
            {
                Shrink(columns, sum - available);
            }
        }

        /// <summary>
        /// ② 富余分配：一律铺满，不按屏宽留白。
        ///
        /// 以前宽屏（1920/2560）走“每列最多涨 1.35 倍、剩下留白”，结果带鱼屏上
        /// 「最近工单」只占左边一半，右边空出一大片，看着像表格没做完。现在分三轮：
        ///   • 长文本列先吃（客户/项目/规格/交期这类，能放更长的名字或备注）；
        ///   • 数值列后吃，且涨得少（金额列撑到 300 宽只是多一片空白）；
        ///   • 还剩就平均补给所有可伸缩列，保证右边缘贴齐。
        /// 单列上限按「基准 × 2.6 或 基准 + 220」取大者，避免一列独吞变成一条白带。
        /// </summary>
        private static void Grow(IReadOnlyList<FitColumn> columns, double surplus, double content, double available)
        {
            var growers = columns.Where(c => !c.Fixed && !c.Locked).ToList();
            if (growers.Count == 0) return;   // 整表都是固定列：宁可留白也不挤压

            double remaining = surplus;

            // 第 1 轮：数值列先领一小份预算（15%），金额/单价这类列不然会一直卡在最小宽度上，
            // 一有「¥1,234.50」就被省略号收尾。给多了也不好，所以封死在 15%。
            var numeric = growers.Where(c => c.Grow < 1.5).ToList();
            if (numeric.Count > 0)
            {
                double budget = remaining * 0.15;
                double left = Fill(numeric, budget, c => Math.Max(c.Intrinsic + 40, c.Intrinsic * 1.2), 190);
                remaining -= (budget - left);   // 只扣掉真正花出去的那部分
            }

            // 第 2 轮：长文本列吃剩下的（客户/项目/规格/交期这类，宽一点能放更长的名字）
            var text = growers.Where(c => c.Grow >= 1.5).ToList();
            remaining = Fill(text, remaining, c => Math.Max(c.Intrinsic + 220, c.Intrinsic * 2.6), 380);

            // 第 3 轮：兜底铺满。仍优先给文本列，只有整表没有文本列时才轮到数值列。
            if (remaining > 0.5 && growers.Count > 0)
            {
                var lastResort = growers.Where(c => c.Grow >= 1.5).ToList();
                if (lastResort.Count == 0) lastResort = growers;
                Fill(lastResort, remaining, _ => double.MaxValue, double.MaxValue);
            }
        }

        /// <summary>按「基准宽度」比例把预算分给一池列，单列到 ceiling（且不超过 absoluteCap）就退出本轮。</summary>
        private static double Fill(List<FitColumn> pool, double budget, Func<FitColumn, double> ceiling, double absoluteCap)
        {
            double remaining = budget;

            for (int pass = 0; pass < 8 && remaining > 0.05 && pool.Count > 0; pass++)
            {
                double total = pool.Sum(c => Math.Max(c.Intrinsic, 40));
                if (total <= 0.01) break;

                double before = remaining;
                var capped = new List<FitColumn>();

                foreach (var column in pool)
                {
                    double limit = Math.Min(ceiling(column), absoluteCap);
                    double headroom = limit - column.Width;
                    if (headroom <= 0.5)
                    {
                        capped.Add(column);
                        continue;
                    }

                    double share = remaining * Math.Max(column.Intrinsic, 40) / total;
                    double used = Math.Min(share, headroom);

                    column.Width += used;
                    remaining -= used;

                    if (headroom - used <= 0.5) capped.Add(column);
                }

                foreach (var column in capped) pool.Remove(column);

                if (Math.Abs(before - remaining) < 0.05) break;
            }

            return remaining;
        }

        /// <summary>③ 溢出收缩：按「权重 × 可让空间」分摊，长文本列先让，压到下限就停。</summary>
        private static void Shrink(IReadOnlyList<FitColumn> columns, double deficit)
        {
            var shrinkables = columns
                .Where(c => !c.Fixed && !c.Locked && c.Shrink > 0 && c.Width - c.Min > 0.5)
                .ToList();

            int guard = 0;
            while (deficit > 0.5 && shrinkables.Count > 0 && guard++ < 64)
            {
                double pool = shrinkables.Sum(c => c.Shrink * (c.Width - c.Min));
                if (pool <= 0.01) break;

                double take = Math.Min(deficit, pool);

                foreach (var column in shrinkables.ToList())
                {
                    double headroom = column.Width - column.Min;
                    double cut = Math.Min(take * (column.Shrink * headroom) / pool, headroom);

                    column.Width -= cut;
                    deficit -= cut;

                    if (column.Width - column.Min <= 0.5) shrinkables.Remove(column);
                }
            }
        }
    }
}