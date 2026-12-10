using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 把主界面「项目产品」的 PriceItem 数据转成开单明细可用的产品方案。
    /// 同一项目 + 规格 + 单位为一组，只取该单位自己的起步档；同产品不同单位（张/㎡/米/包/箱）各自成为一条方案。
    /// 算法不再靠产品文字猜测，而是由「计量单位」配置解释；长度再按价目/口径细分为实际长度或人工长边。
    /// 开单弹窗每次打开重新读取，主界面改价、改规格、启停或新增后即时反映。
    /// </summary>
    public static class OrderProductCatalog
    {
        /// <param name="allowSampleFallback">
        /// 价目为空时是否回退到内置示例方案。只有开单弹窗需要（避免一打开就空列表）；
        /// 协议价、客户编辑等主数据视图必须传 false，否则会把 6 条示例当成真产品列出来。
        /// </param>
        public static List<V2ProductPlan> Load(bool allowSampleFallback = false)
        {
            ItemCatalog.Normalize(SampleData.Prices);

            var rows = SampleData.Prices
                .Where(p => p != null && p.Enabled && !string.IsNullOrWhiteSpace(p.Item))
                .Select(p => new { Price = p, Unit = UnitRules.Normalize(p.UnitText) })
                .Where(x => !string.IsNullOrWhiteSpace(x.Unit))
                .GroupBy(
                    x => (x.Price.Item ?? "").Trim() + "\u001f"
                         + (x.Price.Spec ?? "").Trim() + "\u001f" + x.Unit,
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            var plans = new List<V2ProductPlan>();
            foreach (var row in rows)
            {
                var p = row.Price;
                string unit = row.Unit;
                var unitRule = UnitRules.ResolveWithConfig(unit, DictionaryStore.FindUnit(UnitRules.Normalize(unit)));
                if (!unitRule.IsKnown)
                {
                    // 旧价目里可能存在没有配置的自定义单位；不猜算法，避免把面积/长度当数量。
                    continue;
                }

                string rule = ResolveRule(p, unitRule, unit);
                // 价目里显式存了算法就按它走（单位=张 也能按面积计价），没有才退回按单位推理
                string algo = (p.AlgorithmText ?? "").Trim();
                if (algo.Length > 0) rule = UnitRules.RuleForAlgorithm(algo);
                var template = FindCostTemplate(p);

                plans.Add(new V2ProductPlan
                {
                    Item = (p.Item ?? "").Trim(),
                    Spec = (p.Spec ?? "").Trim(),
                    PlanCode = p.Code ?? "",
                    CategoryKey = p.CategoryKey ?? "",
                    CategoryName = string.IsNullOrWhiteSpace(p.CategoryName)
                        ? ItemCatalog.CategoryName(p.CategoryKey)
                        : p.CategoryName,
                    Mode = algo.Length > 0 ? algo : unitRule.Algorithm,
                    Rule = rule,
                    Unit = unitRule.Unit,
                    PieceUnit = GuessPieceUnit(p, unitRule.Unit, algo.Length > 0 ? algo : unitRule.Algorithm, rule),
                    Price = p.Price,
                    MinPrice = p.MinPrice,
                    Pack = 1,
                    CostRule = template?.CostRule ?? "none",
                    CostUnitPrice = template?.CostUnitPrice ?? 0m,
                    CostNote = template?.CostNote ?? "主界面项目产品未维护成本",
                    SourceNote = SourceNote(p, unitRule.Unit)
                });
            }

            // 只有开单侧显式要求时才回退到内置示例：主数据视图拿到示例行会显示成“目录里没有”的幽灵产品。
            if (plans.Count == 0 && allowSampleFallback)
                plans.AddRange(V2Catalog.Products);
            return plans;
        }

        /// <summary>按项目 + 规格取同一产品的其它计价单位；行内切单位只在这里找价，不跨规格借价。</summary>
        public static List<V2ProductPlan> VariantsFor(string item, string spec)
        {
            string wantedItem = (item ?? "").Trim();
            string wantedSpec = (spec ?? "").Trim();
            var all = Load();
            var exact = all
                .Where(x => Eq(x.Item, wantedItem) && Eq(x.Spec, wantedSpec))
                .OrderBy(x => x.Unit == "㎡" ? 0 : 1)
                .ThenBy(x => x.Unit, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (exact.Count > 0) return exact;
            if (string.IsNullOrWhiteSpace(wantedSpec))
            {
                return all.Where(x => Eq(x.Item, wantedItem))
                    .OrderBy(x => x.Unit == "㎡" ? 0 : 1)
                    .ThenBy(x => x.Unit, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            return exact;
        }

        private static string GuessPieceUnit(PriceItem p, string unit, string algorithm, string rule)
        {
            if (algorithm == UnitRules.Length) return "条";

            if (algorithm == UnitRules.Area)
            {
                string text = (p.Item ?? "") + " " + (p.Spec ?? "") + " " + (p.Measure ?? "");
                string[] sheetWords =
                {
                    "写真", "喷绘", "海报", "画面", "图纸", "工程图", "打印", "复印",
                    "彩印", "印刷", "晒图", "相片", "照片"
                };
                if (sheetWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    return "张";
                return "件";
            }

            return string.IsNullOrWhiteSpace(unit) ? "件" : unit;
        }

        private static string ResolveRule(PriceItem p, UnitRule unitRule, string unit)
        {
            if (unitRule.IsArea) return UnitRules.RuleArea;
            if (!unitRule.IsLength) return UnitRules.RuleCount;

            // 长度只有一种口径：按实际长度计（厘米录入、按米/厘米取价）。
            return UnitRules.RuleActualLength;
        }

        private static V2ProductPlan FindCostTemplate(PriceItem p)
        {
            string item = (p.Item ?? "").Trim();
            string spec = (p.Spec ?? "").Trim();

            var exact = V2Catalog.Products.FirstOrDefault(x =>
                Eq(x.Item, item) && Eq(x.Spec, spec));
            if (exact != null) return exact;

            var byItem = V2Catalog.Products.FirstOrDefault(x => Eq(x.Item, item));
            if (byItem != null) return byItem;

            // 主界面的经营主项名称与内置示例不完全一致时，按业务关键词借用成本口径；
            // 借不到就按“未维护成本”，成本列显示破折号，不再凭空造成本。
            if (item.Contains("彩色") && item.Contains("复印"))
                return V2Catalog.Products.FirstOrDefault(x => x.Item == "彩色打印");
            if (item.Contains("条幅"))
                return V2Catalog.Products.FirstOrDefault(x => x.Item == "条幅制作");
            if (item.Contains("工程图"))
                return V2Catalog.Products.FirstOrDefault(x => x.Item == "工程图纸");
            if (item.Contains("户外写真") || item.Contains("写真"))
                return V2Catalog.Products.FirstOrDefault(x => x.Item == "户外写真");
            if (item.Contains("PVC", StringComparison.OrdinalIgnoreCase))
                return V2Catalog.Products.FirstOrDefault(x => x.Item == "PVC 字");
            return null;
        }

        private static string SourceNote(PriceItem p, string unit)
        {
            string code = string.IsNullOrWhiteSpace(p.Code) ? "未编码" : p.Code;
            string category = string.IsNullOrWhiteSpace(p.CategoryName)
                ? ItemCatalog.CategoryName(p.CategoryKey)
                : p.CategoryName;
            return "项目产品 " + code + " · " + category;
        }

        private static bool Eq(string a, string b) =>
            string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
