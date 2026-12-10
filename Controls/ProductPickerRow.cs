using System.ComponentModel;
using TNYERP.Models;

namespace TNYERP.Controls
{
    /// <summary>项目选择列表的一行；勾选状态只影响本次添加。</summary>
    public sealed class ProductPickerRow : INotifyPropertyChanged
    {
        private bool? _checked = false;

        public ProductPickerRow(V2ProductPlan plan) => Plan = plan;

        public V2ProductPlan Plan { get; }
        public string Item => Plan.Item ?? "";
        public string Spec => Plan.Spec ?? "";
        public string Unit => Plan.Unit ?? "";
        public string PriceText => "¥" + Plan.Price.ToString("N2");
        public string MeasureText => (Plan.Mode ?? "数量") + " · " + Unit;
        public string Category => string.IsNullOrWhiteSpace(Plan.CategoryName) ? "未分类" : Plan.CategoryName;
        public string SourceNote => string.IsNullOrWhiteSpace(Plan.SourceNote) ? "项目产品" : Plan.SourceNote;
        public string SearchHay => Item + " " + Spec + " " + Unit + " " + Category + " " + SourceNote;

        public bool? Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
            }
        }

        /// <summary>本客户 / 所属分组命中的协议价；没命中为 null。</summary>
        public Services.AgreementPrice.Hit Agreement { get; set; }

        public bool HasAgreement => Agreement != null;

        /// <summary>「本客户协议价」列：命中显示协议单价，没命中留「—」。</summary>
        public string AgreementText => Agreement == null ? "—" : "¥" + Agreement.Price.ToString("N2");
        public string AgreementTip => Agreement == null
            ? "这家客户 / 所属分组没有这一项的协议价，按目录价"
            : Agreement.SourceText + " · 目录价 ¥" + Plan.Price.ToString("N2")
              + (string.IsNullOrWhiteSpace(Agreement.Note) ? "" : " · " + Agreement.Note);

        /// <summary>命中协议价用品牌色，没命中用弱化灰——一眼扫出这家客户哪几项谈过价。</summary>
        public Microsoft.UI.Xaml.Media.Brush AgreementBrush =>
            Brush(Agreement == null ? "Ink3Brush" : "BrandDeepBrush");

        private static Microsoft.UI.Xaml.Media.Brush Brush(string key) =>
            Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out object value)
                && value is Microsoft.UI.Xaml.Media.Brush brush
                ? brush
                : null;

        public event PropertyChangedEventHandler PropertyChanged;
    }
}