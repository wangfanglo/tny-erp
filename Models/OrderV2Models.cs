using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TNYERP.Models
{
    /// <summary>
    /// 新版开单的产品计价方案。与旧 PriceItem 分开，避免旧开单页看到不认识的“最长边/自定义面积”规则。
    /// </summary>
    public class V2ProductPlan
    {
        public string Item { get; set; }
        public string Spec { get; set; }
        public string PlanCode { get; set; }        // 项目产品价目编码，用来在同产品不同单位之间找回价格
        public string CategoryKey { get; set; }
        public string CategoryName { get; set; }
        public string Mode { get; set; }            // 数量 / 面积 / 长度
        public string Rule { get; set; }            // count / custom_area / actual_length
        public string Unit { get; set; }            // 计价单位：张 / ㎡ / 米 / 厘米
        public string PieceUnit { get; set; }       // 实物数量单位：张 / 盒 / 本 / 条 / 件
        public decimal Price { get; set; }
        public decimal MinPrice { get; set; }
        public int Pack { get; set; } = 1;          // 起订倍数 / 包装数，来自项目产品
        public string SourceNote { get; set; }       // 项目产品数据摘要（编码 / 分类 / 档位）
        public string CostRule { get; set; }        // none / area / length / quantity
        public decimal CostUnitPrice { get; set; }
        public string CostNote { get; set; }

        /// <summary>单价分母：面积 ㎡、长度 米、数量取实物单位。价目里存的 Unit 是实物口径，不能直接当分母。</summary>
        public string PriceUnit => Mode == "面积" ? "㎡"
            : Mode == "长度" ? "米"
            : (string.IsNullOrWhiteSpace(PieceUnit) ? Unit : PieceUnit);

        public string Display =>
            Item + " / " + Spec + "  ¥" + Price.ToString("N2") + "/" + PriceUnit;

        public OrderLineV2 CreateLine()
        {
            var line = new OrderLineV2
            {
                Item = Item,
                Spec = Spec,
                PlanCode = PlanCode,
                CurrentPlanCode = PlanCode,
                PieceUnit = string.IsNullOrWhiteSpace(PieceUnit) ? (Mode == "面积" ? "件" : Unit) : PieceUnit,
                Mode = Mode,
                Rule = Rule,
                Unit = Unit,
                Qty = 1,
                Price = Price,
                MinPrice = MinPrice,
                CostRule = CostRule,
                CostUnitPrice = CostUnitPrice,
                CostNote = CostNote
            };
            line.CapturePreset();
            return line;
        }
    }

    /// <summary>
    /// 新版开单明细：三种基础算法共用一行模型。
    /// 数量：Qty × Price；
    /// 面积：宽×高×件数 × Price/㎡，宽高是自定义值；
    /// 长度：实际长度 × 条数 × Price/米，或人工长边 × 字数 × Price/厘米。
    /// 成本口径独立：PVC 工厂按面积，条幅工厂可按长度，普通产品可按数量。
    /// </summary>
    public class OrderLineV2 : INotifyPropertyChanged
    {
        public const string PriceSourcePreset = "preset";
        public const string PriceSourceVariant = "variant";
        public const string PriceSourceManual = "manual";
        /// <summary>加行时命中了客户 / 分组协议价（见 Services\AgreementPrice.cs）。</summary>
        public const string PriceSourceAgreement = "agreement";

        public event PropertyChangedEventHandler PropertyChanged;

        public string Item { get; set; }
        public string Spec { get; set; }
        public string Requisition { get; set; } = "";   // 制作要求：缝筒配木棍 / 需折页 …
        public string LineNote { get; set; } = "";      // 明细行备注

        // 产品预设快照：落行时复制，之后行内改价/改单位只改“当前计价”，产品主数据不回写。
        public string PresetPlanCode { get; set; }
        public string PresetUnit { get; set; }
        public string PresetMode { get; set; }
        public string PresetRule { get; set; }
        public decimal PresetPrice { get; set; }
        public decimal PresetMinPrice { get; set; }
        public string PresetPieceUnit { get; set; }
        public string PresetCostRule { get; set; }
        public decimal PresetCostUnitPrice { get; set; }
        public string PresetCostNote { get; set; }

        public string PlanCode { get; set; }
        public string CurrentPlanCode { get; set; }
        public string PriceSource { get; set; } = PriceSourcePreset;
        /// <summary>命中的协议价来源，例如「分组协议价：教育局组」；空串表示走目录价。</summary>
        public string AgreementText { get; set; } = "";

        public string Mode { get; set; } = "数量";
        public string Rule { get; set; } = "count";
        public string Unit { get; set; } = "张";
        public string PieceUnit { get; set; } = "件";   // 实物数量单位，不随计价单位变化
        public int Qty { get; set; } = 1;
        public decimal WidthCm { get; set; }
        public decimal HeightCm { get; set; }
        public decimal LongEdgeCm { get; set; }
        public decimal ShortEdgeCm { get; set; }

        // 录单统一按 cm 输入。内部仍保留米作为计算基准，价目可按 /米 或 /厘米 取用。
        private decimal _lengthM;
        public decimal LengthM
        {
            get => _lengthM;
            set => _lengthM = value;
        }
        public decimal LengthCm
        {
            get => _lengthM * 100m;
            set => _lengthM = value / 100m;
        }

        public decimal Price { get; set; }
        public decimal MinPrice { get; set; }
        public string CostRule { get; set; } = "none";
        public decimal CostUnitPrice { get; set; }
        public string CostNote { get; set; }
        public bool ManualOverride { get; set; }
        public string OverrideReason { get; set; }

        public bool IsPricingChanged =>
            !string.Equals(Unit, PresetUnit, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Mode, PresetMode, StringComparison.Ordinal)
            || Price != PresetPrice
            || MinPrice != PresetMinPrice
            || !string.Equals(PriceSource, PriceSourcePreset, StringComparison.Ordinal);

        public bool IsManualPrice => string.Equals(PriceSource, PriceSourceManual, StringComparison.Ordinal);

        /// <summary>这一行的价是从协议价带进来的（不是手改、也不是目录价）。</summary>
        public bool IsAgreementPrice => string.Equals(PriceSource, PriceSourceAgreement, StringComparison.Ordinal);

        /// <summary>「恢复产品预设」什么时候有意义：有预设快照，且当前计价口径确实偏离了它。
        /// 没快照（手加行 / 从工单反解的老行）恢复不出东西；已与预设一致时恢复也是空操作——两种情况都不该让人点。
        /// 注意只比计价口径：改数量、长边、短边、备注不算，因为 RestorePreset 本来也不碰这些。</summary>
        public bool CanRestorePreset => !string.IsNullOrWhiteSpace(PresetUnit) && IsPricingChanged;

        public string ModeShort => IsArea ? "面积" : (IsLength ? "长度" : "数量");
        public string PricingButtonText => (string.IsNullOrWhiteSpace(Unit) ? "—" : Unit) + " · " + ModeShort;
        public string PricingChangedMark => IsPricingChanged ? "改" : "";
        public string PriceSourceMark => IsManualPrice ? "手" : (IsAgreementPrice ? "协" : "");
        public string PricingToolTip =>
            "当前：" + PricingButtonText + " · ¥" + Price.ToString("N2") + "/" + PriceUnit
            + (IsAgreementPrice
                ? (AgreementText.Length > 0 ? " · " + AgreementText : " · 协议价（来源未记录）")
                : "")
            + (string.IsNullOrWhiteSpace(PresetUnit)
                ? ""
                : "；预设：" + PresetUnit + " · ¥" + PresetPrice.ToString("N2") + "/" + PresetUnit
                  + (PresetMinPrice > 0 ? " · 最低单价 ¥" + PresetMinPrice.ToString("N2") : ""));

        /// <summary>
        /// 计价用单价 = 填写价。v0.9.70 起最低单价只做提示，不再把价抬回去：
        /// 谈定的价、临时的让价都该按人填的数算，系统不该偷偷改金额。
        /// </summary>
        public decimal EffectivePrice => Price;

        /// <summary>低于最低单价（只用于标「低」和提示，不影响计费）。</summary>
        public bool IsMinPriceApplied => MinPrice > 0 && Price < MinPrice;

        /// <summary>低于最低价时的一句话提示，直接给界面用；没低于就是空串。</summary>
        public string BelowFloorText => IsMinPriceApplied
            ? "低于最低单价 ¥" + MinPrice.ToString("N2") + "，按填写价 ¥" + Price.ToString("N2") + " 计"
            : "";
        public decimal RawAmount => Round2(BillableQty * EffectivePrice);

        /// <summary>落行时把产品当前计价复制成预设快照；之后的修改只改当前值。</summary>
        public void CapturePreset()
        {
            PresetPlanCode = CurrentPlanCode ?? PlanCode ?? "";
            PresetUnit = Unit;
            PresetMode = Mode;
            PresetRule = Rule;
            PresetPrice = Price;
            PresetMinPrice = MinPrice;
            PresetPieceUnit = PieceUnit;
            PresetCostRule = CostRule;
            PresetCostUnitPrice = CostUnitPrice;
            PresetCostNote = CostNote ?? "";
            PriceSource = PriceSourcePreset;
        }

        public void CopyPresetFrom(OrderLineV2 other)
        {
            if (other == null) return;
            PresetPlanCode = other.PresetPlanCode;
            PresetUnit = other.PresetUnit;
            PresetMode = other.PresetMode;
            PresetRule = other.PresetRule;
            PresetPrice = other.PresetPrice;
            PresetMinPrice = other.PresetMinPrice;
            PresetPieceUnit = other.PresetPieceUnit;
            PresetCostRule = other.PresetCostRule;
            PresetCostUnitPrice = other.PresetCostUnitPrice;
            PresetCostNote = other.PresetCostNote;
        }

        public void CapturePresetFromPlan(V2ProductPlan plan)
        {
            if (plan == null) return;
            PresetPlanCode = plan.PlanCode ?? "";
            PresetUnit = plan.Unit;
            PresetMode = plan.Mode;
            PresetRule = plan.Rule;
            PresetPrice = plan.Price;
            PresetMinPrice = plan.MinPrice;
            PresetPieceUnit = string.IsNullOrWhiteSpace(plan.PieceUnit) ? PieceUnit : plan.PieceUnit;
            PresetCostRule = plan.CostRule;
            PresetCostUnitPrice = plan.CostUnitPrice;
            PresetCostNote = plan.CostNote ?? "";
        }

        /// <summary>恢复产品预设：只重置计价口径，保留实物数量、尺寸和行备注。</summary>
        public void RestorePreset()
        {
            if (string.IsNullOrWhiteSpace(PresetUnit)) return;
            Unit = PresetUnit;
            Mode = PresetMode;
            Rule = PresetRule;
            Price = PresetPrice;
            MinPrice = PresetMinPrice;
            PieceUnit = string.IsNullOrWhiteSpace(PresetPieceUnit) ? PieceUnit : PresetPieceUnit;
            CurrentPlanCode = PresetPlanCode;
            PriceSource = PriceSourcePreset;
            CostRule = string.IsNullOrWhiteSpace(PresetCostRule) ? CostRule : PresetCostRule;
            CostUnitPrice = PresetCostUnitPrice;
            CostNote = PresetCostNote ?? "";
            ManualOverride = false;
            OverrideReason = "";
            NotifyCalculated();
        }

        /// <summary>切到同产品已维护的另一个计价单位，价格/低消/成本一起带过来。</summary>
        public void ApplyPricingVariant(V2ProductPlan plan)
        {
            if (plan == null) return;
            Unit = plan.Unit;
            Mode = plan.Mode;
            Rule = plan.Rule;
            CurrentPlanCode = plan.PlanCode ?? "";
            PriceSource = PriceSourceVariant;
            Price = plan.Price;
            MinPrice = plan.MinPrice;
            PieceUnit = string.IsNullOrWhiteSpace(plan.PieceUnit) ? PieceUnit : plan.PieceUnit;
            if (plan.CostUnitPrice > 0m && !string.Equals(plan.CostRule, "none", StringComparison.OrdinalIgnoreCase))
            {
                CostRule = plan.CostRule;
                CostUnitPrice = plan.CostUnitPrice;
                CostNote = plan.CostNote ?? "";
            }
            ManualOverride = false;
            OverrideReason = "";
            NotifyCalculated();
        }

        /// <summary>目标单位没有产品价目时，不沿用原单位单价，清空后由用户手定价。</summary>
        public void ApplyManualUnit(string unit, string mode, string rule, string reason)
        {
            Unit = unit;
            Mode = mode;
            Rule = rule;
            CurrentPlanCode = "";
            PriceSource = PriceSourceManual;
            Price = 0m;
            PieceUnit = QtyUnit;
            ManualOverride = true;
            OverrideReason = reason ?? "临时改计价单位";
            NotifyCalculated();
        }

        /// <summary>算法下拉：固定三项 面积 / 数量 / 长度，与 Excel 02 前台开单的 E 列一致。</summary>
        public int ModeIndex => IsArea ? 0 : (IsLength ? 2 : 1);
        public string ModeLabel => IsArea ? "面积" : (IsLength ? "长度" : "数量");

        public bool IsArea => string.Equals(Mode, "面积", StringComparison.Ordinal);
        public bool IsLength => string.Equals(Mode, "长度", StringComparison.Ordinal);
        public bool IsCount => !IsArea && !IsLength;
        public bool IsLengthCm => IsLength && (string.Equals(Unit, "厘米", StringComparison.OrdinalIgnoreCase)
                                              || string.Equals(Unit, "cm", StringComparison.OrdinalIgnoreCase)
                                              || string.Equals(Unit, "公分", StringComparison.OrdinalIgnoreCase));

        public decimal AreaM2 => Round4(WidthCm * HeightCm / 10000m * Math.Max(0, Qty));

        /// <summary>落库用长边 cm：面积取宽高较大者，长度取实际长度，数量型为 0。</summary>
        public decimal LenCmValue => IsArea
            ? Math.Max(WidthCm, HeightCm)
            : (IsLength ? LengthCm : 0m);

        /// <summary>落库用短边 cm：只有面积有值，其余为 0。</summary>
        public decimal WidCmValue => IsArea
            ? Math.Min(WidthCm, HeightCm)
            : 0m;

        public string BillableUnit => IsArea ? "㎡" : (IsLength ? (string.IsNullOrWhiteSpace(Unit) ? "米" : Unit) : (string.IsNullOrWhiteSpace(Unit) ? "张" : Unit));

        public decimal BillableQty
        {
            get
            {
                if (IsArea) return AreaM2;
                if (IsLength) return IsLengthCm
                    ? LengthCm * Math.Max(0, Qty)
                    : LengthM * Math.Max(0, Qty);
                return Math.Max(0, Qty);
            }
        }

        public decimal Amount => RawAmount;

        public decimal CostBasis
        {
            get
            {
                switch (CostRule)
                {
                    case "area": return AreaM2;
                    case "length": return IsLength ? LengthM * Math.Max(0, Qty) : 0m;
                    case "quantity": return Math.Max(0, Qty);
                    default: return 0m;
                }
            }
        }

        public string CostBasisUnit => CostRule == "area" ? "㎡" : (CostRule == "length" ? "米" : "件");

        public decimal CostAmount => CostRule == "none" ? 0m : Round2(CostBasis * CostUnitPrice);

        public decimal GrossProfit => Round2(Amount - CostAmount);
        public decimal GrossMarginPercent => Amount <= 0 ? 0m : Round2(GrossProfit / Amount * 100m);

        public string SchemeText => IsArea ? "面积·自定义" : (IsLength ? "长度·实际" : "数量");
        public string ModeText => IsArea ? "按面积" : (IsLength ? "按长度" : "按数量");

        public string QtyInput => Math.Max(0, Qty).ToString();
        public string PriceInput => Price.ToString("0.##");

        /// <summary>行内尺寸录入：面积=长边×短边，长度=长边（实际长度）；单位统一为 cm。</summary>
        public string DimensionInput
        {
            get
            {
                if (IsArea) return WidthCm.ToString("0.##") + "×" + HeightCm.ToString("0.##");
                if (IsLength) return LengthCm.ToString("0.##");
                return "";
            }
        }

        public bool IsDimensionEditable => IsArea || IsLength;

        public string DimensionPlaceholder =>
            IsArea ? "长边×短边" : IsLength ? "长边" : "—";

        // ── 明细表长边 / 短边两列（按 Excel 02 前台开单 F、G 列） ──
        /// <summary>长边 cm：面积取较大边，长度取实际长度，数量型无。</summary>
        public string LenInput
        {
            get
            {
                if (IsArea)
                {
                    decimal len = Math.Max(WidthCm, HeightCm);
                    return len > 0 ? len.ToString("0.##") : "";
                }
                if (IsLength) return LengthCm > 0 ? LengthCm.ToString("0.##") : "";
                return "";
            }
        }

        /// <summary>短边 cm：面积取较小边；数量型、长度型没有短边。</summary>
        public string WidInput
        {
            get
            {
                if (IsArea)
                {
                    decimal wid = Math.Min(WidthCm, HeightCm);
                    return wid > 0 ? wid.ToString("0.##") : "";
                }
                return "";
            }
        }

        public bool IsLenEditable => IsArea || IsLength;
        public bool IsWidEditable => IsArea;

        /// <summary>改长边：面积写长的那一边（并保证长边≥短边），长度写实际长度。</summary>
        public void SetLenCm(decimal value)
        {
            if (value < 0) value = 0;
            if (IsArea)
            {
                decimal wid = Math.Min(WidthCm, HeightCm);
                WidthCm = value;
                HeightCm = wid;
                SwapAreaEdges();
            }
            else if (IsLength)
            {
                LengthCm = value;
            }
            NotifyCalculated();
        }

        /// <summary>改短边：面积写短的那一边。</summary>
        public void SetWidCm(decimal value)
        {
            if (value < 0) value = 0;
            if (IsArea)
            {
                decimal len = Math.Max(WidthCm, HeightCm);
                HeightCm = value;
                WidthCm = len;
                SwapAreaEdges();
            }
            NotifyCalculated();
        }

        /// <summary>面积统一按「宽 = 长边，高 = 短边」存，避免宽高倒置后各列口径不一。</summary>
        private void SwapAreaEdges()
        {
            if (WidthCm < HeightCm) (WidthCm, HeightCm) = (HeightCm, WidthCm);
        }

        /// <summary>解析行内尺寸文本。面积支持宽×高，长边支持长/短（也可用 ×），长度只填长。</summary>
        public bool TrySetDimensionInput(string raw)
        {
            string text = (raw ?? "").Replace("cm", "", StringComparison.OrdinalIgnoreCase)
                .Replace("厘米", "").Replace(" ", "").Trim();
            if (text.Length == 0) return false;

            if (IsArea)
            {
                var parts = SplitDimension(text, '×', 'x', 'X', '*');
                if (parts.Length != 2 || !TryPositive(parts[0], out decimal w) || !TryPositive(parts[1], out decimal h))
                    return false;
                WidthCm = w;
                HeightCm = h;
                return true;
            }

            if (IsLength)
            {
                if (!TryPositive(text, out decimal length)) return false;
                LengthCm = length;
                return true;
            }

            return false;
        }

        private static string[] SplitDimension(string text, params char[] separators)
        {
            foreach (char separator in separators)
            {
                if (text.IndexOf(separator) >= 0)
                    return text.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            return new[] { text };
        }

        private static bool TryPositive(string text, out decimal value) =>
            decimal.TryParse(text, out value) && value > 0;

        /// <summary>表内直填数量 / 单价后通知所有计算列刷新，避免整行重建。</summary>
        public void NotifyCalculated()
        {
            var names = new[]
            {
                "QtyInput", "PriceInput", "QtyText", "QtyUnit", "BillableText", "PriceText", "PriceUnit", "AmountText",
                "CostText", "DimensionText", "DimensionInput", "DimensionPlaceholder", "IsDimensionEditable",
                "FormulaText", "CostFormulaText", "GrossProfit", "RawAmount", "IsMinPriceApplied",
                "GrossMarginPercent", "Amount", "BillableQty", "PricingButtonText", "PricingChangedMark",
                "IsPricingChanged", "PriceSourceMark", "IsManualPrice", "IsAgreementPrice", "PricingToolTip",
                "ModeIndex", "ModeLabel", "LenInput", "WidInput", "IsLenEditable", "IsWidEditable"
            };
            foreach (var name in names)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>表内直填实物单位（张/块/个）：只改说法，不动金额，所以只刷新与单位有关的文字列。</summary>
        public void SetPieceUnit(string unit)
        {
            PieceUnit = (unit ?? "").Trim();
            // 数量型的计价单位就是实物单位（单价/张 就是 单价/块），面积、长度型不动计价口径
            if (IsCount && PieceUnit.Length > 0) Unit = PieceUnit;
            foreach (string name in new[] { "QtyUnit", "QtyText", "PriceUnit", "PriceText" })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public string QtyUnit
            => !string.IsNullOrWhiteSpace(PieceUnit)
                ? PieceUnit
                : (string.IsNullOrWhiteSpace(Unit) ? "件" : Unit);

        public string QtyText
        {
            get
            {
                return Math.Max(0, Qty) + " " + QtyUnit;
            }
        }

        public string BillableText => BillableQty.ToString("0.##") + " " + BillableUnit;
        public string PriceUnit => IsArea ? "㎡" : (IsLength ? (string.IsNullOrWhiteSpace(Unit) ? "米" : Unit) : (string.IsNullOrWhiteSpace(Unit) ? "张" : Unit));
        /// <summary>表格单元格里的单价后缀，带斜杠：¥15.00/㎡。只写「㎡」会被读成「15 平方米」。</summary>
        public string PriceUnitText => "/" + PriceUnit;
        public string PriceText => "¥" + Price.ToString("N2") + "/" + PriceUnit;
        public string AmountText => "¥" + Amount.ToString("N2");
        public string CostText => CostAmount > 0 ? "¥" + CostAmount.ToString("N2") : "—";
        public string ProfitText => "¥" + GrossProfit.ToString("N2");

        public string DimensionText
        {
            get
            {
                if (IsArea) return LenCmValue.ToString("0.##") + "×" + WidCmValue.ToString("0.##") + " cm × " + Math.Max(0, Qty) + QtyUnit;
                if (IsLength) return LengthCm.ToString("0.##") + " cm × " + Math.Max(0, Qty) + "条";
                return QtyText;
            }
        }

        public string FormulaText
        {
            get
            {
                if (IsArea)
                {
                    if (WidthCm <= 0 || HeightCm <= 0) return "待填长边 / 短边（cm）";
                    return LenCmValue.ToString("0.##") + "×" + WidCmValue.ToString("0.##") + "×" + Math.Max(0, Qty)
                           + "=" + AreaM2.ToString("0.##") + "㎡ × ¥" + Price.ToString("N2") + "/㎡";
                }
                if (IsLength)
                {
                    if (LengthCm <= 0) return "待填长度（cm）";
                    if (IsLengthCm)
                        return LengthCm.ToString("0.##") + "cm×" + Math.Max(0, Qty)
                               + "=" + (LengthCm * Math.Max(0, Qty)).ToString("0.##") + "cm × ¥" + Price.ToString("N2") + "/cm";
                    return LengthCm.ToString("0.##") + "cm×" + Math.Max(0, Qty)
                           + "=" + (LengthM * Math.Max(0, Qty)).ToString("0.##") + "m × ¥" + Price.ToString("N2") + "/m";
                }
                return Math.Max(0, Qty) + "×¥" + Price.ToString("N2") + "/" + PriceUnit;
            }
        }

        public string CostFormulaText
        {
            get
            {
                if (CostRule == "none") return "成本未核算";
                if (CostRule == "area")
                    return AreaM2.ToString("0.##") + "㎡ × ¥" + CostUnitPrice.ToString("N2") + "/㎡ = ¥" + CostAmount.ToString("N2");
                if (CostRule == "length")
                    return (LengthM * Math.Max(0, Qty)).ToString("0.##") + "m × ¥" + CostUnitPrice.ToString("N2") + "/m = ¥" + CostAmount.ToString("N2");
                return Math.Max(0, Qty) + " × ¥" + CostUnitPrice.ToString("N2") + "/" + QtyUnit + " = ¥" + CostAmount.ToString("N2");
            }
        }

        public string OverrideText => ManualOverride
            ? "人工改口径" + (string.IsNullOrWhiteSpace(OverrideReason) ? "" : "：" + OverrideReason)
            : "";

        /// <summary>
        /// 整行照抄。用 MemberwiseClone 而不是手写字段表：手抄列表漏过一次
        /// （v0.9.69 前 AgreementText 一直没抄，编辑完明细「协」还在、出处没了），
        /// 以后再加字段也不会漏。字段都是值类型 / 字符串，浅拷贝够用。
        /// </summary>
        public OrderLineV2 Clone()
        {
            var copy = (OrderLineV2)MemberwiseClone();
            // PropertyChanged 是委托链，浅拷贝会把订阅者一起带过去：改副本会去刷原行的界面
            copy.PropertyChanged = null;
            return copy;
        }

        /// <summary>桥接旧工单模型：金额、计价量、档位说明全部用新版快照，旧页面不改算法。</summary>
        public JobLine ToJobLine()
        {
            return new JobLine
            {
                Item = Item,
                Spec = Spec,
                Requirement = Requisition,
                LineNote = LineNote,
                Measure = SchemeText,
                // v0.9.41：unit 存实物单位（张/块），bill_unit 存计价单位（㎡/米），单价按 bill_unit 解释
                Unit = QtyUnit,
                BillUnit = BillableUnit,
                Qty = Math.Max(1, Qty),
                Faces = 1, // 面数已弃用，统一写 1，避免旧字段留下无意义的 2
                LenCm = LenCmValue,
                WidCm = WidCmValue,
                Price = Price,
                MinPrice = MinPrice,
                AmountOverride = Amount,
                QtyTextOverride = BillableText,
                CalcQtyTextOverride = BillableText,
                TierTextOverride = SchemeText,
                SheetTextOverride = "—",
                PricingNote = FormulaText + "；" + CostFormulaText
                             + (ManualOverride ? "；" + OverrideText : ""),
                CostAmount = CostAmount,
                PieceUnit = PieceUnit,
                PricingPlanCode = string.IsNullOrWhiteSpace(CurrentPlanCode) ? PlanCode : CurrentPlanCode,
                PriceSource = PriceSource,
                PresetJson = PresetSnapshotJson()
            };
        }

        /// <summary>预设快照落库：重开单后能看出当时产品给的是什么价、什么单位，而不是按当前目录重算。</summary>
        public string PresetSnapshotJson() => JsonSerializer.Serialize(new
        {
            plan = PresetPlanCode,
            unit = PresetUnit,
            mode = PresetMode,
            rule = PresetRule,
            price = PresetPrice,
            min = PresetMinPrice,
            piece = PresetPieceUnit,
            costRule = PresetCostRule,
            costUnit = PresetCostUnitPrice,
            costNote = PresetCostNote
        }, SnapshotJsonOptions);

        private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };

        private static decimal Round2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
        private static decimal Round4(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero);
    }
}
