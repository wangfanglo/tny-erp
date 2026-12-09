using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;
using WinUI.TableView;

namespace TNYERP.Pages
{
    public sealed partial class PricingPage : Page
    {
        private List<PriceItem> _all = new();
        private PaneDragHandle _paneHandle;
        private string _category = "";
        private string _mainItem = "";
        private string _mainCategoryKey = "";
        private bool _categoriesCollapsed;
        private bool _loading;
        private bool _narrowAutoCollapsed;
        /// <summary>左栏以浮层形式盖在表格上（窄屏），而不是并排占宽。</summary>
        private bool _paneOverlay;
        private bool _applyingLayout;
        private double _lastPageWidth;
        private const double FullTableWidth = 1064;   // 8 列 1048 + 表头左内边距 16
        private const double DetailRailWidth = 304;
        private const double DetailRailMinShell = 1380;
        /// <summary>页面宽度低于此值时左栏改为浮层，不再挤压表格。</summary>
        private const double SidebarOverlayWidth = 1500;
        /// <summary>左栏展开时的固定宽度。</summary>
        private const double SidebarWidth = 248;

        private bool _suppressScope;
        private bool _applyingView;
        private bool _groupByCategory = true;
        private string _scopeSig = "";
        private List<SavedView> _views = new();

        private sealed class ScopeChoice
        {
            public string Key { get; set; } = "";
            public string Text { get; set; } = "";
        }

        private sealed class SavedView
        {
            public string Name { get; set; } = "";
            public string Category { get; set; } = "";
            public string MainItem { get; set; } = "";
            public string Status { get; set; } = "全部状态";
            public string Keyword { get; set; } = "";
        }

        private sealed class UnitChoice
        {
            public string Unit { get; set; } = "";
            public string Algorithm { get; set; } = "";
            public string Display { get; set; } = "";
            public bool InDictionary { get; set; }
        }

        private sealed class ParentChoice
        {
            public long Id { get; set; }
            public string CategoryKey { get; set; } = "";
            public string CategoryName { get; set; } = "";
            public string Name { get; set; } = "";
            public string Display { get; set; } = "";
        }

        public PricingPage()
        {
            this.InitializeComponent();

            ItemCatalog.Normalize(SampleData.Prices);
            _all = SampleData.Prices.ToList();

            _paneHandle = null;   // 左栏改为固定 248 宽的单列树，不再挂可拖动分隔条

            LoadViews();
            RefreshCategories();
            RefreshProducts();
            SyncSortable();
            // 筛选优先：分类/主项已进筛选条，左栏默认收起，需要浏览时再展开
            CollapseCategoryPane();
            PageRoot.SizeChanged += OnPageSizeChanged;
            TableRegion.SizeChanged += OnTableRegionSizeChanged;
            Loaded += OnPricingLoaded;
            ApplyResponsiveLayout();
        }

        private async void OnPricingLoaded(object sender, RoutedEventArgs e)
        {
            // 窗口先以窄尺寸创建、随后被拉宽时，Page.SizeChanged 可能早于尺寸落定；
            // 这里再补一次响应式判定，保证宽屏不会停在“一级已收起”的状态。
            await System.Threading.Tasks.Task.Delay(300);
            ApplyResponsiveLayout();
        }

        private static readonly string[] LowPriorityColumns = { "category" };

        /// <summary>
        /// 导入 Excel 产品：选文件 → 问同名怎么处理 → 逐行校验落库 → 报结果。
        /// 模板由安装包放到桌面「特能印帮助及导入模板」，也支持用户自己改过的表（列头认别名）。
        /// </summary>
        private async void OnImportProducts(object sender, RoutedEventArgs e)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop
            };
            picker.FileTypeFilter.Add(".xlsx");
            picker.FileTypeFilter.Add(".xls");
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowRef));

            Windows.Storage.StorageFile file;
            try
            {
                file = await picker.PickSingleFileAsync();
            }
            catch (Exception ex)
            {
                await ShowInfoDialog("打不开文件选择器", ex.Message);
                return;
            }
            if (file == null) return;

            var mode = new ContentDialog
            {
                Title = "导入 " + file.Name,
                Content = "表里已有的产品（主项 + 规格 + 单位相同）怎么处理？\n"
                          + "· 覆盖：用表里的价格和算法更新原产品\n"
                          + "· 只新增：已有的一律跳过，只加新行",
                PrimaryButtonText = "覆盖同规格",
                SecondaryButtonText = "只新增",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Secondary,
                XamlRoot = this.XamlRoot
            };
            var choice = await mode.ShowAsync();
            if (choice == ContentDialogResult.None) return;

            ProductImporter.Result result;
            try
            {
                result = ProductImporter.Import(file.Path, choice == ContentDialogResult.Primary);
            }
            catch (Exception ex)
            {
                await ShowInfoDialog("导入失败", ex.Message);
                return;
            }

            // 导入后回到「全部项目」，让用户直接看到刚进来的产品
            _category = "";
            _mainItem = "";
            _mainCategoryKey = "";
            RefreshCategories();
            RefreshProducts();

            await ShowImportResult(result);
        }

        private async Task ShowImportResult(ProductImporter.Result result)
        {
            var panel = new StackPanel { Spacing = 6, MaxWidth = 520 };

            panel.Children.Add(new TextBlock
            {
                Text = "新增 " + result.Added + " 条　更新 " + result.Updated + " 条　跳过 " + result.Skipped
                       + " 条　未导入 " + result.Errors.Count + " 条",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });

            if (result.NewCategories.Count > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "新建分类：" + string.Join("、", result.NewCategories),
                    FontSize = 12,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                    TextWrapping = TextWrapping.Wrap
                });
            }

            if (result.Errors.Count > 0)
            {
                var list = new StackPanel { Spacing = 3 };
                foreach (var err in result.Errors.Take(15))
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = err.Text,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarnBrush"]
                    });
                }
                if (result.Errors.Count > 15)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = "另有 " + (result.Errors.Count - 15) + " 条，改好表后再导一次即可。",
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
                    });
                }

                panel.Children.Add(new ScrollViewer
                {
                    Content = list,
                    MaxHeight = 240,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            else if (result.HasChanges)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "全部行都导入成功，开单弹窗现在就能选到这些产品。",
                    FontSize = 12,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                    TextWrapping = TextWrapping.Wrap
                });
            }

            await new ContentDialog
            {
                Title = result.HasChanges || result.Errors.Count == 0 ? "导入完成" : "没有导入任何产品",
                Content = panel,
                CloseButtonText = "知道了",
                XamlRoot = this.XamlRoot
            }.ShowAsync();
        }

        private async Task ShowInfoDialog(string title, string content)
        {
            await new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "知道了",
                XamlRoot = this.XamlRoot
            }.ShowAsync();
        }

        private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        private void OnTableRegionSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        /// <summary>按表头文字取列：x:Name 在 TableView.Columns 里不可靠，运行期常为 null。</summary>
        private TableViewColumn FindColumn(string header)
        {
            if (ProductTable?.Columns == null) return null;
            return ProductTable.Columns
                .FirstOrDefault(c => c != null && string.Equals(c.Header as string, header, StringComparison.Ordinal));
        }

        private void ApplyResponsiveLayout()
        {
            if (_applyingLayout || PageRoot == null || PricingShell == null || TableRegion == null) return;
            _applyingLayout = true;
            try
            {
                double pageWidth = PageRoot.ActualWidth;
                // 左栏刚切换过显隐时 PricingShell 还没重新测量，用分栏总宽反推，避免读到 0
                double splitWidth = ProductSplitGrid.ActualWidth;
                bool paneInFlow = !_categoriesCollapsed && !_paneOverlay;
                double shellWidth = splitWidth > 0
                    ? splitWidth - (paneInFlow ? SidebarWidth + 12 : 0)
                    : PricingShell.ActualWidth;
                if (pageWidth <= 0 || shellWidth <= 0) return;

                bool narrow = pageWidth < 1500;
                bool wasWide = _lastPageWidth >= 1500;
                if (narrow && !_categoriesCollapsed && (_lastPageWidth <= 0 || wasWide))
                {
                    _narrowAutoCollapsed = true;
                    CollapseCategoryPane();
                    shellWidth = splitWidth > 0 ? splitWidth : shellWidth;
                }
                else if (!narrow && _narrowAutoCollapsed && _categoriesCollapsed)
                {
                    _narrowAutoCollapsed = false;
                    ExpandCategoryPane();
                    shellWidth = splitWidth > 0 ? splitWidth - SidebarWidth - 12 : shellWidth;
                }
                _lastPageWidth = pageWidth;

                FilterHint.Visibility = pageWidth < 1600 ? Visibility.Collapsed : Visibility.Visible;

                // 宽屏给右侧详情栏，窄屏收起；表格宽度不足以放满 8 列时隐去“业务分类”
                bool showRail = shellWidth >= DetailRailMinShell;
                DetailRail.Visibility = showRail ? Visibility.Visible : Visibility.Collapsed;
                DetailRail.Width = DetailRailWidth;

                double tableWidth = TableRegion.ActualWidth;
                if (tableWidth <= 0)
                    tableWidth = shellWidth - (showRail ? DetailRailWidth : 0);
                if (tableWidth > 0 && ProductTable != null)
                {
                    var categoryColumn = FindColumn("业务分类");
                    if (categoryColumn != null)
                    {
                        categoryColumn.Visibility = tableWidth < FullTableWidth
                            ? Visibility.Collapsed
                            : Visibility.Visible;
                    }

                    // 列宽统一交给全局 TableAutoFit（内容驱动三段策略：固有宽度 → 富余按权重分配 → 溢出按优先级收缩），
                    // 这里只保留页面级的「窄屏隐藏业务分类」，不再自己算列宽。
                }
            }
            finally
            {
                _applyingLayout = false;
            }
        }

        private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RefreshProducts();

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => RefreshProducts();

        /// <summary>左栏单列树的选中：分类行 = 该分类全部产品，主项行 = 该主项下的产品。</summary>
        private void OnNavChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            if (NavTree.SelectedItem is NavRow row && row.Name.Length > 0)
            {
                _category = row.CategoryKey ?? "";
                if (row.IsCategory)
                {
                    _mainItem = "";
                    _mainCategoryKey = "";
                }
                else
                {
                    _mainItem = row.Name;
                    _mainCategoryKey = row.CategoryKey ?? "";
                }
            }
            else
            {
                _category = "";
                _mainItem = "";
                _mainCategoryKey = "";
            }
            ApplyScopeVisuals();
            UpdateNavButtons();
            RefreshProducts();
            // 窄屏下左栏是浮层，选完就收起来，把宽度让回表格
            if (!_categoriesCollapsed && ActualWidth < SidebarOverlayWidth) CollapseCategoryPane();
        }

        private void OnSelectAllCategories(object sender, RoutedEventArgs e)
        {
            _category = "";
            _mainItem = "";
            _mainCategoryKey = "";
            _loading = true;
            NavTree.SelectedIndex = -1;
            _loading = false;
            ApplyScopeVisuals();
            UpdateNavButtons();
            RefreshProducts();
        }

        private void OnViewScopeCategory(object sender, RoutedEventArgs e)
        {
            if (_mainCategoryKey.Length == 0) return;
            SetCategoryScope(_mainCategoryKey, keepMainItem: true);
        }

        private void SetCategoryScope(string categoryKey, bool keepMainItem)
        {
            _category = categoryKey ?? "";
            if (!keepMainItem)
            {
                _mainItem = "";
                _mainCategoryKey = "";
            }
            RefreshCategories();
            RefreshProducts();
        }

        /// <summary>重建左栏单列树：一级分类 + 其下二级主项平铺，用缩进区分层级。</summary>
        private void RefreshCategories()
        {
            var categories = ProductTreeStore.Categories(SampleData.Prices).ToList();
            var rows = new List<NavRow>();
            int mainTotal = 0;
            foreach (var category in categories)
            {
                rows.Add(new NavRow
                {
                    IsCategory = true,
                    CategoryKey = category.Key,
                    Name = category.Name,
                    Count = category.MainCount
                });
                foreach (var main in ProductTreeStore.MainItems(category.Key, SampleData.Prices))
                {
                    mainTotal++;
                    rows.Add(new NavRow
                    {
                        IsCategory = false,
                        CategoryKey = category.Key,
                        Id = main.Id,
                        Name = main.Name,
                        Count = main.Count
                    });
                }
            }

            _loading = true;
            NavTree.ItemsSource = rows;
            int index = rows.FindIndex(r => r.IsCategory
                ? (_mainItem.Length == 0 && string.Equals(r.CategoryKey, _category, StringComparison.OrdinalIgnoreCase))
                : (string.Equals(r.Name, _mainItem, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(r.CategoryKey, _mainCategoryKey, StringComparison.OrdinalIgnoreCase)));
            if (index < 0)
            {
                NavTree.SelectedIndex = -1;
                // 选中的主项已被删掉时，回落到“全部项目”
                if (_mainItem.Length > 0 && !rows.Any(r => !r.IsCategory
                        && string.Equals(r.Name, _mainItem, StringComparison.OrdinalIgnoreCase)))
                {
                    _mainItem = "";
                    _mainCategoryKey = "";
                }
            }
            else
            {
                NavTree.SelectedIndex = index;
            }
            _loading = false;

            CategoryNavCount.Text = categories.Count + " 类 · " + mainTotal + " 个主项";
            AllCategoryCountText.Text = mainTotal + " 个主项";
            ApplyScopeVisuals();
            UpdateNavButtons();
        }

        private void UpdateNavButtons()
        {
            MoveProductButton.IsEnabled = SelectedProduct() != null;
        }

        private void ApplyScopeVisuals()
        {
            var soft = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BrandSoftBrush"];
            var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            AllCategoriesButton.Background = _category.Length == 0 ? soft : clear;
            ViewScopeButton.Visibility = _category.Length == 0 && _mainItem.Length > 0
                                        && _mainCategoryKey.Length > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            ViewScopeButton.Content = _mainCategoryKey.Length > 0
                ? "查看「" + ProductTreeStore.CategoryName(_mainCategoryKey) + "」"
                : "查看该分类";
        }

        /// <summary>表内分组：按分类树顺序 → 主项顺序 → 规格 → 编码排列，并给每组首行打标记，续行分类 / 主项留空。</summary>
        private void ApplyGrouping(List<PriceItem> rows)
        {
            foreach (var row in rows)
            {
                row.ShowCategory = true;
                row.ShowItem = true;
            }

            if (!_groupByCategory || rows.Count == 0) return;

            // 用分类树的既有顺序，而不是分类名的 Unicode 排序，避免每次进页顺序都“跳”
            var categoryRank = new Dictionary<string, int>(StringComparer.Ordinal);
            var itemRank = new Dictionary<string, int>(StringComparer.Ordinal);
            int ci = 0;
            foreach (var category in ProductTreeStore.Categories(SampleData.Prices))
            {
                if (!categoryRank.ContainsKey(category.Key)) categoryRank[category.Key] = ci++;
                int ii = 0;
                foreach (var main in ProductTreeStore.MainItems(category.Key, SampleData.Prices))
                {
                    string key = category.Key + "\u001F" + main.Name;
                    if (!itemRank.ContainsKey(key)) itemRank[key] = ii++;
                }
            }

            int Rank(Dictionary<string, int> map, string key)
                => key != null && map.TryGetValue(key, out int v) ? v : int.MaxValue;

            rows.Sort((a, b) =>
            {
                int c = Rank(categoryRank, a.CategoryKey).CompareTo(Rank(categoryRank, b.CategoryKey));
                if (c != 0) return c;
                c = Rank(itemRank, (a.CategoryKey ?? "") + "\u001F" + (a.Item ?? ""))
                    .CompareTo(Rank(itemRank, (b.CategoryKey ?? "") + "\u001F" + (b.Item ?? "")));
                if (c != 0) return c;
                c = string.Compare(a.Spec ?? "", b.Spec ?? "", StringComparison.Ordinal);
                if (c != 0) return c;
                return string.Compare(a.Code ?? "", b.Code ?? "", StringComparison.Ordinal);
            });

            for (int i = 1; i < rows.Count; i++)
            {
                // 分类 / 主项每行都显示：以前同组续行留空，被当成“一级/二级挂载丢了”。
                // 分组只体现在排序上（同分类、同主项相邻），不再靠留空表达。
                var cur = rows[i];
                cur.ShowCategory = true;
                cur.ShowItem = true;
            }
        }

        /// <summary>分组显示时关掉列头排序：按价格等排序会把同一分类的行打散，合并效果就乱了。</summary>
        private void SyncSortable()
        {
            if (ProductTable?.Columns == null) return;
            foreach (var column in ProductTable.Columns)
                if (column != null) column.CanSort = !_groupByCategory;
        }

        private void OnGroupToggle(object sender, RoutedEventArgs e)
        {
            _groupByCategory = GroupToggle.IsChecked == true;
            SyncSortable();
            RefreshProducts();
        }

        private void RefreshProducts()
        {
            if (ProductTable == null) return;

            SyncScopeCombos();

            string kw = (ProductSearch?.Text ?? string.Empty).Trim();
            string status = "全部状态";
            if (StatusBox?.SelectedItem is ComboBoxItem item)
                status = item.Content as string ?? "全部状态";

            var rows = SampleData.Prices.Where(p =>
                    (_category.Length == 0 || p.CategoryKey == _category) &&
                    (_mainItem.Length == 0 || (string.Equals(p.Item, _mainItem, StringComparison.OrdinalIgnoreCase)
                                               && (_mainCategoryKey.Length == 0 || p.CategoryKey == _mainCategoryKey))) &&
                    (status == "全部状态" || (status == "启用" ? p.Enabled : !p.Enabled)) &&
                    (kw.Length == 0 || p.Code.Contains(kw) || p.Item.Contains(kw) ||
                     p.Spec.Contains(kw) || p.CategoryName.Contains(kw)))
                .ToList();

            ApplyGrouping(rows);
            ProductTable.ItemsSource = rows;

            int specCount = rows
                .Select(p => ((p.CategoryKey ?? "") + "|" + (p.Item ?? "") + "|" + (p.Spec ?? "")).ToLowerInvariant())
                .Distinct()
                .Count();
            CategoryCount.Text = rows.Count + " 条价格（" + specCount + " 个规格） · 启用 "
                                 + rows.Count(r => r.Enabled) + " 条";
            EmptyStatePanel.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            RefreshBreadcrumb();
            RefreshFilterChips(kw, status);

            if (rows.Count > 0)
            {
                bool keep = ProductTable.SelectedItem is PriceItem current && rows.Contains(current);
                if (!keep)
                {
                    ProductTable.SelectedIndex = 0;
                }
            }
            else
            {
                ProductTable.SelectedIndex = -1;
            }
            RefreshSelectionState();
        }

        private void RefreshBreadcrumb()
        {
            BreadcrumbHost.Children.Clear();

            string ownerKey = _mainItem.Length > 0 ? _mainCategoryKey : _category;
            bool atRoot = _category.Length == 0 && _mainItem.Length == 0;
            AddBreadcrumb("全部项目", atRoot, () =>
            {
                _category = "";
                _mainItem = "";
                _mainCategoryKey = "";
                RefreshCategories();
                RefreshProducts();
            });

            if (ownerKey.Length > 0)
            {
                AddBreadcrumbSeparator();
                bool currentCategory = string.Equals(_category, ownerKey, StringComparison.OrdinalIgnoreCase)
                                       && _mainItem.Length == 0;
                string categoryName = ProductTreeStore.CategoryName(ownerKey);
                AddBreadcrumb(categoryName, currentCategory, () => SetCategoryScope(ownerKey, keepMainItem: false));
            }

            if (_mainItem.Length > 0)
            {
                AddBreadcrumbSeparator();
                AddBreadcrumb(_mainItem, current: true, click: null);
            }
        }

        private void AddBreadcrumb(string text, bool current, Action click)
        {
            if (current || click == null)
            {
                BreadcrumbHost.Children.Add(new TextBlock
                {
                    Text = text,
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["InkBrush"],
                    VerticalAlignment = VerticalAlignment.Center
                });
                return;
            }

            var link = new HyperlinkButton
            {
                Content = text,
                Padding = new Thickness(0),
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BrandBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            link.Click += (_, _) => click();
            BreadcrumbHost.Children.Add(link);
        }

        private void AddBreadcrumbSeparator()
        {
            BreadcrumbHost.Children.Add(new TextBlock
            {
                Text = "›",
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0, 1, 0)
            });
        }

        private void RefreshFilterChips(string keyword, string status)
        {
            FilterChipHost.Children.Clear();

            if (keyword.Length > 0)
            {
                FilterChipHost.Children.Add(FilterChip("搜索：" + keyword, () =>
                {
                    ProductSearch.Text = "";
                }));
            }
            if (status != "全部状态")
            {
                FilterChipHost.Children.Add(FilterChip("状态：" + status, () =>
                {
                    StatusBox.SelectedIndex = 0;
                }));
            }
            if (_category.Length > 0)
            {
                FilterChipHost.Children.Add(FilterChip("分类：" + ProductTreeStore.CategoryName(_category), () =>
                {
                    if (CategoryFilter != null) CategoryFilter.SelectedIndex = 0;
                }));
            }
            if (_mainItem.Length > 0)
            {
                FilterChipHost.Children.Add(FilterChip("主项：" + _mainItem, () =>
                {
                    if (MainItemFilter != null) MainItemFilter.SelectedIndex = 0;
                }));
            }

            FilterChipHost.Visibility = FilterChipHost.Children.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            int filterCount = (keyword.Length > 0 ? 1 : 0)
                              + (status != "全部状态" ? 1 : 0)
                              + (_category.Length > 0 ? 1 : 0)
                              + (_mainItem.Length > 0 ? 1 : 0);
            FilterBadge.Visibility = filterCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            FilterBadgeText.Text = "筛选 " + filterCount;
        }

        private static Button FilterChip(string text, Action remove)
        {
            var chip = new Button
            {
                Content = text + "  ×",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarnSoftBrush"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarnBrush"]
            };
            chip.Click += (_, _) => remove();
            return chip;
        }

        private void OnClearFilters(object sender, RoutedEventArgs e)
        {
            _applyingView = true;
            try
            {
                _category = "";
                _mainItem = "";
                _mainCategoryKey = "";
                ProductSearch.Text = "";
                StatusBox.SelectedIndex = 0;
                ViewButton.Content = "视图";
                _loading = true;
                try { RefreshCategories(); } finally { _loading = false; }
                RefreshProducts();
            }
            finally
            {
                _applyingView = false;
            }
        }

        private void OnProductSelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSelectionState();

        private PriceItem SelectedProduct() => ProductTable?.SelectedItem as PriceItem;

        /// <summary>跳到协议价页，并把当前产品预选进「添加协议价」表单。</summary>
        private void OnOpenProjectAgreement(object sender, RoutedEventArgs e)
        {
            var p = SelectedProduct();
            if (p == null) return;
            (App.MainWindowRef as MainWindow)?.GoToAgreements(product: p.Item);
        }

        private void RefreshSelectionState()
        {
            bool selected = SelectedProduct() != null;
            DeleteProductButton.IsEnabled = selected;
            MoveProductButton.IsEnabled = selected;
            RefreshDetail();
        }

        /// <summary>右侧详情栏：跟随选中行刷新，空选中时显示提示。</summary>
        private void RefreshDetail()
        {
            if (DetBody == null) return;

            var p = SelectedProduct();
            if (p == null)
            {
                DetBody.Visibility = Visibility.Collapsed;
                DetEmpty.Visibility = Visibility.Visible;
                DetSubtitle.Text = "未选择";
                return;
            }

            DetEmpty.Visibility = Visibility.Collapsed;
            DetBody.Visibility = Visibility.Visible;
            DetSubtitle.Text = p.Code + " · " + p.EnabledText + " · " + p.UnitText;

            DetCode.Text = p.Code ?? "";
            DetCategory.Text = string.IsNullOrWhiteSpace(p.CategoryName)
                ? ProductTreeStore.CategoryName(p.CategoryKey)
                : p.CategoryName;
            DetItem.Text = string.IsNullOrWhiteSpace(p.Item) ? "—" : p.Item;
            DetSpec.Text = string.IsNullOrWhiteSpace(p.Spec) ? "—" : p.Spec;
            DetUnit.Text = p.UnitText;
            DetMeasure.Text = string.IsNullOrWhiteSpace(p.Measure) ? "—" : p.Measure;
            DetFormula.Text = p.FormulaText;
            DetPrice.Text = p.PriceText;
            DetMinPrice.Text = p.MinPriceText;
            DetStatus.Text = p.Enabled ? "启用（开单可取价）" : "停用（开单不可取）";
        }

        // ---------------------------------------------------------------- 筛选条

        /// <summary>把业务分类 / 经营主项灌进筛选条，并回填当前选中；分类变化时主项列表随之联动。</summary>
        private void SyncScopeCombos()
        {
            if (CategoryFilter == null || MainItemFilter == null) return;

            string sig = _category + "|" + _mainCategoryKey + "|" + _mainItem;
            if (sig == _scopeSig) return;
            _scopeSig = sig;

            _suppressScope = true;
            try
            {
                var cats = new List<ScopeChoice> { new ScopeChoice { Key = "", Text = "全部业务分类" } };
                cats.AddRange(ItemCatalog.Categories(SampleData.Prices)
                    .Select(c => new ScopeChoice { Key = c.Key ?? "", Text = c.Name ?? c.Key ?? "" }));

                CategoryFilter.ItemsSource = cats;
                int catIndex = cats.FindIndex(c => string.Equals(c.Key, _category, StringComparison.OrdinalIgnoreCase));
                CategoryFilter.SelectedIndex = catIndex < 0 ? 0 : catIndex;

                var mains = new List<ScopeChoice> { new ScopeChoice { Key = "", Text = "全部经营主项" } };
                var source = _category.Length == 0
                    ? ProductTreeStore.AllMainItems(SampleData.Prices)
                    : ProductTreeStore.MainItems(_category, SampleData.Prices);

                foreach (var m in source.Where(x => !string.IsNullOrWhiteSpace(x.Name)))
                {
                    bool crossCategory = _category.Length == 0;
                    mains.Add(new ScopeChoice
                    {
                        Key = (m.CategoryKey ?? "") + "\u001F" + (m.Name ?? ""),
                        Text = crossCategory
                            ? ProductTreeStore.CategoryName(m.CategoryKey ?? "") + " › " + m.Name
                            : m.Name
                    });
                }

                MainItemFilter.ItemsSource = mains;
                string current = (_mainCategoryKey ?? "") + "\u001F" + (_mainItem ?? "");
                int mainIndex = mains.FindIndex(m => string.Equals(m.Key, current, StringComparison.OrdinalIgnoreCase));
                MainItemFilter.SelectedIndex = mainIndex < 0 ? 0 : mainIndex;
            }
            finally
            {
                _suppressScope = false;
            }
        }

        private void OnScopeFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressScope || _loading || _applyingView) return;

            _category = (CategoryFilter?.SelectedItem as ScopeChoice)?.Key ?? "";
            string mainKey = (MainItemFilter?.SelectedItem as ScopeChoice)?.Key ?? "";
            if (mainKey.Length == 0)
            {
                _mainItem = "";
                _mainCategoryKey = "";
            }
            else
            {
                int split = mainKey.IndexOf('\u001F');
                _mainCategoryKey = split < 0 ? "" : mainKey.Substring(0, split);
                _mainItem = split < 0 ? mainKey : mainKey.Substring(split + 1);
            }

            _loading = true;
            try
            {
                RefreshCategories();   // 同步左栏列表选中与计数
            }
            finally
            {
                _loading = false;
            }
            RefreshProducts();
        }

        // ---------------------------------------------------------------- 常用视图

        private static string ViewsPath => Path.Combine(AppPaths.ConfigDir, "views.json");

        private void LoadViews()
        {
            try
            {
                if (File.Exists(ViewsPath))
                    _views = JsonSerializer.Deserialize<List<SavedView>>(File.ReadAllText(ViewsPath)) ?? new List<SavedView>();
            }
            catch
            {
                _views = new List<SavedView>();
            }
            BuildViewMenu();
        }

        private void BuildViewMenu()
        {
            if (ViewButton?.Flyout is not MenuFlyout menu) return;

            menu.Items.Clear();

            var standard = new MenuFlyoutItem { Text = "标准视图（全部项目）" };
            standard.Click += (_, _) => ApplyView(null);
            menu.Items.Add(standard);

            if (_views.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                foreach (var view in _views.ToList())
                {
                    var captured = view;
                    var mi = new MenuFlyoutItem { Text = captured.Name };
                    mi.Click += (_, _) => ApplyView(captured);
                    menu.Items.Add(mi);
                }
            }

            menu.Items.Add(new MenuFlyoutSeparator());
            var save = new MenuFlyoutItem { Text = "另存当前筛选…" };
            save.Click += async (_, _) => await SaveCurrentViewAsync();
            menu.Items.Add(save);
        }

        private string CurrentStatus()
        {
            if (StatusBox?.SelectedItem is ComboBoxItem item)
                return item.Content as string ?? "全部状态";
            return "全部状态";
        }

        private void ApplyView(SavedView view)
        {
            _applyingView = true;
            try
            {
                _category = view?.Category ?? "";
                _mainItem = view?.MainItem ?? "";
                _mainCategoryKey = "";

                if (_mainItem.Length > 0)
                {
                    var hit = ProductTreeStore.AllMainItems(SampleData.Prices).FirstOrDefault(m =>
                        string.Equals(m.Name, _mainItem, StringComparison.OrdinalIgnoreCase)
                        && (_category.Length == 0 || string.Equals(m.CategoryKey, _category, StringComparison.OrdinalIgnoreCase)));
                    if (hit != null)
                    {
                        _mainCategoryKey = hit.CategoryKey ?? "";
                        if (_category.Length == 0) _category = _mainCategoryKey;
                    }
                }

                ProductSearch.Text = view?.Keyword ?? "";

                string status = view?.Status ?? "全部状态";
                StatusBox.SelectedIndex = status switch
                {
                    "启用" => 1,
                    "停用" => 2,
                    _ => 0
                };

                _loading = true;
                try { RefreshCategories(); } finally { _loading = false; }

                ViewButton.Content = string.IsNullOrWhiteSpace(view?.Name) ? "视图" : view.Name;
                RefreshProducts();
            }
            finally
            {
                _applyingView = false;
            }
        }

        private async Task SaveCurrentViewAsync()
        {
            string name = await ShowTextDialog("另存为常用视图", "视图名称 *", "如：彩色复印 A4 / 名片彩印",
                value => _views.Any(v => string.Equals(v.Name, value.Trim(), StringComparison.OrdinalIgnoreCase))
                    ? "已有同名视图，请换个名字"
                    : null);
            if (string.IsNullOrWhiteSpace(name)) return;

            _views.Add(new SavedView
            {
                Name = name.Trim(),
                Category = _category,
                MainItem = _mainItem,
                Status = CurrentStatus(),
                Keyword = ProductSearch?.Text ?? ""
            });

            try
            {
                Directory.CreateDirectory(AppPaths.ConfigDir);
                File.WriteAllText(ViewsPath, JsonSerializer.Serialize(_views,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                await Info("常用视图没能写入本地配置，本次仅在当前窗口有效。");
            }

            BuildViewMenu();
            ViewButton.Content = name.Trim();
        }

        private async void OnAddCategory(object sender, RoutedEventArgs e)
        {
            string name = await ShowTextDialog("新增业务分类", "业务分类名称 *", "如：数码快印 / 标识标牌",
                value =>
                {
                    if (value.Length == 0) return "分类名称不能为空。";
                    if (value.Length > 24) return "分类名称请控制在 24 个字以内。";
                    if (ProductTreeStore.CategoryExists(value)) return "已存在同名业务分类。";
                    return null;
                });
            if (name == null) return;

            string key = ProductTreeStore.AddCategory(name, "自定义分类");
            if (key == null) return;
            _category = key;
            _mainItem = "";
            _mainCategoryKey = "";
            Audit.Log("项目产品", "新增业务分类", name, "一级分类");
            RefreshCategories();
            RefreshProducts();
        }

        /// <summary>树节点行尾 ⋯：按行类型给出「重命名 / 在此新建主项 / 删除」。</summary>
        private void OnNavMenu(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not NavRow row) return;
            var host = sender as FrameworkElement;
            var flyout = new MenuFlyout();

            var rename = new MenuFlyoutItem { Text = row.IsCategory ? "重命名分类" : "重命名主项" };
            rename.Click += async (_, __) => await RenameNavAsync(row);
            flyout.Items.Add(rename);

            if (row.IsCategory)
            {
                var add = new MenuFlyoutItem { Text = "在此新建主项" };
                add.Click += async (_, __) => await AddMainItemAsync(row.CategoryKey);
                flyout.Items.Add(add);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            var remove = new MenuFlyoutItem { Text = row.IsCategory ? "删除分类" : "删除主项" };
            remove.Click += async (_, __) => await DeleteNavAsync(row);
            flyout.Items.Add(remove);

            flyout.ShowAt(host);
        }

        private async System.Threading.Tasks.Task RenameNavAsync(NavRow row)
        {
            if (row.IsCategory)
            {
                string typed = await ShowTextDialog("重命名业务分类", "业务分类名称 *", "输入新的分类名称", value =>
                {
                    if (value.Length == 0) return "分类名称不能为空。";
                    if (value.Length > 24) return "分类名称请控制在 24 个字以内。";
                    if (!string.Equals(value, row.Name, StringComparison.OrdinalIgnoreCase)
                        && ProductTreeStore.CategoryExists(value)) return "已存在同名业务分类。";
                    return null;
                }, row.Name);
                if (typed == null || string.Equals(typed, row.Name, StringComparison.Ordinal)) return;

                if (!ProductTreeStore.RenameCategory(row.CategoryKey, typed))
                {
                    await Info("重命名失败：分类名可能重复，或数据库写入失败。");
                    return;
                }
                // 价目行上冗余的分类名同步到内存，避免表格里还显示旧名
                foreach (var price in SampleData.Prices.Where(p => p.CategoryKey == row.CategoryKey))
                    price.CategoryName = typed;
                Audit.Log("项目产品", "重命名业务分类", row.Name, typed);
                RefreshCategories();
                RefreshProducts();
                return;
            }

            if (row.Id <= 0)
            {
                await Info("该主项是从价目行自动带出的，没有独立记录，无法直接重命名。请先在产品的「编辑 / 移动」里调整归属。");
                return;
            }

            string renamed = await ShowTextDialog("重命名经营主项", "经营主项名称 *", "输入新的主项名称", value =>
            {
                if (value.Length == 0) return "名称不能为空。";
                if (value.Length > 30) return "名称请控制在 30 个字以内。";
                if (!string.Equals(value, row.Name, StringComparison.OrdinalIgnoreCase)
                    && ProductTreeStore.MainItems(row.CategoryKey, SampleData.Prices)
                        .Any(x => string.Equals(x.Name, value, StringComparison.OrdinalIgnoreCase)))
                    return "该分类下已存在同名主项。";
                return null;
            }, row.Name);
            if (renamed == null || string.Equals(renamed, row.Name, StringComparison.Ordinal)) return;

            if (!ProductTreeStore.RenameMainItem(row.Id, renamed))
            {
                await Info("重命名失败，请稍后重试。");
                return;
            }
            foreach (var price in SampleData.Prices.Where(p => p.CategoryKey == row.CategoryKey
                         && string.Equals(p.Item, row.Name, StringComparison.OrdinalIgnoreCase)))
            {
                price.Item = renamed;
                price.MainItemId = row.Id;
            }
            _mainItem = renamed;
            _mainCategoryKey = row.CategoryKey;
            Audit.Log("项目产品", "重命名经营主项", row.Name, renamed);
            RefreshCategories();
            RefreshProducts();
        }

        /// <summary>⋯ 菜单里的删除：分类 / 主项共用一套校验与确认。</summary>
        private async System.Threading.Tasks.Task DeleteNavAsync(NavRow row)
        {
            NavRow target = row;
            NavTree.SelectedItem = row;   // 复用既有删除实现：它按当前选中行取上下文
            if (target.IsCategory) OnDeleteCategory(null, null);
            else OnDeleteMainItem(null, null);
            await System.Threading.Tasks.Task.CompletedTask;
        }

        private async void OnDeleteCategory(object sender, RoutedEventArgs e)
        {
            if (NavTree.SelectedItem is not NavRow row || !row.IsCategory)
            {
                await Info("请先在左侧分类树里选中一个业务分类。");
                return;
            }
            string categoryName = row.Name;
            string categoryKey = row.CategoryKey;
            if (ProductTreeStore.CategoryHasChildren(categoryKey, SampleData.Prices))
            {
                await Info("该业务分类下还有经营主项或项目产品，不能删除。请先清空下级内容。");
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "删除业务分类",
                Content = "确认删除「" + categoryName + "」？该分类下当前没有下级内容，删除后不可恢复。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            if (!ProductTreeStore.RemoveCategory(categoryKey)) return;
            Audit.Log("项目产品", "删除业务分类", categoryName, "一级分类无下级内容");
            _category = "";
            _mainItem = "";
            _mainCategoryKey = "";
            RefreshCategories();
            RefreshProducts();
        }

        /// <summary>新增二级主项；forcedCategoryKey 非空时（分类行 ⋯ 菜单进入）直接锁定该上级。</summary>
        private async System.Threading.Tasks.Task AddMainItemAsync(string forcedCategoryKey)
        {
            var categories = ItemCatalog.Categories(SampleData.Prices)
                .Where(x => x.Key.Length > 0).ToList();
            if (categories.Count == 0)
            {
                await Info("当前没有可用的业务分类，请先新增一级业务分类。");
                return;
            }

            // 从某个一级业务分类进入时，二级直接继承该上级，不再让用户二次选择；
            // 只有在“全部项目”视图里才放开上级下拉，允许指定归属。
            string inheritedKey = !string.IsNullOrWhiteSpace(forcedCategoryKey)
                ? forcedCategoryKey
                : (_category.Length > 0
                    ? _category
                    : (_mainCategoryKey.Length > 0 ? _mainCategoryKey : ""));
            bool parentLocked = !string.IsNullOrWhiteSpace(forcedCategoryKey) || _category.Length > 0;
            int parentIndex = categories.FindIndex(x => x.Key == inheritedKey);
            if (parentIndex < 0) parentIndex = 0;

            var parentBox = new ComboBox
            {
                Header = "所属上级（一级业务分类）*",
                ItemsSource = categories,
                DisplayMemberPath = "Name",
                SelectedIndex = parentIndex,
                IsEnabled = !parentLocked,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var nameBox = new TextBox
            {
                Header = "新增二级名称 *",
                PlaceholderText = "如：彩色复印 / 写真喷绘",
                MaxLength = 30,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var errorText = new TextBlock
            {
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC9, 0x3B, 0x36)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Put(grid, parentBox, 0, 0);
            Put(grid, nameBox, 0, 1);

            string lockedName = (parentBox.SelectedItem as ProductCategory)?.Name ?? "";
            var hint = new TextBlock
            {
                Text = parentLocked
                    ? "二级分类将继承当前上级「" + lockedName + "」；新增后自动归入该业务分类。"
                    : "从“全部项目”新增时可指定上级；保存后二级自动继承该上级所属。",
                FontSize = 11,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x6C, 0x86)),
                TextWrapping = TextWrapping.Wrap
            };

            var body = new StackPanel { Width = 620, Spacing = 10 };
            body.Children.Add(grid);
            body.Children.Add(hint);
            body.Children.Add(errorText);

            var dialog = new ContentDialog
            {
                Title = "新增二级经营主项",
                Content = body,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            string categoryKey = "";
            string name = "";
            dialog.PrimaryButtonClick += (s, args) =>
            {
                var parent = parentBox.SelectedItem as ProductCategory;
                categoryKey = parent?.Key ?? "";
                name = (nameBox.Text ?? "").Trim();

                if (categoryKey.Length == 0)
                {
                    errorText.Text = "请选择所属上级业务分类。";
                    args.Cancel = true; return;
                }
                if (name.Length == 0)
                {
                    errorText.Text = "新增二级名称不能为空。";
                    args.Cancel = true; return;
                }
                if (name.Length > 30)
                {
                    errorText.Text = "新增二级名称请控制在 30 个字以内。";
                    args.Cancel = true; return;
                }
                var exists = ProductTreeStore.MainItems(categoryKey, SampleData.Prices)
                    .Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (exists)
                {
                    errorText.Text = "当前所属上级下已存在同名二级经营主项。";
                    args.Cancel = true; return;
                }
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (!ProductTreeStore.AddMainItem(categoryKey, name))
            {
                await Info("新增二级经营主项失败，请确认上级分类与名称后重试。");
                return;
            }

            _category = categoryKey;
            _mainItem = name;
            _mainCategoryKey = categoryKey;
            Audit.Log("项目产品", "新增经营主项", ProductTreeStore.CategoryName(categoryKey), name);
            RefreshCategories();
            RefreshProducts();
        }

        private async void OnDeleteMainItem(object sender, RoutedEventArgs e)
        {
            if (NavTree.SelectedItem is not NavRow row || row.IsCategory)
            {
                await Info("请先在左侧分类树里选中一个经营主项。");
                return;
            }
            string mainName = row.Name;
            string mainCategoryKey = row.CategoryKey;
            if (ProductTreeStore.MainItemHasChildren(mainCategoryKey, mainName, SampleData.Prices))
            {
                await Info("该经营主项下还有子项 / 项目产品，不能删除。请先清空下级内容。");
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "删除经营主项",
                Content = "确认删除「" + mainName + "」？该主项下当前没有子项，删除后不可恢复。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            if (!ProductTreeStore.RemoveMainItem(mainCategoryKey, mainName)) return;
            Audit.Log("项目产品", "删除经营主项", ProductTreeStore.CategoryName(mainCategoryKey), mainName);
            _mainItem = "";
            _mainCategoryKey = "";
            RefreshCategories();
            RefreshProducts();
        }

        private void OnToggleCategoryPane(object sender, RoutedEventArgs e)
        {
            if (_categoriesCollapsed) ExpandCategoryPane();
            else CollapseCategoryPane();
        }

        private void CollapseCategoryPane()
        {
            var first = ProductSplitGrid.ColumnDefinitions[0];
            var second = ProductSplitGrid.ColumnDefinitions[1];

            _categoriesCollapsed = true;
            _paneOverlay = false;
            NavCards.Visibility = Visibility.Collapsed;        // 整栏让出宽度：分类与主项都在筛选条里
            first.Width = new GridLength(0);
            second.Width = new GridLength(1, GridUnitType.Star);
            ProductSplitGrid.ColumnSpacing = 0;
            if (_paneHandle != null) _paneHandle.Visibility = Visibility.Collapsed;
            ExpandCategoriesButton.Visibility = Visibility.Visible;
            QueueLayoutPass();
        }

        /// <summary>列宽变了要重算表格列宽与详情栏，等布局跑完再算。</summary>
        private void QueueLayoutPass()
        {
            if (DispatcherQueue == null) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ApplyResponsiveLayout);
        }

        private void ExpandCategoryPane()
        {
            _narrowAutoCollapsed = false;
            _categoriesCollapsed = false;
            NavCards.Visibility = Visibility.Visible;
            // 宽屏并排（让出 248 列），窄屏浮层（不挤压表格，画在表格上方）
            bool overlay = ActualWidth < SidebarOverlayWidth;
            _paneOverlay = overlay;
            ProductSplitGrid.ColumnDefinitions[0].Width = new GridLength(overlay ? 0 : SidebarWidth);
            ProductSplitGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            ProductSplitGrid.ColumnSpacing = overlay ? 0 : 12;
            if (_paneHandle != null) _paneHandle.Visibility = Visibility.Visible;
            ExpandCategoriesButton.Visibility = Visibility.Collapsed;
            QueueLayoutPass();
        }

        private async System.Threading.Tasks.Task<string> ShowTextDialog(
            string title, string header, string placeholder, Func<string, string> validate,
            string initial = null)
        {
            var input = new TextBox
            {
                Header = header,
                PlaceholderText = placeholder,
                MaxLength = 30,
                Text = initial ?? string.Empty
            };
            input.Loaded += (s, e) =>
            {
                input.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                input.SelectAll();
            };
            var error = new TextBlock
            {
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC9, 0x3B, 0x36)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            var body = new StackPanel { Spacing = 8, Width = 400 };
            body.Children.Add(input);
            body.Children.Add(error);

            var dialog = new ContentDialog
            {
                Title = title,
                Content = body,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            string result = null;
            dialog.PrimaryButtonClick += (s, args) =>
            {
                string value = input.Text.Trim();
                string message = validate(value);
                if (message != null)
                {
                    error.Text = message;
                    args.Cancel = true;
                    return;
                }
                result = value;
            };
            await dialog.ShowAsync();
            return result;
        }

        private async void OnAddProduct(object sender, RoutedEventArgs e)
        {
            await ShowProductDialog(null);
        }

        private async void OnEditProduct(object sender, RoutedEventArgs e)
        {
            var p = SelectedProduct();
            if (p == null)
            {
                await Info("请先选择一行项目产品。");
                return;
            }
            await ShowProductDialog(p);
        }

        private async void OnProductDoubleTapped(object sender, TableViewRowDoubleTappedEventArgs e)
        {
            if (e.Item is PriceItem p) await ShowProductDialog(p);
        }

        private async void OnMoveProduct(object sender, RoutedEventArgs e)
        {
            var p = SelectedProduct();
            if (p == null)
            {
                await Info("请先选择一行项目产品。");
                return;
            }

            var categories = ProductTreeStore.Categories(SampleData.Prices)
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .ToList();
            var allParents = BuildParentChoices("");
            if (allParents.Count == 0)
            {
                await Info("当前没有可移动到的二级经营主项，请先新增二级。");
                return;
            }

            string currentCategory = p.CategoryKey ?? "";
            var categoryBox = new ComboBox
            {
                Header = "业务分类",
                ItemsSource = categories,
                DisplayMemberPath = "Name",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var parentBox = new ComboBox
            {
                Header = "移动到经营主项（所属上级）*",
                ItemsSource = Array.Empty<ParentChoice>(),
                DisplayMemberPath = "Name",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "先选业务分类，再选经营主项"
            };

            void ReloadParents(string categoryKey, string preferName)
            {
                var list = allParents
                    .Where(x => categoryKey.Length == 0
                                || string.Equals(x.CategoryKey, categoryKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                parentBox.ItemsSource = list;
                int idx = preferName.Length == 0
                    ? -1
                    : list.FindIndex(x => string.Equals(x.Name, preferName, StringComparison.OrdinalIgnoreCase));
                parentBox.SelectedIndex = list.Count == 0 ? -1 : (idx >= 0 ? idx : 0);
            }

            int categoryIndex = categories.FindIndex(c => string.Equals(c.Key, currentCategory, StringComparison.OrdinalIgnoreCase));
            categoryBox.SelectedIndex = categoryIndex >= 0 ? categoryIndex : (categories.Count > 0 ? 0 : -1);
            ReloadParents(currentCategory, p.Item ?? "");

            string oldPath = (p.CategoryName ?? ProductTreeStore.CategoryName(p.CategoryKey))
                             + " › " + (p.Item ?? "");
            var warning = new TextBlock
            {
                Text = "当前归属：" + oldPath + "\n确认后只改变归属，不修改规格、单位与价格。",
                FontSize = 12,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x6C, 0x86)),
                TextWrapping = TextWrapping.Wrap
            };
            var targetText = new TextBlock
            {
                Text = "",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };

            void SyncTarget()
            {
                var parent = parentBox.SelectedItem as ParentChoice;
                targetText.Text = parent == null
                    ? "移动到：请选择经营主项"
                    : "移动到：" + parent.CategoryName + " › " + parent.Name;
            }
            categoryBox.SelectionChanged += (_, _) =>
            {
                var category = categoryBox.SelectedItem as ProductCategory;
                ReloadParents(category?.Key ?? "", "");
                SyncTarget();
            };
            parentBox.SelectionChanged += (_, _) => SyncTarget();
            SyncTarget();

            var body = new StackPanel { Width = 480, Spacing = 10 };
            body.Children.Add(categoryBox);
            body.Children.Add(parentBox);
            body.Children.Add(targetText);
            body.Children.Add(warning);

            var dialog = new ContentDialog
            {
                Title = "移动项目产品",
                Content = body,
                PrimaryButtonText = "确认移动",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var parent = parentBox.SelectedItem as ParentChoice;
            if (parent == null)
            {
                await Info("请选择要移动到的经营主项。");
                return;
            }
            if (string.Equals(p.CategoryKey, parent.CategoryKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Item, parent.Name, StringComparison.OrdinalIgnoreCase))
            {
                await Info("产品已经在该经营主项下，无需移动。");
                return;
            }

            if (parent.Id <= 0)
            {
                ProductTreeStore.AddMainItem(parent.CategoryKey, parent.Name);
                var ensured = BuildParentChoices(parent.CategoryKey)
                    .FirstOrDefault(x => x.Id > 0 && string.Equals(x.Name, parent.Name, StringComparison.OrdinalIgnoreCase));
                if (ensured == null)
                {
                    await Info("目标经营主项落库失败，请重新新增该经营主项后再移动。");
                    return;
                }
                parent = ensured;
            }

            p.CategoryKey = parent.CategoryKey;
            p.CategoryName = parent.CategoryName;
            p.MainItemId = parent.Id;
            p.Item = parent.Name;
            try
            {
                TnyerpDb.UpdatePrice(p);
            }
            catch (Exception ex)
            {
                await Info("移动失败：" + ex.Message);
                return;
            }

            Audit.Log("项目产品", "移动项目产品", p.Code,
                oldPath + " → " + parent.CategoryName + " › " + parent.Name);
            _category = parent.CategoryKey;
            _mainItem = parent.Name;
            _mainCategoryKey = parent.CategoryKey;
            RefreshCategories();
            RefreshProducts();
            ProductTable.SelectedItem = p;
            ProductTable.ScrollIntoView(p);
            RefreshSelectionState();
        }

        private async void OnToggleProduct(object sender, RoutedEventArgs e)
        {
            var p = SelectedProduct();
            if (p == null)
            {
                await Info("请先选择一行项目产品。");
                return;
            }
            p.Enabled = !p.Enabled;
            try
            {
                TnyerpDb.UpdatePrice(p);
            }
            catch (Exception ex)
            {
                p.Enabled = !p.Enabled;
                await Info("启停保存失败：" + ex.Message);
                return;
            }
            Audit.Log("项目产品", p.Enabled ? "启用项目产品" : "停用项目产品",
                p.Code, p.Item + " / " + p.Spec);
            RefreshProducts();
            ProductTable.SelectedItem = p;
            RefreshSelectionState();
        }

        private async void OnDeleteProduct(object sender, RoutedEventArgs e)
        {
            var p = SelectedProduct();
            if (p == null)
            {
                await Info("请先选择一行项目产品。");
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "删除产品",
                Content = "确认删除「" + p.Code + " · " + p.Item + " / " + p.Spec + "」？删除后不可恢复，关联主项仍保留。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            try
            {
                TnyerpDb.DeletePrice(p);
            }
            catch (Exception ex)
            {
                await Info("价目删除失败：" + ex.Message);
                return;
            }

            // 删除产品前先把所属二级主项落树：即使当前主项下最后一个产品被删，二级仍保留（计数变 0）。
            if (!string.IsNullOrWhiteSpace(p.CategoryKey) && !string.IsNullOrWhiteSpace(p.Item))
                ProductTreeStore.AddMainItem(p.CategoryKey, p.Item);

            SampleData.Prices.Remove(p);
            Audit.Log("项目产品", "删除项目产品", p.Code, p.Item + " / " + p.Spec);
            RefreshCategories();
            RefreshProducts();
        }

        private async System.Threading.Tasks.Task Info(string text)
        {
            var d = new ContentDialog
            {
                Title = "项目产品",
                Content = text,
                CloseButtonText = "知道了",
                XamlRoot = this.XamlRoot
            };
            await d.ShowAsync();
        }

        private static List<UnitChoice> BuildUnitChoices(string preferred)
        {
            var list = new List<UnitChoice>();
            foreach (var entry in DictionaryStore.Units())
            {
                string unit = UnitRules.Normalize(entry.DisplayValue);
                if (unit.Length == 0) continue;
                if (list.Any(x => string.Equals(x.Unit, unit, StringComparison.OrdinalIgnoreCase))) continue;
                string algorithm = UnitRules.NormalizeAlgorithm(entry.Algorithm);
                list.Add(new UnitChoice
                {
                    Unit = unit,
                    Algorithm = algorithm,
                    Display = unit,
                    InDictionary = true
                });
            }

            string wanted = UnitRules.Normalize(preferred);
            if (wanted.Length > 0 && !list.Any(x => string.Equals(x.Unit, wanted, StringComparison.OrdinalIgnoreCase)))
            {
                var entry = DictionaryStore.FindUnit(wanted);
                var rule = UnitRules.ResolveWithConfig(wanted, entry);
                list.Insert(0, new UnitChoice
                {
                    Unit = wanted,
                    Algorithm = rule.Algorithm,
                    Display = wanted,
                    InDictionary = entry != null
                });
            }
            return list;
        }

        private static List<ParentChoice> BuildParentChoices(string scopeCategoryKey)
        {
            var mains = scopeCategoryKey.Length > 0
                ? ProductTreeStore.MainItems(scopeCategoryKey, SampleData.Prices)
                : ProductTreeStore.AllMainItems(SampleData.Prices);

            return mains
                .Where(x => !string.IsNullOrWhiteSpace(x.Name))
                .Select(x =>
                {
                    string categoryName = x.CategoryName ?? ProductTreeStore.CategoryName(x.CategoryKey);
                    return new ParentChoice
                    {
                        Id = x.Id,
                        CategoryKey = x.CategoryKey ?? "",
                        CategoryName = categoryName,
                        Name = x.Name ?? "",
                        Display = categoryName + " › " + (x.Name ?? "")
                    };
                })
                .ToList();
        }

        private async System.Threading.Tasks.Task ShowProductDialog(PriceItem editing)
        {
            bool isNew = editing == null;

            // 三级 = 子项 / 规格，它的“所属上级”是二级经营主项；业务分类只负责筛选主项。
            var categories = ProductTreeStore.Categories(SampleData.Prices)
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .ToList();
            var allParents = BuildParentChoices("");
            if (allParents.Count == 0)
            {
                await Info("当前没有可用的二级经营主项。请先在业务分类下新增一个经营主项，再回来新增子项 / 规格。");
                return;
            }
            if (categories.Count == 0)
            {
                await Info("当前没有业务分类，请先新增一级业务分类。");
                return;
            }

            string preferredCategory = isNew
                ? (_mainCategoryKey.Length > 0 ? _mainCategoryKey : _category)
                : (editing.CategoryKey ?? "");
            if (preferredCategory.Length == 0
                || !categories.Any(c => string.Equals(c.Key, preferredCategory, StringComparison.OrdinalIgnoreCase)))
                preferredCategory = allParents[0].CategoryKey;
            string preferredParent = isNew ? _mainItem : (editing.Item ?? "");

            var originalParent = editing == null
                ? null
                : allParents.FirstOrDefault(x => x.Id > 0 && x.Id == editing.MainItemId)
                  ?? allParents.FirstOrDefault(x =>
                      string.Equals(x.CategoryKey, preferredCategory, StringComparison.OrdinalIgnoreCase)
                      && string.Equals(x.Name, editing.Item, StringComparison.OrdinalIgnoreCase));

            var codeBox = new TextBox
            {
                Header = "编码 *",
                Text = editing?.Code ?? NextCode(),
                PlaceholderText = "PP-0001",
                IsReadOnly = true,
                IsTabStop = false
            };
            var categoryBox = new ComboBox
            {
                Header = "业务分类",
                ItemsSource = categories,
                DisplayMemberPath = "Name",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var parentBox = new ComboBox
            {
                Header = "经营主项（所属上级）*",
                ItemsSource = Array.Empty<ParentChoice>(),
                DisplayMemberPath = "Name",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "先选业务分类，再选经营主项"
            };

            void ReloadParents(string categoryKey, string preferName)
            {
                var list = allParents
                    .Where(p => categoryKey.Length == 0
                                || string.Equals(p.CategoryKey, categoryKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                parentBox.ItemsSource = list;
                int idx = preferName.Length == 0
                    ? -1
                    : list.FindIndex(p => string.Equals(p.Name, preferName, StringComparison.OrdinalIgnoreCase));
                parentBox.SelectedIndex = list.Count == 0 ? -1 : (idx >= 0 ? idx : 0);
            }

            int categoryIndex = categories.FindIndex(c => string.Equals(c.Key, preferredCategory, StringComparison.OrdinalIgnoreCase));
            categoryBox.SelectedIndex = categoryIndex >= 0 ? categoryIndex : 0;
            ReloadParents(preferredCategory, preferredParent);

            var specBox = new TextBox
            {
                Header = isNew ? "子项 / 规格 *" : "子项 / 规格 *",
                Text = editing?.Spec ?? "",
                PlaceholderText = "如：A4 单面 80g；喷绘布 3.2m 宽",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            string preferredUnit = UnitRules.Normalize(editing?.UnitText ?? "张");
            var unitChoices = BuildUnitChoices(preferredUnit);
            int unitIndex = unitChoices.FindIndex(x => string.Equals(x.Unit, preferredUnit, StringComparison.OrdinalIgnoreCase));
            if (unitIndex < 0 && unitChoices.Count > 0) unitIndex = 0;
            var unitBox = new ComboBox
            {
                Header = "计量单位 *",
                ItemsSource = unitChoices,
                DisplayMemberPath = "Display",
                SelectedIndex = unitIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var priceBox = NumBox("标准价（元）", editing != null ? (double)editing.Price : 0, 0, 999999, 2, 0.01);
            var minBox = NumBox("最低价（元）", editing != null ? (double)editing.MinPrice : 0, 0, 999999, 2, 0.01);

            // 算法与实物单位分开：单位=张 时也可选面积，单价按 /㎡ 解释
            var algoChoices = new List<string> { "数量", "面积", "长度" };
            int algoIndex = algoChoices.IndexOf(editing?.AlgorithmText ?? "数量");
            if (algoIndex < 0) algoIndex = 0;
            var algoBox = new ComboBox
            {
                Header = "算法 *",
                ItemsSource = algoChoices,
                SelectedIndex = algoIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            ToolTipService.SetToolTip(algoBox, "数量×单价｜面积：长边×短边×数量×单价｜长度：长边÷100×数量×单价");
            var algoHint = new TextBlock
            {
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x6B, 0x7B, 0x8A)),
                Margin = new Thickness(0, 4, 0, 0)
            };
            void SyncAlgoHint()
            {
                string a = algoBox.SelectedItem as string ?? "数量";
                string unit = (unitBox.SelectedItem as UnitChoice)?.Unit ?? "张";
                algoHint.Text = a == "面积"
                    ? "面积：开单填长边×短边，单价按 /㎡，数量仍按「" + unit + "」计"
                    : (a == "长度" ? "长度：开单填长边（cm），单价按 /米，数量仍按「" + unit + "」计"
                                   : "数量：开单只填数量，单价按 /" + unit);
            }
            algoBox.SelectionChanged += (_, _) => SyncAlgoHint();
            unitBox.SelectionChanged += (_, _) => SyncAlgoHint();
            var enabledBox = new CheckBox
            {
                Content = "启用",
                IsChecked = editing?.Enabled ?? true,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var errorText = new TextBlock
            {
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC9, 0x3B, 0x36)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            var moveConfirmBox = new CheckBox
            {
                Content = "确认移动归属（审计会记录旧值 → 新值）",
                FontSize = 11,
                Visibility = Visibility.Collapsed
            };

            // 编码 + 业务分类一行；经营主项单独整行（名字长也不会被截断）；子项规格 + 单位一行；价格三件套一行。
            var form = new Grid { ColumnSpacing = 12, RowSpacing = 12, Padding = new Thickness(2) };
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 6; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Put(form, codeBox, 0, 0);
            Put(form, categoryBox, 0, 1, 2);
            Put(form, parentBox, 1, 0, 3);
            Put(form, specBox, 2, 0, 2);
            Put(form, unitBox, 2, 2);
            Put(form, priceBox, 3, 1);
            Put(form, minBox, 3, 2);
            Put(form, algoBox, 3, 0);
            Put(form, enabledBox, 4, 0);
            Put(form, algoHint, 4, 1, 2);
            Put(form, errorText, 5, 0, 3);
            SyncAlgoHint();

            var head = new TextBlock
            {
                FontSize = 12,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x6C, 0x86)),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            };

            ContentDialog dialog = null;
            void SyncParentPath()
            {
                var parent = parentBox.SelectedItem as ParentChoice;
                bool moved = editing != null && parent != null && originalParent != null
                             && (parent.Id != originalParent.Id
                                 || !string.Equals(parent.CategoryKey, originalParent.CategoryKey, StringComparison.OrdinalIgnoreCase)
                                 || !string.Equals(parent.Name, originalParent.Name, StringComparison.OrdinalIgnoreCase));

                head.Text = parent == null
                    ? "所属上级：请先选业务分类，再选经营主项（子项 / 规格挂在经营主项下面）"
                    : "所属上级：" + parent.CategoryName + " › " + parent.Name
                      + (editing != null && !moved ? "（当前归属）" : "");

                moveConfirmBox.Visibility = moved ? Visibility.Visible : Visibility.Collapsed;
                if (!moved) moveConfirmBox.IsChecked = false;
                if (dialog != null) dialog.PrimaryButtonText = moved ? "保存并移动" : "保存";
            }

            categoryBox.SelectionChanged += (_, _) =>
            {
                var category = categoryBox.SelectedItem as ProductCategory;
                ReloadParents(category?.Key ?? "", "");
                SyncParentPath();
            };
            parentBox.SelectionChanged += (_, _) => SyncParentPath();

            var body = new StackPanel();
            body.Children.Add(head);
            if (editing != null) body.Children.Add(moveConfirmBox);
            body.Children.Add(form);

            var scroll = new ScrollViewer
            {
                Content = body,
                Width = 560,
                MaxHeight = 560,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            dialog = new ContentDialog
            {
                Title = isNew ? "新增三级项目产品（子项 / 规格）" : "编辑三级项目产品（子项 / 规格）",
                Content = scroll,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            SyncParentPath();

            dialog.PrimaryButtonClick += (s, args) =>
            {
                var parent = parentBox.SelectedItem as ParentChoice;
                string code = codeBox.Text.Trim();
                string spec = specBox.Text.Trim();
                var unitChoice = unitBox.SelectedItem as UnitChoice;
                string unit = unitChoice?.Unit ?? "";
                string algorithm = algoBox.SelectedItem as string ?? "数量";
                decimal price = ToDecimal(priceBox.Value);
                decimal min = ToDecimal(minBox.Value);

                if (parent == null)
                {
                    errorText.Text = "子项 / 规格须挂在经营主项下";
                    args.Cancel = true; return;
                }
                if (code.Length == 0 || spec.Length == 0)
                {
                    errorText.Text = "编码、子项 / 规格不能为空。";
                    args.Cancel = true; return;
                }
                if (unitChoice == null || !unitChoice.InDictionary)
                {
                    errorText.Text = "计量单位必须从基础字典的「计量单位」中选择。";
                    args.Cancel = true; return;
                }
                if (SampleData.Prices.Any(x => x != editing && string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase)))
                {
                    errorText.Text = "编码已存在，请换一个编码。";
                    args.Cancel = true; return;
                }
                if (price < 0 || min < 0)
                {
                    errorText.Text = "标准价 / 最低价不能为负。";
                    args.Cancel = true; return;
                }

                // 二级主项如果是从价目行带出来的（没有独立记录），先补一条，保证 main_item_id 能挂住。
                if (parent.Id <= 0)
                {
                    ProductTreeStore.AddMainItem(parent.CategoryKey, parent.Name);
                    var ensured = BuildParentChoices(parent.CategoryKey)
                        .FirstOrDefault(x => x.Id > 0 && string.Equals(x.Name, parent.Name, StringComparison.OrdinalIgnoreCase));
                    if (ensured == null)
                    {
                        errorText.Text = "所属经营主项落库失败，请到分类栏重新新增该经营主项后再试。";
                        args.Cancel = true; return;
                    }
                    parent = ensured;
                }

                bool moved = editing != null && parent != null && originalParent != null
                             && (parent.Id != originalParent.Id
                                 || !string.Equals(parent.CategoryKey, originalParent.CategoryKey, StringComparison.OrdinalIgnoreCase)
                                 || !string.Equals(parent.Name, originalParent.Name, StringComparison.OrdinalIgnoreCase));
                if (moved && moveConfirmBox.IsChecked != true)
                {
                    errorText.Text = "本次会改变产品归属，请勾选“确认移动归属”后再保存。";
                    args.Cancel = true; return;
                }

                string oldParentPath = originalParent != null
                    ? originalParent.CategoryName + " › " + originalParent.Name
                    : ((editing?.CategoryName ?? "") + " › " + (editing?.Item ?? ""));
                var target = editing ?? new PriceItem();
                target.Code = code;
                target.CategoryKey = parent.CategoryKey;
                target.CategoryName = parent.CategoryName;
                target.MainItemId = parent.Id;
                target.Item = parent.Name;
                target.Spec = spec;
                target.Unit = unit;
                target.Algorithm = algorithm;
                target.Measure = algorithm == "面积" ? "按㎡" : (algorithm == "长度" ? "按米" : UnitToMeasure(unit));
                target.Formula = UnitRules.FormulaForAlgorithm(algorithm);
                target.Price = price;
                target.MinPrice = min;
                target.Enabled = enabledBox.IsChecked == true;

                if (isNew)
                {
                    try
                    {
                        TnyerpDb.InsertPrice(target);
                    }
                    catch (Exception ex)
                    {
                        errorText.Text = "价目落库失败：" + ex.Message;
                        args.Cancel = true;
                        return;
                    }
                    SampleData.Prices.Add(target);
                    Audit.Log("项目产品", "新增项目产品", code, parent.CategoryName + " › " + parent.Name + " / " + spec);
                }
                else
                {
                    try
                    {
                        TnyerpDb.UpdatePrice(target);
                    }
                    catch (Exception ex)
                    {
                        errorText.Text = "价目落库失败：" + ex.Message;
                        args.Cancel = true;
                        return;
                    }
                    Audit.Log("项目产品", "修改项目产品", code, parent.CategoryName + " › " + parent.Name + " / " + spec);
                    if (moved)
                        Audit.Log("项目产品", "移动项目产品", code,
                            oldParentPath + " → " + parent.CategoryName + " › " + parent.Name);
                }

                _category = target.CategoryKey ?? "";
                _mainItem = target.Item ?? "";
                _mainCategoryKey = target.CategoryKey ?? "";
                RefreshCategories();
                RefreshProducts();
                ProductTable.SelectedItem = target;
                ProductTable.ScrollIntoView(target);
                RefreshSelectionState();
            };

            await dialog.ShowAsync();
        }

        private static NumberBox NumBox(string header, double value, double min, double max, int decimals, double step)
        {
            return new NumberBox
            {
                Header = header,
                Value = value,
                Minimum = min,
                Maximum = max,
                SmallChange = step,
                LargeChange = step * 10,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
        }

        private static void Put(Grid grid, FrameworkElement el, int row, int col, int span = 1)
        {
            Grid.SetRow(el, row);
            Grid.SetColumn(el, col);
            Grid.SetColumnSpan(el, span);
            grid.Children.Add(el);
        }

        private string NextCode()
        {
            int n = 1;
            while (SampleData.Prices.Any(x => string.Equals(x.Code, "PP-" + n.ToString("0000"), StringComparison.OrdinalIgnoreCase)))
                n++;
            return "PP-" + n.ToString("0000");
        }

        private static decimal ToDecimal(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 0m;
            return Math.Round((decimal)value, 2, MidpointRounding.AwayFromZero);
        }

        private static string UnitToMeasure(string unit)
        {
            switch (unit)
            {
                case "m²": case "㎡": return "按㎡";
                case "m": return "按m";
                default: return "按" + unit;
            }
        }
    }
}
