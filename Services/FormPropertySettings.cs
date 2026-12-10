using System;

namespace TNYERP.Services
{
    /// <summary>
    /// 表单通用属性的读取层。值来自系统设置「表单通用」分组，弹窗打开时实时读取。
    /// 页面不再各写一套 68 / 3 / 32，改一处参数即可让所有接入的表单继承。
    /// </summary>
    public static class FormPropertySettings
    {
        /// <summary>标签列宽，px。</summary>
        public static double LabelWidth => Number("form.labelWidth", 68m, 60m, 110m);

        /// <summary>表单行间距，px。</summary>
        public static double RowSpacing => Number("form.rowSpacing", 3m, 0m, 10m);

        /// <summary>输入框 / 数字框高度，px。</summary>
        public static double FieldHeight => Number("form.fieldHeight", 32m, 28m, 40m);

        /// <summary>标签与字段、字段与字段之间的横向间距，px。</summary>
        public static double ColumnSpacing => Number("form.columnSpacing", 8m, 4m, 20m);

        /// <summary>表单最小宽度，px。</summary>
        public static double MinWidth => Number("form.minWidth", 450m, 420m, 500m);

        /// <summary>弹窗内容最大高度：默认 460，随行距和字段高度自动留出空间。</summary>
        public static double DialogMaxHeight =>
            Math.Max(420, Math.Min(560, 460 + (RowSpacing - 3) * 9 + (FieldHeight - 32) * 5));

        private static double Number(string key, decimal fallback, decimal min, decimal max)
        {
            decimal value = SystemParamStore.Decimal(key, fallback);
            if (value < min) value = min;
            if (value > max) value = max;
            return (double)value;
        }
    }
}
