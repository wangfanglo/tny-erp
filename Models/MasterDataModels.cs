using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace TNYERP.Models
{
    /// <summary>
    /// 基础字典项：全系统下拉/工序/单位/供应商等主数据的唯一来源。
    /// 分类固定，值可增删改停用；v0.9.2 起落本地账套库 dictionary_entries 表，重启仍生效。
    /// </summary>
    public sealed class DictionaryEntry
    {
        public string Category { get; set; } = "";
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public int Sort { get; set; }
        public bool Enabled { get; set; } = true;

        /// <summary>计量单位专用：数量 / 面积 / 长度。非单位字典项留空。</summary>
        public string Algorithm { get; set; } = "";

        public string Note { get; set; } = "";

        [JsonIgnore] public string EnabledText => Enabled ? "启用" : "停用";
        [JsonIgnore] public string DisplayValue => string.IsNullOrWhiteSpace(Value) ? Name : Value;
        [JsonIgnore] public string SortText => Sort.ToString();
        [JsonIgnore] public string DisplayNote => string.IsNullOrWhiteSpace(Note) ? "—" : Note;

        [JsonIgnore]
        public string AlgorithmText
        {
            get
            {
                if (Category != "unit") return "—";
                if (Algorithm == "面积") return "面积";
                if (Algorithm == "长度") return "长度";
                return string.IsNullOrWhiteSpace(Algorithm) ? "未配置" : "数量";
            }
        }

        [JsonIgnore]
        public string SearchText => (Code + " " + Name + " " + Value + " " + Algorithm + " " + Note + " " + Category).ToLowerInvariant();
    }

    /// <summary>基础字典的分类行（左侧分类列表用），Count 由页面按当前数据刷新。</summary>
    public sealed class DictionaryCategory
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Hint { get; set; } = "";
        public int Count { get; set; }
        public string CountText => Count + " 项";
    }

    /// <summary>
    /// 外协单：把整张工单（或其中一行明细）交给外部厂做。不分工序，只管出去 / 回来。
    /// 单号 WX-yymm-xxxx；状态 待发出 / 已发出 / 已回货 / 已结算 / 已取消。
    /// </summary>
    public sealed class OutsourceOrder
    {
        public string No { get; set; } = "";
        public string JobNo { get; set; } = "";
        public string Customer { get; set; } = "";
        public string Item { get; set; } = "";
        public string Vendor { get; set; } = "";
        public int Qty { get; set; }
        public string Unit { get; set; } = "件";
        public decimal UnitPrice { get; set; }
        public string ExpectedAt { get; set; } = "";
        public string SentAt { get; set; } = "";
        public string ReturnedAt { get; set; } = "";
        public string SettledAt { get; set; } = "";
        /// <summary>取消时间与原因：以前取消只改状态，详情时间线只能拿备注顶在时间位上，事后查不出什么时候、为什么取消。</summary>
        public string CancelAt { get; set; } = "";
        public string CancelReason { get; set; } = "";
        public string Status { get; set; } = "待发出";
        public string Owner { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string Note { get; set; } = "";

        /// <summary>一单多行：同一张工单的多行明细可以一起外发，也可能每行算费方式不同。</summary>
        public List<OutsourceLine> Lines { get; set; } = new();

        /// <summary>单头金额 = 明细合计；没有明细的老单回退到「数量×单价」，老数据金额零变化。</summary>
        public decimal TotalAmount => Lines.Count > 0
            ? Lines.Sum(x => x.Amount)
            : (decimal)Qty * UnitPrice;

        public decimal Amount => TotalAmount;
        public string AmountText => "¥" + Amount.ToString("N2");
        public string UnitPriceText => Lines.Count > 1 ? "多行" : "¥" + UnitPrice.ToString("N2");

        /// <summary>
        /// 计费量：单行写「400 张」，多行写件数合计。
        /// v0.9.64 之前多行写「N 行」，跟左边的「行数」列完全重复，真正的件数反而看不见。
        /// 各行实物单位不一致时（张 + 本）没法相加成一个单位，标「混合」提醒看明细。
        /// </summary>
        public string QtyText
        {
            get
            {
                if (Lines.Count <= 1) return Qty.ToString("N0") + " " + Unit;
                // 按单位分组求和：同单位写「403 张」，混单位写「400 张 + 3 本」，不做单位换算
                var groups = Lines
                    .GroupBy(l => string.IsNullOrWhiteSpace(l.PieceUnit) ? "件" : l.PieceUnit.Trim())
                    .Select(g => g.Sum(l => l.PieceQty).ToString("N0") + " " + g.Key)
                    .ToList();
                return string.Join(" + ", groups);
            }
        }
        /// <summary>
        /// 详情用的计费量。列表里「400 张 + 3 本」这种并列还能看，8 行混 6 种单位就会在一格里
        /// 折成两行、把详情块撑高，所以详情只报规模，具体每行怎么算去下面的明细看。
        /// </summary>
        public string QtySummaryText
        {
            get
            {
                if (Lines.Count <= 1) return QtyText;
                int kinds = Lines
                    .Select(l => string.IsNullOrWhiteSpace(l.BillUnit) ? "件" : l.BillUnit.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .Count();
                return kinds > 1 ? Lines.Count + " 行 · " + kinds + " 种计费单位" : QtyText;
            }
        }

        public string LineCountText => (Lines.Count > 0 ? Lines.Count : 1) + " 行";
        public string ItemText => Lines.Count > 1 ? Item + " 等 " + Lines.Count + " 项" : Item;
        public string SentText => string.IsNullOrWhiteSpace(SentAt) ? "—" : SentAt;
        public string ExpectedText => string.IsNullOrWhiteSpace(ExpectedAt) ? "—" : ExpectedAt;
        public string JobNoText => string.IsNullOrWhiteSpace(JobNo) ? "—" : JobNo;
        public string VendorText => string.IsNullOrWhiteSpace(Vendor) ? "—" : Vendor;

        public bool CanSend => Status == "待发出";
        public bool CanReturn => Status == "已发出";
        public bool CanSettle => Status == "已回货";
        public bool CanCancel => Status == "待发出" || Status == "已发出";
        /// <summary>改备注：结算完的单账已平，不再让改文字；取消单要留档也不动。</summary>
        public bool CanEditNote => Status != "已结算" && Status != "已取消";

        /// <summary>「逾期未回」只看还在外协、预计回货日早于今天的单。</summary>
        public bool IsOverdue
        {
            get
            {
                if (Status != "已发出" || ExpectedAt.Length < 5) return false;
                return string.CompareOrdinal(ExpectedAt.Substring(0, 5), DateTime.Now.ToString("MM-dd")) < 0;
            }
        }

        public string SearchText =>
            (No + " " + JobNo + " " + Customer + " " + Item + " " + Vendor + " " + Note)
            .ToLowerInvariant();
    }

    /// <summary>
    /// 外协明细行：一张外协单可以带多行（同一工单的多行明细一起外发，或一行拆给两个厂做不同工序）。
    /// 算费方式与开单一致：数量 = 件数×单价；面积 = 长×宽÷10000×件数×单价/㎡；长度 = 长边÷100×件数×单价/米。
    /// </summary>
    public sealed class OutsourceLine
    {
        public string OutNo { get; set; } = "";
        /// <summary>
        /// 对应的工单明细 id（job_lines.id）。v0.9.70 起以它为准——工单删行/改行序时行号会整体前移，
        /// 只认 LineIndex 就会把历史外发量算到别人头上。老数据为 0，退回按 LineIndex 比。
        /// </summary>
        public long JobLineId { get; set; }
        /// <summary>对应工单明细第几行（从 1 起；整单外发或新建时可能为 0）。只作显示与老数据兜底。</summary>
        public int LineIndex { get; set; }
        public string Item { get; set; } = "";
        public string Spec { get; set; } = "";
        /// <summary>算费方式：数量 / 面积 / 长度。</summary>
        public string Mode { get; set; } = "数量";
        /// <summary>实物件数（同开单明细的 Qty）。</summary>
        public int PieceQty { get; set; } = 1;
        public string PieceUnit { get; set; } = "件";
        /// <summary>面积算法：长边 cm；长度算法：长边 cm。</summary>
        public decimal LenCm { get; set; }
        /// <summary>面积算法：短边 cm。</summary>
        public decimal WidCm { get; set; }
        /// <summary>计费量：数量=件数；面积=㎡；长度=米。</summary>
        public decimal BillQty { get; set; }
        public string BillUnit { get; set; } = "件";
        public decimal UnitPrice { get; set; }
        public string Note { get; set; } = "";

        public decimal Amount => Math.Round(BillQty * UnitPrice, 2);
        public string AmountText => "¥" + Amount.ToString("N2");
        public string PriceText => "¥" + UnitPrice.ToString("N2") + "/" + BillUnit;

        public string BillText => Services.OutsourceBilling.FormatQty(Mode, BillQty) + " " + BillUnit;

        /// <summary>「面积 100×60cm × 3 张」这种一句话讲清算法的口径，详情和列表提示都用它。</summary>
        public string BasisText
        {
            get
            {
                if (Mode == "面积")
                    return "面积 " + LenCm.ToString("0.##") + "×" + WidCm.ToString("0.##") + "cm × " + PieceQty + " " + PieceUnit;
                if (Mode == "长度")
                    return "长度 " + LenCm.ToString("0.##") + "cm × " + PieceQty + " " + PieceUnit;
                return "数量 " + PieceQty + " " + PieceUnit;
            }
        }

        public string SummaryText => Item + " · " + BasisText + " → " + BillText + " × " + PriceText + " = " + AmountText;

        public OutsourceLine Clone()
        {
            return new OutsourceLine
            {
                OutNo = OutNo,
                JobLineId = JobLineId,
                LineIndex = LineIndex,
                Item = Item,
                Spec = Spec,
                Mode = Mode,
                PieceQty = PieceQty,
                PieceUnit = PieceUnit,
                LenCm = LenCm,
                WidCm = WidCm,
                BillQty = BillQty,
                BillUnit = BillUnit,
                UnitPrice = UnitPrice,
                Note = Note
            };
        }
    }
}
