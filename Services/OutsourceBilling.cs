using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 外协算费：和开单页三条算法完全一致，只换了个「算给外面厂多少钱」的对象。
    /// 数量 = 件数 × 单价；面积 = 长×宽÷10000×件数×单价/㎡；长度 = 长边÷100×件数×单价/米。
    /// 工单行发起外协、外协页手工新建，两处都走这里，避免两套公式算出两个数。
    /// </summary>
    public static class OutsourceBilling
    {
        public const string Count = "数量";
        public const string Area = "面积";
        public const string Length = "长度";

        public static readonly string[] Modes = { Count, Area, Length };

        public static bool IsArea(string mode) => mode == Area;
        public static bool IsLength(string mode) => mode == Length;

        /// <summary>按工单行的计价单位猜一个默认算费方式：㎡ 走面积，米/厘米走长度，其余走数量。</summary>
        public static string GuessMode(string priceUnit)
        {
            string unit = (priceUnit ?? "").Trim();
            if (unit.Contains("㎡") || unit.Contains("平方") || unit.Contains("平米")) return Area;
            if (unit.Contains("米") || unit.Contains("厘米")) return Length;
            return Count;
        }

        /// <summary>计费单位跟着算法走，不跟工单行：面积按㎡、长度按米，数量沿用实物单位。</summary>
        public static string BillUnitOf(string mode, string pieceUnit)
        {
            if (IsArea(mode)) return "㎡";
            if (IsLength(mode)) return "米";
            return string.IsNullOrWhiteSpace(pieceUnit) ? "件" : pieceUnit.Trim();
        }

        /// <summary>计费量。件数为 0 时按 1 件算，避免录了尺寸没录件数算出 0。</summary>
        public static decimal BillQtyOf(string mode, int pieceQty, decimal lenCm, decimal widCm)
        {
            int pieces = pieceQty > 0 ? pieceQty : 1;
            if (IsArea(mode)) return Math.Round(lenCm * widCm / 10000m * pieces, 4);
            if (IsLength(mode)) return Math.Round(lenCm / 100m * pieces, 4);
            return pieces;
        }

        /// <summary>把明细行按当前算法重算一遍计费量与计费单位（改了算法/尺寸/件数后都要调）。</summary>
        public static OutsourceLine Recalc(OutsourceLine line)
        {
            if (line == null) return null;
            line.Mode = Modes.Contains(line.Mode) ? line.Mode : Count;
            line.BillUnit = BillUnitOf(line.Mode, line.PieceUnit);
            line.BillQty = BillQtyOf(line.Mode, line.PieceQty, line.LenCm, line.WidCm);
            return line;   // 短边不主动清：用户来回切算法时还能捡回原尺寸
        }

        /// <summary>件数显示：数量型是整数，面积/长度留两位小数。</summary>
        public static string FormatQty(string mode, decimal qty)
        {
            if (IsArea(mode)) return qty.ToString("0.00");
            if (IsLength(mode)) return qty.ToString("0.00");
            return qty.ToString("0.##");
        }

        /// <summary>
        /// 拿工单明细行起一条外协草稿：算法按计价单位猜，件数/尺寸先带过去。
        /// 外协单价故意留 0：工单行的价是卖给客户的价，拿它当付给外协厂的钱会直接抬高应付，
        /// 宁可让人手填一次（弹窗提交前会拦空的）。
        /// </summary>
        public static OutsourceLine FromJobLine(JobLine line, int lineIndex)
        {
            if (line == null) return new OutsourceLine { LineIndex = lineIndex };
            string mode = GuessMode(line.PriceUnit);
            var draft = new OutsourceLine
            {
                JobLineId = line.Id,
                LineIndex = lineIndex,
                Item = line.Item ?? "",
                Spec = line.Spec ?? "",
                Mode = mode,
                PieceQty = line.Qty > 0 ? line.Qty : 1,
                PieceUnit = string.IsNullOrWhiteSpace(line.Unit)
                    ? (string.IsNullOrWhiteSpace(line.PieceUnit) ? "件" : line.PieceUnit)
                    : line.Unit,
                LenCm = line.LenCm,
                WidCm = IsArea(mode) ? line.WidCm : 0m,
                UnitPrice = 0m,
                Note = line.Requirement ?? ""
            };
            return Recalc(draft);
        }

        /// <summary>整单外发：把这批明细行一次转成外协明细（行号从 1 起，方便回查工单第几行）。</summary>
        public static List<OutsourceLine> FromJobLines(IEnumerable<JobLine> lines)
        {
            var result = new List<OutsourceLine>();
            int index = 0;
            foreach (var line in lines ?? Enumerable.Empty<JobLine>())
            {
                index++;
                result.Add(FromJobLine(line, index));
            }
            return result;
        }

        /// <summary>
        /// 这一行已经发出去多少件（不含已取消的单）。v0.9.70 起按 job_line_id 认行，
        /// 工单删行/改行序不会把历史外发量算到别的行上；老数据 id 为 0 时才退回按行号比。
        /// </summary>
        public static int SentPieces(IEnumerable<OutsourceOrder> orders, string jobNo, long jobLineId, int lineIndex)
        {
            var lines = (orders ?? Enumerable.Empty<OutsourceOrder>())
                .Where(x => x != null && SameNo(x.JobNo, jobNo) && !string.Equals(x.Status, "已取消", StringComparison.Ordinal))
                .SelectMany(x => x.Lines ?? new List<OutsourceLine>());

            return jobLineId > 0
                ? lines.Where(x => x.JobLineId == jobLineId).Sum(x => x.PieceQty)
                : lines.Where(x => x.JobLineId == 0 && x.LineIndex == lineIndex).Sum(x => x.PieceQty);
        }

        /// <summary>按 id 找工单里对应的行；老数据（id=0）退回按行号取。</summary>
        public static JobLine FindJobLine(IEnumerable<JobLine> lines, long jobLineId, int lineIndex)
        {
            var list = (lines ?? Enumerable.Empty<JobLine>()).ToList();
            if (jobLineId > 0)
            {
                var byId = list.FirstOrDefault(x => x != null && x.Id == jobLineId);
                if (byId != null) return byId;
            }
            return lineIndex > 0 && lineIndex <= list.Count ? list[lineIndex - 1] : null;
        }

        private static bool SameNo(string a, string b) =>
            string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }
}