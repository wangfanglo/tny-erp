using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;
using WinUI.TableView;

namespace TNYERP.Pages
{
    public sealed partial class DictionaryPage : Page
    {
        private List<DictionaryEntry> _rows = new();
        private string _category = "unit";
        private bool _loading;

        public DictionaryPage()
        {
            this.InitializeComponent();

            PaneSplitter.AttachColumns(DictionarySplitGrid, "dictionary-categories", 0.16, 0, 1, 240, 560);

            RefreshAll();
            DictionaryStore.Changed += OnDictionaryChanged;

            Perm.Attach(this, new Dictionary<string, string>
            {
                { "＋ 新增字典项", "dict.manage" },
                { "编辑所选", "dict.manage" },
                { "启用 / 停用", "dict.manage" },
                { "删除单位", "dict.manage" }
            });
        }

        private void OnDictionaryChanged() => RefreshAll();

        private void RefreshAll()
        {
            string selectedKey = (CategoryList.SelectedItem as DictionaryCategory)?.Key ?? _category;
            var categories = DictionaryStore.Categories();

            _loading = true;
            CategoryList.ItemsSource = categories;
            int index = categories.FindIndex(x => x.Key == selectedKey);
            if (index < 0) index = 0;
            CategoryList.SelectedIndex = index;
            _loading = false;

            _category = categories.Count > 0 ? categories[index].Key : "unit";
            CurrentCategory.Text = DictionaryStore.CategoryName(_category);
            TopCount.Text = DictionaryStore.Items.Count.ToString();
            RefreshEntries();
        }

        private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var cat = CategoryList.SelectedItem as DictionaryCategory;
            if (cat == null) return;
            _category = cat.Key;
            CurrentCategory.Text = cat.Name;
            RefreshEntries();
        }

        private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RefreshEntries();

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => RefreshEntries();

        private void RefreshEntries()
        {
            if (DictTable == null) return;

            string kw = (DictSearch?.Text ?? string.Empty).Trim();
            string status = SelectedText(StatusBox, "全部状态");

            _rows = DictionaryStore.Items.Where(x =>
                x.Category == _category &&
                (status == "全部状态" || x.EnabledText == status) &&
                (kw.Length == 0 || x.SearchText.Contains(kw.ToLowerInvariant()))
            ).OrderBy(x => x.Sort).ThenBy(x => x.Name).ToList();

            DictTable.ItemsSource = _rows;
            // 算法是计量单位专属列；纸张、工序、外协、结算、客户等级不显示。
            if (AlgorithmColumn != null)
                AlgorithmColumn.Visibility = _category == "unit" ? Visibility.Visible : Visibility.Collapsed;

            // 所有分类都允许删除；确认框会按分类统计引用，历史单据仍保留原文字。
            if (DeleteEntryButton != null)
                DeleteEntryButton.Visibility = Visibility.Visible;

            int enabled = DictionaryStore.Items.Count(x => x.Category == _category && x.Enabled);
            DictCount.Text = "共 " + _rows.Count + " 条 · 启用 " + enabled;
        }

        private static string SelectedText(ComboBox box, string fallback)
        {
            if (box?.SelectedItem is ComboBoxItem item && item.Content is string s) return s;
            return fallback;
        }

        private void OnListDoubleTapped(object sender, TableViewRowDoubleTappedEventArgs e)
        {
            if (e.Item is DictionaryEntry) OnEditEntry(sender, null);
        }

        private async void OnAddEntry(object sender, RoutedEventArgs e)
        {
            await ShowEntryDialog(null);
        }

        private async void OnEditEntry(object sender, RoutedEventArgs e)
        {
            var entry = DictTable.SelectedItem as DictionaryEntry;
            if (entry == null)
            {
                await Tip("先选一条字典项", "选中字典项 → 编辑所选");
                return;
            }
            await ShowEntryDialog(entry);
        }

        private async void OnToggleEntry(object sender, RoutedEventArgs e)
        {
            var entry = DictTable.SelectedItem as DictionaryEntry;
            if (entry == null)
            {
                await Tip("先选一条字典项", "选中字典项 → 启用 / 停用");
                return;
            }

            bool target = !entry.Enabled;
            if (!DictionaryStore.SetEnabled(entry, target))
            {
                await Tip("启停失败", StorageAlert.LastMessage);
                return;
            }
            Audit.Log("基础字典", entry.Enabled ? "启用字典项" : "停用字典项",
                entry.Code, DictionaryStore.CategoryName(entry.Category) + " · " + entry.DisplayValue);
        }

        private async void OnDeleteEntry(object sender, RoutedEventArgs e)
        {
            var entry = DictTable.SelectedItem as DictionaryEntry;
            if (entry == null)
            {
                await Tip("先选一条字典项", "选中字典项 → 删除字典项");
                return;
            }

            var (used, scope) = CountReferences(entry);
            string categoryName = DictionaryStore.CategoryName(entry.Category);
            string warning = used > 0
                ? "当前有 " + used + " " + scope + "使用「" + entry.DisplayValue + "」。删除后这些记录不会自动替换；历史单据保留原文字，但下拉/选择列表将不再出现该值。非必要建议先改用「启用 / 停用」。"
                : "删除后该字典项会从「" + categoryName + "」列表移除；已保存的历史单据保留原文字。";

            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "删除" + categoryName + " · " + entry.DisplayValue,
                Content = warning,
                PrimaryButtonText = "确认删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            if (!DictionaryStore.DeleteEntry(entry))
            {
                await Tip("删除失败", StorageAlert.LastMessage);
                return;
            }
            Audit.Log("基础字典", "删除字典项", entry.Code,
                DictionaryStore.CategoryName(entry.Category) + " · " + entry.DisplayValue
                + (string.IsNullOrWhiteSpace(entry.Algorithm) ? "" : " · " + entry.Algorithm));
        }

        /// <summary>按分类统计当前业务数据里对该字典值的引用，供删除确认提示。</summary>
        private static (int Used, string Scope) CountReferences(DictionaryEntry entry)
        {
            if (entry.Category == "employeeRole")
            {
                string roleName = (entry.Name ?? "").Trim();
                string roleValue = (entry.DisplayValue ?? "").Trim();
                return (AppConfig.Employees.Count(x =>
                    (roleName.Length > 0 && Contains(x.Role, roleName))
                    || (roleValue.Length > 0 && Contains(x.Role, roleValue))),
                    "名员工");
            }

            string value = (entry.DisplayValue ?? "").Trim();
            if (value.Length == 0) return (0, "条记录");

            switch (entry.Category)
            {
                case "unit":
                    string unitKey = UnitRules.Normalize(value);
                    return (SampleData.Prices.Count(p =>
                        string.Equals(UnitRules.Normalize(p.UnitText), unitKey, StringComparison.OrdinalIgnoreCase)),
                        "条价目");

                case "paper":
                    return (SampleData.Stock.Count(x => Contains(x.Name, value) || Contains(x.Spec, value)),
                        "条库存记录");

                case "process":
                    // 生产阶段直接写在工单状态上，这里按状态名统计在制工单
                    return (SampleData.Orders.Count(x => string.Equals((x.Status ?? "").Trim(), value, StringComparison.OrdinalIgnoreCase)),
                        "张工单");

                case "outsource":
                    return (SampleData.Outsources.Count(x => Contains(x.Vendor, value))
                        + SampleData.Purchases.Count(x => Contains(x.Supplier, value))
                        + SampleData.Stock.Count(x => Contains(x.Supplier, value)),
                        "条外协/采购/库存记录");

                case "settlement":
                    return (SampleData.Customers.Count(x => Contains(x.Settlement, value))
                        + SampleData.Orders.Count(x => Contains(x.Settlement, value)),
                        "条客户/工单记录");

                case "customerTier":
                    return (SampleData.Customers.Count(x => Contains(x.Tier, value)),
                        "位客户");

                default:
                    return (0, "条记录");
            }
        }

        private static bool Contains(string haystack, string needle) =>
            !string.IsNullOrWhiteSpace(haystack)
            && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private async Task ShowEntryDialog(DictionaryEntry editing)
        {
            bool isEdit = editing != null;
            string category = isEdit ? editing.Category : _category;

            var name = new TextBox { Text = isEdit ? editing.Name : "", PlaceholderText = "显示名称" };
            var code = new TextBox { Text = isEdit ? editing.Code : "", PlaceholderText = "按名称自动生成" };
            var value = new TextBox { Text = isEdit ? editing.Value : "", PlaceholderText = "默认同名称" };
            var sort = new NumberBox
            {
                Value = isEdit ? editing.Sort : 10,
                Minimum = 0,
                Maximum = 9999,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var enabled = new ToggleSwitch
            {
                IsOn = isEdit ? editing.Enabled : true,
                OnContent = "启用",
                OffContent = "停用"
            };
            var note = new TextBox
            {
                Text = isEdit ? editing.Note : "",
                PlaceholderText = "用途说明（可不填）",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 64
            };

            RadioButtons algorithmButtons = null;
            if (category == "unit")
            {
                string algorithm = UnitRules.NormalizeAlgorithm(isEdit ? editing.Algorithm : UnitRules.Count);
                if (algorithm.Length == 0) algorithm = UnitRules.Count;

                algorithmButtons = new RadioButtons { MaxColumns = 3, FontSize = 12 };
                algorithmButtons.Items.Add("数量");
                algorithmButtons.Items.Add("面积");
                algorithmButtons.Items.Add("长度");
                algorithmButtons.SelectedIndex = algorithm == UnitRules.Area ? 1 : (algorithm == UnitRules.Length ? 2 : 0);
            }

            // 新增时编码、字典值跟随名称；手动改过之后就停止覆盖，编辑已有项也默认保留原值。
            bool codeAuto = !isEdit;
            bool valueAuto = !isEdit;
            bool syncing = false;
            name.TextChanged += (_, _) =>
            {
                if (syncing) return;
                string text = (name.Text ?? "").Trim();
                if (codeAuto)
                {
                    syncing = true;
                    code.Text = CodeRules.Generate(text, category,
                        DictionaryStore.Items.Where(x => x.Category == category && x != editing).Select(x => x.Code),
                        code.Text);
                    syncing = false;
                }
                if (valueAuto)
                {
                    syncing = true;
                    value.Text = text;
                    syncing = false;
                }
            };
            code.TextChanged += (_, _) =>
            {
                if (!syncing) codeAuto = false;
            };
            value.TextChanged += (_, _) =>
            {
                if (!syncing) valueAuto = false;
            };

            var panel = new StackPanel { Width = 540, Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                Text = "分类：" + DictionaryStore.CategoryName(category),
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
            });

            var fields = new Grid { ColumnSpacing = 8 };
            for (int i = 0; i < 3; i++)
                fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var nameField = Field("名称", name);
            Grid.SetColumn(nameField, 0);
            fields.Children.Add(nameField);
            var codeField = Field("编码", code);
            Grid.SetColumn(codeField, 1);
            fields.Children.Add(codeField);
            var valueField = Field("字典值", value);
            Grid.SetColumn(valueField, 2);
            fields.Children.Add(valueField);
            panel.Children.Add(fields);
            panel.Children.Add(new TextBlock
            {
                Text = isEdit
                    ? "编码不随名称自动改动；如需调整可手动修改。"
                    : "编码按名称自动生成（拼音/英文 + 数字），同分类重复时追加 _2；手动修改后不再自动覆盖。",
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                TextWrapping = TextWrapping.Wrap
            });

            if (algorithmButtons != null)
            {
                panel.Children.Add(Label("算法"));
                panel.Children.Add(algorithmButtons);
            }

            var metaRow = new Grid { ColumnSpacing = 8 };
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var sortField = Field("排序", sort);
            var statusField = Field("状态", enabled);
            enabled.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(sortField, 0);
            Grid.SetColumn(statusField, 1);
            metaRow.Children.Add(sortField);
            metaRow.Children.Add(statusField);
            panel.Children.Add(metaRow);
            panel.Children.Add(Label("备注"));
            panel.Children.Add(note);

            while (true)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = this.XamlRoot,
                    Title = (isEdit ? "编辑字典项" : "新增字典项") + " · " + DictionaryStore.CategoryName(category),
                    Content = panel,
                    PrimaryButtonText = isEdit ? "保存" : "新增",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                // 弹窗关闭后释放内容面板，否则校验失败再次打开时会因 panel 仍属于旧弹窗而报
                // “Element is already the child of another element”。
                dialog.Content = null;

                string trimCode = (code.Text ?? "").Trim();
                string trimName = (name.Text ?? "").Trim();
                string trimValue = (value.Text ?? "").Trim();
                if (trimCode.Length == 0 || trimName.Length == 0)
                {
                    await Tip("编码和名称不能为空", "编码用于唯一标识，名称用于界面显示；请补齐后再保存。");
                    continue;
                }
                if (DictionaryStore.Items.Any(x => x.Category == category &&
                    x.Code.Equals(trimCode, StringComparison.OrdinalIgnoreCase) &&
                    x != editing))
                {
                    await Tip("编码重复", "当前分类下已有编码「" + trimCode + "」，请换一个。");
                    continue;
                }

                string algorithm = "";
                if (category == "unit")
                {
                    int ai = algorithmButtons.SelectedIndex;
                    algorithm = ai == 1 ? UnitRules.Area : (ai == 2 ? UnitRules.Length : UnitRules.Count);
                }

                if (isEdit)
                {
                    var updated = new DictionaryEntry
                    {
                        Category = category,
                        Code = trimCode,
                        Name = trimName,
                        Value = trimValue,
                        Sort = (int)(sort.Value),
                        Enabled = enabled.IsOn,
                        Note = (note.Text ?? "").Trim(),
                        Algorithm = algorithm
                    };
                    if (!DictionaryStore.UpdateEntry(updated, editing.Code))
                    {
                        await Tip("保存失败", StorageAlert.LastMessage);
                        continue;
                    }
                    Audit.Log("基础字典", "修改字典项", updated.Code,
                        DictionaryStore.CategoryName(category) + " · " + trimName
                        + (category == "unit" ? " · " + algorithm : ""));
                }
                else
                {
                    var entry = new DictionaryEntry
                    {
                        Category = category,
                        Code = trimCode,
                        Name = trimName,
                        Value = trimValue,
                        Sort = (int)(sort.Value),
                        Enabled = enabled.IsOn,
                        Note = (note.Text ?? "").Trim(),
                        Algorithm = algorithm
                    };
                    if (!DictionaryStore.InsertEntry(entry))
                    {
                        await Tip("新增失败", StorageAlert.LastMessage);
                        continue;
                    }
                    Audit.Log("基础字典", "新增字典项", trimCode,
                        DictionaryStore.CategoryName(category) + " · " + trimName
                        + (category == "unit" ? " · " + algorithm : ""));
                }
                return;
            }
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        }

        private static StackPanel Field(string label, Control input)
        {
            var stack = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12 });
            stack.Children.Add(input);
            return stack;
        }

        private async Task Tip(string title, string message)
        {
            await new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = title,
                Content = message,
                CloseButtonText = "知道了"
            }.ShowAsync();
        }
    }
}
