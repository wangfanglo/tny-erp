using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 项目产品的主数据口径：业务分类、编码、单位、计量公式与档位参数。
    /// 对齐原型 erp.html 的「项目产品」：业务分类 → 经营主项 → 子项（产品）/ 规格 / 档位参数。
    /// </summary>
    public static class ItemCatalog
    {
        private static readonly (string Key, string Name, string Hint)[] Defs =
        {
            ("kp_bw",   "快印黑白", "黑白打印 / 复印"),
            ("kp_color","快印彩色", "彩印 / 数码印刷"),
            ("bind",    "文本装订", "胶装 / 骑马钉 / 铁圈"),
            ("post",    "后道工艺", "覆膜 / 烫金 / 压痕"),
            ("photo",   "写真喷绘", "室内写真 / 背胶 / 灯箱"),
            ("outdoor", "户外喷绘", "灯箱布 / 网格布 / 围挡"),
            ("banner",  "条幅旗帜", "条幅 / 绶带 / 旗帜"),
            ("draw",    "工程图纸", "蓝图 / 白图 / 折叠"),
            ("card",    "名片彩页", "名片 / 单页 / 折页"),
            ("show",    "展示器材", "易拉宝 / 展架 / KT 板"),
            ("pack",    "包装纸品", "纸袋 / 信封 / 包装"),
            ("deliver", "配送服务", "同城 / 加急 / 安装"),
            ("design",  "设计排版", "设计 / 排版 / 文件处理"),
        };

        public static IReadOnlyList<ProductCategory> DefaultCategories()
            => Defs.Select(d => new ProductCategory
            {
                Key = d.Key,
                Name = d.Name,
                Hint = d.Hint
            }).ToList();

        public static IReadOnlyList<ProductCategory> Categories(IEnumerable<PriceItem> items)
            => ProductTreeStore.Categories(items);

        public static string CategoryName(string key)
            => ProductTreeStore.CategoryName(key);

        public static string CategoryFor(PriceItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.CategoryKey)) return item.CategoryKey;
            string name = item.Item ?? string.Empty;

            if (name.Contains("黑白")) return "kp_bw";
            if (name.Contains("彩色") || name.Contains("彩印") || name.Contains("数码印刷") || name.Contains("封面")) return "kp_color";
            if (name.Contains("设计") || name.Contains("排版")) return "design";
            if (name.Contains("名片")) return "card";
            if (name.Contains("胶装") || name.Contains("骑马钉") || name.Contains("装订")) return "bind";
            if (name.Contains("烫金") || name.Contains("覆膜") || name.Contains("压痕") || name.Contains("UV")) return "post";
            if (name.Contains("户外")) return "outdoor";
            if (name.Contains("写真") || name.Contains("喷绘") || name.Contains("背胶") || name.Contains("灯箱")) return "photo";
            if (name.Contains("条幅") || name.Contains("绶带") || name.Contains("旗帜")) return "banner";
            if (name.Contains("工程") || name.Contains("蓝图") || name.Contains("白图")) return "draw";
            if (name.Contains("易拉宝") || name.Contains("展架") || name.Contains("KT")) return "show";
            if (name.Contains("纸袋") || name.Contains("信封") || name.Contains("包装")) return "pack";
            if (name.Contains("配送") || name.Contains("安装") || name.Contains("运费") || name.Contains("同城")) return "deliver";

            string spec = item.Spec ?? string.Empty;
            if (spec.Contains("覆膜") || spec.Contains("烫金")) return "post";
            if (spec.Contains("写真") || spec.Contains("喷绘")) return "photo";
            if (spec.Contains("条幅")) return "banner";
            if (spec.Contains("工程") || spec.Contains("蓝图")) return "draw";
            if (spec.Contains("名片") || spec.Contains("单页") || spec.Contains("折页")) return "card";
            return "kp_color";
        }

        /// <summary>补齐老数据缺的分类 / 编码 / 单位 / 公式 / 档位参数，幂等。</summary>
        public static void Normalize(IEnumerable<PriceItem> items)
        {
            if (items == null) return;
            int seq = 1;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in items)
            {
                if (!string.IsNullOrWhiteSpace(p.Code)) used.Add(p.Code);
            }

            foreach (var p in items)
            {
                p.CategoryKey = CategoryFor(p);
                p.CategoryName = CategoryName(p.CategoryKey);

                if (string.IsNullOrWhiteSpace(p.Code))
                {
                    string code;
                    do { code = "PP-" + seq.ToString("0000"); seq++; } while (used.Contains(code));
                    used.Add(code);
                    p.Code = code;
                }

                if (string.IsNullOrWhiteSpace(p.Unit))
                {
                    string measure = (p.Measure ?? string.Empty).Replace("按", "").Trim();
                    p.Unit = measure == "㎡" ? "m²" : (measure.Length > 0 ? measure : "张");
                }
                p.Unit = UnitRules.Normalize(p.Unit);

                // 单位算法是计量公式的唯一来源：基础字典里配了数量 / 面积 / 长度，
                // 价目行的公式就跟着变，不再允许产品行单独维护一套与之冲突的口径。
                var unitRule = UnitRules.ResolveWithConfig(p.Unit, DictionaryStore.FindUnit(p.Unit));
                string autoFormula = UnitRules.FormulaForAlgorithm(unitRule.Algorithm);
                if (autoFormula.Length > 0)
                {
                    p.Formula = autoFormula;
                }
                else if (string.IsNullOrWhiteSpace(p.Formula))
                {
                    // 未配置算法的历史自定义单位保留原公式；完全空的仍给一个可读兜底。
                    p.Formula = "[数量]";
                }
            }
        }
    }
}
