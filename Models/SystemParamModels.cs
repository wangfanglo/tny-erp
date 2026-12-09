using System;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using TNYERP.Services;

namespace TNYERP.Models
{
    /// <summary>系统参数一行：分组、参数名、当前值、说明与编辑类型。</summary>
    public class SystemParam
    {
        public string Key { get; set; } = "";
        public string GroupKey { get; set; } = "";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public string Description { get; set; } = "";
        public string Kind { get; set; } = "text";     // text / bool / number / percent / currency / hours / days / minutes / px / rule
        public string Suffix { get; set; } = "";

        /// <summary>表格里展示的完整值，数字带单位，布尔和文本原样显示。</summary>
        [JsonIgnore]
        public string ValueText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Suffix)) return Value ?? "";
                return (Value ?? "") + (Suffix == "%" ? " %" : " " + Suffix);
            }
        }

        [JsonIgnore] public bool IsNumeric => Kind == "percent" || Kind == "currency" || Kind == "hours" || Kind == "days" || Kind == "minutes" || Kind == "px";
    }

    /// <summary>左侧参数分组，数量由页面按当前 Items 计算。</summary>
    public class SystemParamGroup
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Hint { get; set; } = "";
        public int Count { get; set; }
        public string CountText => Count + " 项";
        public SolidColorBrush DotBrush { get; set; } = new(Color.FromArgb(255, 31, 111, 178));
    }

    /// <summary>单据号规则。日期段固定 yyMM，流水按当前同前缀最大号 +1。</summary>
    public class NumberRule
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Prefix { get; set; } = "";
        public int SeqWidth { get; set; } = 4;
        public int StartAt { get; set; } = 1;
        public string DateFormat { get; set; } = "yyMM";

        [JsonIgnore] public string RuleText => NumberingRules.RulePattern(Key);
        [JsonIgnore] public string NextNoText => NumberingRules.Peek(Key);
        [JsonIgnore] public string CountText => NumberingRules.DocCount(Key) + " 张";
    }
}
