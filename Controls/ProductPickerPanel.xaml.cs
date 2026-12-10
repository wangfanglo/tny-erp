using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Controls
{
    /// <summary>
    /// 添加明细的项目选择面板：搜索 + 分类 + 多选表格，双击直接加入明细。
    /// 直接放在右侧抽屉里用（非模态），不再包 ContentDialog，所以不会挡住明细表。
    /// </summary>
    public sealed partial class ProductPickerPanel : UserControl
    {
        private const string DefaultHint =
            "单击行勾选，双击行直接加入（已勾选的行会一起加入）；也可以勾好多行再点底部「添加选中行」。面积 / 长度项目加入后仍可在明细行里改尺寸和数量。";

        private readonly List<ProductPickerRow> _allRows;
        private readonly ObservableCollection<ProductPickerRow> _visibleRows = new();
        private string _category = "";

        /// <summary>双击某一行时触发；参数是这次要加入的产品方案——已勾选的行 + 被双击这一行。</summary>
        public event EventHandler<List<V2ProductPlan>> AddRequested;

        public ProductPickerPanel(IEnumerable<V2ProductPlan> plans,
            Func<V2ProductPlan, AgreementPrice.Hit> resolveAgreement = null)
        {
            _allRows = (plans ?? Enumerable.Empty<V2ProductPlan>())
                .Where(p => p != null)
                .OrderBy(p => string.IsNullOrWhiteSpace(p.CategoryName) ? "未分类" : p.CategoryName)
                .ThenBy(p => p.Item ?? "")
                .ThenBy(p => p.Spec ?? "")
                .Select(p => new ProductPickerRow(p) { Agreement = resolveAgreement?.Invoke(p) })
                .ToList();

            InitializeComponent();

            ProductList.ItemsSource = _visibleRows;
            BuildCategoryBar();
            UpdateCategoryButtons();
            Loaded += (_, _) => SearchBox.Focus(FocusState.Programmatic);
            RefreshFilter();
        }

        /// <summary>离屏验收：直接按关键词筛一次（只动界面，不影响选择）。</summary>
        internal void ShotFilter(string query)
        {
            if (SearchBox == null) return;
            SearchBox.Text = query ?? "";
            RefreshFilter();
        }

        /// <summary>底部「添加选中行」按下时取勾选结果；没勾选就返回空并提示。</summary>
        public List<V2ProductPlan> SelectedPlans()
        {
            var selected = _allRows.Where(r => r.Checked == true).Select(r => r.Plan).ToList();
            if (selected.Count == 0)
            {
                HintText.Text = "还没有勾选经营项目。单击行勾选，或双击某一行直接加入。";
                HintText.Foreground = Brush("DangerBrush");
            }
            return selected;
        }

        private void BuildCategoryBar()
        {
            CategoryBar.Children.Clear();
            AddCategoryButton("全部", "");
            foreach (string category in _allRows
                         .Select(r => r.Category)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
                AddCategoryButton(category, category);
        }

        private void AddCategoryButton(string text, string category)
        {
            var button = new Button
            {
                Content = text,
                Tag = category,
                Height = 26,
                FontSize = 10.5,
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1)
            };
            button.Click += OnCategoryClick;
            CategoryBar.Children.Add(button);
        }

        private void OnCategoryClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;
            _category = button.Tag as string ?? "";
            UpdateCategoryButtons();
            RefreshFilter();
        }

        private void UpdateCategoryButtons()
        {
            foreach (var child in CategoryBar.Children)
            {
                if (child is not Button button) continue;
                bool selected = string.Equals(button.Tag as string ?? "", _category,
                    StringComparison.OrdinalIgnoreCase);
                button.Background = selected ? Brush("BrandSoftBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                button.BorderBrush = selected ? Brush("BrandBrush") : Brush("LineBrush");
                button.Foreground = selected ? Brush("BrandBrush") : Brush("Ink2Brush");
            }
        }

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            if (ProductList == null) return;
            RefreshFilter();
        }

        private void OnSearchQueryClick(object sender, RoutedEventArgs e) => RefreshFilter();

        /// <summary>全选 / 取消全选当前筛选结果（不影响被筛掉的行上面已勾的）。</summary>
        private void OnSelectAllClick(object sender, RoutedEventArgs e)
        {
            var visible = _visibleRows.ToList();
            if (visible.Count == 0) return;

            bool allChecked = visible.All(r => r.Checked == true);
            foreach (var row in visible) row.Checked = !allChecked;

            UpdateSelectionSummary();
        }

        private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            RefreshFilter();
        }

        private void RefreshFilter()
        {
            if (ProductList == null || _allRows == null) return;

            string query = (SearchBox?.Text ?? "").Trim();
            var rows = _allRows
                .Where(r => string.IsNullOrWhiteSpace(_category) || string.Equals(r.Category, _category, StringComparison.OrdinalIgnoreCase))
                .Where(r => ContainsAll(r.SearchHay, query))
                .ToList();

            _visibleRows.Clear();
            foreach (var row in rows) _visibleRows.Add(row);
            UpdateSelectionSummary();
        }

        private void OnRowCheckClick(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox box && box.DataContext is ProductPickerRow row)
                row.Checked = box.IsChecked == true;
            UpdateSelectionSummary();
        }

        private void OnRowTapped(object sender, TappedRoutedEventArgs e)
        {
            if (FromCheckBox(e.OriginalSource)) return;
            if (sender is not FrameworkElement { DataContext: ProductPickerRow row }) return;

            row.Checked = !(row.Checked == true);
            UpdateSelectionSummary();
            e.Handled = true;
        }

        private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (FromCheckBox(e.OriginalSource)) return;
            if (sender is not FrameworkElement { DataContext: ProductPickerRow row }) return;

            // 双击一行时，已经勾选的行要一起带走；这一行自己没勾选也补进列表，
            // 否则「勾了 3 行再双击第 4 行」会把前 3 行弄丢。
            var rows = _allRows.Where(r => r.Checked == true).ToList();
            if (!rows.Contains(row)) rows.Add(row);

            AddRequested?.Invoke(this, rows.Select(r => r.Plan).ToList());
        }

        private void UpdateSelectionSummary()
        {
            int count = _visibleRows.Count;
            int selected = _allRows.Count(r => r.Checked == true);
            RowsCountText.Text = selected > 0
                ? "共 " + count + " 个子项 · 已选 " + selected
                : "共 " + count + " 个子项";

            // 按钮跟着当前筛选结果变：全都勾上了就变成“取消全选”，没结果时不可点。
            bool allVisibleChecked = count > 0 && _visibleRows.All(r => r.Checked == true);
            SelectAllButton.IsEnabled = count > 0;
            SelectAllButton.Content = allVisibleChecked ? "取消全选" : "全选当前筛选";

            if (selected > 0)
            {
                HintText.Text = DefaultHint;
                HintText.Foreground = Brush("Ink3Brush");
            }
        }

        private static bool ContainsAll(string text, string query)
        {
            foreach (string token in (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if ((text ?? "").IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        private static bool FromCheckBox(object originalSource)
        {
            var node = originalSource as DependencyObject;
            while (node != null)
            {
                if (node is CheckBox) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        private static Brush Brush(string key) =>
            Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }
}