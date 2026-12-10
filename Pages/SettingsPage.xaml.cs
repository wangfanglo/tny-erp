using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;
using WinUI.TableView;

namespace TNYERP.Pages
{
    /// <summary>
    /// 系统设置：系统参数分组 / 员工与权限 / 操作日志与审计 / 打印模板 / 账套备份。
    /// 所有配置落 %LOCALAPPDATA%\TNYERP，重启仍在。
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        private bool _auditHooked;
        private readonly List<SystemParamGroup> _paramGroups;
        private string _currentParamGroup = "system";
        private int _paramDirty;
        private bool _loadingDemo;

        public SettingsPage()
        {
            this.InitializeComponent();

            _paramGroups = SystemParamStore.Groups.ToList();
            InitSystemParams();

            // 设置内各双栏区域统一接入可拖拽分栏，比例按分区独立记忆
            PaneSplitter.AttachColumns(SystemSettingsSplitGrid, "settings-system", 0.19, 0, 1, 260, 560);
            PaneSplitter.AttachColumns(SettingsPermissionSplitGrid, "settings-permissions", 0.61, 0, 1, 620, 360);
            PaneSplitter.AttachColumns(SettingsTemplateSplitGrid, "settings-templates", 0.50, 0, 1, 420, 420);

            EmployeeTable.ItemsSource = AppConfig.Employees;
            BuildRoleMatrix();
            LoadTemplateFields();
            RefreshEmployeeStats();
            RefreshAudit();
            RefreshBackupStats();

            Loaded += (s, e) =>
            {
                if (!_auditHooked)
                {
                    Audit.Changed += OnAuditChanged;
                    _auditHooked = true;
                }
            };
            Unloaded += (s, e) =>
            {
                if (_auditHooked)
                {
                    Audit.Changed -= OnAuditChanged;
                    _auditHooked = false;
                }
            };
        }

        /// <summary>侧边栏子项直接打开对应设置分组：params / employees / audit / templates / backup。</summary>
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            ShowSection(e.Parameter as string);
        }

        private void ShowSection(string section)
        {
            section = string.IsNullOrWhiteSpace(section) ? "params" : section;
            SectionParams.Visibility = section == "params" ? Visibility.Visible : Visibility.Collapsed;
            SectionEmployees.Visibility = section == "employees" ? Visibility.Visible : Visibility.Collapsed;
            SectionAudit.Visibility = section == "audit" ? Visibility.Visible : Visibility.Collapsed;
            SectionTemplates.Visibility = section == "templates" ? Visibility.Visible : Visibility.Collapsed;
            SectionBackup.Visibility = section == "backup" ? Visibility.Visible : Visibility.Collapsed;

            switch (section)
            {
                case "employees":
                    SettingsTitle.Text = "员工与权限";
                    SettingsSubtitle.Text = "员工账号、角色权限矩阵与新增员工角色来源（基础字典 → 员工角色设置）";
                    break;
                case "audit":
                    SettingsTitle.Text = "操作日志与审计";
                    SettingsSubtitle.Text = "关键业务动作留痕，按时间倒序展示";
                    break;
                case "templates":
                    SettingsTitle.Text = "打印模板";
                    SettingsSubtitle.Text = "小票/单据打印字段与模板设置";
                    break;
                case "backup":
                    SettingsTitle.Text = "账套与备份";
                    SettingsSubtitle.Text = "本机账套位置、备份与恢复";
                    break;
                default:
                    SettingsTitle.Text = "系统参数";
                    SettingsSubtitle.Text = "系统 / 业务规则 / 表单通用 / 库存与生产 / 财务参数";
                    break;
            }
        }

        // ───────────────────────── 员工与角色 ─────────────────────────

        private void OnAddEmployee(object sender, RoutedEventArgs e) => _ = ShowEmployeeDialog(null);

        private async void OnEditEmployee(object sender, RoutedEventArgs e)
        {
            var emp = (sender as FrameworkElement)?.Tag as Employee;
            if (emp == null) return;
            await ShowEmployeeDialog(emp);
        }

        private async void OnDeleteEmployee(object sender, RoutedEventArgs e)
        {
            var emp = (sender as FrameworkElement)?.Tag as Employee;
            if (emp == null) return;
            if (emp.IsAdmin)
            {
                await Tip("默认管理员不可删除", "管理员固定最高权限：\n可改姓名手机，不可删 / 降级");
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "删除员工 · " + emp.Name,
                Content = "删除账号，\n业务数据与日志保留。\n\n不可撤销。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            AppConfig.Employees.Remove(emp);
            AppConfig.SaveEmployees();
            Audit.Log("设置", "删除员工", emp.Name, "角色 " + emp.RoleText + " · " + emp.StatusText);
            RefreshEmployeeStats();
            RefreshEmployeeRows();
        }

        private void RefreshEmployeeRows()
        {
            if (EmployeeTable == null) return;
            EmployeeTable.ItemsSource = null;
            EmployeeTable.ItemsSource = AppConfig.Employees;
        }

        private async Task ShowEmployeeDialog(Employee edit)
        {
            bool isNew = edit == null;
            bool isProtectedAdmin = edit?.IsAdmin == true;

            var nameBox = new TextBox { Header = "姓名", Text = edit?.Name ?? string.Empty, PlaceholderText = "必填", MinWidth = 0 };
            var phoneBox = new TextBox { Header = "手机", Text = edit?.Phone ?? string.Empty, PlaceholderText = "用于登录与通知", MinWidth = 0 };

            var namePhoneGrid = new Grid { ColumnSpacing = 10 };
            namePhoneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            namePhoneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            Grid.SetColumn(nameBox, 0);
            Grid.SetColumn(phoneBox, 1);
            namePhoneGrid.Children.Add(nameBox);
            namePhoneGrid.Children.Add(phoneBox);

            // 角色来源：基础字典 →「员工角色设置」→ 启用的角色，按排序显示。
            var roles = DictionaryStore.EmployeeRoles();
            string selectedRole = isProtectedAdmin
                ? Perm.RoleLabel(Perm.Manager)
                : edit?.Role ?? (roles.FirstOrDefault(r => !string.Equals(r, "管理员", StringComparison.Ordinal))
                    ?? roles.FirstOrDefault() ?? string.Empty);
            if (selectedRole.Length > 0 && !roles.Contains(selectedRole))
                roles.Insert(0, selectedRole);     // 角色已被停用/删除时，编辑旧员工仍能看到原角色

            var roleBox = new ComboBox
            {
                Header = "角色（来源：基础字典 → 员工角色设置）",
                ItemsSource = roles,
                SelectedItem = selectedRole.Length > 0 ? selectedRole : null,
                PlaceholderText = roles.Count == 0 ? "暂无启用角色" : "请选择角色",
                IsEnabled = !isProtectedAdmin,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0,
                MaxDropDownHeight = 240
            };

            var passwordBox = new PasswordBox
            {
                Header = isNew ? "登录密码（至少 6 位）" : "登录密码（留空则保留原密码）",
                PlaceholderText = isNew
                    ? "为员工设置登录密码"
                    : (edit.HasPassword ? "当前已设置，留空不变" : "当前未设置，可在这里补设"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0
            };

            var activeBox = new CheckBox
            {
                Content = "在职（允许登录与业务操作）",
                IsChecked = edit?.Active ?? true,
                Margin = new Thickness(0, 6, 0, 0)
            };
            var error = new TextBlock
            {
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DangerBrush"],
                FontSize = 12,
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap
            };

            var panel = new StackPanel { Spacing = 10, Width = 460 };
            panel.Children.Add(namePhoneGrid);
            panel.Children.Add(roleBox);
            panel.Children.Add(passwordBox);
            if (roles.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "字典里没有启用的员工角色，请先到「基础字典 → 员工角色设置」新增或启用角色。",
                    FontSize = 12,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DangerBrush"],
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (isProtectedAdmin)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "系统默认管理员固定为最高权限，不可删除、不可改为其它角色。",
                    FontSize = 11,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                    TextWrapping = TextWrapping.Wrap
                });
            }
            panel.Children.Add(activeBox);
            panel.Children.Add(error);

            var dialog = new ContentDialog
            {
                Title = isNew ? "新增员工" : (isProtectedAdmin ? "编辑管理员 · " + edit.Name : "编辑员工 · " + edit.Name),
                Content = panel,
                PrimaryButtonText = isNew ? "新增" : "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            dialog.PrimaryButtonClick += (s, args) =>
            {
                if (nameBox.Text.Trim().Length == 0)
                {
                    error.Text = "姓名不能为空。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                if (!isProtectedAdmin && roleBox.SelectedItem == null)
                {
                    error.Text = "请先选择角色；如角色列表为空，请到「基础字典 → 员工角色设置」添加。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                string pwd = passwordBox.Password.Trim();
                if (isNew && pwd.Length < 6)
                {
                    error.Text = "新增员工必须设置登录密码，至少 6 位。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                if (!isNew && pwd.Length > 0 && pwd.Length < 6)
                {
                    error.Text = "登录密码至少 6 位；留空则保留原密码。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            string roleName = roleBox.SelectedItem as string ?? string.Empty;
            if (isProtectedAdmin && roleName.Length == 0) roleName = "管理员";
            string statusText = activeBox.IsChecked == true ? "在职" : "停用";

            string pwd = passwordBox.Password.Trim();
            bool passwordChanged = pwd.Length > 0;
            string passwordNote = passwordChanged ? " · 密码已设置" : "";

            if (isNew)
            {
                var employee = new Employee
                {
                    Name = nameBox.Text.Trim(),
                    Phone = phoneBox.Text.Trim(),
                    Role = roleName,
                    Active = activeBox.IsChecked == true
                };
                var secret = PasswordHasher.Create(pwd);
                employee.PasswordHash = secret.Hash;
                employee.PasswordSalt = secret.Salt;
                AppConfig.Employees.Add(employee);
                Audit.Log("设置", "新增员工", employee.Name, "角色 " + roleName + passwordNote + " · " + statusText);
            }
            else
            {
                string before = edit.Role + " · " + edit.StatusText;
                edit.Name = nameBox.Text.Trim();
                edit.Phone = phoneBox.Text.Trim();
                edit.Role = roleName;
                edit.Active = activeBox.IsChecked == true;
                if (passwordChanged)
                {
                    var secret = PasswordHasher.Create(pwd);
                    edit.PasswordHash = secret.Hash;
                    edit.PasswordSalt = secret.Salt;
                }
                Audit.Log("设置", "修改员工", edit.Name, before + " → " + edit.Role + passwordNote + " · " + edit.StatusText);
            }

            AppConfig.SaveEmployees();
            RefreshEmployeeStats();
            RefreshEmployeeRows();     // x:Bind 默认 OneTime，编辑后重挂一次才会显示新值
            BuildRoleMatrix();     // 角色变了，权限摘要同步
        }

        private void RefreshEmployeeStats()
        {
            if (EmployeeCount == null) return;
            int active = AppConfig.Employees.Count(x => x.Active);
            EmployeeCount.Text = "在职 " + active + " / 共 " + AppConfig.Employees.Count;
        }

        private void BuildRoleMatrix()
        {
            if (RoleMatrixHost == null) return;
            RoleMatrixHost.Children.Clear();
            RoleMatrixHost.ColumnDefinitions.Clear();
            RoleMatrixHost.RowDefinitions.Clear();

            RoleMatrixHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            foreach (var _ in Perm.RoleOrder)
                RoleMatrixHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });

            int row = 0;
            AddMatrixHeader(row++);
            string lastGroup = null;
            foreach (var item in Perm.Catalog)
            {
                if (item.Group != lastGroup)
                {
                    AddGroupRow(row++, item.Group);
                    lastGroup = item.Group;
                }
                AddPermissionRow(row++, item);
            }
        }

        private void AddMatrixHeader(int row)
        {
            RoleMatrixHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
            var action = new TextBlock
            {
                Text = "操作权限",
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"],
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(action, row);
            RoleMatrixHost.Children.Add(action);

            for (int i = 0; i < Perm.RoleOrder.Length; i++)
            {
                var label = new TextBlock
                {
                    Text = Perm.RoleLabel(Perm.RoleOrder[i]),
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetRow(label, row);
                Grid.SetColumn(label, i + 1);
                RoleMatrixHost.Children.Add(label);
            }
        }

        private void AddGroupRow(int row, string group)
        {
            RoleMatrixHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            var border = new Border
            {
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TableHeaderBrush"],
                CornerRadius = new CornerRadius(3)
            };
            var text = new TextBlock
            {
                Text = group,
                FontSize = 10,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            border.Child = text;
            Grid.SetRow(border, row);
            Grid.SetColumnSpan(border, 5);
            RoleMatrixHost.Children.Add(border);
        }

        private void AddPermissionRow(int row, PermissionInfo item)
        {
            RoleMatrixHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(27) });
            var name = new TextBlock
            {
                Text = item.Name,
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["InkBrush"],
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(name, row);
            RoleMatrixHost.Children.Add(name);

            for (int i = 0; i < Perm.RoleOrder.Length; i++)
            {
                string role = Perm.RoleOrder[i];
                var cb = new CheckBox
                {
                    Tag = item.Key,
                    IsChecked = Perm.IsAllowed(item.Key, role),
                    IsEnabled = role != Perm.Manager,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 0
                };
                ToolTipService.SetToolTip(cb, role == Perm.Manager
                    ? "管理员为最高权限，固定拥有全部权限"
                    : Perm.RoleLabel(role) + " · " + item.Name);

                // 先设初值再挂事件，避免初始化时把权限写一遍
                cb.Checked += (s, e) => OnPermissionToggled((CheckBox)s, role, true);
                cb.Unchecked += (s, e) => OnPermissionToggled((CheckBox)s, role, false);

                Grid.SetRow(cb, row);
                Grid.SetColumn(cb, i + 1);
                RoleMatrixHost.Children.Add(cb);
            }
        }

        private void OnPermissionToggled(CheckBox cb, string role, bool allowed)
        {
            string perm = cb.Tag as string;
            if (string.IsNullOrEmpty(perm)) return;
            Perm.SetAllowed(perm, role, allowed);
            Audit.Log("设置", "修改角色权限", Perm.RoleLabel(role),
                (allowed ? "授予 " : "撤销 ") + PermissionName(perm));
        }

        private static string PermissionName(string key)
            => Perm.Catalog.FirstOrDefault(x => x.Key == key)?.Name ?? key;

        private async void OnResetPermissions(object sender, RoutedEventArgs e)
        {
            Perm.ResetRules();
            BuildRoleMatrix();
            Audit.Log("设置", "恢复默认权限", "角色矩阵", "全部操作权限恢复出厂白名单");
            await Tip("权限已恢复默认", "管理员仍为最高权限；其它角色按默认白名单重新生效。");
        }

        // ───────────────────────── 审计日志 ─────────────────────────

        private void OnAuditSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RefreshAudit();

        private void OnAuditFilterChanged(object sender, SelectionChangedEventArgs e) => RefreshAudit();

        private void OnAuditChanged() => RefreshAudit();

        private void RefreshAudit()
        {
            if (AuditTable == null) return;
            string module = (AuditModuleBox?.SelectedItem as ComboBoxItem)?.Content as string ?? "全部模块";
            var rows = Audit.Query(AuditSearch?.Text, module);
            AuditTable.ItemsSource = rows;
            AuditCount.Text = "共 " + rows.Count + " 条";
        }

        private async void OnExportAudit(object sender, RoutedEventArgs e)
        {
            try
            {
                string module = (AuditModuleBox?.SelectedItem as ComboBoxItem)?.Content as string ?? "全部模块";
                var rows = Audit.Query(AuditSearch?.Text, module);
                string file = Audit.ExportCsv(rows);
                Audit.Log("设置", "导出审计日志", rows.Count + " 条", Path.GetFileName(file));

                var dialog = new ContentDialog
                {
                    Title = "已导出 " + rows.Count + " 条日志",
                    Content = "文件位置：\n" + file,
                    PrimaryButtonText = "打开文件",
                    CloseButtonText = "关闭",
                    XamlRoot = XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                await Tip("导出失败", ex.Message);
            }
        }

        // ───────────────────────── 打印模板 ─────────────────────────

        private void LoadTemplateFields()
        {
            if (TplShopName == null) return;
            TplShopName.Text = AppConfig.Template.ShopName;
            TplShopLine.Text = AppConfig.Template.ShopLine;
            TplReceiptThanks.Text = AppConfig.Template.ReceiptThanks;
            TplReceiptFooter.Text = AppConfig.Template.ReceiptFooter;
            TplDeliveryTerms.Text = AppConfig.Template.DeliveryTerms;
            TplDeliveryFooter.Text = AppConfig.Template.DeliveryFooter;
            TplPickup.Text = AppConfig.Template.PickupMessage;
        }

        private void ApplyTemplateFields(bool persist)
        {
            string V(TextBox box) => (box.Text ?? string.Empty).Trim();

            if (V(TplShopName).Length > 0) AppConfig.Template.ShopName = V(TplShopName);
            if (V(TplShopLine).Length > 0) AppConfig.Template.ShopLine = V(TplShopLine);
            if (V(TplReceiptThanks).Length > 0) AppConfig.Template.ReceiptThanks = V(TplReceiptThanks);
            AppConfig.Template.ReceiptFooter = V(TplReceiptFooter);
            if (V(TplDeliveryTerms).Length > 0) AppConfig.Template.DeliveryTerms = V(TplDeliveryTerms);
            AppConfig.Template.DeliveryFooter = V(TplDeliveryFooter);
            if (V(TplPickup).Length > 0) AppConfig.Template.PickupMessage = V(TplPickup);
            if (persist) AppConfig.SaveTemplate();
        }

        private async void OnSaveTemplate(object sender, RoutedEventArgs e)
        {
            ApplyTemplateFields(true);
            Audit.Log("设置", "修改打印模板", "小票 / 送货单", "店铺抬头、页脚、签收条款或取件文案已更新");
            await Tip("模板已保存", "新生成的小票、送货单和取件文案会立即使用这套模板。");
        }

        private async void OnResetTemplate(object sender, RoutedEventArgs e)
        {
            AppConfig.ResetTemplate();
            LoadTemplateFields();
            Audit.Log("设置", "恢复默认模板", "打印模板", "恢复出厂小票 / 送货单 / 取件文案");
            await Tip("已恢复默认文案", "店铺抬头与页脚已回到初始内容，可继续微调后保存。");
        }

        private async void OnPreviewReceipt(object sender, RoutedEventArgs e)
        {
            try
            {
                ApplyTemplateFields(false);
                var o = SampleData.Orders.FirstOrDefault(x => x.No.EndsWith("0186")) ?? SampleData.Orders.First();
                var rows = BuildReceiptRows(o);
                string file = Receipt.Render(
                    AppConfig.Template.ShopName,
                    AppConfig.Template.ShopLine,
                    o.No,
                    o.Customer,
                    o.IsMulti ? o.Item + "（" + o.LineCount + " 项）" : o.Item + " / " + o.Spec,
                    o.Owner ?? "—",
                    rows,
                    o.Amount,
                    0m,
                    o.Paid,
                    0m,
                    "微信 / 现金",
                    AppConfig.Template.ReceiptFooter);

                Audit.Log("设置", "预览小票模板", o.No, "80mm · " + Path.GetFileName(file));
                await ShowPreview(file, "小票模板预览 · 80mm", "以 " + o.No + " 为样例生成，模板尚未影响历史单据。");
            }
            catch (Exception ex)
            {
                await Tip("预览失败", ex.Message);
            }
        }

        private async void OnPreviewDelivery(object sender, RoutedEventArgs e)
        {
            try
            {
                ApplyTemplateFields(false);
                var o = SampleData.Orders.FirstOrDefault(x => x.No.EndsWith("0186")) ?? SampleData.Orders.First();
                var files = DeliveryNote.Render(o);
                Audit.Log("设置", "预览送货单模板", o.No, "A5 · " + files.Count + " 页");
                await ShowPreview(files[0], "送货单模板预览 · A5",
                    "共 " + files.Count + " 页；合计大写、签收栏与跨页规则保持不变。");
            }
            catch (Exception ex)
            {
                await Tip("预览失败", ex.Message);
            }
        }

        private static List<Receipt.Row> BuildReceiptRows(JobOrder o)
        {
            var rows = new List<Receipt.Row>();
            if (o.Lines != null && o.Lines.Count > 0)
            {
                foreach (var l in o.Lines)
                    rows.Add(new Receipt.Row(l.Item, l.QtyText + " × " + l.PriceText, l.AmountText));
            }
            else
            {
                decimal price = o.Qty > 0 ? Math.Round(o.Amount / o.Qty, 2) : o.Amount;
                rows.Add(new Receipt.Row(o.Item, o.QtyText + " × ¥" + price.ToString("N2"), o.AmountText));
            }
            return rows;
        }

        private async Task ShowPreview(string file, string title, string note)
        {
            var image = new Image
            {
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                MaxHeight = 520,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            try
            {
                var sf = await Windows.Storage.StorageFile.GetFileFromPathAsync(file);
                using var stream = await sf.OpenReadAsync();
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(stream);
                image.Source = bmp;
            }
            catch { /* 预览图加载失败就让用户直接打开文件 */ }

            var panel = new StackPanel { Spacing = 8, MaxWidth = 540 };
            panel.Children.Add(image);
            panel.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"], TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = file, FontSize = 10, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"], TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });

            var dialog = new ContentDialog
            {
                Title = title,
                Content = new ScrollViewer { Content = panel, MaxHeight = 640 },
                PrimaryButtonText = "打开文件",
                CloseButtonText = "关闭",
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        }

        // ───────────────────────── 系统设置：参数分组 + 参数表 + 单据号规则 ─────────────────────────

        private void InitSystemParams()
        {
            ParamGroupList.ItemsSource = _paramGroups;
            ParamGroupList.SelectedIndex = 0;
        }

        private void OnParamGroupChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ParamGroupList.SelectedItem is not SystemParamGroup group) return;
            _currentParamGroup = group.Key;
            ShowParamGroup(group);
        }

        private void ShowParamGroup(SystemParamGroup group)
        {
            NumberingPanel.Visibility = Visibility.Collapsed;
            ParamGroupTitle.Text = group.Name;
            ParamCountText.Text = group.CountText;
            ParamList.ItemsSource = SystemParamStore.Items
                .Where(x => x.GroupKey == group.Key)
                .ToList();
        }

        private void RefreshParamGroupList()
        {
            SystemParamStore.RefreshGroupCounts();
            string keep = _currentParamGroup;
            ParamGroupList.ItemsSource = null;
            ParamGroupList.ItemsSource = _paramGroups;
            var group = _paramGroups.FirstOrDefault(x => x.Key == keep) ?? _paramGroups.First();
            ParamGroupList.SelectedItem = group;
            ShowParamGroup(group);
        }

        private void RefreshParamRows()
        {
            var group = _paramGroups.FirstOrDefault(x => x.Key == _currentParamGroup) ?? _paramGroups.First();
            ParamCountText.Text = group.CountText;
            ParamList.ItemsSource = SystemParamStore.Items
                .Where(x => x.GroupKey == group.Key)
                .ToList();
        }

        private async void OnEditParam(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not SystemParam p) return;
            if (p.Kind == "rule") { ShowNumberingPanel(); return; }
            await ShowParamDialog(p);
        }

        private async void OnParamDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (ParamList.SelectedItem is not SystemParam p) return;
            if (p.Kind == "rule") { ShowNumberingPanel(); return; }
            await ShowParamDialog(p);
        }

        private async Task ShowParamDialog(SystemParam p)
        {
            FrameworkElement editor;
            RadioButtons boolBox = null;
            NumberBox numberBox = null;
            TextBox textBox = null;

            if (p.Kind == "bool")
            {
                boolBox = new RadioButtons
                {
                    ItemsSource = new[] { "是", "否" },
                    SelectedIndex = p.Value == "是" ? 0 : 1,
                    MaxColumns = 2
                };
                editor = boolBox;
            }
            else if (p.IsNumeric)
            {
                double max = p.Kind switch
                {
                    "percent" => 200,
                    "currency" => 100000,
                    "hours" => 240,
                    "days" => 365,
                    _ => 1440
                };
                numberBox = new NumberBox
                {
                    Minimum = 0,
                    Maximum = max,
                    SmallChange = 1,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                    Value = double.TryParse(p.Value, out double v) ? v : 0
                };
                editor = numberBox;
            }
            else
            {
                textBox = new TextBox
                {
                    Text = p.Value,
                    MinWidth = 360,
                    MaxLength = 120
                };
                editor = textBox;
            }

            var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
            panel.Children.Add(new TextBlock
            {
                Text = "当前值：" + p.ValueText,
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"]
            });
            panel.Children.Add(editor);
            panel.Children.Add(new TextBlock
            {
                Text = p.Description,
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                Title = "修改参数 · " + p.Name,
                Content = panel,
                PrimaryButtonText = "确定",
                CloseButtonText = "取消",
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            string value;
            if (p.Kind == "bool") value = boolBox.SelectedIndex == 0 ? "是" : "否";
            else if (numberBox != null)
            {
                double v = double.IsNaN(numberBox.Value) ? 0 : numberBox.Value;
                value = v.ToString("0.##");
            }
            else value = (textBox?.Text ?? "").Trim();

            if (value == p.Value) return;
            p.Value = value;
            _paramDirty++;
            ParamSaveHint.Text = _paramDirty + " 处改动待保存";
            RefreshParamRows();
        }

        private async void OnSaveSystemParams(object sender, RoutedEventArgs e)
        {
            int changed = _paramDirty;
            SystemParamStore.Save();
            _paramDirty = 0;
            ParamSaveHint.Text = "已保存 " + DateTime.Now.ToString("HH:mm:ss");
            Audit.Log("设置", "修改系统参数", "系统设置", "保存 " + changed + " 项参数 · 开单默认值已同步");
            RefreshParamGroupList();
            await Tip("系统参数已保存", "定金 / 交期 / 取件同步新单；加急只标记不加收；部分参数重登生效");
        }

        private void OnRefreshSystemParams(object sender, RoutedEventArgs e)
        {
            SystemParamStore.Load();
            _paramDirty = 0;
            ParamSaveHint.Text = "已刷新 " + DateTime.Now.ToString("HH:mm:ss");
            RefreshParamGroupList();
            RefreshNumbering();
        }

        private void ShowNumberingPanel()
        {
            NumberingPanel.Visibility = Visibility.Visible;
            RefreshNumbering();
        }

        private void RefreshNumbering()
        {
            NumberingList.ItemsSource = null;
            NumberingList.ItemsSource = NumberingRules.Rules;
            int docs = NumberingRules.Rules.Sum(x => NumberingRules.DocCount(x.Key));
            NumberingCountText.Text = "已统计 " + NumberingRules.Rules.Count + " 种开单单据 · 系统现存 " + docs + " 张";
        }

        private void OnBackToParamGroup(object sender, RoutedEventArgs e)
        {
            NumberingPanel.Visibility = Visibility.Collapsed;
            var group = _paramGroups.FirstOrDefault(x => x.Key == _currentParamGroup) ?? _paramGroups.First();
            ShowParamGroup(group);
        }

        private async void OnEditNumberingRule(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not NumberRule rule) return;

            var prefixBox = new TextBox { Text = rule.Prefix, MaxLength = 6, MinWidth = 220 };
            var widthBox = new NumberBox
            {
                Minimum = 1,
                Maximum = 8,
                SmallChange = 1,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                Value = rule.SeqWidth
            };
            var startBox = new NumberBox
            {
                Minimum = 1,
                Maximum = 999999,
                SmallChange = 1,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                Value = rule.StartAt
            };

            var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
            panel.Children.Add(new TextBlock { Text = "单据前缀（1–6 位大写字母或数字）", FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"], Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(prefixBox);
            panel.Children.Add(new TextBlock { Text = "流水位数", FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"], Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(widthBox);
            panel.Children.Add(new TextBlock { Text = "起始号", FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"], Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(startBox);
            panel.Children.Add(new TextBlock
            {
                Text = "日期段固定为 yyMM，按月自动换段。当前规则：" + rule.RuleText,
                FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink3Brush"],
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                Title = "修改单据号规则 · " + rule.Name,
                Content = panel,
                PrimaryButtonText = "应用",
                CloseButtonText = "取消",
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            string prefix = (prefixBox.Text ?? "").Trim().ToUpperInvariant();
            if (prefix.Length < 1 || prefix.Length > 6
                || !prefix.All(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')))
            {
                await Tip("前缀不合规", "只能使用 1–6 位大写字母或数字。");
                return;
            }

            int width = (int)(double.IsNaN(widthBox.Value) ? rule.SeqWidth : widthBox.Value);
            int start = (int)(double.IsNaN(startBox.Value) ? rule.StartAt : startBox.Value);
            rule.Prefix = prefix;
            rule.SeqWidth = Math.Max(1, Math.Min(8, width));
            rule.StartAt = Math.Max(1, start);
            NumberingRules.Save();
            RefreshNumbering();
            Audit.Log("设置", "修改单据号规则", rule.Name, prefix + " · " + rule.SeqWidth + " 位 · 起始 " + rule.StartAt);
            await Tip("规则已更新", "只影响之后新建的" + rule.Name + "，已有单据号保持不变。");
        }

        private async void OnResetNumbering(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "恢复默认单据号规则",
                Content = "四类单据恢复为 WO / BJ / PR / WX + yyMM + 4 位流水，只影响新单据。",
                PrimaryButtonText = "恢复默认",
                CloseButtonText = "取消",
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            NumberingRules.ResetDefaults();
            RefreshNumbering();
            Audit.Log("设置", "恢复默认单据号规则", "系统设置", "四类单据恢复默认前缀与流水");
            await Tip("已恢复默认规则", "新建单据将按默认规则取号。");
        }

        private void RefreshBackupStats()
        {
            if (BackupStats == null) return;
            int layouts = 0;
            try
            {
                string dir = Path.Combine(AppConfig.RootDir, "layouts");
                if (Directory.Exists(dir)) layouts = Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories).Length;
            }
            catch { }
            int active = AppConfig.Employees.Count(x => x.Active);
            int dbOrders = SampleData.Orders.Count;
            BackupStats.Text = "员工 " + AppConfig.Employees.Count + " 人（在职 " + active + "） · 审计 "
                + Audit.Entries.Count + " 条 · 表格布局 " + layouts + " 份 · 业务库 工单 " + dbOrders
                + " · 报价 " + SampleData.Quotes.Count + " · 请购 " + SampleData.Purchases.Count
                + " · 外协 " + SampleData.Outsources.Count + " · 库存 " + SampleData.Stock.Count;
            DataPathText.Text = "数据目录：" + AppConfig.RootDir + "（业务库 data\\tnyerp.db）";

            _loadingDemo = true;
            DemoModeSwitch.IsOn = AppConfig.Shop.DemoMode;
            _loadingDemo = false;
        }

        private async void OnDemoModeToggled(object sender, RoutedEventArgs e)
        {
            if (_loadingDemo) return;
            bool on = DemoModeSwitch.IsOn;
            AppConfig.Shop.DemoMode = on;
            AppConfig.SaveShop();
            Audit.Log("设置", on ? "开启演示模式" : "关闭演示模式", "账套",
                on ? "下次启动空库时写入演示种子" : "下次启动空库时保持空白账套");
            await Tip(on ? "演示模式已开启" : "演示模式已关闭",
                on
                    ? "如果业务库为空，下次启动会写入演示客户 / 工单 / 报价 / 库存 / 请购 / 外协 / 应收应付；已有数据不会重复叠加，默认价目始终保留。"
                    : "下次启动遇到空库时保持空白账套（仅保留默认价目）；当前已有业务数据不会被自动删除。");
        }

        private async void OnBackup(object sender, RoutedEventArgs e)
        {
            try
            {
                string file = AppConfig.Backup();
                Audit.Log("设置", "整账套备份", Path.GetFileName(file), "zip · 含配置 / 日志 / 表格布局");
                RefreshBackupStats();
                var dialog = new ContentDialog
                {
                    Title = "账套已备份",
                    Content = "文件位置：\n" + file + "\n\n下次升级或换机前，直接带上这个 zip。",
                    PrimaryButtonText = "打开所在文件夹",
                    CloseButtonText = "关闭",
                    XamlRoot = XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
            }
            catch (Exception ex)
            {
                await Tip("备份失败", ex.Message);
            }
        }

        private void OnOpenDataDir(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.RootDir);
                System.Diagnostics.Process.Start("explorer.exe", AppConfig.RootDir);
            }
            catch { }
        }

        private async Task Tip(string title, string content)
        {
            await new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = "好的",
                XamlRoot = XamlRoot
            }.ShowAsync();
        }
    }
}
