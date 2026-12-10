namespace TNYERP.Models
{
    /// <summary>
    /// 工单（前台开单 → 工单管理 → 生产 → 收银 的唯一主线对象）。
    /// v0.1 只保留界面绑定的字段，后续接数据库时按此结构扩展。
    /// </summary>
    public class JobOrder
    {
        public string No { get; set; }              // 工单号
        public string Customer { get; set; }        // 客户
        public string Item { get; set; }            // 项目名称
        public string Spec { get; set; }            // 规格
        public int Qty { get; set; }                // 数量
        public string Unit { get; set; }            // 单位
        public decimal Amount { get; set; }         // 金额
        public decimal Paid { get; set; }           // 已收（定金 + 已结算）
        public string Status { get; set; }          // 状态：印前/印中/印后/待取件/已完成
        public string Delivery { get; set; }        // 交期（落库 yyyy-MM-dd HH:mm，绝对时间）
        public string Owner { get; set; }           // 业务员
        public string Contact { get; set; }         // 联系人（开单时快照）
        public string Phone { get; set; }           // 电话（开单时快照）
        public string Store { get; set; }           // 门店
        public string Pickup { get; set; }          // 取件方式
        public string Settlement { get; set; }      // 结算方式（开单时快照）
        public string Note { get; set; }            // 备注
        public string CreatedAt { get; set; }       // 开单时间（落库 yyyy-MM-dd HH:mm，绝对时间）
        public decimal Discount { get; set; }       // 优惠金额
        public decimal RushFee { get; set; }        // 加急附加费（v0.9.33 起停用，恒为 0）
        public bool IsRush { get; set; }            // 加急标记：只表示有加急需求，不参与计费
        public string QuoteNo { get; set; }         // 来源报价单号；直接开单为空

        // ── 作废（v0.9.39）：作废后单据保留可查，但不进生产、不计营收 ──
        public string VoidedAt { get; set; }        // 作废时间（绝对时间）；为空表示未作废
        public string VoidReason { get; set; }      // 作废原因（含「作废并重开 → 新单号」这类去向）
        public string VoidFrom { get; set; }        // 作废前的状态，反作废时原样恢复
        public string ReissueOf { get; set; }       // 本单是「作废并重开」出来的，记原单号

        // ── 结转时间（v0.9.44）──
        public string DoneAt { get; set; }          // 结单时间：状态第一次转成「已完成」时写入，退回前面阶段清空
        public string NotifiedAt { get; set; }      // 取件通知时间：最后一次「通知客户取件」的时间，为空表示没通知过

        /// <summary>
        /// 改状态并顺带维护结单时间：进到「已完成」记第一次完成时间（重复推进不改写），
        /// 退回印前/印中/印后/待取件就清掉——看板据此判断这单还算不算「近期完成」。
        /// </summary>
        public void SetStage(string stage, DateTime now)
        {
            Status = stage;
            if (Services.StageFlow.IsFinished(stage))
            {
                if (string.IsNullOrWhiteSpace(DoneAt)) DoneAt = now.ToString("yyyy-MM-dd HH:mm:ss");
            }
            else
            {
                DoneAt = "";
            }
        }

        /// <summary>记一次取件通知（按钮文案「复制并标记已通知」的真正落点）。</summary>
        public void MarkNotified(DateTime now) => NotifiedAt = now.ToString("yyyy-MM-dd HH:mm:ss");

        /// <summary>「取件通知 12-08 15:00」这类文案；没通知过返回空串，调用处判断要不要显示。</summary>
        public string NotifiedText => string.IsNullOrWhiteSpace(NotifiedAt)
            ? ""
            : "取件通知 " + Services.OrderText.ShowDate(NotifiedAt) + " " + (NotifiedAt.Length >= 16 ? NotifiedAt.Substring(11, 5) : "");

        /// <summary>结单时间文案；老单据没有这个字段时返回空串。</summary>
        public string DoneText => string.IsNullOrWhiteSpace(DoneAt) ? "" : Services.OrderText.ShowDate(DoneAt);

        public bool IsVoided => !string.IsNullOrWhiteSpace(VoidedAt)
            || string.Equals((Status ?? "").Trim(), Services.JobVoid.VoidStatus, StringComparison.Ordinal);

        /// <summary>列表「状态」列显示：作废单直接显示「已作废（原印中）」这类，避免看不出它原来走到哪一步。</summary>
        public string StatusText => IsVoided
            ? Services.JobVoid.VoidStatus + (string.IsNullOrWhiteSpace(VoidFrom) ? "" : "（原" + VoidFrom + "）")
            : Status;

        /// <summary>来源：报价转来的显示报价号，作废重开的显示原单号。</summary>
        public string OriginText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(ReissueOf)) return "重开自 " + ReissueOf;
                return string.IsNullOrWhiteSpace(QuoteNo) ? "" : "报价 " + QuoteNo;
            }
        }

        /// <summary>明细行：一单可以有多项（封面/内页/装订、试卷/答题卡/装订…）。为空则按 Item/Spec/Qty 当单行。</summary>
        public System.Collections.Generic.List<JobLine> Lines { get; set; } = new System.Collections.Generic.List<JobLine>();

        public bool IsMulti => Lines != null && Lines.Count > 1;
        public int LineCount => Lines == null ? 0 : Lines.Count;

        /// <summary>表格「项目」列用：多项目时带项数，避免宽表里看不出是多行单。</summary>
        public string ItemText => IsMulti ? Item + " · " + LineCount + " 项" : Item;

        /// <summary>表格「交期」列用：库里存绝对时间，列表显示「今天/明天 HH:mm」。</summary>
        public string DeliveryText => Services.OrderText.ShowDelivery(Delivery);

        /// <summary>列表用开单时间：当年只显示 MM-dd HH:mm。</summary>
        public string CreatedText => Services.OrderText.ShowDate(CreatedAt);

        /// <summary>小票/送货单单头「数量」用：多项目写「3 项」，单项目写「1200 张」。</summary>
        public string SummaryQtyText => IsMulti ? LineCount + " 项" : QtyText;

        public string AmountText => "¥" + Amount.ToString("N2");
        public string QtyText => Qty + " " + Unit;
        public decimal Due => Amount - Paid;
        public string DueText => "¥" + Due.ToString("N2");
        public string PaidText => "¥" + Paid.ToString("N2");
        public string PayStatus => Due <= 0 ? "已结清" : (Paid > 0 ? "部分已收" : "未收款");

        /// <summary>加急标记（只表示有加急需求，不参与计费）。</summary>
        public string RushText => IsRush ? "加急" : "";

        /// <summary>来源报价单号：直接从开单来的为空，报价转来的显示报价号。</summary>
        public string SourceText => OriginText;
    }

    /// <summary>开单明细行（开单页右侧汇总按它算）。金额由 Services.Pricing 按「计量口径 + 档位修正」算，不再直接 Qty*Price。</summary>
    public class JobLine
    {
        /// <summary>job_lines.id：工单行的稳定身份。外协按它挂行，改行序/删行也不会串到别人身上。</summary>
        public long Id { get; set; }
        public string Item { get; set; }
        public string Spec { get; set; }
        public string Measure { get; set; }         // 计量方式（显示用）：按张 / 按㎡ / 按本 / 按印面
        public string Unit { get; set; }            // 实物单位：张 / 块 / 个 / 条（v0.9.41 起不再表示计价单位）
        public string BillUnit { get; set; }        // 计价单位：㎡ / 米 / 厘米 / 张；单价按它算，空则按计量方式推
        public int Qty { get; set; }                // 计量数量（按印面时是「面数」）
        public decimal LenCm { get; set; }          // 长边 cm：面积/长度的计价依据
        public decimal WidCm { get; set; }          // 短边 cm：仅面积算法使用，数量/长度为 0

        // v0.9.43：开单只让填厘米，米和面积由厘米换算。落库进 len_m / wid_m / area_m2，
        // 库里存一份是为了以后做排版面积统计、对账、按平方米报价时能直接查，不用每次再算。
        public decimal LenM => Services.UnitRules.CmToM(LenCm);
        public decimal WidM => Services.UnitRules.CmToM(WidCm);
        public decimal AreaM2 => Services.UnitRules.AreaM2(LenCm, WidCm);

        /// <summary>
        /// 列表页的长边/短边显示：0 表示这一维没填（数量型明细），显示空串而不是「0」。
        /// 只是显示格式，数值仍是厘米，计价口径不变。
        /// </summary>
        public string LenCmText => LenCm > 0 ? SizeNumber(LenCm) : "";

        public string WidCmText => WidCm > 0 ? SizeNumber(WidCm) : "";

        private static string SizeNumber(decimal v) =>
            v == decimal.Truncate(v)
                ? v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                : v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        public decimal Price { get; set; }
        public int Faces { get; set; } = 2;         // 每张面数：单面 1、双面 2（按印面折张用）
        public decimal MinCharge { get; set; }      // 旧口径：行最低消费（v0.9.33 起新单不再使用，保留兼容）
        public decimal MinPrice { get; set; }       // 最低单价：单价低于它时按它计（v0.9.33）

        // 新版混合计价快照：旧开单页不填这些字段，仍走原 Pricing.Calc；新版页面填了就走快照，
        // 这样数量、面积、长度可以在同一张工单里共存，且不会改掉旧页面的算法。
        public decimal? AmountOverride { get; set; }
        public string QtyTextOverride { get; set; }
        public string CalcQtyTextOverride { get; set; }
        public string TierTextOverride { get; set; }
        public string SheetTextOverride { get; set; }
        public string PricingNote { get; set; }
        public decimal CostAmount { get; set; }

        // v0.9.28 落库可追溯字段：老库这几列为 NULL，读取时按空串处理，不影响旧页面。
        public string PieceUnit { get; set; }        // 实物数量单位：张 / 盒 / 本
        public string PricingPlanCode { get; set; }  // 当前计价方案码
        public string PriceSource { get; set; }      // preset / variant / manual
        public string PresetJson { get; set; }       // 产品预设快照（JSON）
        public string Requirement { get; set; }      // 制作要求：缝筒配木棍 / 需折页 / 出血 3mm …
        public string LineNote { get; set; }         // 明细行备注

        /// <summary>明细表最左列的勾选状态：只给「多行一起发起外协」用，纯界面态，不落库。</summary>
        public bool OutsourcePicked { get; set; }

        public Services.Pricing.Result Calc => Services.Pricing.Calc(PriceUnit, Qty, Price, Faces, MinCharge);

        /// <summary>
        /// 整行照抄。用 MemberwiseClone 而不是手写字段列表：以后再加字段，
        /// 克隆也不会漏（手抄列表正是报价转工单丢字段的老毛病）。
        /// </summary>
        public JobLine Clone() => (JobLine)MemberwiseClone();

        /// <summary>计价单位：单价后面跟的就是它。老行 bill_unit 为空时按计量方式推。</summary>
        public string PriceUnit
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(BillUnit)) return BillUnit;
                string measure = Measure ?? "";
                if (measure.Contains("面积")) return "㎡";
                if (measure.Contains("长边")) return "厘米";
                if (measure.Contains("长度")) return "米";
                return string.IsNullOrWhiteSpace(Unit) ? "张" : Unit;
            }
        }

        public decimal Amount => AmountOverride ?? Services.OrderEdit.FromJobLine(this).Amount;
        public string AmountText => "¥" + Amount.ToString("N2");
        public string PriceText => "¥" + Price.ToString("N2") + "/" + PriceUnit;
        public string QtyText => QtyTextOverride ?? (Qty.ToString("N0") + " " + (string.IsNullOrEmpty(Unit) ? "张" : Unit));

        /// <summary>计价量：档位折算后的数量（车间下料请看 QtyText，不要看这个）。</summary>
        public string CalcQtyText
        {
            get
            {
                if (CalcQtyTextOverride != null) return CalcQtyTextOverride;
                var c = Calc;
                return c.TierApplied ? c.TierQty.ToString("N2") : c.Qty.ToString("N0");
            }
        }

        public string TierText
        {
            get
            {
                if (TierTextOverride != null) return TierTextOverride;
                var c = Calc;
                return c.TierName + "（" + c.TierRange + "）" + (c.TierApplied ? " · 已折算" : "");
            }
        }

        /// <summary>按印面时的折张数（领料、抄表看它）；其它口径显示 —。</summary>
        public string SheetText => SheetTextOverride ?? (Calc.Kind == "face" ? ("折 " + Calc.Sheets.ToString("N0") + " 张") : "—");
    }

    /// <summary>客户档案。</summary>
    public class Customer
    {
        public long Id { get; set; }                // SQLite 行号；0 表示还没落库
        public string Name { get; set; } = "";
        public string Contact { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Settlement { get; set; } = "";      // 结算方式：现结 / 月结 30 天 / 预付 50%
        public string GroupName { get; set; } = "";       // 客户分组：协议价按组继承（见 PriceAgreement）
        public string Tier { get; set; } = "普通";        // 客户分级：高价值 / 普通 / 沉睡
        public bool ManualTier { get; set; }               // 人工指定分级，不参与规则口径 KPI
        public decimal Spend { get; set; }          // 累计消费
        public decimal Stored { get; set; }         // 储值余额
        public string LastOrder { get; set; } = ""; // 最近下单，ISO yyyy-MM-dd
        public DateTime? CreatedAt { get; set; }
        public bool Enabled { get; set; } = true;

        public string SpendText => "¥" + Spend.ToString("N0");
        public string StoredText => "¥" + Stored.ToString("N2");
        public string NameText => Enabled ? Name : Name + "（停用）";
        public string TierText => ManualTier ? Tier + " · 手动" : Tier;
        public string CreatedAtText => CreatedAt.HasValue ? CreatedAt.Value.ToString("yyyy-MM-dd") : "—";

        public string LastOrderText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(LastOrder) || LastOrder == "—") return "—";
                if (DateTime.TryParse(LastOrder, out DateTime d)) return d.ToString("MM-dd");
                return LastOrder;
            }
        }
    }

    /// <summary>
    /// 客户分组：同一档价格口径的客户归一组，协议价可挂在组上由组内客户继承。
    /// 分组只管「谁能用哪份价」，不改变分级（高价值/普通/沉睡）那套按消费金额算的规则口径。
    /// </summary>
    public class CustomerGroup
    {
        public string Name { get; set; } = "";
        public string Note { get; set; } = "";
        public int CustomerCount { get; set; }        // 运行期统计，不落库

        public string CountText => CustomerCount + " 家客户";
        public string NoteText => string.IsNullOrWhiteSpace(Note) ? "—" : Note;
    }

    /// <summary>
    /// 协议价：客户级或分组级对某个「项目 + 规格 + 单位」的单价覆盖。
    /// 取价优先级：客户专属 → 所属分组 → 目录价（见 Services\AgreementPrice.cs）。
    /// 规格留空表示「该项目不分规格的通用价」，只做兜底，命中具体规格时以具体规格为准。
    /// </summary>
    public class PriceAgreement
    {
        public const string OwnerCustomer = "客户";
        public const string OwnerGroup = "分组";

        public long Id { get; set; }
        public string OwnerType { get; set; } = OwnerCustomer;   // 客户 / 分组
        public string Owner { get; set; } = "";                  // 客户名或分组名
        public string Item { get; set; } = "";                   // 项目，如「户外写真」
        public string Spec { get; set; } = "";                   // 规格，留空 = 不限规格
        public string Unit { get; set; } = "㎡";                  // 计价单位
        public decimal Price { get; set; }
        public string Note { get; set; } = "";
        /// <summary>生效日 yyyy-MM-dd；空 = 立即生效。</summary>
        public string ValidFrom { get; set; } = "";
        /// <summary>失效日 yyyy-MM-dd（含当天）；空 = 长期有效。</summary>
        public string ValidUntil { get; set; } = "";
        public string UpdatedAt { get; set; } = "";

        /// <summary>「2026-01-01 起 · 2026-12-31 止」这种一句话，列表和提示都用它。</summary>
        public string ValidText
        {
            get
            {
                string from = (ValidFrom ?? "").Trim();
                string until = (ValidUntil ?? "").Trim();
                if (from.Length == 0 && until.Length == 0) return "长期有效";
                if (from.Length == 0) return "至 " + until;
                if (until.Length == 0) return from + " 起";
                return from + " 至 " + until;
            }
        }

        /// <summary>按今天判这条价还能不能用：空值一律放行。</summary>
        public bool IsEffectiveOn(DateTime today)
        {
            string from = (ValidFrom ?? "").Trim();
            string until = (ValidUntil ?? "").Trim();
            string day = today.ToString("yyyy-MM-dd");
            if (from.Length > 0 && string.CompareOrdinal(day, from) < 0) return false;
            if (until.Length > 0 && string.CompareOrdinal(day, until) > 0) return false;
            return true;
        }

        public string SpecText => string.IsNullOrWhiteSpace(Spec) ? "不限规格" : Spec;
        public string PriceText => "¥" + Price.ToString("N2") + " / " + Unit;
        public string OwnerLabel => OwnerType + "：" + Owner;
    }

    /// <summary>客户联系人：一名客户下可有多名员工，各自带身份与联系方式。</summary>
    public class CustomerContact
    {
        public long Id { get; set; }
        public string CustomerName { get; set; } = "";   // 所属客户，新增时从当前客户继承
        public string Name { get; set; } = "";
        public string Role { get; set; } = "";           // 身份 / 职务：校长、财务、采购…
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public bool IsPrimary { get; set; }
        public string Note { get; set; } = "";
        public DateTime? CreatedAt { get; set; }

        public string RoleText => string.IsNullOrWhiteSpace(Role) ? "—" : Role;
        public string PhoneText => string.IsNullOrWhiteSpace(Phone) ? "—" : Phone;
        public string EmailText => string.IsNullOrWhiteSpace(Email) ? "—" : Email;
        public string NoteText => string.IsNullOrWhiteSpace(Note) || Note.Contains("自动带入") ? "—" : Note;
        public string PrimaryMark => IsPrimary ? "主" : "—";
        public string PrimaryText => IsPrimary ? "主联系人" : "";
        public string SummaryText => (IsPrimary ? "★ " : "") + Name
            + (string.IsNullOrWhiteSpace(Role) ? "" : " · " + Role)
            + (string.IsNullOrWhiteSpace(Phone) ? "" : " · " + Phone);
    }

    /// <summary>库存余额行（纸张 / 耗材 / 成品）。</summary>
    public class StockItem
    {
        public string Name { get; set; }
        public string Spec { get; set; }
        public string Unit { get; set; }
        public double Qty { get; set; }
        public double Safe { get; set; }            // 安全库存
        public decimal Cost { get; set; }           // 单位成本
        public string Supplier { get; set; }        // 主供应商
        public double OnOrder { get; set; }         // 在途（已下请购未入库）

        public string QtyText => Qty.ToString("N0") + " " + Unit;
        public string OnOrderText => OnOrder > 0 ? "+" + OnOrder.ToString("N0") + " " + Unit : "—";
        public string SafeText => Safe.ToString("N0") + " " + Unit;
        public string AmountText => "¥" + (Cost * (decimal)Qty).ToString("N2");
        public string CostText => "¥" + Cost.ToString("N2");
        public string Level => Qty <= Safe * 0.5 ? "缺货" : (Qty < Safe ? "偏低" : "充足");
    }

    /// <summary>项目产品 / 价格档位。</summary>
    public class PriceItem
    {
        public long Id { get; set; }                // SQLite 行号；0 表示还没落库
        public string Code { get; set; }
        public string CategoryKey { get; set; }
        public string CategoryName { get; set; }
        public long MainItemId { get; set; }        // 二级经营主项稳定 ID；0 表示待同步
        public string Item { get; set; }            // 经营主项
        public string Spec { get; set; }            // 子项 / 规格说明
        public string Measure { get; set; }         // 按张 / 按本 / 按㎡
        public string Unit { get; set; }            // 张 / 本 / m² / 套
        public string Formula { get; set; } = "[数量]";
        /// <summary>计价算法：数量 / 面积 / 长度。与实物单位分开，单位=张也能按面积算。</summary>
        public string Algorithm { get; set; } = "";
        public decimal Price { get; set; }
        public decimal MinPrice { get; set; }
        public bool Enabled { get; set; }

        public string PriceText => "¥" + Price.ToString("N2");
        public string MinPriceText => MinPrice > 0 ? "¥" + MinPrice.ToString("N2") : "—";
        public string UnitText => string.IsNullOrWhiteSpace(Unit) ? (Measure ?? "").Replace("按", "") : Unit;
        public string FormulaText => string.IsNullOrWhiteSpace(Formula) ? "[数量]" : Formula;
        public string AlgorithmText
        {
            get
            {
                string a = (Algorithm ?? "").Trim();
                if (a.Length > 0) return a;
                string u = Unit ?? "";
                if (u == "㎡" || u == "m²") return "面积";
                if (u == "m" || u == "米") return "长度";
                return "数量";
            }
        }
        public string EnabledText => Enabled ? "启用" : "停用";

        /// <summary>列表按分类分组显示时，只有组内首行为 true；false 时该列留空。</summary>
        public bool ShowCategory { get; set; } = true;
        public bool ShowItem { get; set; } = true;
        public string CategoryText => ShowCategory ? (CategoryName ?? "") : "";
        public string ItemText => ShowItem ? (Item ?? "") : "";
#if !TNYERP_TESTS
        public Windows.UI.Text.FontWeight CategoryWeight =>
            ShowCategory ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
#endif
    }

    /// <summary>项目产品的业务分类（左侧分类栏一级）。</summary>
    public class ProductCategory
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Hint { get; set; }
        public int Count { get; set; }
        public int MainCount { get; set; }
        public string CountText => MainCount + " 个主项";
        public string MainCountText => MainCount + " 个主项";
    }

    /// <summary>经营主项（左侧分类栏二级）。</summary>
    public class ProductMainItem
    {
        public long Id { get; set; }                 // SQLite 主键，重命名 / 移动按 ID 走
        public string CategoryKey { get; set; }
        public string CategoryName { get; set; }
        public string Name { get; set; }
        public int Count { get; set; }
        public string CountText => Count + " 项";
        public string SubText => (string.IsNullOrWhiteSpace(CategoryName)
            ? Count + " 项"
            : CategoryName + " · " + Count + " 项");
    }

    /// <summary>子项 / 规格（左侧分类栏三级）。</summary>
    public class ProductSubItem
    {
        public string CategoryKey { get; set; }
        public string Item { get; set; }
        public string Name { get; set; }
        public int Count { get; set; }
        public string CountText => Count + " 项";
    }

    /// <summary>应收 / 应付台账行。</summary>
    public class LedgerItem
    {
        public string Date { get; set; }
        public string No { get; set; }
        public string Partner { get; set; }
        public string Direction { get; set; }       // 应收 / 应付
        public decimal Amount { get; set; }
        public decimal Balance { get; set; }
        public string Due { get; set; }
        public string Status { get; set; }          // 逾期 / 临期 / 正常 / 已结
        public int RemindCount { get; set; }        // 已催收次数
        public string LastNote { get; set; }        // 最后一次动作（催收/收款/付款）

        public string AmountText => "¥" + Amount.ToString("N2");
        public string BalanceText => "¥" + Balance.ToString("N2");
        public string StatusText => Status + (RemindCount > 0 ? " · 催" + RemindCount + " 次" : "");
        public string TraceText => string.IsNullOrWhiteSpace(LastNote) ? Date : LastNote;
    }

    /// <summary>收付款流水（payment_records 的一行）。</summary>
    public class PaymentRecord
    {
        public string OrderNo { get; set; } = "";
        public decimal Amount { get; set; }
        public string Method { get; set; } = "";
        public string At { get; set; } = "";
        public string Note { get; set; } = "";

        public string AmountText => "¥" + Amount.ToString("N2");
        public string LineText =>
            (At.Length >= 16 ? At.Substring(5, 11) : At) + " · " + AmountText;
    }

    /// <summary>采购请购单（库存页提交后落在这里，是库存与财务之间的桥）。</summary>
    public class PurchaseOrder
    {
        public string No { get; set; }              // PR-2611-0001
        public string Date { get; set; }
        public string Item { get; set; }            // 品名
        public string Spec { get; set; }            // 规格
        public double Qty { get; set; }             // 请购数量（合计）
        public string Unit { get; set; }
        public string Supplier { get; set; }
        public decimal Amount { get; set; }         // 预估金额（数量 × 单位成本）
        public string Status { get; set; }          // 待审 / 已下单（已批准） / 部分入库 / 已入库 / 已驳回

        /// <summary>已收货累计：支持一单分几次到货（部分入库）。</summary>
        public double Received { get; set; }

        public double Remaining => Qty - Received > 0 ? Qty - Received : 0;
        public bool CanReceive => Status == "已下单" || Status == "部分入库";

        public string QtyText => Qty.ToString("N0") + " " + Unit;
        public string ReceivedText => Received > 0 ? Received.ToString("N0") + " " + Unit : "—";

        /// <summary>收货进度：未收就是总量，收过就是「已收/合计」。</summary>
        public string ProgressText => Received > 0
            ? Received.ToString("N0") + "/" + Qty.ToString("N0") + " " + Unit
            : Qty.ToString("N0") + " " + Unit;

        public string AmountText => "¥" + Amount.ToString("N2");
    }
}
