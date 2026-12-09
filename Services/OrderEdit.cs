using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 整单编辑的跳转参数：列表页点「编辑本单」或双击明细行时，带着单号跳到开单页，
    /// 开单页按单号把原单整份载进来，保存时再按原单号原地回写（不新起单号）。
    /// </summary>
    public sealed class OrderEditTarget
    {
        public string Kind { get; init; } = OrderEdit.KindJob;   // job / quote
        public string No { get; init; } = "";
        public int LineIndex { get; init; } = -1;                // 双击明细行进来时，定位到这一行

        public OrderEditTarget() { }

        public OrderEditTarget(string kind, string no, int lineIndex = -1)
        {
            Kind = kind;
            No = no ?? "";
            LineIndex = lineIndex;
        }
    }

    /// <summary>
    /// 整单编辑（方案 A）的纯逻辑：能不能改、老单明细怎么还原成新版行、改完前后差在哪。
    /// 不写库、不弹窗、不读页面状态，单测可以直接覆盖。
    /// </summary>
    public static class OrderEdit
    {
        public const string KindJob = "job";
        public const string KindQuote = "quote";

        // ── 闸门：什么单不能整单改 ──────────────────────────────────────────
        public static string QuoteBlock(Quote q)
        {
            if (q == null) return "找不到这张报价（可能已被删除或换过筛选）。";
            if (q.Status == "已转工单")
                return "报价 " + q.No + " 已经转成工单 " + q.JobNoText + "，报价本身锁定不能再改。要改请到「工单管理」改那张工单（工单在「" + StageFlow.First + "」时可以整单改）。";
            // 待确认、已失效都能改：客户过了有效期回头问价是常事，改完直接改回待确认接着做
            if (q.Status == "待确认" || q.Status == "已失效") return "";
            return "报价 " + q.No + " 的状态是「" + (q.Status ?? "") + "」，这张单不能再改。";
        }

        /// <summary>报价默认给客户几天的有效期（和开单页「存为报价」一致）。</summary>
        public const int DefaultValidDays = 7;

        /// <summary>
        /// 改「已失效」报价时的复活口径：状态改回待确认；有效期已过就按今天起重新给 N 天，没过就保留原有效期。
        /// 不复活有效期的话，改完还是「待确认但已过期」，照样转不了工单。
        /// </summary>
        public static void Revive(Quote q, DateTime today, int days = DefaultValidDays)
        {
            if (q == null) return;
            q.Status = "待确认";
            if (Services.OrderText.TryRead(q.ValidUntil, out DateTime valid) && valid.Date >= today.Date) return;
            q.ValidUntil = Services.OrderText.StoreDate(today.Date.AddDays(days));
        }

        public static string JobBlock(JobOrder o)
        {
            if (o == null) return "找不到这张工单（可能已被删除或换过筛选）。";
            if (o.IsVoided)
                return "工单 " + o.No + " 已作废，明细和金额都不能改。要接着做请先「恢复作废」，要改钱请「作废并重开」。";
            string first = StageFlow.First;
            string status = string.IsNullOrWhiteSpace(o.Status) ? first : o.Status.Trim();
            if (!string.Equals(status, first, StringComparison.OrdinalIgnoreCase))
                return "工单 " + o.No + " 已经推进到「" + status + "」，金额和明细都锁定了。要改请先在生产看板把它退回「" + first + "」。";
            return "";
        }

        // ── 反向映射：库里存的 JobLine → 开单页能编辑的 OrderLineV2 ─────────
        public static List<OrderLineV2> FromJobLines(IEnumerable<JobLine> lines)
        {
            var result = new List<OrderLineV2>();
            if (lines == null) return result;
            foreach (var l in lines)
            {
                if (l == null) continue;
                result.Add(FromJobLine(l));
            }
            return result;
        }

        /// <summary>
        /// 把已落库的明细行还原成开单页的计价行。
        /// 计量口径看 Measure（面积·自定义 / 长度·长边 / 长度·实际 / 数量），
        /// 预算价快照看 PresetJson，当前单价、最低单价、尺寸、制作要求一律用行上的真实值。
        /// </summary>
        public static OrderLineV2 FromJobLine(JobLine src)
        {
            if (src == null) throw new ArgumentNullException(nameof(src));

            var line = new OrderLineV2
            {
                Item = src.Item ?? "",
                Spec = src.Spec ?? "",
                Requisition = src.Requirement ?? "",
                LineNote = src.LineNote ?? "",
                PlanCode = src.PricingPlanCode ?? "",
                CurrentPlanCode = src.PricingPlanCode ?? "",
                PriceSource = string.IsNullOrWhiteSpace(src.PriceSource) ? OrderLineV2.PriceSourcePreset : src.PriceSource,
                // v0.9.41：库里的 Unit 是实物单位（张/块），BillUnit 才是计价单位；老行 BillUnit 空时按计量方式推
                PieceUnit = string.IsNullOrWhiteSpace(src.Unit)
                    ? (string.IsNullOrWhiteSpace(src.PieceUnit) ? "件" : src.PieceUnit)
                    : src.Unit,
                Qty = Math.Max(1, src.Qty),
                Price = src.Price,
                MinPrice = src.MinPrice
            };

            string measure = src.Measure ?? "";
            string bill = string.IsNullOrWhiteSpace(src.BillUnit) ? "" : src.BillUnit.Trim();
            if (measure.Contains("面积"))
            {
                line.Mode = "面积";
                line.Rule = "custom_area";
                line.Unit = bill.Length > 0 ? bill : "㎡";
                line.WidthCm = src.LenCm;
                line.HeightCm = src.WidCm;
            }
            else if (measure.Contains("长边"))
            {
                line.Mode = "长度";
                line.Rule = "long_edge";
                line.Unit = bill.Length > 0 ? bill : "厘米";
                line.LongEdgeCm = src.LenCm;
                line.ShortEdgeCm = src.WidCm;
            }
            else if (measure.Contains("长度"))
            {
                line.Mode = "长度";
                line.Rule = "actual_length";
                line.Unit = bill.Length > 0 ? bill : "米";
                line.LengthM = src.LenCm / 100m;
            }
            else
            {
                line.Mode = "数量";
                line.Rule = "count";
                line.Unit = bill.Length > 0 ? bill : "张";
            }

            ApplyPresetSnapshot(line, src.PresetJson);
            return line;
        }

        /// <summary>PresetJson 里存的是「当时项目产品给的预设值」，原样填回 Preset*，供「恢复预设」用。</summary>
        private static void ApplyPresetSnapshot(OrderLineV2 line, string presetJson)
        {
            if (string.IsNullOrWhiteSpace(presetJson)) return;
            try
            {
                using var doc = JsonDocument.Parse(presetJson);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;

                string Str(string key) =>
                    root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                decimal Num(string key) =>
                    root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out decimal d) ? d : 0m;

                line.PresetPlanCode = Str("plan");
                line.PresetUnit = Str("unit");
                line.PresetMode = Str("mode");
                line.PresetRule = Str("rule");
                line.PresetPrice = Num("price");
                line.PresetMinPrice = Num("min");
                line.PresetPieceUnit = Str("piece");
                line.PresetCostRule = Str("costRule");
                line.PresetCostUnitPrice = Num("costUnit");
                line.PresetCostNote = Str("costNote");

                // 成本口径不进 JobLine 单列字段（只存了合计成本），恢复预设时按快照还原，
                // 这样毛利率、成本能重新算出来，而不是一进编辑就变成 0。
                if (!string.IsNullOrWhiteSpace(line.PresetCostRule))
                {
                    line.CostRule = line.PresetCostRule;
                    line.CostUnitPrice = line.PresetCostUnitPrice;
                    line.CostNote = line.PresetCostNote ?? "";
                }
            }
            catch
            {
                // 快照脏了就当没有：不影响价格、尺寸这些真实字段
            }
        }

        // ── 前后差异：审计一条「整单修改」里要写清改了啥 ──────────────────────
        public sealed class Snapshot
        {
            public string No { get; set; } = "";
            public string Customer { get; set; } = "";
            public string Contact { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Owner { get; set; } = "";
            public string Settlement { get; set; } = "";
            public string Pickup { get; set; } = "";
            public string Delivery { get; set; } = "";
            public string Note { get; set; } = "";
            public string Item { get; set; } = "";
            public string Spec { get; set; } = "";
            public string Status { get; set; } = "";        // 报价才有：已失效 → 待确认 这类状态变化要进差异
            public string ValidUntil { get; set; } = "";    // 报价才有：复活时有效期会顺延
            public bool IsRush { get; set; }
            public decimal Amount { get; set; }
            public decimal Discount { get; set; }
            public decimal Paid { get; set; }
            public List<string> Lines { get; set; } = new();
        }

        public static Snapshot Capture(JobOrder o)
        {
            var s = new Snapshot();
            if (o == null) return s;
            s.No = o.No ?? "";
            s.Customer = o.Customer ?? "";
            s.Contact = o.Contact ?? "";
            s.Phone = o.Phone ?? "";
            s.Owner = o.Owner ?? "";
            s.Settlement = o.Settlement ?? "";
            s.Pickup = o.Pickup ?? "";
            s.Delivery = o.Delivery ?? "";
            s.Note = o.Note ?? "";
            s.Item = o.Item ?? "";
            s.Spec = o.Spec ?? "";
            s.IsRush = o.IsRush;
            s.Amount = o.Amount;
            s.Discount = o.Discount;
            s.Paid = o.Paid;
            foreach (var l in o.Lines ?? new List<JobLine>())
                s.Lines.Add(LineSummary(l));
            return s;
        }

        public static Snapshot Capture(Quote q)
        {
            var s = new Snapshot();
            if (q == null) return s;
            s.No = q.No ?? "";
            s.Customer = q.Customer ?? "";
            s.Contact = q.Contact ?? "";
            s.Phone = q.Phone ?? "";
            s.Owner = q.Owner ?? "";
            s.Settlement = q.Settlement ?? "";
            s.Pickup = q.Pickup ?? "";
            s.Delivery = q.Delivery ?? "";
            s.Note = q.Note ?? "";
            s.Item = q.Item ?? "";
            s.Spec = q.Spec ?? "";
            s.Status = q.Status ?? "";
            s.ValidUntil = q.ValidUntil ?? "";
            s.IsRush = q.IsRush;
            s.Amount = q.Amount;
            s.Discount = q.Discount;
            s.Paid = 0m;
            foreach (var l in q.Lines ?? new List<JobLine>())
                s.Lines.Add(LineSummary(l));
            return s;
        }

        /// <summary>行摘要：数量去掉千分位，免得同一行只因「1,200 → 1200」被判成改过。</summary>
        public static string LineSummary(JobLine l)
        {
            if (l == null) return "";
            string qty = (l.QtyText ?? "").Replace(",", "");
            return (l.Item ?? "") + "｜" + qty + " × " + l.PriceText + " = " + l.AmountText;
        }

        /// <summary>改完前后差在哪：一行一条，没有差异返回空列表。</summary>
        public static List<string> Diff(Snapshot before, Snapshot after)
        {
            var diffs = new List<string>();
            if (before == null || after == null) return diffs;

            void Field(string label, string a, string b)
            {
                a ??= ""; b ??= "";
                if (string.Equals(a.Trim(), b.Trim(), StringComparison.Ordinal)) return;
                // 原来空着、这次补上的，说「补填」而不是「A → B」，免得看着像改了客户
                if (a.Trim().Length == 0) { diffs.Add(label + "：补填 " + b.Trim()); return; }
                if (b.Trim().Length == 0) { diffs.Add(label + "：清空（原 " + a.Trim() + "）"); return; }
                diffs.Add(label + "：" + Dash(a) + " → " + Dash(b));
            }
            void Money(string label, decimal a, decimal b)
            {
                if (Math.Abs(a - b) < 0.005m) return;
                diffs.Add(label + "：¥" + a.ToString("N2") + " → ¥" + b.ToString("N2"));
            }

            Field("客户", before.Customer, after.Customer);
            Field("联系人", before.Contact, after.Contact);
            Field("电话", before.Phone, after.Phone);
            Field("业务员", before.Owner, after.Owner);
            Field("结算", before.Settlement, after.Settlement);
            Field("取件", before.Pickup, after.Pickup);
            Field("交期", OrderText.ShowDelivery(before.Delivery), OrderText.ShowDelivery(after.Delivery));
            // 报价复活（已失效 → 待确认）时状态与有效期会一起变，要写进差异
            if (before.Status.Length > 0 || after.Status.Length > 0) Field("状态", before.Status, after.Status);
            if (before.Status.Length > 0 || after.Status.Length > 0)
                Field("有效期",
                    string.IsNullOrWhiteSpace(before.ValidUntil) ? "" : OrderText.ShowDate(before.ValidUntil),
                    string.IsNullOrWhiteSpace(after.ValidUntil) ? "" : OrderText.ShowDate(after.ValidUntil));
            Field("加急", before.IsRush ? "加急" : "常规", after.IsRush ? "加急" : "常规");
            Field("备注", before.Note, after.Note);

            if (before.Lines.Count != after.Lines.Count)
                diffs.Add("明细行数：" + before.Lines.Count + " 行 → " + after.Lines.Count + " 行");

            int common = Math.Min(before.Lines.Count, after.Lines.Count);
            for (int i = 0; i < common; i++)
            {
                if (string.Equals(before.Lines[i], after.Lines[i], StringComparison.Ordinal)) continue;
                diffs.Add("第 " + (i + 1) + " 行：" + before.Lines[i] + " → " + after.Lines[i]);
            }
            for (int i = common; i < after.Lines.Count; i++)
                diffs.Add("新增第 " + (i + 1) + " 行：" + after.Lines[i]);
            for (int i = common; i < before.Lines.Count; i++)
                diffs.Add("删除原第 " + (i + 1) + " 行：" + before.Lines[i]);

            Money("金额", before.Amount, after.Amount);
            Money("优惠", before.Discount, after.Discount);
            if (after.Paid > 0m || before.Paid > 0m) Money("已收", before.Paid, after.Paid);
            return diffs;
        }

        private static string Dash(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

        /// <summary>审计里那一行摘要：差异太长时截断，细节看审计详情。</summary>
        public static string Summarize(IEnumerable<string> diffs, int max = 6)
        {
            var list = (diffs ?? Enumerable.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            if (list.Count == 0) return "无字段变化";
            string head = string.Join("；", list.Take(max));
            return list.Count > max ? head + "；等 " + list.Count + " 项" : head;
        }

        // ── 保存前要说清的风险：已收款、已有外协 ────────────────────────────
        /// <summary>
        /// 改单会牵扯到已经发生的钱和外协，这里把要说清的话拼出来，页面拿去二次确认。
        /// 返回空列表表示可以静默保存。
        /// </summary>
        public static List<string> Risks(JobOrder original, IReadOnlyList<JobLine> newLines, decimal newAmount,
            IEnumerable<OutsourceOrder> outsources)
        {
            var risks = new List<string>();
            if (original == null) return risks;

            decimal delta = newAmount - original.Amount;
            if (original.Paid > 0m && Math.Abs(delta) >= 0.005m)
            {
                decimal newDue = Math.Max(0m, newAmount - original.Paid);
                risks.Add("这张单已经收了 ¥" + original.Paid.ToString("N2")
                          + "，金额改完 " + (delta > 0 ? "多" : "少") + " ¥" + Math.Abs(delta).ToString("N2")
                          + "，应收会从 ¥" + Math.Max(0m, original.Amount - original.Paid).ToString("N2")
                          + " 变成 ¥" + newDue.ToString("N2") + "。");
            }
            if (original.Paid >= 0.005m && newAmount + 0.005m < original.Paid)
            {
                risks.Add("新金额 ¥" + newAmount.ToString("N2") + " 比已收的 ¥" + original.Paid.ToString("N2")
                          + " 还低，保存后这单会变成多收。请先到收银台退款，再改单。");
            }

            var mine = (outsources ?? Enumerable.Empty<OutsourceOrder>())
                .Where(x => x != null && string.Equals(x.JobNo, original.No, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (mine.Count > 0)
            {
                var oldByItem = (original.Lines ?? new List<JobLine>())
                    .GroupBy(l => (l.Item ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Sum(l => (decimal)l.Qty), StringComparer.OrdinalIgnoreCase);
                var newByItem = (newLines ?? Array.Empty<JobLine>())
                    .GroupBy(l => (l.Item ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Sum(l => (decimal)l.Qty), StringComparer.OrdinalIgnoreCase);

                string numbers = string.Join("、", mine.Select(w => w.No).Distinct().Take(3))
                                 + (mine.Select(w => w.No).Distinct().Count() > 3 ? " 等" : "");

                // 外协的项目名有的跟明细行同名（按行发起），有的直接用整单项目名，两种情况话术不同。
                // 多行外协只看单头项目会漏判——改的是第 2 行时单头项目（= 首行）根本没变，
                // 所以要把明细各行项目也算进来。
                Func<OutsourceOrder, IEnumerable<string>> namesOf = w =>
                    (w.Lines ?? new List<OutsourceLine>())
                        .Select(l => (l.Item ?? "").Trim())
                        .Where(s => s.Length > 0)
                        .Concat(new[] { (w.Item ?? "").Trim() })
                        .Where(s => s.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase);

                var sameName = mine.Where(w => namesOf(w).Any(k => oldByItem.ContainsKey(k) || newByItem.ContainsKey(k)))
                                   .ToList();
                if (sameName.Count == 0)
                {
                    risks.Add("这张单已经有外协 " + mine.Count + " 张（" + numbers
                              + "），外协挂在整单项目「" + (mine[0].Item ?? "") + "」上。"
                              + "改数量或删行后，外协的数量、金额不会自动跟着变，保存后请到「外协管理」核对。");
                }
                else
                {
                    bool qtyChanged = sameName.Any(w => namesOf(w).Any(key =>
                    {
                        oldByItem.TryGetValue(key, out decimal oldQty);
                        newByItem.TryGetValue(key, out decimal newQty);
                        return Math.Abs(oldQty - newQty) >= 0.005m;
                    }));
                    if (qtyChanged)
                        risks.Add("这张单已经有外协 " + mine.Count + " 张（" + numbers
                                  + "），这次改到了外协那几行的数量：外协数量、金额不会自动跟着变，保存后请到「外协管理」核对。"
                                  + "外协记录里的「第 N 行」是发起当时的行号，删行或调序后会错位，核对时以项目名为准。");
                    else
                        risks.Add("这张单已经有外协 " + mine.Count + " 张（" + numbers + "），本次没有改到外协那几行。");
                }
            }
            return risks;
        }
    }
}