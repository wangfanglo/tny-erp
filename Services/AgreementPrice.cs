using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 协议价取价（v0.9.45）。优先级：客户专属 → 所属分组 → 不覆盖（走目录价）。
    /// 同一级里，规格精确命中的优先于「不限规格」的兜底行。
    /// 只做纯内存解析，不碰数据库，便于单测和开单页复用。
    /// </summary>
    public static class AgreementPrice
    {
        public sealed class Hit
        {
            public decimal Price { get; set; }
            public string Source { get; set; } = "";     // 客户协议价 / 分组协议价
            public string Owner { get; set; } = "";
            public string Spec { get; set; } = "";
            public string Note { get; set; } = "";
            public string ValidText { get; set; } = "";  // 有效期一句话；长期有效时为空

            public string SourceText => Source + "：" + Owner;
        }

        /// <summary>按客户 → 分组顺序找价；都没有就返回 false，调用处继续用目录价。</summary>
        public static bool TryResolve(IEnumerable<PriceAgreement> rows, string customerName, string groupName,
            string item, string spec, string unit, out Hit hit)
        {
            return TryResolve(rows, customerName, groupName, item, spec, unit, DateTime.Today, out hit, out _);
        }

        /// <summary>
        /// 带有效期的取价：只认今天仍在有效期内的行；已经失效/还没生效的跳过，
        /// 并且通过 <paramref name="expiredHint"/> 告诉调用方「有价但过期了」，好给用户一句提示。
        /// </summary>
        public static bool TryResolve(IEnumerable<PriceAgreement> rows, string customerName, string groupName,
            string item, string spec, string unit, DateTime today, out Hit hit, out string expiredHint)
        {
            hit = null;
            expiredHint = "";
            if (rows == null || string.IsNullOrWhiteSpace(item)) return false;

            var sameKey = rows.Where(x => Same(x.Item, item)
                                          && SameUnit(x.Unit, unit)
                                          && !string.IsNullOrWhiteSpace(x.Owner)).ToList();
            if (sameKey.Count == 0) return false;

            var pool = sameKey.Where(x => x.IsEffectiveOn(today)).ToList();

            // 客户级优先；同一级里精确规格优先，其次「不限规格」
            hit = Pick(pool, PriceAgreement.OwnerCustomer, customerName, spec, "客户协议价")
                  ?? Pick(pool, PriceAgreement.OwnerGroup, groupName, spec, "分组协议价");
            if (hit != null) return true;

            // 没有可用价，但同一归属下有过期/未生效的记录 —— 说清楚，别让人以为没谈过价
            var stale = sameKey.FirstOrDefault(x => Same(x.OwnerType, PriceAgreement.OwnerCustomer) && Same(x.Owner, customerName)
                                                    && !x.IsEffectiveOn(today))
                        ?? sameKey.FirstOrDefault(x => Same(x.OwnerType, PriceAgreement.OwnerGroup) && Same(x.Owner, groupName)
                                                       && !x.IsEffectiveOn(today));
            if (stale != null)
            {
                expiredHint = stale.OwnerLabel + "「" + stale.Item + "」的协议价 " + stale.ValidText + "，已不在有效期，按目录价";
            }
            return false;
        }

        private static Hit Pick(List<PriceAgreement> pool, string ownerType, string owner, string spec, string source)
        {
            if (string.IsNullOrWhiteSpace(owner)) return null;

            var mine = pool.Where(x => Same(x.OwnerType, ownerType) && Same(x.Owner, owner)).ToList();
            if (mine.Count == 0) return null;

            var exact = mine.FirstOrDefault(x => Same(x.Spec, spec) && !string.IsNullOrWhiteSpace(spec));
            var wildcard = mine.FirstOrDefault(x => string.IsNullOrWhiteSpace(x.Spec));
            var chosen = exact ?? wildcard;
            if (chosen == null) return null;

            return new Hit
            {
                Price = chosen.Price,
                Source = source,
                Owner = chosen.Owner,
                Spec = chosen.SpecText,
                Note = chosen.Note,
                ValidText = chosen.ValidText
            };
        }

        private static bool Same(string a, string b) =>
            string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>单位比较：㎡ 与 m2 / 平方米、米 与 m 都算同一个分母，其余按字面不区分大小写。</summary>
        private static bool SameUnit(string a, string b)
        {
            string x = (a ?? "").Trim();
            string y = (b ?? "").Trim();
            if (Same(x, y)) return true;

            static string Norm(string s) => s.Replace("平方米", "㎡")
                                            .Replace("m2", "㎡", StringComparison.OrdinalIgnoreCase)
                                            .Replace("M2", "㎡", StringComparison.OrdinalIgnoreCase)
                                            .Replace("米", "m");
            return Same(Norm(x), Norm(y));
        }
    }
}