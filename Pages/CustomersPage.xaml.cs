using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Pages
{
    public sealed partial class CustomersPage : Page
    {
        private const string AllTier = "全部分级";
        private const string AllSettlement = "全部结算";
        private const string AutoTier = "自动（按规则）";

        private List<Customer> _all = new();
        private List<Customer> _rows = new();
        private string _tier = AllTier;
        private string _settlement = AllSettlement;

        /// <summary>新增客户时去联系人弹窗再回来，用这份快照还原已填内容。</summary>
        private sealed class CustomerEditorSeed
        {
            public string Name { get; set; } = "";
            public string Contact { get; set; } = "";
            public string Phone { get; set; } = "";
            public string Settlement { get; set; } = "现结";
            public string Tier { get; set; } = AutoTier;
            public string ContactScope { get; set; } = "";
        }

        public CustomersPage()
        {
            this.InitializeComponent();

            _all = TnyerpDb.LoadCustomers();
            CustomerTier.RefreshAll(_all);
            SyncTierChips();
            ApplyFilter();

            SampleData.OrdersChanged += OnBusinessDataChanged;
            Unloaded += (_, _) => SampleData.OrdersChanged -= OnBusinessDataChanged;
        }

        private void ReloadCustomersFromDb()
        {
            _all = TnyerpDb.LoadCustomers();
            CustomerTier.RefreshAll(_all);
        }

        private void OnBusinessDataChanged()
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ReloadCustomersFromDb();
                ApplyFilter();
            });
        }

        private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            ApplyFilter();
        }

        private void OnTierChipClick(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton chip && chip.Tag is string tag)
            {
                _tier = tag;
            }
            SyncTierChips();
            ApplyFilter();
        }

        private void OnSettlementChanged(object sender, SelectionChangedEventArgs e)
        {
            _settlement = SettlementBox?.SelectedItem is ComboBoxItem item && item.Content is string text
                ? text : AllSettlement;
            ApplyFilter();
        }

        private void OnClearFilters(object sender, RoutedEventArgs e)
        {
            _tier = AllTier;
            _settlement = AllSettlement;
            if (SettlementBox != null) SettlementBox.SelectedIndex = 0;
            SyncTierChips();
            ApplyFilter();
        }

        private void SyncTierChips()
        {
            if (TierAllChip == null) return;
            TierAllChip.IsChecked = _tier == AllTier;
            TierHighChip.IsChecked = _tier == CustomerTier.HighValue;
            TierNormalChip.IsChecked = _tier == CustomerTier.Normal;
            TierDormantChip.IsChecked = _tier == CustomerTier.Dormant;
        }

        private void ApplyFilter()
        {
            if (CustomerTable == null) return;

            string kw = (CustomerSearch?.Text ?? string.Empty).Trim();
            var rows = _all.Where(c =>
                    (_tier == AllTier || c.Tier == _tier) &&
                    (_settlement == AllSettlement || c.Settlement == _settlement) &&
                    (kw.Length == 0
                     || c.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || c.Contact.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || c.Phone.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || c.Settlement.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || c.Tier.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || c.NameText.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(c => c.Enabled)
                .ThenByDescending(c => c.Spend)
                .ThenBy(c => c.Name)
                .ToList();

            _rows = rows;
            CustomerTable.ItemsSource = rows;
            if (CustomerTable.SelectedItem is Customer selected && !rows.Contains(selected))
                CustomerTable.SelectedItem = null;
            CountText.Text = "共 " + rows.Count + " 家";
            RefreshFilterChips();
            RefreshKpis();
        }

        private void RefreshFilterChips()
        {
            if (ActiveFilterChips == null) return;
            ActiveFilterChips.Children.Clear();

            if (_tier != AllTier)
                ActiveFilterChips.Children.Add(FilterChip(_tier, () =>
                {
                    _tier = AllTier;
                    SyncTierChips();
                    ApplyFilter();
                }));

            if (_settlement != AllSettlement)
                ActiveFilterChips.Children.Add(FilterChip(_settlement, () =>
                {
                    _settlement = AllSettlement;
                    if (SettlementBox != null) SettlementBox.SelectedIndex = 0;
                    ApplyFilter();
                }));

            ActiveFilters.Visibility = ActiveFilterChips.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private Button FilterChip(string text, Action onClear)
        {
            var chip = new Button
            {
                Content = text + " ×",
                FontSize = 11,
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(10),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBrush"],
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"],
                BorderThickness = new Thickness(1)
            };
            chip.Click += (_, _) => onClear();
            return chip;
        }

        private void RefreshKpis()
        {
            if (KpiTotal == null) return;

            DateTime now = DateTime.Now;
            DateTime monthStart = new DateTime(now.Year, now.Month, 1);
            var active = _all.Where(c => c.Enabled).ToList();

            int addedThisMonth = active.Count(c => c.CreatedAt.HasValue && c.CreatedAt.Value >= monthStart);
            decimal totalSpend = active.Sum(c => c.Spend);
            var high = active.Where(c => CustomerTier.Compute(c, now) == CustomerTier.HighValue).ToList();
            decimal highSpend = high.Sum(c => c.Spend);
            int storedCount = active.Count(c => c.Stored > 0);
            decimal storedTotal = active.Sum(c => c.Stored);
            int dormant = active.Count(c => CustomerTier.Compute(c, now) == CustomerTier.Dormant);
            double share = totalSpend <= 0m ? 0d : (double)(highSpend / totalSpend * 100m);

            KpiTotal.Text = active.Count.ToString();
            KpiTotalHint.Text = "本月新增 " + addedThisMonth + " 家";
            KpiHigh.Text = high.Count.ToString();
            KpiHighHint.Text = "贡献 " + share.ToString("0.#") + "% 营业额";
            KpiStored.Text = "¥" + storedTotal.ToString("N2");
            KpiStoredHint.Text = storedCount + " 家有余额";
            KpiDormant.Text = dormant.ToString();
            KpiDormantHint.Text = "超 " + CustomerTier.DormantDays + " 天未下单 · 规则口径";
        }

        private void OnRowMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.DataContext is Customer c)
                CustomerTable.SelectedItem = c;
        }

        private void OnRowContactsClick(object sender, RoutedEventArgs e) => _ = OpenContacts();
        private void OnRowEditClick(object sender, RoutedEventArgs e) => _ = OpenEditor();
        private void OnRowToggleClick(object sender, RoutedEventArgs e) => _ = ToggleSelected();

        private async System.Threading.Tasks.Task OpenContacts()
        {
            // 「联系人」不再单开小弹窗，直接开编辑弹窗并停在第 2 页；
            // 页签里的联系人面板是即时落库的，看完点「完成」就关。
            if (CustomerTable.SelectedItem is Customer c) await ShowCustomerEditorTabs(c, 1);
        }

        private async System.Threading.Tasks.Task OpenEditor()
        {
            // 编辑走标签页版本（基本信息 / 联系人 / 协议价 / 账户与流水）；新增仍用原来的单页弹窗
            if (CustomerTable.SelectedItem is Customer c) await ShowCustomerEditorTabs(c);
        }

        private async void OnAddCustomer(object sender, RoutedEventArgs e)
        {
            await ShowCustomerEditor(null);
        }

        /// <summary>新增与编辑共用；校验在 PrimaryButtonClick 内完成，失败取消关闭并内联提示。</summary>
        private async System.Threading.Tasks.Task<bool> ShowCustomerEditor(Customer existing, CustomerEditorSeed seed = null)
        {
            bool isNew = existing == null;
            string oldName = existing?.Name ?? "";

            var nameBox = new TextBox { Header = "客户名称 *", PlaceholderText = "必填，例如：城东小学", Text = existing?.Name ?? seed?.Name ?? "" };
            var contactBox = new TextBox { Header = "联系人", PlaceholderText = "王主任 / 刘经理", Text = existing?.Contact ?? seed?.Contact ?? "" };
            var phoneBox = new TextBox { Header = "电话", PlaceholderText = "手机或座机", Text = existing?.Phone ?? seed?.Phone ?? "" };
            var settlementBox = new ComboBox { Header = "结算方式", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in new[] { "现结", "月结 30 天", "预付 50%", "内部" }) settlementBox.Items.Add(s);
            settlementBox.SelectedItem = existing?.Settlement ?? seed?.Settlement;
            if (settlementBox.SelectedIndex < 0) settlementBox.SelectedIndex = 0;

            var tierBox = new ComboBox { Header = "客户分级", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in new[] { AutoTier, CustomerTier.HighValue, CustomerTier.Normal, CustomerTier.Dormant })
                tierBox.Items.Add(s);
            tierBox.SelectedIndex = existing == null
                ? Math.Max(0, new[] { AutoTier, CustomerTier.HighValue, CustomerTier.Normal, CustomerTier.Dormant }.ToList().IndexOf(seed?.Tier ?? AutoTier))
                : existing.ManualTier
                    ? Math.Max(0, new[] { AutoTier, CustomerTier.HighValue, CustomerTier.Normal, CustomerTier.Dormant }.ToList().IndexOf(existing.Tier))
                    : 0;

            string ruleText = existing == null
                ? "规则分级：普通 · 高价值阈值 ¥20,000，超 " + CustomerTier.DormantDays + " 天未下单判沉睡"
                : "规则分级：" + CustomerTier.Compute(existing) + " · 累计 " + existing.SpendText + " · 最近 " + existing.LastOrderText;
            var ruleHint = new TextBlock
            {
                Text = ruleText,
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                TextWrapping = TextWrapping.Wrap
            };

            var enabledSwitch = new ToggleSwitch
            {
                Header = "状态",
                OnContent = "启用",
                OffContent = "停用",
                IsOn = existing?.Enabled ?? true
            };
            enabledSwitch.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;

            var addContactButton = new Button
            {
                Content = "＋ 新增联系人",
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = !string.IsNullOrWhiteSpace(nameBox.Text)
            };
            var contactActionLabel = new TextBlock
            {
                Text = "联系人档案",
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
            };
            var contactAction = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
            contactAction.Children.Add(contactActionLabel);
            if (isNew)
                contactAction.Children.Add(addContactButton);
            else
                contactAction.Children.Add(new TextBlock
                {
                    Text = "在「营业中心 › 联系簿」维护",
                    FontSize = 12,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                    TextWrapping = TextWrapping.Wrap
                });
            contactAction.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;

            var error = new TextBlock
            {
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DangerBrush"],
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            var fields = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (!isNew)
                fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            for (int i = 0; i < 3; i++) fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddEditorField(fields, nameBox, 0, 0);
            AddEditorField(fields, contactBox, 0, 1);
            if (isNew)
            {
                AddEditorField(fields, phoneBox, 1, 0);
                AddEditorField(fields, contactAction, 1, 1);
                AddEditorField(fields, settlementBox, 2, 0);
                AddEditorField(fields, tierBox, 2, 1);
            }
            else
            {
                enabledSwitch.VerticalAlignment = VerticalAlignment.Bottom;
                AddEditorField(fields, enabledSwitch, 0, 2);
                AddEditorField(fields, phoneBox, 1, 0);
                AddEditorField(fields, settlementBox, 1, 1);
                AddEditorField(fields, tierBox, 1, 2);
            }

            var panel = new StackPanel { Spacing = 10, Width = 560 };
            panel.Children.Add(fields);
            panel.Children.Add(ruleHint);
            panel.Children.Add(error);

            string contactScope = seed?.ContactScope ?? "";

            var dialog = new ContentDialog
            {
                Title = isNew ? "新增客户" : "编辑客户",
                Content = panel,
                PrimaryButtonText = isNew ? "保存客户" : "保存修改",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            dialog.Resources["ContentDialogMaxWidth"] = 700.0;
            dialog.Resources["ContentDialogMinWidth"] = 620.0;

            bool openContacts = false;
            Customer pendingContacts = null;
            nameBox.TextChanged += (_, _) =>
            {
                if (addContactButton != null) addContactButton.IsEnabled = (nameBox.Text ?? "").Trim().Length > 0;
            };
            addContactButton.Click += (_, _) =>
            {
                string scope = (nameBox.Text ?? "").Trim();
                if (scope.Length == 0)
                {
                    ShowError(error, "先填写客户名称，再维护该客户下的联系人。");
                    return;
                }
                if (_all.Any(x => x != existing && string.Equals(x.Name, scope, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowError(error, scope + " 已在客户档案里，请直接搜索后维护联系人。");
                    return;
                }
                if (contactScope.Length > 0 && !string.Equals(contactScope, scope, StringComparison.OrdinalIgnoreCase))
                    TnyerpDb.MoveContactsToCustomer(contactScope, scope);
                contactScope = scope;
                pendingContacts = new Customer
                {
                    Name = scope,
                    Contact = (contactBox.Text ?? "").Trim(),
                    Phone = (phoneBox.Text ?? "").Trim(),
                    Settlement = settlementBox.SelectedItem as string ?? "现结",
                    Tier = CustomerTier.Normal,
                    Enabled = true,
                    CreatedAt = DateTime.Now
                };
                openContacts = true;
                dialog.Hide();
            };

            bool saved = false;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                string name = (nameBox.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    ShowError(error, "客户名称不能为空。");
                    args.Cancel = true;
                    return;
                }
                if (_all.Any(x => x != existing && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowError(error, name + " 已在客户档案里，请直接搜索后开单。");
                    args.Cancel = true;
                    return;
                }

                string settlement = settlementBox.SelectedItem as string ?? "现结";
                string tierChoice = tierBox.SelectedItem as string ?? AutoTier;
                bool manual = tierChoice != AutoTier;
                string tier = manual ? tierChoice : CustomerTier.Compute(existing?.Spend ?? 0m, existing?.LastOrder ?? "");
                bool enabled = isNew || enabledSwitch.IsOn;

                var draft = new Customer
                {
                    Id = existing?.Id ?? 0,
                    Name = name,
                    Contact = (contactBox.Text ?? "").Trim(),
                    Phone = (phoneBox.Text ?? "").Trim(),
                    Settlement = settlement,
                    Tier = tier,
                    ManualTier = manual,
                    Spend = existing?.Spend ?? 0m,
                    Stored = existing?.Stored ?? 0m,
                    LastOrder = existing?.LastOrder ?? "",
                    CreatedAt = existing?.CreatedAt ?? DateTime.Now,
                    Enabled = enabled
                };

                if (isNew)
                {
                    try
                    {
                        TnyerpDb.InsertCustomer(draft);
                    }
                    catch (Exception ex)
                    {
                        ShowError(error, "数据库写入失败，本次未建档。\n" + ex.Message);
                        args.Cancel = true;
                        return;
                    }
                    if (contactScope.Length > 0 && !string.Equals(contactScope, name, StringComparison.OrdinalIgnoreCase))
                        TnyerpDb.MoveContactsToCustomer(contactScope, name);
                    SampleData.Customers.Add(draft);
                    ReloadCustomersFromDb();
                    SyncPrimaryContactFromCustomer(draft);
                    Audit.Log("客户", "新增客户", draft.Name,
                        draft.Contact + " · " + draft.Phone + " · " + draft.Settlement + " · " + draft.Tier
                        + (draft.ManualTier ? "（手动指定）" : "（规则）"));
                }
                else
                {
                    bool ok = TnyerpDb.UpdateCustomer(draft, oldName);
                    if (!ok)
                    {
                        ShowError(error, "客户修改未写入数据库，请稍后重试。");
                        args.Cancel = true;
                        return;
                    }
                    bool renamed = !string.Equals(oldName, name, StringComparison.OrdinalIgnoreCase);
                    CopyCustomer(draft, existing);
                    var mirror = SampleData.Customers.FirstOrDefault(x => string.Equals(x.Name, oldName, StringComparison.OrdinalIgnoreCase));
                    if (mirror != null) CopyCustomer(draft, mirror);
                    else SampleData.Customers.Add(draft);
                    ReloadCustomersFromDb();
                    if (renamed) RenameReferencesInMemory(oldName, name);
                    SyncPrimaryContactFromCustomer(draft);
                    Audit.Log("客户", renamed ? "编辑客户并改名" : "编辑客户", draft.Name,
                        (renamed ? "原名 " + oldName + " → " + draft.Name + " · " : "")
                        + draft.Contact + " · " + draft.Phone + " · " + draft.Settlement + " · " + draft.Tier
                        + (draft.ManualTier ? "（手动指定）" : "（规则）"));
                }

                saved = true;
                CustomerTier.RefreshAll(_all);
                ApplyFilter();
            };

            var result = await dialog.ShowAsync();
            if (openContacts && pendingContacts != null)
            {
                // ContentDialog 不能嵌套，先收起新增客户弹窗，再进入原有联系人管理弹窗。
                var draft = pendingContacts;
                await ShowContactManager(draft);
                var primary = TnyerpDb.LoadContacts(draft.Name).FirstOrDefault(x => x.IsPrimary);
                return await ShowCustomerEditor(null, new CustomerEditorSeed
                {
                    Name = draft.Name,
                    Contact = primary?.Name ?? draft.Contact,
                    Phone = primary?.Phone ?? draft.Phone,
                    Settlement = settlementBox.SelectedItem as string ?? "现结",
                    Tier = tierBox.SelectedItem as string ?? AutoTier,
                    ContactScope = draft.Name
                });
            }
            if (isNew && !saved && contactScope.Length > 0
                && !TnyerpDb.LoadCustomers().Any(x => string.Equals(x.Name, contactScope, StringComparison.OrdinalIgnoreCase)))
                TnyerpDb.DeleteContactsForCustomer(contactScope);
            return saved;
        }

        private static void ShowError(TextBlock error, string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }

        private static void AddEditorField(Grid grid, FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        /// <summary>客户主档的联系人 / 电话以主联系人为准；编辑客户时同步回联系人表。</summary>
        private static void SyncPrimaryContactFromCustomer(Customer customer)
        {
            var contacts = TnyerpDb.LoadContacts(customer.Name);
            var primary = contacts.FirstOrDefault(x => x.IsPrimary);
            if (primary != null)
            {
                bool changed = false;
                if (!string.IsNullOrWhiteSpace(customer.Contact)
                    && !string.Equals(primary.Name, customer.Contact.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    primary.Name = customer.Contact.Trim();
                    changed = true;
                }
                if (!string.Equals(primary.Phone, (customer.Phone ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    primary.Phone = (customer.Phone ?? "").Trim();
                    changed = true;
                }
                if (changed) TnyerpDb.UpdateContact(primary);
                return;
            }
            if (string.IsNullOrWhiteSpace(customer.Contact) && string.IsNullOrWhiteSpace(customer.Phone)) return;
            TnyerpDb.InsertContact(new CustomerContact
            {
                CustomerName = customer.Name,
                Name = string.IsNullOrWhiteSpace(customer.Contact) ? "联系人" : customer.Contact.Trim(),
                Role = "负责人",
                Phone = (customer.Phone ?? "").Trim(),
                IsPrimary = true,
                Note = "由客户主档联系人自动带入",
                CreatedAt = DateTime.Now
            });
        }

        private static void CopyCustomer(Customer source, Customer target)
        {
            target.Id = source.Id;
            target.Name = source.Name;
            target.Contact = source.Contact;
            target.Phone = source.Phone;
            target.Settlement = source.Settlement;
            target.Tier = source.Tier;
            target.ManualTier = source.ManualTier;
            target.Spend = source.Spend;
            target.Stored = source.Stored;
            target.LastOrder = source.LastOrder;
            target.CreatedAt = source.CreatedAt;
            target.Enabled = source.Enabled;
        }

        private static void RenameReferencesInMemory(string oldName, string newName)
        {
            foreach (var o in SampleData.Orders.Where(o => o.Customer == oldName)) o.Customer = newName;
            foreach (var r in SampleData.Receivables.Where(r => r.Partner == oldName && r.Direction == "应收"))
                r.Partner = newName;
            foreach (var q in SampleData.Quotes.Where(q => q.Customer == oldName)) q.Customer = newName;
        }

        private async System.Threading.Tasks.Task ToggleSelected()
        {
            if (CustomerTable.SelectedItem is not Customer c) return;

            bool disabling = c.Enabled;
            var dialog = new ContentDialog
            {
                Title = disabling ? "停用客户" : "启用客户",
                Content = disabling
                    ? "停用 " + c.Name + " 后，新开单不再列出该客户；历史工单和账单保留，不会删除。"
                    : "启用 " + c.Name + " 后，新开单会重新列出该客户。",
                PrimaryButtonText = disabling ? "停用" : "启用",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            c.Enabled = !disabling;
            if (!TnyerpDb.UpdateCustomer(c))
            {
                c.Enabled = disabling;
                await new ContentDialog
                {
                    Title = "状态未保存",
                    Content = "数据库写入失败，客户状态保持原样。",
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                }.ShowAsync();
                return;
            }

            Audit.Log("客户", disabling ? "停用客户" : "启用客户", c.Name, c.Tier + " · " + c.Settlement);
            CustomerTier.RefreshAll(_all);
            ApplyFilter();
        }

        /// <summary>联系人管理：按客户继承归属，支持新建 / 编辑 / 删除与联系方式直接修改。</summary>
        private async System.Threading.Tasks.Task ShowContactManager(Customer customer)
        {
            var body = new StackPanel { Spacing = 10, Width = 680 };

            var headGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto }
                }
            };
            var headText = new TextBlock
            {
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["InkBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            var addButton = new Button
            {
                Content = "＋ 新增联系人",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 5, 10, 5)
            };
            Grid.SetColumn(headText, 0);
            Grid.SetColumn(addButton, 2);
            headGrid.Children.Add(headText);
            headGrid.Children.Add(addButton);
            body.Children.Add(headGrid);

            var nameBox = new TextBox { Header = "姓名 *", PlaceholderText = "如：王主任" };
            var roleBox = new TextBox { Header = "身份 / 职务", PlaceholderText = "如：校长 / 财务 / 采购" };
            var phoneBox = new TextBox { Header = "电话", PlaceholderText = "手机或座机" };
            var emailBox = new TextBox { Header = "邮箱", PlaceholderText = "name@company.com" };
            var noteBox = new TextBox { Header = "备注", PlaceholderText = "对接事项、开票信息等" };
            var primaryBox = new CheckBox
            {
                Content = "主联系人（同步客户联系人 / 电话）",
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var form = new Grid { ColumnSpacing = 10, RowSpacing = 6 };
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 4; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var inheritText = new TextBlock
            {
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                Text = "所属客户：" + customer.Name + "（新增联系人自动继承；编辑可修改姓名、身份与联系方式）"
            };
            Grid.SetColumnSpan(inheritText, 3);
            PutContactField(form, inheritText, 0, 0);
            PutContactField(form, nameBox, 1, 0);
            PutContactField(form, roleBox, 1, 1);
            PutContactField(form, phoneBox, 1, 2);
            PutContactField(form, emailBox, 2, 0);
            Grid.SetColumnSpan(noteBox, 2);
            PutContactField(form, noteBox, 2, 1);

            var saveButton = new Button
            {
                Content = "保存联系人",
                Style = (Style)Application.Current.Resources["PrimaryButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(14, 5, 14, 5)
            };
            var resetButton = new Button
            {
                Content = "取消编辑",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 5, 10, 5)
            };
            var actionPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            actionPanel.Children.Add(saveButton);
            actionPanel.Children.Add(resetButton);
            actionPanel.Children.Add(primaryBox);
            Grid.SetColumnSpan(actionPanel, 3);
            PutContactField(form, actionPanel, 3, 0);
            body.Children.Add(form);

            var statusText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
            };
            body.Children.Add(statusText);

            var confirmBar = new Border
            {
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(10, 6, 10, 6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"],
                CornerRadius = new CornerRadius(8)
            };
            var confirmGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = GridLength.Auto }
                }
            };
            var confirmText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var confirmYes = new Button
            {
                Content = "确认删除",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4)
            };
            var confirmNo = new Button
            {
                Content = "取消",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4)
            };
            Grid.SetColumn(confirmText, 0);
            Grid.SetColumn(confirmYes, 1);
            Grid.SetColumn(confirmNo, 2);
            confirmGrid.Children.Add(confirmText);
            confirmGrid.Children.Add(confirmYes);
            confirmGrid.Children.Add(confirmNo);
            confirmBar.Child = confirmGrid;
            body.Children.Add(confirmBar);

            var listHeader = new Grid
            {
                Height = 30,
                ColumnSpacing = 6,
                Padding = new Thickness(8, 0, 8, 0),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TableHeaderBrush"],
                BorderThickness = new Thickness(0, 1, 0, 1),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"]
            };
            foreach (double width in new[] { 40d, 120d, 100d, 140d, 140d })
                listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            AddContactHeader(listHeader, 0, "主");
            AddContactHeader(listHeader, 1, "姓名");
            AddContactHeader(listHeader, 2, "身份 / 职务");
            AddContactHeader(listHeader, 3, "电话");
            AddContactHeader(listHeader, 4, "操作", true);
            body.Children.Add(listHeader);

            var listPanel = new StackPanel { Spacing = 0 };
            body.Children.Add(listPanel);

            var contacts = new List<CustomerContact>();
            long editingId = 0;
            long pendingDeleteId = 0;

            void ResetForm()
            {
                editingId = 0;
                nameBox.Text = "";
                roleBox.Text = "";
                phoneBox.Text = "";
                emailBox.Text = "";
                noteBox.Text = "";
                primaryBox.IsChecked = false;
                primaryBox.IsEnabled = true;
                saveButton.Content = "保存联系人";
            }

            void RefreshContacts()
            {
                contacts.Clear();
                contacts.AddRange(TnyerpDb.LoadContacts(customer.Name));
                headText.Text = "客户：" + customer.Name + " · " + contacts.Count + " 名联系人";
                listPanel.Children.Clear();
                if (contacts.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "暂无联系人，点「＋ 新增联系人」建档。",
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                        Padding = new Thickness(8, 10, 8, 10)
                    });
                    return;
                }

                foreach (var ct in contacts)
                {
                    CustomerContact current = ct;
                    var row = new Grid
                    {
                        ColumnSpacing = 8,
                        Padding = new Thickness(8, 6, 8, 6),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"]
                    };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                    AddContactCell(row, 0, current.IsPrimary ? "主" : "", 0);
                    AddContactCell(row, 1, current.Name, 0);
                    AddContactCell(row, 2, current.RoleText, 1);
                    AddContactCell(row, 3, current.PhoneText, 1);

                    var ops = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        HorizontalAlignment = HorizontalAlignment.Right
                    };
                    var editBtn = new Button
                    {
                        Content = "编辑",
                        Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                        FontSize = 11,
                        Padding = new Thickness(8, 3, 8, 3)
                    };
                    editBtn.Click += (_, _) =>
                    {
                        editingId = current.Id;
                        nameBox.Text = current.Name;
                        roleBox.Text = current.Role;
                        phoneBox.Text = current.Phone;
                        emailBox.Text = current.Email;
                        noteBox.Text = current.Note;
                        primaryBox.IsChecked = current.IsPrimary;
                        primaryBox.IsEnabled = !current.IsPrimary;
                        saveButton.Content = "保存修改";
                        statusText.Text = "正在编辑 " + current.Name + "，保存后立即写库。";
                        form.StartBringIntoView();
                    };
                    var delBtn = new Button
                    {
                        Content = "删除",
                        Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                        FontSize = 11,
                        Padding = new Thickness(8, 3, 8, 3)
                    };
                    delBtn.Click += (_, _) =>
                    {
                        pendingDeleteId = current.Id;
                        confirmText.Text = "确认删除联系人「" + current.Name + "」？删除后不可恢复。";
                        confirmBar.Visibility = Visibility.Visible;
                    };
                    ops.Children.Add(editBtn);
                    ops.Children.Add(delBtn);
                    Grid.SetColumn(ops, 4);
                    row.Children.Add(ops);
                    listPanel.Children.Add(row);
                }
            }

            addButton.Click += (_, _) =>
            {
                ResetForm();
                statusText.Text = "新增联系人将归入客户「" + customer.Name + "」，电话为必填。";
                form.StartBringIntoView();
                nameBox.Focus(FocusState.Programmatic);
            };
            resetButton.Click += (_, _) =>
            {
                ResetForm();
                statusText.Text = "已取消编辑。";
            };
            confirmNo.Click += (_, _) =>
            {
                pendingDeleteId = 0;
                confirmBar.Visibility = Visibility.Collapsed;
            };
            confirmYes.Click += (_, _) =>
            {
                long deleting = pendingDeleteId;
                bool deletingPrimary = contacts.FirstOrDefault(x => x.Id == deleting)?.IsPrimary == true;
                if (deleting > 0 && TnyerpDb.DeleteContact(deleting))
                {
                    Audit.Log("客户联系人", "删除联系人", customer.Name, "id=" + deleting);
                    statusText.Text = "联系人已删除。";
                    if (editingId == deleting) ResetForm();
                    if (deletingPrimary)
                    {
                        // 删掉主联系人后，优先把剩余第一位联系人或下一位主联系人顶上来。
                        var remaining = TnyerpDb.LoadContacts(customer.Name);
                        var next = remaining.FirstOrDefault(x => x.IsPrimary) ?? remaining.FirstOrDefault();
                        if (next != null)
                        {
                            next.IsPrimary = true;
                            TnyerpDb.UpdateContact(next);
                            customer.Contact = next.Name;
                            customer.Phone = next.Phone;
                        }
                        else
                        {
                            customer.Contact = "";
                            customer.Phone = "";
                        }
                        TnyerpDb.UpdateCustomer(customer);
                        ApplyFilter();
                    }
                }
                else statusText.Text = "删除失败，请稍后重试。";
                pendingDeleteId = 0;
                confirmBar.Visibility = Visibility.Collapsed;
                RefreshContacts();
            };
            saveButton.Click += (_, _) =>
            {
                string name = (nameBox.Text ?? "").Trim();
                string phone = (phoneBox.Text ?? "").Trim();
                string email = (emailBox.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    statusText.Text = "联系人姓名不能为空。";
                    return;
                }
                if (phone.Length == 0 && email.Length == 0)
                {
                    statusText.Text = "至少填写电话或邮箱，便于直接联系。";
                    return;
                }
                if (contacts.Any(x => x.Id != editingId
                    && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Phone, phone, StringComparison.OrdinalIgnoreCase)))
                {
                    statusText.Text = "该客户下已有同名同电话的联系人。";
                    return;
                }

                var existing = contacts.FirstOrDefault(x => x.Id == editingId);
                bool firstContact = contacts.Count == 0 && editingId == 0;
                bool makePrimary = primaryBox.IsChecked == true || firstContact;
                var draft = new CustomerContact
                {
                    Id = editingId,
                    CustomerName = customer.Name,
                    Name = name,
                    Role = (roleBox.Text ?? "").Trim(),
                    Phone = phone,
                    Email = email,
                    IsPrimary = makePrimary,
                    Note = (noteBox.Text ?? "").Trim(),
                    CreatedAt = existing?.CreatedAt ?? DateTime.Now
                };

                if (draft.IsPrimary)
                {
                    foreach (var other in contacts.Where(x => x.IsPrimary && x.Id != draft.Id).ToList())
                    {
                        other.IsPrimary = false;
                        TnyerpDb.UpdateContact(other);
                    }
                }
                bool ok = editingId > 0 ? TnyerpDb.UpdateContact(draft) : TnyerpDb.InsertContact(draft);
                if (!ok)
                {
                    statusText.Text = "保存失败：可能已存在同名同电话联系人，或数据库写入失败。";
                    return;
                }
                if (draft.IsPrimary)
                {
                    // 主联系人是客户主档的对外联系人与电话，保存后同步回列表和数据库。
                    customer.Contact = draft.Name;
                    customer.Phone = draft.Phone;
                    TnyerpDb.UpdateCustomer(customer);
                    ApplyFilter();
                }
                Audit.Log("客户联系人", editingId > 0 ? "编辑联系人" : "新增联系人", customer.Name,
                    draft.Name + " · " + draft.Role + " · " + draft.Phone + " · " + draft.Email);
                ResetForm();
                RefreshContacts();
                statusText.Text = "已保存。";
            };

            // 列表在前、编辑表单在后；新增或编辑时把表单带入视野，避免长列表把操作区挤出弹窗。
            body.Children.Clear();
            body.Children.Add(headGrid);
            body.Children.Add(listHeader);
            body.Children.Add(listPanel);
            body.Children.Add(statusText);
            body.Children.Add(confirmBar);
            var editorTitle = new TextBlock
            {
                Text = "新增 / 编辑联系人",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 4, 0, 0)
            };
            body.Children.Add(editorTitle);
            body.Children.Add(form);

            RefreshContacts();

            var dialog = new ContentDialog
            {
                Title = "联系人管理",
                Content = new ScrollViewer
                {
                    Content = body,
                    Width = 680,
                    MaxHeight = 560,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                },
                CloseButtonText = "完成",
                DefaultButton = ContentDialogButton.Close,
                MinWidth = 700,
                MaxWidth = 760,
                XamlRoot = this.XamlRoot
            };
            // ContentDialog 默认模板把内容宽度限制在 548，必须覆盖模板资源，否则三列表单会被裁掉。
            dialog.Resources["ContentDialogMaxWidth"] = 760.0;
            dialog.Resources["ContentDialogMinWidth"] = 700.0;
            await dialog.ShowAsync();
        }

        /// <summary>
        /// 联系人面板：「编辑客户 › 联系人」标签页唯一的联系人 UI，自带增删改，操作即时落库。
        /// （v0.9.45 起行菜单的「联系人」也停在这一页，不再单独开小弹窗，所以只剩这一份。）
        /// </summary>
        private FrameworkElement BuildContactsPane(Customer customer, out Action refresh, double width = 780)
        {
            var body = new StackPanel { Spacing = 8, Width = width };

            var headGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto }
                }
            };
            var headText = new TextBlock
            {
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["InkBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            var addButton = new Button
            {
                Content = "＋ 新增联系人",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 5, 10, 5)
            };
            Grid.SetColumn(addButton, 1);
            headGrid.Children.Add(headText);
            headGrid.Children.Add(addButton);
            body.Children.Add(headGrid);

            var listHost = new StackPanel { Spacing = 0 };
            body.Children.Add(new ScrollViewer
            {
                Content = listHost,
                MaxHeight = 238,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            });

            var statusText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
            };
            body.Children.Add(statusText);

            var confirmBar = new Border
            {
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(10, 6, 10, 6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"],
                CornerRadius = new CornerRadius(8)
            };
            var confirmGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = GridLength.Auto }
                }
            };
            var confirmText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var confirmYes = new Button
            {
                Content = "确认删除",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4)
            };
            var confirmNo = new Button
            {
                Content = "取消",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4)
            };
            Grid.SetColumn(confirmText, 0);
            Grid.SetColumn(confirmYes, 1);
            Grid.SetColumn(confirmNo, 2);
            confirmGrid.Children.Add(confirmText);
            confirmGrid.Children.Add(confirmYes);
            confirmGrid.Children.Add(confirmNo);
            confirmBar.Child = confirmGrid;
            body.Children.Add(confirmBar);

            var editorTitle = new TextBlock
            {
                Text = "新增联系人",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Visibility = Visibility.Collapsed
            };
            var nameBox = new TextBox { Header = "姓名 *", PlaceholderText = "如：王主任" };
            var roleBox = new TextBox { Header = "身份 / 分管", PlaceholderText = "如：校长 / 财务 / 采购" };
            var phoneBox = new TextBox { Header = "电话 *", PlaceholderText = "手机或座机" };
            var noteBox = new TextBox { Header = "备注", PlaceholderText = "对接事项、开票信息等" };
            var primaryBox = new CheckBox
            {
                Content = "设为主联系人（同步客户档案联系人 / 电话）",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var formGrid = new Grid { ColumnSpacing = 10, RowSpacing = 6 };
            for (int i = 0; i < 3; i++)
                formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 2; i++) formGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            PutContactField(formGrid, nameBox, 0, 0);
            PutContactField(formGrid, roleBox, 0, 1);
            PutContactField(formGrid, phoneBox, 0, 2);
            Grid.SetColumnSpan(noteBox, 3);
            PutContactField(formGrid, noteBox, 1, 0);

            var saveButton = new Button
            {
                Content = "保存联系人",
                Style = (Style)Application.Current.Resources["PrimaryButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(14, 5, 14, 5)
            };
            var cancelButton = new Button
            {
                Content = "取消",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 5, 10, 5)
            };
            var actionRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 2, 0, 0)
            };
            actionRow.Children.Add(saveButton);
            actionRow.Children.Add(cancelButton);
            actionRow.Children.Add(primaryBox);

            var formPanel = new StackPanel
            {
                Spacing = 6,
                Visibility = Visibility.Collapsed
            };
            formPanel.Children.Add(editorTitle);
            formPanel.Children.Add(formGrid);
            formPanel.Children.Add(actionRow);
            body.Children.Add(formPanel);

            var contacts = new List<CustomerContact>();
            long editingId = 0;
            long pendingDeleteId = 0;

            void ResetForm()
            {
                editingId = 0;
                nameBox.Text = "";
                roleBox.Text = "";
                phoneBox.Text = "";
                noteBox.Text = "";
                primaryBox.IsChecked = false;
                primaryBox.IsEnabled = true;
                saveButton.Content = "保存联系人";
                editorTitle.Text = "新增联系人";
                formPanel.Visibility = Visibility.Collapsed;
            }

            void ShowForm()
            {
                formPanel.Visibility = Visibility.Visible;
                formPanel.StartBringIntoView();
                nameBox.Focus(FocusState.Programmatic);
            }

            void RefreshContacts()
            {
                contacts.Clear();
                contacts.AddRange(TnyerpDb.LoadContacts(customer.Name));
                headText.Text = "客户：" + customer.Name + " · " + contacts.Count + " 名联系人";
                listHost.Children.Clear();
                if (contacts.Count == 0)
                {
                    listHost.Children.Add(new TextBlock
                    {
                        Text = "该客户暂无联系人，点「＋ 新增联系人」建档。",
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                        Padding = new Thickness(8, 14, 8, 14)
                    });
                    return;
                }

                foreach (var ct in contacts)
                {
                    CustomerContact current = ct;
                    var card = new Border
                    {
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LineBrush"],
                        Padding = new Thickness(8, 7, 8, 7)
                    };
                    var row = new Grid
                    {
                        ColumnSpacing = 8,
                        ColumnDefinitions =
                        {
                            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                            new ColumnDefinition { Width = GridLength.Auto }
                        }
                    };
                    var info = new StackPanel { Spacing = 2 };
                    var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    titleRow.Children.Add(new TextBlock
                    {
                        Text = current.Name,
                        FontSize = 13,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    });
                    if (current.IsPrimary)
                    {
                        titleRow.Children.Add(new Border
                        {
                            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BrandSoftBrush"],
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(6, 1, 6, 1),
                            Child = new TextBlock
                            {
                                Text = "主",
                                FontSize = 10,
                                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BrandBrush"]
                            }
                        });
                    }
                    titleRow.Children.Add(new TextBlock
                    {
                        Text = current.RoleText,
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
                    });
                    info.Children.Add(titleRow);
                    info.Children.Add(new TextBlock
                    {
                        Text = "电话 " + current.PhoneText,
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"],
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    string note = current.NoteText;
                    if (!string.IsNullOrWhiteSpace(note) && note != "—")
                    {
                        info.Children.Add(new TextBlock
                        {
                            Text = note,
                            FontSize = 11,
                            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                    }
                    row.Children.Add(info);

                    var ops = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var editButton = new Button
                    {
                        Content = "编辑",
                        Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                        FontSize = 11,
                        Padding = new Thickness(7, 3, 7, 3)
                    };
                    editButton.Click += (_, _) =>
                    {
                        editingId = current.Id;
                        nameBox.Text = current.Name;
                        roleBox.Text = current.Role;
                        phoneBox.Text = current.Phone;
                        noteBox.Text = current.Note;
                        primaryBox.IsChecked = current.IsPrimary;
                        primaryBox.IsEnabled = !current.IsPrimary;
                        saveButton.Content = "保存修改";
                        editorTitle.Text = "编辑联系人";
                        statusText.Text = "正在编辑「" + current.Name + "」。";
                        ShowForm();
                    };
                    var deleteButton = new Button
                    {
                        Content = "删除",
                        Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                        FontSize = 11,
                        Padding = new Thickness(7, 3, 7, 3)
                    };
                    deleteButton.Click += (_, _) =>
                    {
                        pendingDeleteId = current.Id;
                        confirmText.Text = "确认删除「" + current.Name + "」？删除后不可恢复。";
                        confirmBar.Visibility = Visibility.Visible;
                    };
                    ops.Children.Add(editButton);
                    ops.Children.Add(deleteButton);
                    Grid.SetColumn(ops, 1);
                    row.Children.Add(ops);
                    card.Child = row;
                    listHost.Children.Add(card);
                }
            }

            addButton.Click += (_, _) =>
            {
                ResetForm();
                statusText.Text = "新增联系人自动归入「" + customer.Name + "」。";
                editorTitle.Text = "新增联系人";
                ShowForm();
            };
            cancelButton.Click += (_, _) =>
            {
                ResetForm();
                statusText.Text = "已取消编辑。";
            };
            confirmNo.Click += (_, _) =>
            {
                pendingDeleteId = 0;
                confirmBar.Visibility = Visibility.Collapsed;
            };
            confirmYes.Click += (_, _) =>
            {
                long deleting = pendingDeleteId;
                bool deletingPrimary = contacts.FirstOrDefault(x => x.Id == deleting)?.IsPrimary == true;
                if (deleting > 0 && TnyerpDb.DeleteContact(deleting))
                {
                    Audit.Log("客户联系人", "删除联系人", customer.Name, "id=" + deleting);
                    statusText.Text = "联系人已删除。";
                    if (editingId == deleting) ResetForm();
                    if (deletingPrimary)
                    {
                        var remaining = TnyerpDb.LoadContacts(customer.Name);
                        var next = remaining.FirstOrDefault();
                        if (next != null)
                        {
                            next.IsPrimary = true;
                            TnyerpDb.UpdateContact(next);
                            customer.Contact = next.Name;
                            customer.Phone = next.Phone;
                        }
                        else
                        {
                            customer.Contact = "";
                            customer.Phone = "";
                        }
                        TnyerpDb.UpdateCustomer(customer);
                        ApplyFilter();
                    }
                }
                else statusText.Text = "删除失败，请稍后重试。";
                pendingDeleteId = 0;
                confirmBar.Visibility = Visibility.Collapsed;
                RefreshContacts();
            };
            saveButton.Click += (_, _) =>
            {
                string name = (nameBox.Text ?? "").Trim();
                string phone = (phoneBox.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    statusText.Text = "联系人姓名不能为空。";
                    return;
                }
                if (phone.Length == 0)
                {
                    statusText.Text = "请填写电话，便于直接联系。";
                    return;
                }
                if (contacts.Any(x => x.Id != editingId
                    && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Phone, phone, StringComparison.OrdinalIgnoreCase)))
                {
                    statusText.Text = "该客户下已有同名同电话的联系人。";
                    return;
                }

                var existing = contacts.FirstOrDefault(x => x.Id == editingId);
                bool firstContact = contacts.Count == 0 && editingId == 0;
                bool makePrimary = primaryBox.IsChecked == true || firstContact;
                var draft = new CustomerContact
                {
                    Id = editingId,
                    CustomerName = customer.Name,
                    Name = name,
                    Role = (roleBox.Text ?? "").Trim(),
                    Phone = phone,
                    Email = "",
                    IsPrimary = makePrimary,
                    Note = (noteBox.Text ?? "").Trim(),
                    CreatedAt = existing?.CreatedAt ?? DateTime.Now
                };

                bool ok = editingId > 0 ? TnyerpDb.UpdateContact(draft) : TnyerpDb.InsertContact(draft);
                if (!ok)
                {
                    statusText.Text = "保存失败：可能已存在同名同电话联系人，或数据库写入失败。";
                    return;
                }
                if (draft.IsPrimary)
                {
                    customer.Contact = draft.Name;
                    customer.Phone = draft.Phone;
                    TnyerpDb.UpdateCustomer(customer);
                    ApplyFilter();
                }
                Audit.Log("客户联系人", editingId > 0 ? "编辑联系人" : "新增联系人", customer.Name,
                    draft.Name + " · " + draft.Role + " · " + draft.Phone);
                ResetForm();
                RefreshContacts();
                statusText.Text = "已保存。";
            };

            RefreshContacts();
            refresh = RefreshContacts;
            return body;
        }

        private static void PutContactField(Grid grid, FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        private static void AddContactCell(Grid row, int column, string text, int style)
        {
            var block = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(text) ? "—" : text,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[style == 0 ? "InkBrush" : "Ink3Brush"]
            };
            Grid.SetColumn(block, column);
            row.Children.Add(block);
        }

        private static void AddContactHeader(Grid row, int column, string text, bool right = false)
        {
            var block = new TextBlock
            {
                Text = text,
                Style = (Style)Application.Current.Resources["TableHeaderTextStyle"],
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left
            };
            Grid.SetColumn(block, column);
            row.Children.Add(block);
        }

        private async void OnExportCustomers(object sender, RoutedEventArgs e)
        {
            if (_rows.Count == 0)
            {
                await new ContentDialog
                {
                    Title = "没有可导出的客户",
                    Content = "当前筛选结果为空，请调整筛选后再导出。",
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                }.ShowAsync();
                return;
            }

            try
            {
                var picker = new Windows.Storage.Pickers.FileSavePicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = "客户档案-" + DateTime.Now.ToString("yyyyMMdd")
                };
                picker.FileTypeChoices.Add("Excel 工作簿", new List<string> { ".xlsx" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker,
                    WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowRef));
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                ExcelExport.SaveTo(file.Path, BuildExcel(_rows), "客户档案");

                Audit.Log("客户", "导出客户", file.Name,
                    "当前筛选 " + _rows.Count + " 家 · " + _tier + " · " + _settlement);
            }
            catch (Exception ex)
            {
                await new ContentDialog
                {
                    Title = "导出失败",
                    Content = ex.Message,
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                }.ShowAsync();
            }
        }

        private static DataTable BuildExcel(IEnumerable<Customer> rows)
        {
            var table = ExcelExport.NewTable(
                ("客户", typeof(string)), ("联系人", typeof(string)), ("电话", typeof(string)),
                ("结算方式", typeof(string)), ("分级", typeof(string)), ("手动指定", typeof(string)),
                ("累计消费", typeof(decimal)), ("储值", typeof(decimal)),
                ("最近下单", typeof(string)), ("建档日期", typeof(string)), ("状态", typeof(string)));
            foreach (var c in rows)
            {
                ExcelExport.AddRow(table, c.Name, c.Contact, c.Phone, c.Settlement, c.Tier,
                    c.ManualTier ? "是" : "否", c.Spend, c.Stored,
                    c.LastOrderText, c.CreatedAtText, c.Enabled ? "启用" : "停用");
            }
            return table;
        }
    }
}
