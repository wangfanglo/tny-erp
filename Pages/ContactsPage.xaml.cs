using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Pages
{
    public sealed partial class ContactsPage : Page
    {
        private const string AllCustomers = "全部客户";
        private const string AllPrimary = "全部";

        private List<CustomerContact> _all = new();
        private List<CustomerContact> _rows = new();
        private HashSet<string> _customerNames = new(StringComparer.OrdinalIgnoreCase);
        private string _customer = AllCustomers;
        private string _primary = AllPrimary;
        private bool _ready;

        public ContactsPage()
        {
            this.InitializeComponent();
            RefreshCustomerFilter();
            _ready = true;
            ReloadContacts();
        }

        private async void OnExportExcel(object sender, RoutedEventArgs e) =>
            await TableExcel.ExportAsync(this, ContactTable, "联系簿", "客户");

        private void RefreshCustomerFilter()
        {
            if (CustomerFilter == null) return;
            var customers = TnyerpDb.LoadCustomers();
            _customerNames = customers.Select(x => x.Name).Where(x => !string.IsNullOrWhiteSpace(x))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = _customerNames.OrderBy(x => x).ToList();
            CustomerFilter.Items.Clear();
            CustomerFilter.Items.Add(AllCustomers);
            foreach (var name in names) CustomerFilter.Items.Add(name);
            CustomerFilter.SelectedItem = names.Contains(_customer) ? _customer : AllCustomers;
        }

        private void ReloadContacts()
        {
            _all = TnyerpDb.LoadContacts();
            ApplyFilter();
        }

        private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

        private void OnCustomerFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready) return;
            _customer = CustomerFilter?.SelectedItem as string ?? AllCustomers;
            ApplyFilter();
        }

        private void OnPrimaryChipClick(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton chip && chip.Tag is string tag) _primary = tag;
            SyncPrimaryChips();
            ApplyFilter();
        }

        private void SyncPrimaryChips()
        {
            if (PrimaryAllChip == null) return;
            PrimaryAllChip.IsChecked = _primary == AllPrimary;
            PrimaryYesChip.IsChecked = _primary == "主联系人";
            PrimaryNoChip.IsChecked = _primary == "非主联系人";
        }

        private void ApplyFilter()
        {
            if (ContactTable == null) return;
            var customers = _customerNames;
            var valid = _all.Where(x => customers.Contains(x.CustomerName)).ToList();
            string keyword = (ContactSearch?.Text ?? "").Trim();

            IEnumerable<CustomerContact> query = valid;
            if (_customer != AllCustomers)
                query = query.Where(x => string.Equals(x.CustomerName, _customer, StringComparison.OrdinalIgnoreCase));
            if (_primary == "主联系人") query = query.Where(x => x.IsPrimary);
            else if (_primary == "非主联系人") query = query.Where(x => !x.IsPrimary);
            if (keyword.Length > 0)
                query = query.Where(x =>
                    Contains(x.CustomerName, keyword) || Contains(x.Name, keyword) || Contains(x.Role, keyword)
                    || Contains(x.Phone, keyword) || Contains(x.Note, keyword));

            _rows = query.OrderBy(x => x.CustomerName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(x => x.IsPrimary)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ContactTable.ItemsSource = _rows;

            CountText.Text = "共 " + _rows.Count + " 条";
            EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            int totalCustomers = customers.Count;
            int covered = valid.Select(x => x.CustomerName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int primary = valid.Count(x => x.IsPrimary);
            int missing = valid.Count(x => string.IsNullOrWhiteSpace(x.Phone) || x.Phone.Trim() == "—");
            KpiTotal.Text = valid.Count.ToString();
            KpiTotalHint.Text = "覆盖 " + covered + " 家客户";
            KpiCoverage.Text = covered + " / " + totalCustomers;
            KpiCoverageHint.Text = covered >= totalCustomers
                ? "全部客户已有联系人"
                : "另有 " + Math.Max(0, totalCustomers - covered) + " 家待补";
            KpiPrimary.Text = primary.ToString();
            KpiPrimaryHint.Text = "覆盖 " + valid.Where(x => x.IsPrimary).Select(x => x.CustomerName)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() + " 家客户";
            KpiMissing.Text = missing.ToString();
        }

        private static bool Contains(string source, string keyword)
            => !string.IsNullOrEmpty(source) && source.Contains(keyword, StringComparison.OrdinalIgnoreCase);

        private async void OnAddContact(object sender, RoutedEventArgs e) => await ShowContactEditor(null);

        private async void OnEditContact(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is CustomerContact contact)
                await ShowContactEditor(contact);
        }

        private async void OnDeleteContact(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element || element.DataContext is not CustomerContact contact) return;
            var confirm = new ContentDialog
            {
                Title = "删除联系人",
                Content = "确定删除「" + contact.Name + "」（" + contact.CustomerName + "）？删除后不可恢复。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            if (!TnyerpDb.DeleteContact(contact.Id))
            {
                await new ContentDialog
                {
                    Title = "删除失败",
                    Content = "联系人未删除，请稍后重试。",
                    CloseButtonText = "关闭",
                    XamlRoot = this.XamlRoot
                }.ShowAsync();
                return;
            }
            if (contact.IsPrimary) PromotePrimary(contact.CustomerName);
            SyncCustomerMaster(contact.CustomerName);
            Audit.Log("客户联系人", "删除联系人", contact.CustomerName,
                contact.Name + " · " + contact.Role + " · " + contact.Phone);
            ReloadContacts();
        }

        private static void PromotePrimary(string customerName)
        {
            var remaining = TnyerpDb.LoadContacts(customerName);
            if (remaining.Any(x => x.IsPrimary)) return;
            var next = remaining.FirstOrDefault();
            if (next == null) return;
            next.IsPrimary = true;
            TnyerpDb.UpdateContact(next);
        }

        private static void SyncCustomerMaster(string customerName)
        {
            var customer = TnyerpDb.LoadCustomers()
                .FirstOrDefault(x => string.Equals(x.Name, customerName, StringComparison.OrdinalIgnoreCase));
            if (customer == null) return;
            var primary = TnyerpDb.LoadContacts(customerName).FirstOrDefault(x => x.IsPrimary);
            customer.Contact = primary?.Name ?? "";
            customer.Phone = primary?.Phone ?? "";
            if (customer.Id > 0) TnyerpDb.UpdateCustomer(customer);
            var mirror = SampleData.Customers.FirstOrDefault(x => string.Equals(x.Name, customerName, StringComparison.OrdinalIgnoreCase));
            if (mirror != null)
            {
                mirror.Contact = customer.Contact;
                mirror.Phone = customer.Phone;
            }
        }

        private async System.Threading.Tasks.Task ShowContactEditor(CustomerContact existing)
        {
            bool isNew = existing == null;
            var names = TnyerpDb.LoadCustomers().Select(x => x.Name).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            if (names.Count == 0)
            {
                await new ContentDialog
                {
                    Title = "没有客户",
                    Content = "请先在客户档案里新增客户，再为它添加联系人。",
                    CloseButtonText = "关闭",
                    XamlRoot = this.XamlRoot
                }.ShowAsync();
                return;
            }

            var customerBox = new ComboBox { Header = "所属客户 *", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var name in names) customerBox.Items.Add(name);
            string defaultCustomer = isNew
                ? (_customer != AllCustomers && names.Contains(_customer) ? _customer : names[0])
                : existing.CustomerName;
            customerBox.SelectedItem = names.Contains(defaultCustomer) ? defaultCustomer : names[0];
            customerBox.IsEnabled = isNew;

            var nameBox = new TextBox { Header = "姓名 *", PlaceholderText = "如：王主任", Text = existing?.Name ?? "" };
            var roleBox = new TextBox { Header = "身份 / 分管", PlaceholderText = "校长 / 财务 / 采购", Text = existing?.Role ?? "" };
            var phoneBox = new TextBox { Header = "电话 *", PlaceholderText = "手机或座机", Text = existing?.Phone ?? "" };
            var noteBox = new TextBox { Header = "分管说明 / 备注", PlaceholderText = "对接事项、开票信息、负责范围", Text = existing?.Note ?? "" };
            var primaryBox = new CheckBox
            {
                Content = "主联系人（同步客户档案联系人 / 电话）",
                IsChecked = existing?.IsPrimary ?? false,
                IsEnabled = !(existing?.IsPrimary ?? false)
            };

            var fields = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            for (int i = 0; i < 3; i++)
                fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 2; i++) fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddField(fields, nameBox, 0, 0);
            AddField(fields, roleBox, 0, 1);
            AddField(fields, phoneBox, 0, 2);
            AddField(fields, noteBox, 1, 0);
            Grid.SetColumnSpan(noteBox, 3);

            var error = new TextBlock
            {
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DangerBrush"],
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            var panel = new StackPanel { Spacing = 10, Width = 560 };
            panel.Children.Add(customerBox);
            panel.Children.Add(fields);
            panel.Children.Add(primaryBox);
            panel.Children.Add(error);

            var dialog = new ContentDialog
            {
                Title = isNew ? "新增联系人" : "编辑联系人",
                Content = panel,
                PrimaryButtonText = isNew ? "保存联系人" : "保存修改",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            dialog.Resources["ContentDialogMaxWidth"] = 700.0;
            dialog.Resources["ContentDialogMinWidth"] = 620.0;

            dialog.PrimaryButtonClick += (_, args) =>
            {
                string customerName = customerBox.SelectedItem as string ?? "";
                string name = (nameBox.Text ?? "").Trim();
                string phone = (phoneBox.Text ?? "").Trim();
                if (customerName.Length == 0)
                {
                    ShowError(error, "请选择所属客户。");
                    args.Cancel = true;
                    return;
                }
                if (name.Length == 0)
                {
                    ShowError(error, "联系人姓名不能为空。");
                    args.Cancel = true;
                    return;
                }
                if (phone.Length == 0)
                {
                    ShowError(error, "请填写电话，便于直接联系。");
                    args.Cancel = true;
                    return;
                }
                var peer = TnyerpDb.LoadContacts(customerName);
                if (peer.Any(x => x.Id != (existing?.Id ?? 0)
                    && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Phone, phone, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowError(error, "该客户下已有同名同电话的联系人。");
                    args.Cancel = true;
                    return;
                }

                bool firstContact = existing == null && peer.Count == 0;
                bool wasEdit = existing != null;
                var draft = new CustomerContact
                {
                    Id = existing?.Id ?? 0,
                    CustomerName = customerName,
                    Name = name,
                    Role = (roleBox.Text ?? "").Trim(),
                    Phone = phone,
                    Email = "",
                    IsPrimary = primaryBox.IsChecked == true || firstContact,
                    Note = (noteBox.Text ?? "").Trim(),
                    CreatedAt = existing?.CreatedAt ?? DateTime.Now
                };
                bool ok = draft.Id > 0 ? TnyerpDb.UpdateContact(draft) : TnyerpDb.InsertContact(draft);
                if (!ok)
                {
                    ShowError(error, "数据库写入失败，请稍后重试。");
                    args.Cancel = true;
                    return;
                }
                SyncCustomerMaster(customerName);
                Audit.Log("客户联系人", wasEdit ? "编辑联系人" : "新增联系人", customerName,
                    name + " · " + draft.Role + " · " + phone);
                ReloadContacts();
            };

            await dialog.ShowAsync();
        }

        private static void AddField(Grid grid, FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        private static void ShowError(TextBlock error, string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }
    }
}
