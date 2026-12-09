using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Controls
{
    /// <summary>
    /// 明细抽屉里的表单：产品带参、项目 / 规格联想、单位与算法、尺寸与价格、校验。
    /// 页面只负责把 <see cref="View"/> 放进抽屉，并在「保存」时调 <see cref="TryBuild"/> 取结果，
    /// 不再在页面里堆几百行建控件的代码。
    /// </summary>
    public sealed class LineDrawerForm
    {
        private readonly IReadOnlyList<V2ProductPlan> _products;
        private readonly OrderLineV2 _existing;

        private readonly AutoSuggestBox _productBox;
        private readonly TextBlock _productCountText;
        private readonly TextBlock _productMetaText;
        private readonly AutoSuggestBox _itemBox;
        private readonly AutoSuggestBox _specBox;
        private readonly ComboBox _unitBox;
        private readonly ComboBox _algoBox;
        private readonly TextBlock _algorithmHint;
        private readonly TextBox _qtyBox;
        private readonly TextBox _longBox;
        private readonly TextBox _shortBox;
        private readonly TextBox _priceBox;
        private readonly TextBox _minBox;
        private readonly TextBox _reqBox;
        private readonly TextBox _noteBox;
        private readonly TextBlock _errorText;
        private readonly TextBlock _longLabel;
        private readonly TextBlock _shortLabel;
        private readonly TextBlock _previewText;
        private readonly TextBlock _previewNote;
        private readonly Border _previewBar;
        private readonly ComboBox _pieceBox;
        private readonly TextBlock _qtyLabel;
        private readonly TextBlock _priceLabel;

        private readonly List<(string Unit, string Algorithm, string Rule, V2ProductPlan Plan)> _unitOptions = new();
        private List<V2ProductPlan> _visibleProducts;

        private bool _loading = true;
        private bool _autoBusy;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _previewTimer;
        private string _productQuery = "";
        private V2ProductPlan _appliedPlan;
        private decimal _costPrice;
        private string _costNote = "";
        private bool _manualOverride;
        private string _overrideReason = "";

        public LineDrawerForm(IEnumerable<V2ProductPlan> products, OrderLineV2 existing)
        {
            _products = (products ?? Enumerable.Empty<V2ProductPlan>()).Where(p => p != null).ToList();
            _existing = existing;
            _visibleProducts = new List<V2ProductPlan>(_products);

            double fieldHeight = FormPropertySettings.FieldHeight;

            // 抽屉不是模态框，可以放心用 AutoSuggestBox：输入即筛、点选带参。
            // 当前选中的产品只由 _appliedPlan 记录，不再维护一份隐藏的单选列表。
            _productBox = new AutoSuggestBox
            {
                PlaceholderText = "搜产品 / 规格，输入即筛，选中带出规格·算法·单位·价格",
                FontSize = 12,
                Height = fieldHeight
            };
            _productCountText = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                Margin = new Thickness(0, 3, 0, 0)
            };
            _productMetaText = new TextBlock
            {
                Text = "产品取自「项目产品」，自动带出规格 / 单位 / 价格",
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            };
            var productPanel = new StackPanel { Spacing = 0 };
            productPanel.Children.Add(_productBox);
            productPanel.Children.Add(_productCountText);
            productPanel.Children.Add(_productMetaText);
            var manualButton = new Button
            {
                Content = "手工录入（不套产品价目）",
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 5, 0, 0)
            };
            productPanel.Children.Add(manualButton);

            // 项目和规格也做成可搜索下拉：输入即筛，选中就带出整条价目（规格来自选定主项）。
            _itemBox = new AutoSuggestBox
            {
                Text = existing?.Item ?? "",
                PlaceholderText = "项目名称，可下拉选",
                FontSize = 12,
                Height = fieldHeight
            };
            _specBox = new AutoSuggestBox
            {
                Text = existing?.Spec ?? "",
                PlaceholderText = "规格 / 工艺，可下拉选",
                FontSize = 12,
                Height = fieldHeight
            };

            // 右侧抽屉不是模态对话框，ComboBox 下拉不会再被当成“点外面”关掉，
            // 单位和算法都改成下拉，选项多也不会把面板撑长。
            _unitBox = new ComboBox
            {
                PlaceholderText = "选择单位",
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 150
            };
            _algoBox = new ComboBox
            {
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 96
            };
            // v0.9.41：实物单位和计价单位分开。这里填「这是 1 张还是 6 块」，和算法、单价无关。
            _pieceBox = new ComboBox
            {
                IsEditable = true,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 110,
                PlaceholderText = "张 / 块 / 个"
            };
            foreach (string unit in UnitRules.PhysicalUnits)
                _pieceBox.Items.Add(unit);
            _pieceBox.Text = !string.IsNullOrWhiteSpace(existing?.PieceUnit) ? existing.PieceUnit : (existing?.QtyUnit ?? "");
            // 顺序与明细表「算法」列、与 OrderLineV2.ModeIndex 保持一致：面积 / 数量 / 长度。
            _algoBox.Items.Add(UnitRules.Area);
            _algoBox.Items.Add(UnitRules.Count);
            _algoBox.Items.Add(UnitRules.Length);
            _algorithmHint = new TextBlock
            {
                Text = "",
                FontSize = 12,
                Foreground = Res("Ink2Brush"),
                TextWrapping = TextWrapping.Wrap
            };

            // 弹窗内的数字输入统一用 TextBox：NumberBox 的 Value 在点“确定”时尚未提交，
            // 且失焦会把界面文字回退成旧 Value，实测输入 3 包 / 28 元会落成 1 包 / 10 元。
            _qtyBox = new TextBox { Text = (existing?.Qty ?? 1).ToString("0"), Height = fieldHeight };
            // 长边 / 短边就两槽，三种算法共用（和明细表的「长边cm / 短边cm」两列一一对应）：
            // 面积 = 长边×短边，长度 = 长边（短边禁用），数量 = 两槽都不用。
            string longText = existing == null
                ? ""
                : Dim(existing.IsLength ? existing.LengthCm : existing.WidthCm);
            _longBox = new TextBox { Text = longText, Height = fieldHeight, PlaceholderText = "cm" };
            _shortBox = new TextBox
            {
                Text = existing != null && existing.IsArea ? Dim(existing.HeightCm) : "",
                Height = fieldHeight,
                PlaceholderText = "cm"
            };
            _priceBox = new TextBox { Text = (existing?.Price ?? 0m).ToString("0.##"), Height = fieldHeight };
            _minBox = new TextBox { Text = (existing?.MinPrice ?? 0m).ToString("0.##"), Height = fieldHeight };
            _reqBox = new TextBox { Text = existing?.Requisition ?? "", Height = fieldHeight };
            _noteBox = new TextBox { Text = existing?.LineNote ?? "", Height = fieldHeight };

            // 抽屉里的输入框统一起无障碍名：读屏能念，自动化测试也不会和明细表里的同名列撞车。
            AutomationProperties.SetName(_productBox, "抽屉产品搜索");
            AutomationProperties.SetName(_itemBox, "抽屉项目");
            AutomationProperties.SetName(_specBox, "抽屉规格");
            AutomationProperties.SetName(_unitBox, "抽屉单位");
            AutomationProperties.SetName(_algoBox, "抽屉算法");
            AutomationProperties.SetName(_pieceBox, "抽屉实物单位");
            AutomationProperties.SetName(_qtyBox, "抽屉数量");
            AutomationProperties.SetName(_longBox, "抽屉长边cm");
            AutomationProperties.SetName(_shortBox, "抽屉短边cm");
            AutomationProperties.SetName(_priceBox, "抽屉单价");
            AutomationProperties.SetName(_minBox, "抽屉最低单价");
            AutomationProperties.SetName(_reqBox, "抽屉制作要求");
            AutomationProperties.SetName(_noteBox, "抽屉备注");

            _costPrice = existing?.CostUnitPrice ?? 0m;
            _costNote = existing?.CostNote ?? "";
            _manualOverride = existing?.ManualOverride ?? false;
            _overrideReason = existing?.OverrideReason ?? "";

            _longLabel = L("长边(cm)");
            _shortLabel = L("短边(cm)");
            _qtyLabel = L("数量");
            _priceLabel = L("单价");

            // 计价条：把「算了多少 × 单价 = 多少钱」当场算给用户看，占掉抽屉底部的空白。
            _previewText = new TextBlock
            {
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res("BrandDeepBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            _previewNote = new TextBlock
            {
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextWrapping = TextWrapping.Wrap
            };
            var previewRow = new Grid();
            previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_previewText, 0);
            Grid.SetColumn(_previewNote, 1);
            previewRow.Children.Add(_previewText);
            previewRow.Children.Add(_previewNote);
            _previewBar = new Border
            {
                Background = Res("BrandSoftBrush"),
                BorderBrush = Res("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 2, 0, 0),
                Child = previewRow
            };

            _errorText = new TextBlock
            {
                FontSize = 11,
                Foreground = Res("DangerBrush"),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            View = BuildView(productPanel);
            WireEvents(manualButton);
            LoadValues();
        }

        /// <summary>要放进抽屉的表单本体。</summary>
        public FrameworkElement View { get; }

        /// <summary>本次真正套用的产品价目（没有则为 null），用于记常用。</summary>
        public V2ProductPlan AppliedPlan => _appliedPlan;

        /// <summary>保存时调用：把界面上的值收成一条明细；校验不过就把原因显示在表单底部并返回 false。</summary>
        public bool TryBuild(out OrderLineV2 line)
        {
            line = BuildLine(true, out string error);
            if (error.Length == 0) return true;

            _errorText.Text = error;
            _errorText.Visibility = Visibility.Visible;
            return false;
        }

        private Grid BuildView(StackPanel productPanel)
        {
            var form = new Grid
            {
                ColumnSpacing = FormPropertySettings.ColumnSpacing,
                RowSpacing = FormPropertySettings.RowSpacing,
                // 抽屉宽度固定，不再套用弹窗最小宽度，否则右侧一列会被裁掉。
                MinWidth = 0
            };
            for (int i = 0; i < 4; i++)
                form.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = i % 2 == 0
                        ? new GridLength(FormPropertySettings.LabelWidth)
                        : new GridLength(1, GridUnitType.Star)
                });
            for (int i = 0; i < 12; i++)
                form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            void Put(FrameworkElement el, int row, int col, int span = 1)
            {
                Grid.SetRow(el, row);
                Grid.SetColumn(el, col);
                Grid.SetColumnSpan(el, span);
                form.Children.Add(el);
            }

            // 字段顺序照抄明细表列顺序（长边 → 短边 → 数量 → 单位 → 单价），抽屉与表格同一套叫法。
            Put(L("项目产品"), 1, 0);
            Put(productPanel, 1, 1, 3);
            Put(L("项目"), 2, 0); Put(_itemBox, 2, 1);
            Put(L("规格"), 2, 2); Put(_specBox, 2, 3);
            Put(L("单位"), 3, 0); Put(_unitBox, 3, 1); Put(L("算法 *"), 3, 2); Put(_algoBox, 3, 3);
            Put(_algorithmHint, 4, 0, 4);
            // 尺寸行常驻：数量模式下两个框禁用显示 —，不整行消失，切算法时下面的行不跳。
            Put(_longLabel, 5, 0); Put(_longBox, 5, 1);
            Put(_shortLabel, 5, 2); Put(_shortBox, 5, 3);
            Put(_qtyLabel, 6, 0); Put(_qtyBox, 6, 1); Put(L("实物单位"), 6, 2); Put(_pieceBox, 6, 3);
            Put(_priceLabel, 7, 0); Put(_priceBox, 7, 1);
            Put(L("最低单价"), 7, 2); Put(_minBox, 7, 3);
            Put(_previewBar, 8, 0, 4);
            Put(L("制作要求"), 9, 0); Put(_reqBox, 9, 1, 3);
            Put(L("备注"), 10, 0); Put(_noteBox, 10, 1, 3);
            Put(_errorText, 11, 0, 4);
            return form;
        }

        private void WireEvents(Button manualButton)
        {
            _productBox.TextChanged += (_, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                _productQuery = (_productBox.Text ?? "").Trim();
                RefreshProducts();
            };

            // 实物单位改了，单价分母和计价条要跟着变
            _pieceBox.SelectionChanged += (_, _) => { if (!_loading) UpdateDynamic(); };
            _pieceBox.TextSubmitted += (_, _) => { if (!_loading) UpdateDynamic(); };

            // 数量 / 长边 / 短边 / 单价 / 最低单价 → 计价条 150ms 防抖刷新
            foreach (TextBox box in new[] { _qtyBox, _longBox, _shortBox, _priceBox, _minBox })
                box.TextChanged += (_, _) => { if (!_loading) SchedulePreview(); };

            _itemBox.TextChanged += (_, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                RefreshItemSuggestions((_itemBox.Text ?? "").Trim());
                RefreshSpecSuggestions("");
            };
            _specBox.TextChanged += (_, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                RefreshSpecSuggestions((_specBox.Text ?? "").Trim());
            };

            // 点进输入框就直接把候选铺开（等同“下拉”），再输入就继续筛。
            // 注意：先按当前文字重算一遍候选再开，否则 ItemsSource 为空时控件不会展开列表。
            _productBox.GotFocus += (_, _) =>
            {
                string t = (_productBox.Text ?? "").Trim();
                // 已经回显着「★ 喷绘 / 普通布 ¥15.00/张」这类已选产品时，点进框就清空重选，
                // 免得拿着整串展示文字去筛出 0 条。
                if (t.StartsWith("★") || t.StartsWith("◷") || t.Contains("¥"))
                {
                    _productBox.Text = "";
                    t = "";
                }
                _productQuery = t;
                RefreshProducts();
                View.DispatcherQueue.TryEnqueue(() =>
                {
                    if (_productBox.ItemsSource != null) _productBox.IsSuggestionListOpen = true;
                });
            };
            _itemBox.GotFocus += (_, _) =>
            {
                RefreshItemSuggestions("");
                if (_itemBox.ItemsSource != null) _itemBox.IsSuggestionListOpen = true;
            };
            _specBox.GotFocus += (_, _) =>
            {
                RefreshSpecSuggestions("");
                if (_specBox.ItemsSource != null) _specBox.IsSuggestionListOpen = true;
            };

            // 三个可搜索下拉的选中动作（放在 ApplyProduct 之后绑定，避免引用未赋值的控件）。
            _productBox.SuggestionChosen += (_, e) =>
            {
                if (_autoBusy) return;
                string text = e.SelectedItem as string ?? "";
                int index = _visibleProducts.FindIndex(p => ProductDisplay(p) == text);
                if (index >= 0) ApplyProduct(_visibleProducts[index]);
            };
            _productBox.QuerySubmitted += (_, _) =>
            {
                if (_autoBusy || _visibleProducts.Count == 0) return;
                ApplyProduct(_visibleProducts[0]);
            };
            _itemBox.SuggestionChosen += (_, e) =>
            {
                if (_autoBusy) return;
                string name = e.SelectedItem as string ?? "";
                var plan = _products.FirstOrDefault(p =>
                    string.Equals(p.Item, name, StringComparison.OrdinalIgnoreCase));
                if (plan != null) ApplyProduct(plan);
            };
            _specBox.SuggestionChosen += (_, e) =>
            {
                if (_autoBusy) return;
                string spec = e.SelectedItem as string ?? "";
                string itemText = (_itemBox.Text ?? "").Trim();
                var plan = _products.FirstOrDefault(p =>
                        string.Equals(p.Item, itemText, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.Spec, spec, StringComparison.OrdinalIgnoreCase))
                    ?? _products.FirstOrDefault(p =>
                        string.Equals(p.Spec, spec, StringComparison.OrdinalIgnoreCase));
                if (plan != null) ApplyProduct(plan);
            };

            _unitBox.SelectionChanged += (_, _) =>
            {
                if (_loading) return;
                var option = SelectedUnitOption();
                _appliedPlan = option.Plan;
                _loading = true;
                if (option.Plan != null)
                {
                    _priceBox.Text = option.Plan.Price.ToString("0.##");
                    _minBox.Text = option.Plan.MinPrice.ToString("0.##");
                    _costPrice = option.Plan.CostUnitPrice;
                    _costNote = option.Plan.CostNote ?? "";
                    _productMetaText.Text = (option.Plan.SourceNote ?? "项目产品")
                                            + " · 已切到 " + option.Unit
                                            + " · ¥" + option.Plan.Price.ToString("N2") + "/" + option.Unit;
                }
                else
                {
                    // 目标单位没有同产品价目：清空旧单位单价，避免把㎡价直接套到“张”。
                    // 最低单价保留产品预设值，由用户按需要改；保存前仍会拦截单价 <= 0。
                    _priceBox.Text = "0";
                    _productMetaText.Text = "手工录入：单位为 " + option.Unit
                                            + "，算法由单位配置决定；单价按本次录入为准。";
                }
                _loading = false;
                UpdateDynamic();
            };

            _algoBox.SelectionChanged += (_, _) =>
            {
                if (_loading) return;
                UpdateDynamic();
            };

            manualButton.Click += (_, _) =>
            {
                _loading = true;
                _appliedPlan = null;
                RefreshUnits("", false);
                _priceBox.Text = "0";
                _minBox.Text = "0";
                _costPrice = 0m;
                _costNote = "";
                _productMetaText.Text = "手工录入：单位可自由选（包 / 箱 / 支 / 米 / 厘米等），算法由单位配置决定。";
                _loading = false;
                UpdateDynamic();
            };
        }

        private void LoadValues()
        {
            RefreshProducts();
            RefreshItemSuggestions("");
            RefreshSpecSuggestions("");

            if (_existing != null)
            {
                var existing = _existing;
                _loading = true;
                _itemBox.Text = existing.Item;
                _specBox.Text = existing.Spec;
                var existingPlan = _products.FirstOrDefault(x =>
                        string.Equals(x.Item, existing.Item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Spec, existing.Spec, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(UnitRules.Normalize(x.Unit), UnitRules.Normalize(existing.Unit), StringComparison.OrdinalIgnoreCase))
                    ?? _products.FirstOrDefault(x =>
                        string.Equals(x.Item, existing.Item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Spec, existing.Spec, StringComparison.OrdinalIgnoreCase));
                RefreshUnits(existing.Unit, existingPlan != null);
                if (existingPlan != null)
                {
                    _autoBusy = true;
                    _productBox.Text = ProductDisplay(existingPlan);
                    _autoBusy = false;
                }
                _qtyBox.Text = existing.Qty.ToString("0");
                _longBox.Text = existing.IsLength ? Dim(existing.LengthCm) : Dim(existing.WidthCm);
                _shortBox.Text = existing.IsArea ? Dim(existing.HeightCm) : "";
                _priceBox.Text = existing.Price.ToString("0.##");
                _minBox.Text = existing.MinPrice.ToString("0.##");
                var source = _products.FirstOrDefault(x =>
                        string.Equals(x.Item, existing.Item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Spec, existing.Spec, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(UnitRules.Normalize(x.Unit), UnitRules.Normalize(existing.Unit), StringComparison.OrdinalIgnoreCase))
                    ?? _products.FirstOrDefault(x =>
                        string.Equals(x.Item, existing.Item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Spec, existing.Spec, StringComparison.OrdinalIgnoreCase))
                    ?? _products.FirstOrDefault(x =>
                        string.Equals(x.Item, existing.Item, StringComparison.OrdinalIgnoreCase));
                _productMetaText.Text = source == null
                    ? "历史明细 / 手工录入，不在主界面项目产品中。"
                    : source.SourceNote + " · 当前单价 ¥" + existing.Price.ToString("N2") + "/" + existing.BillableUnit;
                string existingMeta = _productMetaText.Text;
                _loading = false;
                View.DispatcherQueue.TryEnqueue(() =>
                {
                    _loading = true;
                    _productMetaText.Text = existingMeta;
                    _loading = false;
                });
            }
            else if (_visibleProducts.Count > 0)
            {
                ApplyProduct(_visibleProducts[0]);
            }

            UpdateDynamic();
        }

        private void RefreshProducts()
        {
            string query = _productQuery;
            _visibleProducts = _products
                .Where(p => ContainsAll(QuickHay(p), query))
                .ToList();
            _productBox.ItemsSource = _visibleProducts.Select(ProductDisplay).ToList();
            _productCountText.Text = "共 " + _visibleProducts.Count + " 个"
                + (string.IsNullOrEmpty(query) ? " · ★ 常用 / ◷ 最近优先" : " · 匹配「" + query + "」")
                + "；点选下拉项即可带参。";
            if (_visibleProducts.Count == 0)
                _productMetaText.Text = "没有匹配产品；可直接在下方手工录入，或到「项目产品」新增。";
            else
                _productMetaText.Text = "产品取自「项目产品」，自动带出规格 / 单位 / 价格";
        }

        private void RefreshItemSuggestions(string query)
        {
            var names = _products
                .Select(p => p.Item)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Where(x => ContainsAll(x, query))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _autoBusy = true;
            _itemBox.ItemsSource = names;
            _autoBusy = false;
        }

        private void RefreshSpecSuggestions(string query)
        {
            string item = (_itemBox.Text ?? "").Trim();
            var specs = _products
                .Where(p => item.Length == 0 || string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Spec)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Where(x => ContainsAll(x, query))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _autoBusy = true;
            _specBox.ItemsSource = specs;
            _autoBusy = false;
        }

        private (string Unit, string Algorithm, string Rule, V2ProductPlan Plan) SelectedUnitOption()
        {
            int i = _unitBox.SelectedIndex;
            return i >= 0 && i < _unitOptions.Count ? _unitOptions[i] : default;
        }

        private static string AutoCostTag(string mode, string rule)
        {
            if (mode == UnitRules.Area) return "area";
            if (mode == UnitRules.Length) return "length";
            return "quantity";
        }

        // 算法下拉是唯一真源：单位只决定列哪些价目，算法可单独覆盖。
        private string CurrentAlgorithm()
        {
            var option = SelectedUnitOption();
            string picked = _algoBox.SelectedItem as string;
            return string.IsNullOrEmpty(picked) ? option.Algorithm : UnitRules.Normalize(picked);
        }

        private string CurrentRule()
        {
            var option = SelectedUnitOption();
            string algo = CurrentAlgorithm();
            return algo == option.Algorithm ? option.Rule : UnitRules.RuleForAlgorithm(algo);
        }

        private void RefreshUnits(string preferUnit, bool scopedToProduct)
        {
            string item = (_itemBox.Text ?? "").Trim();
            string spec = (_specBox.Text ?? "").Trim();
            string preferred = UnitRules.Normalize(preferUnit);
            var options = new List<(string Unit, string Algorithm, string Rule, V2ProductPlan Plan)>();

            if (scopedToProduct)
            {
                // 选中产品后只列该产品真正有价目的单位，避免“单位换了但价格没换”。
                var variants = _products
                    .Where(p => string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(p.Spec, spec, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (variants.Count == 0)
                    variants = _products
                        .Where(p => string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                foreach (var p in variants)
                {
                    string unit = UnitRules.Normalize(p.Unit);
                    if (unit.Length == 0) continue;
                    if (options.Any(x => string.Equals(x.Unit, unit, StringComparison.OrdinalIgnoreCase))) continue;
                    options.Add((unit, p.Mode, p.Rule, p));
                }
            }

            if (!scopedToProduct || options.Count == 0)
            {
                foreach (var entry in DictionaryStore.Units())
                {
                    string unit = UnitRules.Normalize(entry.Value);
                    if (unit.Length == 0) continue;
                    if (options.Any(x => string.Equals(x.Unit, unit, StringComparison.OrdinalIgnoreCase))) continue;

                    var rule = UnitRules.ResolveWithConfig(unit, entry);
                    var plan = _products.FirstOrDefault(p =>
                        string.Equals(UnitRules.Normalize(p.Unit), unit, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.Spec, spec, StringComparison.OrdinalIgnoreCase));
                    string lengthRule = rule.IsLength
                        ? (plan?.Rule ?? rule.Rule)
                        : rule.Rule;
                    string algorithm = string.IsNullOrWhiteSpace(plan?.Mode) ? rule.Algorithm : plan.Mode;
                    options.Add((unit, algorithm, lengthRule, plan));
                }
            }

            // 历史明细的单位可能已停用；编辑时仍要能显示并允许保存，不能让单位凭空变成空值。
            if (preferred.Length > 0 && !options.Any(x => string.Equals(x.Unit, preferred, StringComparison.OrdinalIgnoreCase)))
            {
                var rule = UnitRules.ResolveWithConfig(preferred, DictionaryStore.FindUnit(preferred));
                var plan = _products.FirstOrDefault(p =>
                    string.Equals(UnitRules.Normalize(p.Unit), preferred, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.Spec, spec, StringComparison.OrdinalIgnoreCase));
                options.Insert(0, (preferred, rule.Algorithm, plan?.Rule ?? rule.Rule, plan));
            }

            _unitOptions.Clear();
            _unitOptions.AddRange(options);
            _unitBox.Items.Clear();
            foreach (var option in _unitOptions)
            {
                // 只写「实物单位 · 这条价目的价格」：算法由上方下拉单独表达。
                // 以前这里还拼了价目算法（「张 · 数量 ¥0.85/张」），一旦手动改算法，
                // 就会出现「张 · 数量」配「单价(/㎡)」的自相矛盾；价格是这条价目的事实，可以留。
                string text = option.Unit;
                if (option.Plan != null)
                {
                    // 分母跟着这条价目的算法走：面积 /㎡、长度 /米、数量 /实物单位。
                    string denom = UnitRules.BillUnitFor(option.Algorithm, option.Rule,
                        option.Plan.PieceUnit ?? option.Unit);
                    text += " · ¥" + option.Plan.Price.ToString("N2") + "/" + denom;
                }
                _unitBox.Items.Add(text);
            }

            int index = _unitOptions.FindIndex(x => string.Equals(x.Unit, preferred, StringComparison.OrdinalIgnoreCase));
            if (index < 0 && _unitOptions.Count > 0) index = 0;
            _unitBox.SelectedIndex = index;
            // 可编辑 ComboBox 若之前被赋过 Text，重建 Items 后仍会显示旧字符串，需显式把 Text 落到新项上。
            if (index >= 0 && index < _unitBox.Items.Count && _unitBox.Items[index] is string picked)
            {
                bool wasLoading = _loading;
                _loading = true;
                try { _unitBox.Text = picked; }
                finally { _loading = wasLoading; }
            }

            // 单位与算法彻底解耦：算法取该价目行自己的 algorithm（面积/数量/长度），
            // 单位只负责“多少张/多少本”，不再顺手把算法拖回数量。
            string algo = index >= 0 && index < _unitOptions.Count ? _unitOptions[index].Algorithm : "";
            _algoBox.SelectedIndex = UnitRules.NormalizeAlgorithm(algo) == UnitRules.Area ? 0
                : UnitRules.NormalizeAlgorithm(algo) == UnitRules.Length ? 2 : 1;
        }

        /// <summary>离屏验收钩子：强制切到某个算法（0 面积 / 1 数量 / 2 长度，与明细表一致）。</summary>
        internal void ShotSetAlgorithm(int index)
        {
            if (index >= 0 && index < _algoBox.Items.Count) _algoBox.SelectedIndex = index;
            UpdateDynamic();
        }

        /// <summary>离屏验收钩子：把三种算法下的行位置量出来，判断切算法时表单会不会跳。</summary>
        internal string ShotMetrics()
        {
            var size = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            View.Measure(size);
            View.Arrange(new Windows.Foundation.Rect(0, 0, View.DesiredSize.Width, View.DesiredSize.Height));

            string M(FrameworkElement el)
            {
                if (el == null || el.Visibility != Visibility.Visible) return "—";
                var p = el.TransformToVisual(View).TransformPoint(new Windows.Foundation.Point(0, 0));
                return "y" + p.Y.ToString("0") + "/h" + el.ActualHeight.ToString("0");
            }

            FrameworkElement dims = _longBox;
            return "算法=" + CurrentAlgorithm() + "|规则=" + CurrentRule()
                + "|表单 h" + View.DesiredSize.Height.ToString("0")
                + "|数量 " + M(_qtyBox)
                + "|长边 " + M(dims)
                + "|短边 " + M(_shortBox) + " 可用=" + _shortBox.IsEnabled
                + "|单价 " + M(_priceBox)
                + "|数量标签=" + _qtyLabel.Text
                + "|单价标签=" + _priceLabel.Text
                + "|预览=" + _previewText.Text + " " + _previewNote.Text
                + "|提示=" + _algorithmHint.Text;
        }

        private void UpdateDynamic()
        {
            var option = SelectedUnitOption();
            string mode = CurrentAlgorithm();
            bool area = mode == UnitRules.Area;
            bool length = mode == UnitRules.Length;

            // 两槽尺寸：面积两槽都用、长度只用长边、数量两槽都不用。
            _longLabel.Text = area ? "长边(cm)" : length ? "长度(cm)" : "长边(cm)";
            _shortLabel.Text = "短边(cm)";
            _longBox.IsEnabled = area || length;
            _shortBox.IsEnabled = area;
            _longBox.PlaceholderText = area ? "长边" : length ? "如 5 米填 500" : "—";
            _shortBox.PlaceholderText = area ? "短边" : "—";

            string pieceText = (_pieceBox.Text ?? "").Trim();
            if (pieceText.Length == 0) pieceText = option.Plan?.PieceUnit ?? (_existing?.PieceUnit ?? "张");
            _qtyLabel.Text = "数量";
            _priceLabel.Text = "单价(/" + UnitRules.BillUnitFor(mode, CurrentRule(), pieceText) + ")";

            // 实物单位候选跟着算法走：长度类只能是条/米，别再让用户给条幅挑“张”。
            SyncPieceUnits(length);

            if (mode.Length == 0)
            {
                _algorithmHint.Text = "单位未配算法，请到「基础字典 → 计量单位」设置";
                _algorithmHint.Foreground = Res("DangerBrush");
            }
            else
            {
                string detail = area ? "长边×短边×数量 算 ㎡"
                    : (length ? "实际长度×数量 算 米" : "直接按 " + option.Unit + " 数量计价");
                string text = "算法：" + mode + " · " + detail;

                // 手改算法后与这条价目的口径不一致时点明，避免把按张报的价当成每平米价直接用。
                string planAlgo = UnitRules.NormalizeAlgorithm(option.Plan?.Mode ?? "");
                if (option.Plan != null && planAlgo.Length > 0 && planAlgo != mode)
                {
                    text += "｜价目按" + planAlgo + " ¥" + option.Plan.Price.ToString("N2")
                        + "/" + UnitRules.BillUnitFor(planAlgo, UnitRules.RuleForAlgorithm(planAlgo),
                            option.Plan.PieceUnit ?? option.Unit) + "，单价请核对";
                }

                _algorithmHint.Text = text;
                _algorithmHint.Foreground = Res("Ink2Brush");
            }

            _priceBox.PlaceholderText = area ? "每 ㎡" : length ? "每 米" : "每 " + pieceText;
            RefreshPreview();
        }

        /// <summary>实物单位下拉按算法过滤：长度给「条/米/件」，其余给常用实物单位。</summary>
        private void SyncPieceUnits(bool length)
        {
            var wanted = length ? new[] { "条", "米", "件" } : UnitRules.PhysicalUnits;
            string current = (_pieceBox.Text ?? "").Trim();
            // 长度行不能沿用「张」这种按张的说法；反过来数量行没有值时给「张」。
            if (length && !wanted.Contains(current)) current = "条";
            if (!length && current.Length == 0) current = "张";

            var existing = _pieceBox.Items.OfType<string>().ToList();
            bool loading = _loading;
            _loading = true;
            if (!existing.SequenceEqual(wanted))
            {
                _pieceBox.Items.Clear();
                foreach (string unit in wanted) _pieceBox.Items.Add(unit);
            }

            // 用 SelectedIndex 落值：可编辑下拉只在选中项变化时才刷新输入框里的文字。
            int index = wanted.ToList().IndexOf(current);
            if (index >= 0)
            {
                _pieceBox.SelectedIndex = index;
            }
            else
            {
                _pieceBox.SelectedIndex = -1;
                _pieceBox.Text = current;
            }
            _loading = loading;
        }

        /// <summary>计价条：算一行临时明细，把「计价量 × 单价 = 金额」显示出来（不落库）。</summary>
        private void SchedulePreview()
        {
            if (_previewTimer == null)
            {
                _previewTimer = View.DispatcherQueue.CreateTimer();
                _previewTimer.IsRepeating = false;
                _previewTimer.Interval = TimeSpan.FromMilliseconds(150);
                _previewTimer.Tick += (_, _) => RefreshPreview();
            }
            // 重新起算：连续输入只在停下 150ms 后算一次
            _previewTimer.Stop();
            _previewTimer.Start();
        }

        private void RefreshPreview()
        {
            var line = BuildLineForPreview();
            if (line == null)
            {
                _previewText.Text = "¥0.00";
                _previewNote.Text = "";
                return;
            }

            string unit = line.BillableUnit;
            _previewText.Text = line.Amount.ToString("N2") == "0.00" && line.Price <= 0
                ? "¥0.00"
                : "¥" + line.Amount.ToString("N2");
            _previewNote.Text = line.BillableQty.ToString("0.##") + " " + unit
                                + " × ¥" + line.EffectivePrice.ToString("N2") + "/" + unit;

            string warn = "";
            if (line.IsArea && (line.WidthCm <= 0 || line.HeightCm <= 0)) warn = "待填长边 / 短边";
            else if (line.IsLength && line.LengthM <= 0) warn = "待填长度";
            else if (line.Price <= 0) warn = "待填单价";
            else if (line.IsMinPriceApplied) warn = line.BelowFloorText;

            if (warn.Length > 0)
            {
                _previewNote.Text = warn;
                _previewNote.Foreground = Res("WarnBrush");
                _previewBar.Background = Res("WarnSoftBrush");
                _previewText.Foreground = Res("Ink2Brush");
            }
            else
            {
                _previewNote.Foreground = Res("Ink3Brush");
                _previewBar.Background = Res("BrandSoftBrush");
                _previewText.Foreground = Res("BrandDeepBrush");
            }
        }

        private OrderLineV2 BuildLineForPreview()
        {
            try { return BuildLine(false, out _); }
            catch { return null; }
        }

        private OrderLineV2 BuildLine(bool validate, out string error)
        {
            var existing = _existing;
            error = "";
            var option = SelectedUnitOption();
            string mode = CurrentAlgorithm();
            string rule = CurrentRule();
            string unit = option.Unit;
            string item = (_itemBox.Text ?? "").Trim();
            string spec = (_specBox.Text ?? "").Trim();
            int qty = Math.Max(1, (int)Math.Round((double)Num(_qtyBox)));
            decimal price = Num(_priceBox);
            decimal min = Num(_minBox);
            // 实物单位以手填/下拉为准；没填才退回产品预设
            string pieceUnit = (_pieceBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(pieceUnit)) pieceUnit = option.Plan?.PieceUnit;
            if (string.IsNullOrWhiteSpace(pieceUnit)) pieceUnit = existing?.PieceUnit;
            if (string.IsNullOrWhiteSpace(pieceUnit))
                pieceUnit = mode == UnitRules.Area ? "张" : unit;
            bool keepPreset = existing != null
                && !string.IsNullOrWhiteSpace(existing.PresetUnit)
                && string.Equals(existing.Item, item, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.Spec, spec, StringComparison.OrdinalIgnoreCase);
            bool sameCurrentAsExisting = existing != null
                && string.Equals(UnitRules.Normalize(existing.Unit), UnitRules.Normalize(unit), StringComparison.OrdinalIgnoreCase)
                && existing.Price == price;
            string costRule = _appliedPlan != null
                              && _appliedPlan.CostUnitPrice > 0m
                              && !string.Equals(_appliedPlan.CostRule, "none", StringComparison.OrdinalIgnoreCase)
                ? _appliedPlan.CostRule
                : (existing != null && !string.IsNullOrWhiteSpace(existing.CostRule)
                    ? existing.CostRule
                    : AutoCostTag(mode, rule));

            var line = new OrderLineV2
            {
                Item = item,
                Spec = spec,
                PieceUnit = pieceUnit,
                CurrentPlanCode = option.Plan?.PlanCode
                                   ?? (sameCurrentAsExisting ? existing.CurrentPlanCode : ""),
                Mode = mode,
                Rule = rule,
                Unit = unit,
                Qty = qty,
                // 两槽尺寸按算法落位：面积 → 宽(长边)/高(短边)，长度 → 实际长度；
                // 当前算法用不到的槽保留原值，避免改算法顺手把历史尺寸抹掉。
                WidthCm = mode == UnitRules.Area ? Num(_longBox) : (existing?.WidthCm ?? 0m),
                HeightCm = mode == UnitRules.Area ? Num(_shortBox) : (existing?.HeightCm ?? 0m),
                LengthCm = mode == UnitRules.Length ? Num(_longBox) : (existing?.LengthCm ?? 0m),
                Price = Math.Round(price, 2),
                MinPrice = Math.Round(min, 2),
                Requisition = (_reqBox.Text ?? "").Trim(),
                LineNote = (_noteBox.Text ?? "").Trim(),
                CostRule = costRule,
                CostUnitPrice = Math.Round(_costPrice, 2),
                CostNote = _costNote,
                ManualOverride = _manualOverride,
                OverrideReason = _overrideReason
            };

            if (keepPreset)
                line.CopyPresetFrom(existing);
            else if (_appliedPlan != null)
                line.CapturePresetFromPlan(_appliedPlan);
            else
                line.CapturePreset();

            if (option.Plan != null)
            {
                line.PriceSource = line.CurrentPlanCode == line.PresetPlanCode
                                   && string.Equals(UnitRules.Normalize(line.Unit), UnitRules.Normalize(line.PresetUnit), StringComparison.OrdinalIgnoreCase)
                                   && line.Price == line.PresetPrice
                    ? OrderLineV2.PriceSourcePreset
                    : OrderLineV2.PriceSourceVariant;
            }
            else if (sameCurrentAsExisting)
            {
                line.PriceSource = existing.PriceSource;
                // 整行重建的坑：来源标留着、出处文本丢了，会出现「协」角标但查不到是谁给的价
                line.AgreementText = existing.AgreementText ?? "";
            }
            else
            {
                line.PriceSource = string.Equals(UnitRules.Normalize(line.Unit), UnitRules.Normalize(line.PresetUnit), StringComparison.OrdinalIgnoreCase)
                                   && line.Price == line.PresetPrice
                    ? OrderLineV2.PriceSourcePreset
                    : OrderLineV2.PriceSourceManual;
            }

            if (option.Plan == null && existing != null
                && !string.Equals(UnitRules.Normalize(existing.Unit), UnitRules.Normalize(unit), StringComparison.OrdinalIgnoreCase))
            {
                line.ManualOverride = true;
                if (string.IsNullOrWhiteSpace(line.OverrideReason))
                    line.OverrideReason = "编辑弹窗改计价单位";
            }

            if (!validate) return line;

            if (line.Item.Length == 0) { error = "项目不能为空。"; return line; }
            if (line.Qty <= 0) { error = "数量必须大于 0。"; return line; }
            if (line.Mode.Length == 0) { error = "这个单位还没有配置算法，请先到「基础字典 → 计量单位」配置。"; return line; }
            if (line.IsArea && (line.WidthCm <= 0 || line.HeightCm <= 0))
            {
                error = "面积产品必须填长边和短边（cm）。";
                return line;
            }
            if (line.IsLength && line.LengthM <= 0)
            {
                error = "长度产品必须填实际长度（cm）。";
                return line;
            }
            if (line.Price <= 0) { error = "单价必须大于 0。"; return line; }
            if (line.ManualOverride && line.OverrideReason.Length == 0)
            {
                error = "勾选人工改口径后，必须填写原因。";
                return line;
            }
            return line;
        }

        private void ApplyProduct(V2ProductPlan p)
        {
            if (p == null) return;
            _loading = true;
            _appliedPlan = p;
            _itemBox.Text = p.Item;
            _specBox.Text = p.Spec;
            _autoBusy = true;
            _productBox.Text = ProductDisplay(p);
            _autoBusy = false;
            RefreshSpecSuggestions("");
            RefreshUnits(p.Unit, true);
            _qtyBox.Text = Math.Max(1, p.Pack).ToString("0");
            _priceBox.Text = p.Price.ToString("0.##");
            _minBox.Text = p.MinPrice.ToString("0.##");
            // 实物单位跟着产品走（产品是什么就默认什么），用户仍可手改
            if (!string.IsNullOrWhiteSpace(p.PieceUnit)) _pieceBox.Text = p.PieceUnit;
            _costPrice = p.CostUnitPrice;
            _costNote = p.CostNote ?? "";
            string meta = string.IsNullOrWhiteSpace(p.SourceNote)
                ? "产品来自主界面「项目产品」；成本口径在后台维护，开单界面不显示。"
                : p.SourceNote + " · 单价 ¥" + p.Price.ToString("N2") + "/" + p.Unit;
            _productMetaText.Text = meta;
            _loading = false;
            UpdateDynamic();

            // 单位列表重建后，部分选择事件会晚于本方法触发；再排一次队，
            // 把单位选中态和产品摘要稳定回来。
            View.DispatcherQueue.TryEnqueue(() =>
            {
                _loading = true;
                int unitIndex = _unitOptions.FindIndex(x =>
                    string.Equals(x.Unit, UnitRules.Normalize(p.Unit), StringComparison.OrdinalIgnoreCase));
                if (unitIndex >= 0) _unitBox.SelectedIndex = unitIndex;
                _productMetaText.Text = meta;
                _loading = false;
            });
        }

        private static string ProductDisplay(V2ProductPlan p) => OrderEntryUsageStore.BadgeOf(p) + p.Display;

        private static TextBlock L(string text) => new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("Ink2Brush")
        };

        private static Brush Res(string key) =>
            Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        private static bool ContainsAll(string text, string query)
        {
            foreach (string token in (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if ((text ?? "").IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        private static string QuickHay(V2ProductPlan p) =>
            (p.Item ?? "") + " " + (p.Spec ?? "") + " " + (p.SourceNote ?? "") + " " + (p.Unit ?? "");

        private static decimal Num(TextBox box)
        {
            if (box == null) return 0m;
            if (!decimal.TryParse((box.Text ?? "").Replace("¥", "").Replace(",", "").Trim(), out decimal v))
                return 0m;
            return Math.Max(0m, v);
        }

        /// <summary>尺寸框回显：没填（0/空）就留空，不预填默认尺寸。</summary>
        private static string Dim(decimal? v) =>
            v.HasValue && v.Value > 0 ? v.Value.ToString("0.##") : "";
    }
}