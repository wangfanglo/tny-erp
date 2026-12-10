using System;
using System.Collections.Generic;
using System.Linq;

namespace TNYERP.Models
{
    /// <summary>
    /// 报价单：客户还在比价、尚未确认制作时先落这里。
    /// 确认制作后由报价管理页转成 JobOrder，报价记录保留为「已转工单」历史。
    /// </summary>
    public class Quote
    {
        public string No { get; set; }                 // BJ-yymm-xxxx
        public string Customer { get; set; }
        public string Contact { get; set; }
        public string Phone { get; set; }
        public string Item { get; set; }               // 项目名称
        public string Spec { get; set; }
        public int Qty { get; set; }
        public string Unit { get; set; }
        public decimal Amount { get; set; }            // 给客户的最终报价（已减优惠，不含定金）
        public decimal RushFee { get; set; }           // 加急附加费（只用于展示/追溯）
        public decimal Discount { get; set; }          // 优惠金额
        public string Status { get; set; } = "待确认"; // 待确认 / 已转工单 / 已失效
        public string CreatedAt { get; set; }          // 落库 yyyy-MM-dd HH:mm（绝对时间）
        public string ValidUntil { get; set; }         // 落库 yyyy-MM-dd（绝对日期）
        public string Owner { get; set; }
        public string Note { get; set; }
        public string JobNo { get; set; }             // 转工单后的 WO 单号
        public string ConvertedAt { get; set; }        // 落库 yyyy-MM-dd HH:mm（绝对时间）

        // ── 单据头快照：报价时问清、转工单时直接带过去，不再靠客户档案临时补 ──
        public string Store { get; set; }              // 门店
        public string Pickup { get; set; }             // 取件方式：到店自取 / 送货上门
        public string Settlement { get; set; }         // 结算方式：现结 / 月结 30 天 / 预付 50%
        public string Delivery { get; set; }           // 期望交期，落库 yyyy-MM-dd HH:mm（绝对时间）
        public bool IsRush { get; set; }               // 加急标记（只标记，不计费）

        public List<JobLine> Lines { get; set; } = new();

        public bool IsMulti => Lines != null && Lines.Count > 1;
        public int LineCount => Lines == null ? 0 : Lines.Count;
        public string ItemText => IsMulti ? Item + " · " + LineCount + " 项" : Item;
        public string SummaryQtyText => IsMulti ? LineCount + " 项" : Qty + " " + Unit;
        public string AmountText => "¥" + Amount.ToString("N2");
        public string StatusText => Status;
        public string JobNoText => string.IsNullOrEmpty(JobNo) ? "—" : JobNo;
        public string ValidText => Status == "已转工单" ? "—" : "有效至 " + Services.OrderText.ShowDate(ValidUntil);

        /// <summary>明细合计（未减优惠）。转单前的金额复核按它算。</summary>
        public decimal Subtotal => Lines == null ? 0m : Lines.Sum(l => l == null ? 0m : l.Amount);

        /// <summary>有效期已过（只按日期比，当天仍然有效）。没有有效期的老报价不算过期。</summary>
        public bool IsExpired
        {
            get
            {
                if (!Services.OrderText.TryRead(ValidUntil, out DateTime valid)) return false;
                return valid.Date < DateTime.Today;
            }
        }

        /// <summary>能转工单的两条硬条件：状态待确认、有效期没过。其余闸口在转单时再复核。</summary>
        public bool CanConvert => Status == "待确认" && !IsExpired;
        public bool CanVoid => Status == "待确认";

        /// <summary>不能转单的原因，列表页和弹窗共用一句话。</summary>
        public string ConvertBlockReason
        {
            get
            {
                if (Status != "待确认") return "当前状态是「" + Status + "」，只有「待确认」的报价可以转工单。";
                if (IsExpired) return "报价有效期到 " + Services.OrderText.ShowDate(ValidUntil) + "，已过期，请重新报价。";
                return "";
            }
        }

        public string SearchText => (No + " " + Customer + " " + Item + " " + Spec + " " + JobNo).ToLowerInvariant();
    }
}