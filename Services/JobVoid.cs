using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 工单作废 / 反作废 / 作废并重开（v0.9.39）。
    /// 不写库、不弹窗：只改内存里的单据对象，落库、看板、应收由调用方接。
    /// 口径：
    ///   · 作废≠删除。原单保留单号与明细，状态记「已作废」，另记作废时间、原因、作废前状态；
    ///   · 作废单不进看板、不进生产统计、不占应收；反作废按原状态复活，应收按「金额 − 已收」重算；
    ///   · 「作废并重开」= 原单作废 + 复制一张新单（新单号、印前、带「重开自 原单号」）。
    ///     新单不复制已收款：定金留在原单上冲平，新单从 0 起收，避免同一笔钱收两遍。
    /// </summary>
    public static class JobVoid
    {
        public const string VoidStatus = "已作废";

        /// <summary>不能作废时返回原因（页面直接拿去弹提示）；可以作废返回空串。</summary>
        public static string Block(JobOrder o)
        {
            if (o == null) return "找不到这张工单（可能已被删除或换过筛选）。";
            if (o.IsVoided) return "工单 " + o.No + " 已经作废了。要改请先「恢复作废」。";
            return "";
        }

        /// <summary>作废：记下原状态，状态改成「已作废」。</summary>
        public static void Void(JobOrder o, string reason, DateTime now)
        {
            if (o == null) return;
            if (string.IsNullOrWhiteSpace(o.VoidFrom))
                o.VoidFrom = string.IsNullOrWhiteSpace(o.Status) ? StageFlow.First : o.Status.Trim();
            o.VoidedAt = OrderText.StoreDateTime(now);
            o.VoidReason = string.IsNullOrWhiteSpace(reason) ? "未填原因" : reason.Trim();
            o.Status = VoidStatus;
        }

        /// <summary>反作废：状态还原到作废前那一段（缺省回印前），作废字段清空。</summary>
        public static void Restore(JobOrder o)
        {
            if (o == null) return;
            o.Status = string.IsNullOrWhiteSpace(o.VoidFrom) ? StageFlow.First : o.VoidFrom;
            o.VoidedAt = "";
            o.VoidReason = "";
            o.VoidFrom = "";
        }

        /// <summary>作废时给应收行写的原因，财务页一眼能看出这笔为什么是 0。</summary>
        public static string ReceivableNote(JobOrder o)
        {
            string at = OrderText.ShowDate(o.VoidedAt);
            return "工单作废 " + at + (string.IsNullOrWhiteSpace(o.VoidReason) ? "" : " · " + o.VoidReason);
        }

        /// <summary>
        /// 作废并重开：按原单复制出一张新单（调用方负责取号、落库、把原单作废）。
        /// 明细整份复制，金额按明细重算（有优惠先减优惠，最低 0），不走「已收」。
        /// </summary>
        public static JobOrder Reissue(JobOrder src, string newNo, DateTime now, string reason)
        {
            if (src == null) throw new ArgumentNullException(nameof(src));
            if (string.IsNullOrWhiteSpace(newNo)) throw new ArgumentException("新单号不能为空", nameof(newNo));

            var o = new JobOrder
            {
                No = newNo,
                Customer = src.Customer,
                Contact = src.Contact,
                Phone = src.Phone,
                Item = src.Item,
                Spec = src.Spec,
                Qty = src.Qty,
                Unit = src.Unit,
                Status = StageFlow.First,
                Delivery = src.Delivery,
                Owner = src.Owner,
                Store = src.Store,
                Pickup = src.Pickup,
                Settlement = src.Settlement,
                Note = src.Note,
                CreatedAt = OrderText.StoreDateTime(now),
                Discount = src.Discount,
                RushFee = src.RushFee,
                IsRush = src.IsRush,
                QuoteNo = "",              // 来源改成「重开自 原单」，不再挂旧报价
                ReissueOf = src.No,
                Paid = 0m
            };

            foreach (var l in src.Lines ?? new List<JobLine>())
                o.Lines.Add(CloneLine(l));

            decimal sum = o.Lines.Sum(l => l.Amount);
            o.Amount = o.Lines.Count > 0 ? Math.Max(0m, sum - o.Discount) : src.Amount;
            return o;
        }

        /// <summary>作废原因里写的去向：方便在原单上一眼看到「续单在哪」。</summary>
        public static string ReissueNote(string newNo, string reason)
        {
            string tail = string.IsNullOrWhiteSpace(reason) ? "" : " · " + reason.Trim();
            return "作废并重开 → " + newNo + tail;
        }

        private static JobLine CloneLine(JobLine s)
        {
            if (s == null) return null;
            return new JobLine
            {
                Item = s.Item,
                Spec = s.Spec,
                Measure = s.Measure,
                Unit = s.Unit,
                BillUnit = s.PriceUnit,
                Qty = s.Qty,
                Price = s.Price,
                Faces = s.Faces,
                MinCharge = s.MinCharge,
                AmountOverride = s.AmountOverride,
                QtyTextOverride = s.QtyTextOverride,
                CalcQtyTextOverride = s.CalcQtyTextOverride,
                TierTextOverride = s.TierTextOverride,
                SheetTextOverride = s.SheetTextOverride,
                PricingNote = s.PricingNote,
                CostAmount = s.CostAmount,
                PieceUnit = s.PieceUnit,
                PricingPlanCode = s.PricingPlanCode,
                PriceSource = s.PriceSource,
                PresetJson = s.PresetJson,
                LenCm = s.LenCm,
                WidCm = s.WidCm,
                MinPrice = s.MinPrice,
                Requirement = s.Requirement,
                LineNote = s.LineNote
            };
        }
    }
}