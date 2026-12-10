using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TinyPinyin;

namespace TNYERP.Services
{
    /// <summary>
    /// 基础字典编码规则：分类内唯一、大写 ASCII、尽量保留语义。
    /// 单位为单字时优先用完整拼音；箱 / 项等同音字用业务英文义项区分。
    /// 其他分类取名称的拼音首字母，并保留其中的英文和数字。
    /// </summary>
    public static class CodeRules
    {
        private const int MaxLength = 20;

        private static readonly Dictionary<string, string> UnitCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["箱"] = "BOX",
            ["盒"] = "BOX_S",
            ["项"] = "ITEM",
            ["只"] = "PIECE",
            ["支"] = "STICK",
            ["个"] = "PCS",
            ["平方米"] = "SQM",
            ["㎡"] = "SQM",
            ["m²"] = "SQM",
            ["m2"] = "SQM",
            ["米"] = "M",
            ["厘米"] = "CM"
        };

        public static string Generate(string name, string category, IEnumerable<string> existingCodes = null!,
            string currentCode = "")
        {
            string raw = (name ?? "").Trim();
            if (raw.Length == 0) return "";

            string stem = category == "unit" ? UnitStem(raw) : InitialsStem(raw);
            stem = Clean(stem);
            if (stem.Length == 0)
                stem = FallbackPrefix(category);

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string current = Clean(currentCode);
            foreach (string code in existingCodes ?? Array.Empty<string>())
            {
                string normalized = Clean(code);
                if (normalized.Length > 0 && !string.Equals(normalized, current, StringComparison.OrdinalIgnoreCase))
                    used.Add(normalized);
            }

            string candidate = stem;
            int suffix = 2;
            while (used.Contains(candidate))
            {
                candidate = stem + "_" + suffix;
                suffix++;
            }
            return candidate;
        }

        private static string UnitStem(string name)
        {
            if (UnitCodes.TryGetValue(name, out string mapped)) return mapped;

            // 单字单位用完整拼音，避免全部退化成首字母 X / Z / S；
            // 多字单位取首字母，编码更短；“平方米 / 厘米”等已在映射表中固定。
            if (name.Length == 1)
            {
                string full = PinyinHelper.GetPinyin(name, "") ?? "";
                return string.IsNullOrWhiteSpace(full) ? name : full;
            }
            string initials = PinyinHelper.GetPinyinInitials(name, "") ?? "";
            return string.IsNullOrWhiteSpace(initials) ? name : initials;
        }

        private static string InitialsStem(string name)
        {
            string text = StripBracketed(name);
            string initials = PinyinHelper.GetPinyinInitials(text, "") ?? "";
            if (string.IsNullOrWhiteSpace(initials)) initials = text;
            return initials;
        }

        private static string StripBracketed(string text)
        {
            var sb = new StringBuilder(text.Length);
            int depth = 0;
            foreach (char c in text)
            {
                if (c == '（' || c == '(') { depth++; continue; }
                if (c == '）' || c == ')') { if (depth > 0) depth--; continue; }
                if (depth == 0) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string Clean(string raw)
        {
            var sb = new StringBuilder();
            foreach (char c in (raw ?? "").ToUpperInvariant())
            {
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                    sb.Append(c);
            }
            string code = sb.ToString().Trim('_', '-');
            if (code.Length > MaxLength) code = code.Substring(0, MaxLength).Trim('_', '-');
            return code;
        }

        private static string FallbackPrefix(string category)
        {
            return category == "unit" ? "U"
                : category == "paper" ? "P"
                : category == "process" ? "PR"
                : category == "outsource" ? "O"
                : category == "settlement" ? "S"
                : category == "customerTier" ? "CT"
                : "D";
        }
    }
}
