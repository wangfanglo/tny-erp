using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Windows.UI.Text;

namespace TNYERP.Pages
{
    /// <summary>
    /// 项目产品左栏「单列分类树」的一行：一级业务分类或二级经营主项平铺成一条列表，
    /// 用缩进和字重区分层级，省掉并排两列的宽度。
    /// </summary>
    public sealed class NavRow
    {
        public bool IsCategory { get; set; }
        public long Id { get; set; }
        public string CategoryKey { get; set; } = "";
        public string Name { get; set; } = "";
        public int Count { get; set; }

        public string CountText => IsCategory ? Count + " 个主项" : Count + " 项";
        public double RowHeight => IsCategory ? 40 : 36;
        public Thickness RowPadding => new Thickness(IsCategory ? 12 : 30, 0, 2, 0);
        public FontWeight NameWeight => IsCategory ? FontWeights.SemiBold : FontWeights.Normal;
        public double NameSize => IsCategory ? 13 : 12;
        public Visibility TreeGlyphVisibility => IsCategory ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>ListViewItem 的无障碍名称取自此值，默认会是类名。</summary>
        public override string ToString() => (IsCategory ? "分类 " : "主项 ") + Name + "（" + CountText + "）";
    }
}