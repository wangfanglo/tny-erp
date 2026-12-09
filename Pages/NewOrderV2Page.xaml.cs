using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Pages
{
    /// <summary>
    /// 开单页：同一张单混合数量、面积、长度三类算法。
    /// </summary>
    public sealed partial class NewOrderV2Page : Page
    {
        public ObservableCollection<OrderLineV2> Lines { get; } = new();

        private readonly List<Customer> _customers = new();
        private List<CustomerContact> _contacts = new();
        private bool _loadingCustomer;
        private bool _loadingContact;
        private decimal _discount;
        private decimal _deposit;
        private bool _depositTouched;    // 定金被手工填过 / 由原单带入：不再自动预填默认定金
        private bool _applyingDeposit;   // 程序正在写定金框，不算手工修改
        private string _lastSavedNo;

        // ── 整单修改（方案 A）：从报价/工单列表带着单号进来，改完整单按原单号原地回写 ──
        private JobOrder _editingJob;
        private Quote _editingQuote;
        private DateTime _editDeliveryAt;   // 原单交期（含时分），编辑时日期未动就沿用它
        private OrderEdit.Snapshot _editBefore;
        private bool IsEditing => _editingJob != null || _editingQuote != null;
        private List<V2ProductPlan> _quickPlans = new();
        private double[] _lineColumnDefaults = Array.Empty<double>();
        private static readonly SolidColorBrush EditingBorderBrush = new(Windows.UI.Color.FromArgb(255, 31, 111, 178));
        private static readonly SolidColorBrush EditingBackgroundBrush = new(Windows.UI.Color.FromArgb(255, 234, 243, 251));
        private static readonly SolidColorBrush TransparentCellBrush = new(Microsoft.UI.Colors.Transparent);

        public NewOrderV2Page()
        {
            this.InitializeComponent();

            // ListView 会先把 Tab 当成「切换列表项」吃掉，行内单元格的 KeyDown 收不到；
            // 这里用 handledEventsToo=true 在页面层补一层，抢在焦点系统之前按 TabIndex 走格。
            this.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnPageKeyDownForInlineTab), true);
            // 双击行由 TableView 自己的 RowDoubleTapped / CellDoubleTapped 给出行数据（见 XAML），
            // 不再在页面层抓 DoubleTapped 再满树找行——那样既可能找错行，也可能找不到。

            // 明细表列宽走全系统统一那一套（Services\TableViewLayout，按页面.表名存 tv-*.json），
            // 页面里不再单独记一份，避免拖一次写两份、恢复时闪一下。
            _lineColumnDefaults = new[] { 160d, 180d, 92d, 74d, 74d, 92d, 132d, 96d, 44d, 220d, 200d };

            _loadingCustomer = true;
            foreach (var c in TnyerpDb.LoadCustomers().Where(c => c.Enabled)) _customers.Add(c);
            _customers.Add(new Customer
            {
                Name = "散客",
                Contact = "",
                Phone = "",
                Settlement = "现结",
                Tier = "普通"
            });
            CustomerBox.ItemsSource = _customers;
            _loadingCustomer = false;

            DiscountBox.Text = "0.00";
            SetDepositText("0.00");
            _deposit = 0m;

            SelectCustomer(_customers.FirstOrDefault(c => c.Name == "散客") ?? _customers.FirstOrDefault());

            var operators = AppConfig.Employees
                .Where(e => e.Active)
                .Select(e => e.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .ToList();
            string currentOperator = OwnerName();
            if (!operators.Contains(currentOperator)) operators.Insert(0, currentOperator);
            SalespersonBox.ItemsSource = operators;
            SalespersonBox.SelectedItem = currentOperator;

            OrderDatePicker.Date = new DateTimeOffset(DateTime.Today);
            DueDatePicker.Date = DateTimeOffset.Now.AddHours(AppConfig.Shop.LeadHours);
            _quickPlans = OrderEntryUsageStore.OrderForEntry(OrderProductCatalog.Load(true));

            Recalc();

            TNYERP.Services.Perm.Attach(this, new Dictionary<string, string>
            {
                { "保存并开单", "order.create" },
                { "存为报价", "quote.create" },
                { "打印小票", "order.receipt" }
            });
        }

        private static string OwnerName()
        {
            var employee = AppConfig.Employees.FirstOrDefault(x => x.Active && x.Role == Perm.RoleName);
            return employee?.Name ?? Perm.RoleName;
        }

        private string SelectedOwnerName()
        {
            string name = SalespersonBox?.SelectedItem as string;
            return string.IsNullOrWhiteSpace(name) ? OwnerName() : name.Trim();
        }

        /// <summary>下单日期可回填历史单，时间仍取当前开单时刻，落库沿用 CreatedAt 字段。</summary>
        private string SelectedOrderCreatedAt()
        {
            DateTime date = OrderDatePicker?.Date?.LocalDateTime.Date ?? DateTime.Today;
            // 落库用绝对时间，跨年排序不会错；显示层再用 OrderText.ShowDate/ShowDelivery 转人话。
            return Services.OrderText.StoreDateTime(date.Add(DateTime.Now.TimeOfDay));
        }

        private static string LineText(object item, Func<OrderLineV2, string> pick) =>
            item is OrderLineV2 line ? pick(line) : "";

        private void OnColumnSettings(object sender, RoutedEventArgs e)
        {
            // 列宽交给全局 TableViewLayout 记；这里只负责一键把各列宽度调回默认，
            // 改动会被全局的宽度监听接住并落盘。
            // 页面刚加载就点齿轮时，低优先级的 Restore 可能还没跑；先同步恢复一次，
            // 否则随后的 Restore 会把刚设好的默认值又覆盖回记忆值。
            Services.TableViewLayout.EnsureRestored(LineList);

            // 一键复位：解除「拖过就锁定」的列，再回到默认宽度，
            // 之后由内容驱动的自动排宽重新接管。
            Services.TableViewLayout.UnlockColumns(LineList);
            Services.TableViewLayout.ApplyProgrammatic(LineList, () =>
            {
                for (int i = 0; i < LineList.Columns.Count && i < _lineColumnDefaults.Length; i++)
                    LineList.Columns[i].Width = new GridLength(_lineColumnDefaults[i]);
            });
        }

        private async void OnClearDraft(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0) return;
            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "清空当前草稿",
                Content = "只清空本页未保存的明细，不影响项目产品，也不影响已保存工单。",
                PrimaryButtonText = "清空",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            Lines.Clear();
            ClearSavedNo();
            AfterLineChange();
        }

        private void OnCustomerChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingCustomer) return;
            ClearSavedNo();
            if (CustomerBox.SelectedItem is Customer c) ApplyCustomer(c);
        }

        private void ApplyCustomer(Customer c)
        {
            CustomerTierText.Text = string.IsNullOrWhiteSpace(c.Tier)
                ? "—"
                : c.Tier + (c.ManualTier ? " · 手动" : "");

            _loadingContact = true;
            _contacts = c.Name == "散客"
                ? new List<CustomerContact>()
                : TnyerpDb.LoadContacts(c.Name);
            ContactBox.ItemsSource = _contacts;
            var primary = _contacts.FirstOrDefault(x => x.IsPrimary) ?? _contacts.FirstOrDefault();
            ContactBox.SelectedItem = primary;
            ContactBox.Text = primary?.Name ?? Clean(c.Contact);
            PhoneBox.Text = primary != null ? Clean(primary.Phone) : Clean(c.Phone);
            _loadingContact = false;

            SelectText(SettlementBox, c.Settlement ?? "现结");
            // 换客户 / 协议价在别处被改过，都要让下一次加行重新取价
            _agreementKey = "";
        }

        private void OnContactChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingContact) return;
            if (ContactBox.SelectedItem is CustomerContact contact)
                PhoneBox.Text = Clean(contact.Phone);
        }

        private void OnContactTextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
        {
            if (_loadingContact) return;
            string name = (args.Text ?? "").Trim();
            if (name.Length == 0) return;
            var hit = _contacts.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return;
            _loadingContact = true;
            ContactBox.SelectedItem = hit;
            PhoneBox.Text = Clean(hit.Phone);
            _loadingContact = false;
        }

        private string SelectedContactName()
        {
            string text = (ContactBox?.Text ?? "").Trim();
            if (ContactBox?.SelectedItem is CustomerContact contact
                && (text.Length == 0 || string.Equals(text, contact.Name, StringComparison.OrdinalIgnoreCase)))
                return contact.Name;
            return text;
        }

        private static string Clean(string value) =>
            string.IsNullOrWhiteSpace(value) || value == "—" ? "" : value;

        private void SelectCustomer(Customer c)
        {
            if (c == null) return;
            _loadingCustomer = true;
            CustomerBox.SelectedItem = c;
            _loadingCustomer = false;
            ApplyCustomer(c);
        }

        private static void SelectText(ComboBox box, string value)
        {
            if (box == null) return;
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (box.Items[i] is ComboBoxItem item
                    && string.Equals(item.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
                {
                    box.SelectedIndex = i;
                    return;
                }
            }
            box.SelectedIndex = -1;
        }

        private static string SelectedText(ComboBox box)
        {
            if (box?.SelectedItem is ComboBoxItem ci && ci.Content != null) return ci.Content.ToString();
            return "";
        }

        private static decimal ReadMoney(TextBox box)
        {
            if (box == null) return 0m;
            if (!decimal.TryParse((box.Text ?? "").Replace("¥", "").Replace(",", "").Trim(), out decimal v))
                return 0m;
            return Math.Max(0m, v);
        }

        private string SelectedCustomerName() =>
            CustomerBox?.SelectedItem is Customer c ? c.Name : "散客";

        private void OnRushChanged(object sender, SelectionChangedEventArgs e)
        {
            ClearSavedNo();
            Recalc();
        }

        private void OnMoneyChanged(object sender, TextChangedEventArgs e)
        {
            if (!_applyingDeposit && ReferenceEquals(sender, DepositBox)) _depositTouched = true;
            ClearSavedNo();
            Recalc();
        }

        /// <summary>
        /// 写定金框并屏蔽「用户手工改过」的判定。
        /// 空单不预填默认定金：小计 ¥0.00 时顶上「已收定金 ¥500.00」纯属误导，明细出现第一行才带入。
        /// </summary>
        private void SetDepositText(string text, bool touched = false)
        {
            _applyingDeposit = true;
            DepositBox.Text = text;
            _applyingDeposit = false;
            _depositTouched = touched;
        }

        private void OnMoneyLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox box)
            {
                box.Text = ReadMoney(box).ToString("N2");
                Recalc();
            }
        }

        /// <summary>草稿改动后清掉「上次保存的单号」；整单修改时单号是固定的，不能被清掉。</summary>
        private void ClearSavedNo()
        {
            if (IsEditing) return;
            _lastSavedNo = null;
        }

        private void Recalc()
        {
            if (SubtotalText == null) return;

            decimal subtotal = 0m;
            var notes = new List<string>();
            foreach (var line in Lines)
            {
                subtotal += line.Amount;
                notes.Add(line.Item + "：" + line.FormulaText);
            }

            // 明细出现第一行时才把「开单默认定金」带进来：空单预填 500 会让人以为已经收过钱。
            // 带入值不超过本单应收，避免 ¥2.70 的小单顶着一行「已收定金 ¥500.00」。
            if (!_depositTouched && !IsEditing && subtotal > 0 && AppConfig.Shop.DefaultDeposit > 0)
                SetDepositText(Math.Min(AppConfig.Shop.DefaultDeposit, subtotal).ToString("N2"), touched: true);

            int rushLevel = RushBox?.SelectedIndex ?? 0;

            // 加急只是标记，不计费：这里不再有任何加急金额参与结算。
            var totals = PricingPolicy.Settle(subtotal, ReadMoney(DiscountBox), ReadMoney(DepositBox));
            _discount = totals.Discount;
            _deposit = totals.Deposit;
            decimal total = totals.Receivable;

            SubtotalText.Text = "¥" + subtotal.ToString("N2");

            RushRow.Visibility = rushLevel >= 1 ? Visibility.Visible : Visibility.Collapsed;
            if (rushLevel >= 1)
            {
                RushLabel.Text = "加急标记（不加收费用）";
                RushFeeText.Text = "已勾选";
            }
            TotalText.Text = "¥" + total.ToString("N2");

            var extras = new List<string>();
            if (rushLevel >= 1) extras.Add("加急 · 不加收");
            if (_discount > 0) extras.Add("优惠 -¥" + _discount.ToString("N2"));
            if (_deposit > 0) extras.Add("实收定金 ¥" + _deposit.ToString("N2"));
            string calcNote = string.Join("；", notes)
                + (extras.Count > 0 ? "；" + string.Join("；", extras) : "");
            CalcNoteText.Text = calcNote;
            ToolTipService.SetToolTip(CalcNoteText, calcNote);
        }

        private string BusinessViolation(string customer, decimal amount, decimal paid, bool checkCredit)
        {
            var messages = new List<string>();
            if (checkCredit && SystemParamStore.Bool("credit.check", true) && customer != "散客")
            {
                decimal limit = SystemParamStore.Decimal("credit.limit", 10000m);
                var profile = _customers.FirstOrDefault(c => c.Name == customer);
                if (profile != null && limit > 0)
                {
                    decimal outstanding = SampleData.Receivables
                        .Where(r => r.Partner == customer && r.Direction == "应收")
                        .Sum(r => r.Balance);
                    decimal due = Math.Max(0m, amount - paid);
                    if (PricingPolicy.CreditExceeded(outstanding, amount, paid, limit))
                        messages.Add(PricingPolicy.CreditMessage(customer, outstanding, amount, paid, limit));
                }
            }
            return string.Join("\n", messages);
        }

        private static string Money(decimal value) => "¥" + value.ToString("N2");

        private List<OrderLineV2> ValidLines(out string error)
        {
            error = "";
            var lines = Lines.Where(l => l != null && l.Qty > 0 && l.Amount > 0).ToList();
            if (lines.Count == 0)
            {
                error = "至少填一行有效明细（数量、尺寸、单价要完整）。";
                return lines;
            }
            for (int i = 0; i < lines.Count; i++)
            {
                if (!ValidateLine(lines[i], out string msg))
                {
                    error = "第 " + (i + 1) + " 行：" + msg;
                    return lines;
                }
            }
            return lines;
        }

        private static bool ValidateLine(OrderLineV2 line, out string error)
        {
            error = "";
            if (line == null) { error = "明细为空。"; return false; }
            if (string.IsNullOrWhiteSpace(line.Item)) { error = "项目不能为空。"; return false; }
            if (line.Qty <= 0) { error = "数量必须大于 0。"; return false; }
            if (line.IsArea && (line.WidthCm <= 0 || line.HeightCm <= 0))
            {
                error = "面积产品必须填长边、短边。";
                return false;
            }
            if (line.IsLength && line.LengthM <= 0)
            {
                error = "长度产品必须填实际长度。";
                return false;
            }
            if (line.Price <= 0) { error = "单价必须大于 0。"; return false; }
            if (line.ManualOverride && string.IsNullOrWhiteSpace(line.OverrideReason))
            {
                error = "人工改口径必须填写原因。";
                return false;
            }
            return true;
        }

        private DateTime SelectedDeliveryAt()
        {
            DateTime fallback = DateTime.Now.AddHours(AppConfig.Shop.LeadHours);
            if (DueDatePicker?.Date == null) return fallback;
            var chosenDate = DueDatePicker.Date.Value.LocalDateTime.Date;
            var due = chosenDate + fallback.TimeOfDay;
            if (due < DateTime.Now) due = fallback;
            return due;
        }

        /// <summary>编辑旧单时，只要交期日期没被改动，就保留原交期的时分，不要按「现在 + 制作时长」重算。</summary>
        private DateTime ResolvedDeliveryAt()
        {
            DateTime picked = SelectedDeliveryAt();
            if (IsEditing && _editDeliveryAt != default && DueDatePicker?.Date != null
                && DueDatePicker.Date.Value.LocalDateTime.Date == _editDeliveryAt.Date)
                return _editDeliveryAt;   // 日期没动，时事分沿用原单（否则会被「现在 + 制作时长」顶成明天）
            return picked;
        }

        private async void OnAddLine(object sender, RoutedEventArgs e) =>
            await OpenProductPicker();

        private async Task OpenProductPicker()
        {
            var plans = OrderProductCatalog.Load(true);
            _quickPlans = OrderEntryUsageStore.OrderForEntry(plans);

            var panel = new Controls.ProductPickerPanel(plans, ResolvePickerAgreement);
            ShotPickerPanel = panel;
            var picked = new List<V2ProductPlan>();
            var tcs = new TaskCompletionSource<int>();
            _drawerResult = tcs;

            // 选择面板是七列表格，抽屉临时放宽；编辑明细时再收回 580。
            LineDrawerColumn.Width = new GridLength(900);
            LineDrawerTitle.Text = "添加明细 · 选择经营项目";
            LineDrawerPrimary.Content = "添加选中行";
            LineDrawerDelete.Visibility = Visibility.Collapsed;

            panel.AddRequested += (_, list) =>
            {
                picked.Clear();
                picked.AddRange(list);
                CloseLineDrawer(1);
            };

            _drawerSave = () =>
            {
                var selected = panel.SelectedPlans();
                if (selected.Count == 0) return false;
                picked.Clear();
                picked.AddRange(selected);
                return true;
            };

            LineDrawerHost.Content = panel;
            LineDrawer.Visibility = Visibility.Visible;

            int result = await tcs.Task;
            LineDrawerHost.Content = null;
            if (result != 1 || picked.Count == 0) return;

            OrderLineV2 last = null;
            foreach (var plan in picked)
            {
                var line = CreateLineFromPlan(plan);
                ApplyAgreementPrice(line);
                Lines.Add(line);
                OrderEntryUsageStore.Record(plan);
                last = line;
            }

            LineList.SelectedItem = last;
            AfterLineChange();

            if (last == null) return;
            await Task.Delay(80);
            FocusLineItem(last);
        }

        /// <summary>按产品方案落一行。尺寸不预填，由开单人按实际成品填写。</summary>
        private static OrderLineV2 CreateLineFromPlan(V2ProductPlan p)
        {
            var line = p.CreateLine();
            line.Qty = Math.Max(1, p.Pack);
            return line;
        }

        // ── 协议价：客户专属 → 所属分组 → 目录价（Services\AgreementPrice.cs）
        // 只在「加行」这一刻带入一次：之后谁手改了价，就以手改为准，不再被覆盖回去。
        private List<PriceAgreement> _agreements = new();
        private string _agreementKey = "";

        private void ReloadAgreements()
        {
            var c = CustomerBox?.SelectedItem as Customer;
            string name = c?.Name ?? "散客";
            string group = c?.GroupName ?? "";
            string key = name + "|" + group;
            if (key == _agreementKey) return;

            _agreementKey = key;
            _agreements = new List<PriceAgreement>();
            if (string.IsNullOrWhiteSpace(name) || name == "散客") return;

            try
            {
                _agreements.AddRange(TnyerpDb.LoadAgreements(PriceAgreement.OwnerCustomer, name));
                if (!string.IsNullOrWhiteSpace(group))
                    _agreements.AddRange(TnyerpDb.LoadAgreements(PriceAgreement.OwnerGroup, group));
            }
            catch (Exception ex)
            {
                MainWindow.Log("协议价载入: " + ex.Message);
            }
        }

        /// <summary>
        /// 加行时按协议价落价：命中就把单价换成协议价并标来源「协」；没命中保持目录价。
        /// 协议价是谈定价，不再受价目「最低单价」兜底，所以同时把行下限清零。
        /// </summary>
        private void ApplyAgreementPrice(OrderLineV2 line)
        {
            if (line == null) return;
            ReloadAgreements();
            if (_agreements.Count == 0) return;

            var c = CustomerBox?.SelectedItem as Customer;
            // 单价分母用 PriceUnit（面积 ㎡、长度 米、数量实物单位），协议价也是按这个口径存的
            bool found = AgreementPrice.TryResolve(_agreements, SelectedCustomerName(), c?.GroupName ?? "",
                line.Item, line.Spec, line.PriceUnit, DateTime.Today, out var hit, out string expiredHint);
            if (!found)
            {
                // 谈过价但过期了：明确告诉开单人，别让人以为这客户没协议价
                if (!string.IsNullOrWhiteSpace(expiredHint))
                    Controls.Toast.Show(this, expiredHint, "协议价已失效");
                return;
            }

            line.Price = hit.Price;
            // 最低单价保留不清零：协议价低于它时界面照常标「低」并提示，但金额按协议价算
            // （v0.9.70 起不再抬价，也不静默放行）
            line.PriceSource = OrderLineV2.PriceSourceAgreement;
            line.AgreementText = string.IsNullOrWhiteSpace(hit.ValidText) || hit.ValidText == "长期有效"
                ? hit.SourceText
                : hit.SourceText + "（" + hit.ValidText + "）";
            line.NotifyCalculated();
        }

        /// <summary>
        /// 选择面板里「本客户协议价」列用：按当前客户 → 所属分组解析，跟加行时的 ApplyAgreementPrice 同一套口径
        /// （单价分母取 PriceUnit），避免面板显示协议价、加进来却回到目录价的错位。
        /// </summary>
        private AgreementPrice.Hit ResolvePickerAgreement(V2ProductPlan plan)
        {
            if (plan == null) return null;
            ReloadAgreements();
            if (_agreements.Count == 0) return null;

            var c = CustomerBox?.SelectedItem as Customer;
            return AgreementPrice.TryResolve(_agreements, SelectedCustomerName(), c?.GroupName ?? "",
                plan.Item, plan.Spec, plan.PriceUnit, out var hit)
                ? hit
                : null;
        }

        private void FocusLineItem(OrderLineV2 line)
        {
            LineList.ScrollIntoView(line);
            if (LineList.ContainerFromItem(line) is not ListViewItem container) return;
            var firstBox = FindFirstTextBox(container);
            firstBox?.Focus(FocusState.Programmatic);
        }

        private static TextBox FindFirstTextBox(DependencyObject root) =>
            InlineBoxes(root).FirstOrDefault();

        private static List<TextBox> InlineBoxes(DependencyObject root)
        {
            var boxes = new List<TextBox>();
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                if (node is TextBox box && box.IsEnabled && box.Visibility == Visibility.Visible) boxes.Add(box);
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
            return boxes.OrderBy(b => b.TabIndex).ToList();
        }

        /// <summary>
        /// 页面级 Tab 兜底：明细行内的输入框按 Tab / Shift+Tab 时，沿 TabIndex 走上一格 / 下一格，
        /// 目标格若被隐藏（例如数量行没有长边短边）自动跳过。焦点离开时各格自己的 LostFocus 会提交数值。
        /// </summary>
        private void OnPageKeyDownForInlineTab(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Tab) return;
            if (e.OriginalSource is not TextBox box) return;
            if (box.Tag is not OrderLineV2) return;
            if (FindAncestor<ListViewItem>(box) is null) return;

            bool back = (Microsoft.UI.Input.InputKeyboardSource
                            .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                         & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;

            if (MoveInlineFocus(box, back))
            {
                e.Handled = true;
                return;
            }

            // 已经是本行最后一格 / 第一格：交回系统，走默认 Tab 顺序
        }

        private static bool MoveInlineFocus(TextBox current, bool back)
        {
            var row = FindAncestor<ListViewItem>(current);
            if (row == null) return false;

            var boxes = InlineBoxes(row);
            int index = boxes.IndexOf(current);
            if (index < 0) return false;

            int next = back ? index - 1 : index + 1;
            if (next < 0 || next >= boxes.Count) return false;

            boxes[next].Focus(FocusState.Programmatic);
            boxes[next].SelectAll();
            return true;
        }

        private static bool FocusNextInlineBox(TextBox current)
        {
            var row = FindAncestor<ListViewItem>(current);
            if (row == null) return false;

            var boxes = InlineBoxes(row);
            int index = boxes.IndexOf(current);
            if (index >= 0 && index < boxes.Count - 1)
            {
                boxes[index + 1].Focus(FocusState.Programmatic);
                return true;
            }
            return false;
        }

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T match) return match;
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        // ── 离屏验收钩子：把明细行 ⋯ 菜单弹出来单独截图，核对菜单项与分隔线 ──
        public static FrameworkElement ShotMenuPresenter { get; private set; }

        // ── 离屏验收钩子：明细抽屉在 数量 / 面积 / 长度 三种算法下的布局对照 ──
        private Controls.LineDrawerForm _shotForm;
        internal FrameworkElement ShotDrawerRoot => LineDrawer;

        /// <summary>离屏验收用：当前打开过的选品面板。</summary>
        internal Controls.ProductPickerPanel ShotPickerPanel { get; private set; }

        /// <summary>离屏验收用：在选品面板里按关键词筛一次，把有协议价的行顶到上面。</summary>
        internal void ShotPickerFilter(string query) => ShotPickerPanel?.ShotFilter(query);

        /// <summary>离屏验收用：拿一条真有协议价的项目名当筛选词。</summary>
        internal string ShotPickerFilterHint { get; private set; } = "";

        internal void ShotOpenDrawer()
        {
            if (Lines.Count == 0)
            {
                foreach (var plan in OrderProductCatalog.Load(true).Take(2))
                    Lines.Add(CreateLineFromPlan(plan));
            }
            _ = EditLineAsync(Lines[0], false);
        }

        internal string ShotSetDrawerAlgo(int index)
        {
            if (_shotForm == null) return "抽屉没打开";
            _shotForm.ShotSetAlgorithm(index);
            return _shotForm.ShotMetrics();
        }

        internal string ShotMeasureDrawer() => _shotForm?.ShotMetrics() ?? "抽屉没打开";

        /// <summary>
        /// 离屏验收（v0.9.70）：把单价改到最低价之下，确认抽屉里是黄色提示「按填写价计」，
        /// 而不是像以前那样把价硬抬回最低价。
        /// </summary>
        internal string ShotOpenDrawerBelowFloor()
        {
            var plan = OrderProductCatalog.Load(true).FirstOrDefault(p => p.Mode == "面积" && p.MinPrice > 0 && p.Price > 0);
            if (plan == null) return "没有带最低单价的面积类产品";
            var line = CreateLineFromPlan(plan);
            line.WidthCm = 600m;
            line.HeightCm = 120m;
            line.Qty = 1;
            line.Price = Math.Round(line.MinPrice * 0.8m, 2);
            line.PriceSource = OrderLineV2.PriceSourceManual;
            line.ManualOverride = true;
            line.OverrideReason = "客户压价";
            Lines.Add(line);
            _ = EditLineAsync(line, false);
            return "产品=" + plan.Item + " 填=" + line.Price.ToString("N2")
                   + " 最低=" + line.MinPrice.ToString("N2")
                   + " 计费单价=" + line.EffectivePrice.ToString("N2")
                   + " 金额=" + line.Amount.ToString("N2")
                   + " 提示=" + line.BelowFloorText;
        }

        internal void ShotCloseDrawer() => CloseLineDrawer(0);

        /// <summary>离屏验收：用真实产品开一条面积明细（喷绘 600×120、1 张），核对计价条算得对不对。</summary>
        internal void ShotOpenDrawerArea()
        {
            var plan = OrderProductCatalog.Load(true).FirstOrDefault(p => p.Mode == "面积" && p.Price > 0);
            if (plan == null) return;
            var line = CreateLineFromPlan(plan);
            line.WidthCm = 600m;
            line.HeightCm = 120m;
            line.Qty = 1;
            Lines.Add(line);
            _ = EditLineAsync(line, false);
        }

        /// <summary>离屏验收：用真实产品开一条长度明细（条幅 800cm、2 条），核对计价条。</summary>
        internal void ShotOpenDrawerLength()
        {
            var plan = OrderProductCatalog.Load(true).FirstOrDefault(p => p.Mode == "长度");
            if (plan == null) return;
            var line = CreateLineFromPlan(plan);
            line.LengthCm = 800m;
            line.Qty = 2;
            Lines.Add(line);
            _ = EditLineAsync(line, false);
        }

        internal void ShotOpenLineMenu()
        {
            if (Lines.Count == 0)
            {
                foreach (var plan in OrderProductCatalog.Load(true).Take(2))
                    Lines.Add(CreateLineFromPlan(plan));
            }

            // 第二行改一下单价，用来验证「改过 → 可恢复」「没改 → 置灰」两种状态
            if (Lines.Count > 1 && Lines[1].CanRestorePreset == false && Lines[1].Price > 0)
                Lines[1].Price = Lines[1].Price + 1;
            AfterLineChange();   // 直插集合不会触发结算，这里补一次，截图里的小计/定金才是真实值
            _ = ShotMenuAsync();
        }

        private async Task ShotMenuAsync()
        {
            await Task.Delay(700);

            var button = FindDescendant<Button>(this, b => b.Flyout is MenuFlyout m
                && m.Items.OfType<MenuFlyoutItem>().Any(i => i.Text == "恢复产品预设"));
            if (button?.Flyout is not MenuFlyout menu)
            {
                MainWindow.Log("order-menu: 没找到 ⋯ 按钮，行数=" + Lines.Count);
                return;
            }

            var texts = new List<string>();
            foreach (var item in menu.Items)
                texts.Add(item is MenuFlyoutSeparator ? "──────" : (item as MenuFlyoutItem)?.Text ?? "?");
            MainWindow.Log("order-menu 项: " + string.Join(" | ", texts));
            foreach (var l in Lines.Take(4))
                MainWindow.Log("order-menu 行: " + l.Item + " 预设=" + (string.IsNullOrWhiteSpace(l.PresetUnit) ? "无" : l.PresetUnit + "/¥" + l.PresetPrice.ToString("N2"))
                    + " 当前=" + l.Unit + "/¥" + l.Price.ToString("N2") + " 可恢复=" + l.CanRestorePreset);

            // 走真实路径：先走点击处理器（负责置灰判定），再展开菜单
            OnLineMenuButtonClick(button, null);
            menu.ShowAt(button);
            await Task.Delay(400);

            var restoreItem = menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(i => i.Name == "RestorePresetMenuItem");
            MainWindow.Log("order-menu 「恢复产品预设」IsEnabled=" + (restoreItem?.IsEnabled.ToString() ?? "?")
                + "（行=" + (LineOf(button)?.Item ?? "?") + "）");

            var node = menu.Items.Count > 0 ? menu.Items[0] as DependencyObject : null;
            var presenter = FindAncestor<MenuFlyoutPresenter>(node);
            if (presenter is null)
            {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
                {
                    if (popup.Child is MenuFlyoutPresenter p) { presenter = p; break; }
                }
            }
            ShotMenuPresenter = presenter;
            MainWindow.Log("order-menu presenter: " + (presenter is null ? "null" : presenter.ActualWidth.ToString("0")));
        }

        private static T FindDescendant<T>(DependencyObject root, Func<T, bool> match = null) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed && (match == null || match(typed))) return typed;
                var deeper = FindDescendant(child, match);
                if (deeper != null) return deeper;
            }
            return null;
        }

        private static string QuickDisplay(V2ProductPlan p) =>
            OrderEntryUsageStore.BadgeOf(p) + p.Item + " / " + p.Spec
            + "  ¥" + p.Price.ToString("N2") + "/" + p.Unit;

        private static bool ContainsAll(string text, string query)
        {
            foreach (string token in (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if (text.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        private static string QuickHay(V2ProductPlan p) =>
            (p.Item ?? "") + " " + (p.Spec ?? "") + " " + (p.SourceNote ?? "") + " " + (p.Unit ?? "");

        private void OnQuickProductChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            string query = (sender.Text ?? "").Trim();
            if (query.Length == 0)
            {
                sender.ItemsSource = null;
                return;
            }
            sender.ItemsSource = _quickPlans
                .Where(p => ContainsAll(QuickHay(p), query))
                .Take(8)
                .Select(QuickDisplay)
                .ToList();
        }

        private void OnQuickProductChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            if (args.SelectedItem is string text) sender.Text = text;
        }

        private V2ProductPlan FindQuickPlan(string text)
        {
            string query = (text ?? "").Trim();
            if (query.StartsWith("★ ")) query = query.Substring(2);
            if (query.StartsWith("◷ ")) query = query.Substring(2);
            string exact = query.Trim();
            var hit = _quickPlans.FirstOrDefault(p => string.Equals(p.Display, exact, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            return _quickPlans.FirstOrDefault(p => ContainsAll(QuickHay(p), query));
        }

        private async void OnQuickProductSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            string query = (args.QueryText ?? "").Trim();
            if (query.Length == 0) return;
            var p = FindQuickPlan(query);
            if (p == null)
            {
                await Tip("没找到这个产品", "换个关键词，或点「＋ 添加明细行」从经营项目里选择。\n已启用产品：" + _quickPlans.Count + " 个。");
                return;
            }

            QuickAddProduct(p);
            sender.Text = "";
            DispatcherQueue.TryEnqueue(() => sender.Focus(FocusState.Programmatic));
        }

        /// <summary>
        /// 页内快速添加：不打开弹窗，按产品起订量和默认尺寸直接落一行。
        /// 面积默认 60×90cm、长度默认 3m；项目、规格、尺寸、数量、单价均可在行内直填。
        /// </summary>
        private void QuickAddProduct(V2ProductPlan p)
        {
            if (p == null) return;
            var line = CreateLineFromPlan(p);

            ApplyAgreementPrice(line);
            Lines.Add(line);
            LineList.SelectedItem = line;
            OrderEntryUsageStore.Record(p);
            AfterLineChange();
        }

        /// <summary>
        /// 离屏验收：选一家有分组的客户，按协议价加行，返回每行的取价结果。
        /// 用来核对「客户专属 → 分组 → 目录」这条链在开单页是不是真的接通了。
        /// </summary>
        /// <summary>离屏验收：选一个有专属价的客户，打开选品面板核对「本客户协议价」列。</summary>
        internal string ShotOpenProductPicker()
        {
            // 优先挑真谈过价的客户；演示库里客户大多没归组，就临时把第一个客户挂到有分组价的分组上（只改内存对象）
            var ags = TnyerpDb.LoadAgreements();
            string groupWithPrice = ags.FirstOrDefault(a => a.OwnerType == PriceAgreement.OwnerGroup)?.Owner ?? "";
            var customer = _customers.FirstOrDefault(c => ags.Any(a =>
                               a.OwnerType == PriceAgreement.OwnerCustomer
                               && string.Equals(a.Owner, c.Name, StringComparison.OrdinalIgnoreCase)))
                           ?? _customers.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.GroupName))
                           ?? _customers.FirstOrDefault();
            if (customer == null) return "没有客户";

            if (!ags.Any(a => a.OwnerType == PriceAgreement.OwnerCustomer)
                && !string.IsNullOrWhiteSpace(groupWithPrice))
                customer.GroupName = groupWithPrice;

            ShotPickerFilterHint = ags.FirstOrDefault()?.Item ?? "";
            SelectCustomer(customer);
            _ = OpenProductPicker();
            return "客户=" + customer.Name + " 组=" + (customer.GroupName ?? "") + " 滤=" + ShotPickerFilterHint;
        }

        internal string ShotAgreementProof()
        {
            var customer = _customers.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.GroupName));
            if (customer == null) return "没有归组客户，跳过";

            SelectCustomer(customer);
            var plans = OrderProductCatalog.Load(true)
                .Where(p => p.Price > 0 && (p.Item == "喷绘" || p.Item == "条幅制作" || p.Item == "名片"))
                .GroupBy(p => p.Item).Select(g => g.First()).ToList();
            if (plans.Count == 0) return "目录里没有喷绘/条幅/名片";

            var report = new List<string> { "客户=" + customer.Name + " 组=" + customer.GroupName };
            foreach (var plan in plans)
            {
                var line = CreateLineFromPlan(plan);
                ApplyAgreementPrice(line);
                Lines.Add(line);
                report.Add(line.Item + " 单价=¥" + line.Price.ToString("N2") + "/" + line.PriceUnit
                           + " 来源=" + line.PriceSource
                           + (line.AgreementText.Length > 0 ? "(" + line.AgreementText + ")" : ""));
            }
            AfterLineChange();
            return string.Join(" | ", report);
        }

        private void OnFocusQuickSearchAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            args.Handled = true;
            QuickProductBox.Focus(FocusState.Programmatic);
            var textBox = QuickProductBox.FindName("TextBox") as TextBox;
            if (textBox != null) textBox.SelectAll();
        }

        private void OnSaveAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            args.Handled = true;
            OnSave(null, null);
        }

        private async void OnQuickQtyMenuClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is OrderLineV2 line) await EditLineNumberAsync(line, false);
        }

        private async void OnQuickPriceMenuClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is OrderLineV2 line) await EditLineNumberAsync(line, true);
        }

        private async Task EditLineNumberAsync(OrderLineV2 line, bool price)
        {
            if (line == null) return;
            var box = new TextBox
            {
                Text = price ? line.Price.ToString("0.##") : line.Qty.ToString(),
                Width = 180,
                TextAlignment = TextAlignment.Right,
                FontSize = 14,
                Padding = new Thickness(8, 4, 8, 4),
                PlaceholderText = price ? "单价" : "数量"
            };
            var hint = new TextBlock
            {
                Text = line.Item + (string.IsNullOrWhiteSpace(line.Spec) ? "" : " / " + line.Spec)
                       + "\n当前 " + line.QtyText + " · " + line.PriceText
                       + " · 金额 " + line.AmountText,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["Ink3Brush"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            var panel = new StackPanel { Width = 360, Spacing = 6 };
            panel.Children.Add(hint);
            panel.Children.Add(box);
            var error = new TextBlock
            {
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["DangerBrush"],
                Visibility = Visibility.Collapsed
            };
            panel.Children.Add(error);

            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = price ? "改单价" : "改数量",
                Content = panel,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Opened += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            };
            OrderLineV2 updatedLine = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                decimal value = 0m;
                decimal.TryParse((box.Text ?? "").Replace("¥", "").Replace(",", "").Trim(), out value);
                if (price && value <= 0)
                {
                    error.Text = "单价必须大于 0。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                if (!price && value < 1)
                {
                    error.Text = "数量至少为 1。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                updatedLine = line.Clone();
                if (price)
                {
                    updatedLine.Price = Math.Round(value, 2);
                    updatedLine.ManualOverride = true;
                    updatedLine.OverrideReason = "行内快速改价";
                }
                else
                {
                    updatedLine.Qty = Math.Max(1, (int)Math.Round((double)value));
                }
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary || updatedLine == null) return;

            int index = Lines.IndexOf(line);
            if (index >= 0)
            {
                Lines[index] = updatedLine;
                LineList.SelectedItem = updatedLine;
            }
            else
            {
                Lines.Add(updatedLine);
            }
            Audit.Log("开单", price ? "行内改单价" : "行内改数量", _lastSavedNo ?? "草稿",
                updatedLine.Item + " " + updatedLine.Spec + " · " + updatedLine.QtyText + " · " + updatedLine.PriceText);
            AfterLineChange();
        }

        private void OnInlineNumberGotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            BeginInlineEdit(box);
            box.SelectAll();
        }

        private void OnInlineTextGotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox box) BeginInlineEdit(box);
        }

        private static void BeginInlineEdit(TextBox box)
        {
            box.BorderBrush = EditingBorderBrush;
            box.Background = EditingBackgroundBrush;
        }

        private static void EndInlineEdit(TextBox box)
        {
            box.BorderBrush = TransparentCellBrush;
            box.Background = TransparentCellBrush;
        }

        private void OnInlineQtyKeyDown(object sender, KeyRoutedEventArgs e) =>
            CommitInlineOnEnter(sender, e, false);

        private void OnInlinePriceKeyDown(object sender, KeyRoutedEventArgs e) =>
            CommitInlineOnEnter(sender, e, true);

        private void CommitInlineOnEnter(object sender, KeyRoutedEventArgs e, bool price)
        {
            if (sender is not TextBox box) return;

            // Tab 也按界面顺序走：先提交本格，再进下一格；已是最后一格则交回系统
            if (e.Key == Windows.System.VirtualKey.Tab)
            {
                CommitInlineNumber(box, price);
                if (FocusNextInlineBox(box)) e.Handled = true;
                return;
            }

            if (e.Key != Windows.System.VirtualKey.Enter) return;
            CommitInlineNumber(box, price);
            e.Handled = true;
            FocusNextInlineBox(box);
        }

        private void OnInlineQtyLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineNumber(box, false);
            EndInlineEdit(box);
        }

        private void OnInlinePriceLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineNumber(box, true);
            EndInlineEdit(box);
        }

        /// <summary>v0.9.41 明细「单位」列：实物单位下拉。只改说法不动钱，改完刷新单价后缀与提示。</summary>
        private void OnUnitBoxLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not ComboBox box) return;
            if (box.ItemsSource == null)
                box.ItemsSource = Services.UnitRules.PhysicalUnits;
            if (box.Tag is OrderLineV2 line)
            {
                box.SelectedItem = string.IsNullOrWhiteSpace(line.PieceUnit) ? line.QtyUnit : line.PieceUnit;
            }
        }

        private void OnUnitBoxChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox box || box.Tag is not OrderLineV2 line) return;
            string picked = box.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(picked))
                picked = (box.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(picked)) return;
            if (string.Equals(picked, line.PieceUnit, StringComparison.Ordinal)) return;
            line.SetPieceUnit(picked);
            AfterLineChange();
        }

        private enum InlineTextPart { Item, Spec, Requirement, Note, Dimension }

        private void OnInlineItemKeyDown(object sender, KeyRoutedEventArgs e) =>
            CommitInlineTextOnEnter(sender, e, InlineTextPart.Item);

        private void OnInlineSpecKeyDown(object sender, KeyRoutedEventArgs e) =>
            CommitInlineTextOnEnter(sender, e, InlineTextPart.Spec);

        private void OnInlineRequirementKeyDown(object sender, KeyRoutedEventArgs e) =>
            CommitInlineTextOnEnter(sender, e, InlineTextPart.Requirement);

        private void OnInlineNoteKeyDown(object sender, KeyRoutedEventArgs e) =>
            CommitInlineTextOnEnter(sender, e, InlineTextPart.Note);

        private void CommitInlineTextOnEnter(object sender, KeyRoutedEventArgs e, InlineTextPart part)
        {
            if (sender is not TextBox box) return;

            if (e.Key == Windows.System.VirtualKey.Tab)
            {
                CommitInlineText(box, part);
                if (FocusNextInlineBox(box)) e.Handled = true;
                return;
            }

            if (e.Key != Windows.System.VirtualKey.Enter) return;
            CommitInlineText(box, part);
            e.Handled = true;
            FocusNextInlineBox(box);
        }

        private void OnInlineItemLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineText(box, InlineTextPart.Item);
            EndInlineEdit(box);
        }

        private void OnInlineSpecLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineText(box, InlineTextPart.Spec);
            EndInlineEdit(box);
        }

        private void OnInlineRequirementLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineText(box, InlineTextPart.Requirement);
            EndInlineEdit(box);
        }

        private void OnInlineNoteLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineText(box, InlineTextPart.Note);
            EndInlineEdit(box);
        }

        private void CommitInlineText(TextBox box, InlineTextPart part)
        {
            if (box.Tag is not OrderLineV2 line) return;
            string raw = (box.Text ?? "").Trim();

            if (part == InlineTextPart.Item)
            {
                if (raw.Length == 0)
                {
                    box.Text = line.Item;
                    return;
                }
                if (raw == line.Item) return;
                line.Item = raw;
                Audit.Log("开单", "表内直填项目", _lastSavedNo ?? "草稿", raw);
                AfterLineChange();
                return;
            }

            if (part == InlineTextPart.Spec)
            {
                if (raw == line.Spec) return;
                line.Spec = raw;
                Audit.Log("开单", "表内直填规格", _lastSavedNo ?? "草稿",
                    line.Item + " · " + raw);
                AfterLineChange();
                return;
            }

            if (part == InlineTextPart.Requirement)
            {
                raw = (box.Text ?? "").Trim();
                if (raw == (line.Requisition ?? "")) return;
                line.Requisition = raw;
                Audit.Log("开单", "表内直填制作要求", _lastSavedNo ?? "草稿",
                    line.Item + " " + line.Spec + " · " + raw);
                AfterLineChange();
                return;
            }

            if (part == InlineTextPart.Note)
            {
                raw = (box.Text ?? "").Trim();
                if (raw == (line.LineNote ?? "")) return;
                line.LineNote = raw;
                Audit.Log("开单", "表内直填行备注", _lastSavedNo ?? "草稿",
                    line.Item + " " + line.Spec + " · " + raw);
                AfterLineChange();
                return;
            }

            if (raw.Length == 0 || raw == line.DimensionInput)
            {
                box.Text = line.DimensionInput;
                return;
            }
            if (!line.TrySetDimensionInput(raw))
            {
                box.Text = line.DimensionInput;
                return;
            }

            line.NotifyCalculated();
            box.Text = line.DimensionInput;
            Audit.Log("开单", "表内直填尺寸", _lastSavedNo ?? "草稿",
                line.Item + " " + line.Spec + " · " + line.DimensionText + " · 金额 " + line.AmountText);
            AfterLineChange();
        }

        /// <summary>
        /// 表内直填字段：项目、规格、尺寸、数量、单价。金额 / 计价量 / 成本由计价引擎即时重算；
        /// 算法、成本口径等结构字段仍留给行尾菜单的完整编辑。
        /// </summary>
        private void CommitInlineNumber(TextBox box, bool price)
        {
            if (box.Tag is not OrderLineV2 line) return;
            string raw = (box.Text ?? "").Replace("¥", "").Replace(",", "").Trim();
            if (!decimal.TryParse(raw, out decimal value))
            {
                ResetInlineNumber(box, line, price);
                return;
            }

            if (price)
            {
                value = Math.Round(value, 2);
                if (value <= 0)
                {
                    ResetInlineNumber(box, line, price);
                    return;
                }
                if (value == line.Price)
                {
                    box.Text = line.PriceInput;
                    return;
                }
                line.Price = value;
                line.PriceSource = OrderLineV2.PriceSourceManual;
                line.ManualOverride = true;
                line.OverrideReason = "表内直填改价";
                line.NotifyCalculated();
                Audit.Log("开单", "表内直填单价", _lastSavedNo ?? "草稿",
                    line.Item + " " + line.Spec + " · " + line.PriceText + " · 金额 " + line.AmountText);
            }
            else
            {
                int qty = Math.Max(1, (int)Math.Round((double)value));
                if (qty == line.Qty)
                {
                    box.Text = line.QtyInput;
                    return;
                }
                line.Qty = qty;
                line.NotifyCalculated();
                Audit.Log("开单", "表内直填数量", _lastSavedNo ?? "草稿",
                    line.Item + " " + line.Spec + " · " + line.QtyText + " · 金额 " + line.AmountText);
            }

            box.Text = price ? line.PriceInput : line.QtyInput;
            AfterLineChange();
        }

        private static void ResetInlineNumber(TextBox box, OrderLineV2 line, bool price) =>
            box.Text = price ? line.PriceInput : line.QtyInput;

        /// <summary>双击明细行任意位置打开编辑抽屉；行数据由 TableView 直接给，不依赖选中状态。</summary>
        private async void OnLineRowDoubleTapped(object sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
        {
            if (e.Item is OrderLineV2 line) await EditLineAsync(line, false);
        }

        private async void OnLineCellDoubleTapped(object sender, WinUI.TableView.TableViewCellDoubleTappedEventArgs e)
        {
            if (e.Item is OrderLineV2 line) await EditLineAsync(line, false);
        }

        private static OrderLineV2 LineOf(object sender) =>
            (sender as FrameworkElement)?.Tag as OrderLineV2;

        private void OnLineMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is not OrderLineV2 line) return;
            LineList.SelectedItem = line;

            // 「恢复产品预设」没有预设快照、或计价口径已经等于预设时置灰：点了什么都不会发生，
            // 留着能点只会让人以为系统没响应。
            if (sender is Button { Flyout: MenuFlyout menu })
            {
                var restore = menu.Items.OfType<MenuFlyoutItem>()
                    .FirstOrDefault(i => i.Name == "RestorePresetMenuItem");
                if (restore != null) restore.IsEnabled = line.CanRestorePreset;
            }
        }

        private void OnInlineEdgeKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (sender is not TextBox box) return;

            if (e.Key == Windows.System.VirtualKey.Tab)
            {
                CommitInlineEdge(box, box.TabIndex == 2);
                if (FocusNextInlineBox(box)) e.Handled = true;
                return;
            }

            if (e.Key != Windows.System.VirtualKey.Enter) return;
            CommitInlineEdge(box, box.TabIndex == 2);
            e.Handled = true;
            FocusNextInlineBox(box);
        }

        private void OnInlineLenLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineEdge(box, true);
            EndInlineEdit(box);
        }

        private void OnInlineWidLostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            CommitInlineEdge(box, false);
            EndInlineEdit(box);
        }

        /// <summary>表内直填长边 / 短边（cm）。算不出合法数字就回退原值，不做静默清零。</summary>
        private void CommitInlineEdge(TextBox box, bool isLen)
        {
            if (box.Tag is not OrderLineV2 line) return;
            string original = isLen ? line.LenInput : line.WidInput;
            string raw = (box.Text ?? "").Replace("cm", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (raw.Length == 0)
            {
                box.Text = original;
                return;
            }
            if (!decimal.TryParse(raw, out decimal value) || value < 0)
            {
                box.Text = original;
                return;
            }

            string before = line.DimensionText + " · " + line.AmountText;
            if (isLen) line.SetLenCm(value); else line.SetWidCm(value);
            box.Text = isLen ? line.LenInput : line.WidInput;
            if (before == line.DimensionText + " · " + line.AmountText) return;

            Audit.Log("开单", isLen ? "表内直填长边" : "表内直填短边", _lastSavedNo ?? "草稿",
                line.Item + " " + line.Spec + " · " + line.DimensionText + " · 金额 " + line.AmountText);
            AfterLineChange();
        }

        /// <summary>表内切算法：面积 / 数量 / 长度。同产品有该算法价目就带价，没有就保留现价由人改。</summary>
        private void OnLineModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox box || box.Tag is not OrderLineV2 line) return;
            string mode = box.SelectedIndex == 0 ? UnitRules.Area
                : box.SelectedIndex == 2 ? UnitRules.Length
                : UnitRules.Count;
            if (string.Equals(line.Mode, mode, StringComparison.Ordinal)) return;
            SwitchLineMode(line, mode);
        }

        private void SwitchLineMode(OrderLineV2 line, string mode)
        {
            var variant = OrderProductCatalog.VariantsFor(line.Item, line.Spec)
                .FirstOrDefault(p => string.Equals(p.Mode, mode, StringComparison.Ordinal));
            if (variant != null)
            {
                line.ApplyPricingVariant(variant);
                if (!string.IsNullOrWhiteSpace(variant.PlanCode)) OrderEntryUsageStore.Record(variant);
            }
            else
            {
                line.Mode = mode;
                line.Rule = mode == UnitRules.Area ? UnitRules.RuleArea
                    : mode == UnitRules.Length ? UnitRules.RuleActualLength
                    : UnitRules.RuleCount;
                line.Unit = mode == UnitRules.Area ? "㎡"
                    : mode == UnitRules.Length ? "米"
                    : (string.IsNullOrWhiteSpace(line.PieceUnit) ? "张" : line.PieceUnit);
                line.PriceSource = OrderLineV2.PriceSourceManual;
                line.ManualOverride = true;
                line.OverrideReason = "表内改算法";
                line.NotifyCalculated();
            }

            Audit.Log("开单", "表内改算法", _lastSavedNo ?? "草稿",
                line.Item + " " + line.Spec + " · " + line.ModeLabel + " · " + line.PriceText + " · 金额 " + line.AmountText);
            AfterLineChange();
        }

        private void OnRestorePresetMenuClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is not OrderLineV2 line) return;
            if (!line.CanRestorePreset) return;
            line.RestorePreset();
            Audit.Log("开单", "恢复产品预设", _lastSavedNo ?? "草稿",
                line.Item + " " + line.Spec + " · " + line.PricingButtonText + " · " + line.PriceText);
            AfterLineChange();
        }


        private async void OnEditLineMenuClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is OrderLineV2 line) await EditLineAsync(line, false);
        }

        private void OnDuplicateLineMenuClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is not OrderLineV2 source) return;
            var copy = source.Clone();
            int index = Lines.IndexOf(source);
            if (index >= 0) Lines.Insert(index + 1, copy); else Lines.Add(copy);
            LineList.SelectedItem = copy;
            AfterLineChange();
        }

        private async void OnDeleteLineMenuClick(object sender, RoutedEventArgs e)
        {
            if (LineOf(sender) is not OrderLineV2 line) return;
            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "删除本行明细",
                Content = line.Item + (string.IsNullOrWhiteSpace(line.Spec) ? "" : " / " + line.Spec)
                          + "\n\n只从当前开单草稿移除，不影响项目产品，也不影响已保存工单。",
                PrimaryButtonText = "删除本行",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            Lines.Remove(line);
            AfterLineChange();
        }

        private void AfterLineChange()
        {
            ClearSavedNo();
            Recalc();
        }

        // ---- 明细编辑抽屉（替代 ContentDialog，避免弹窗里 ComboBox 下拉被吞）----
        private TaskCompletionSource<int> _drawerResult;
        private Func<bool> _drawerSave;

        private void OnLineDrawerDismiss(object sender, RoutedEventArgs e) => CloseLineDrawer(0);

        private void OnLineDrawerDelete(object sender, RoutedEventArgs e) => CloseLineDrawer(2);

        private void OnLineDrawerSave(object sender, RoutedEventArgs e)
        {
            if (_drawerSave == null || _drawerSave()) CloseLineDrawer(1);
        }

        private void CloseLineDrawer(int result)
        {
            LineDrawer.Visibility = Visibility.Collapsed;
            LineDrawerHost.Content = null;
            _drawerSave = null;
            var tcs = _drawerResult;
            _drawerResult = null;
            tcs?.TrySetResult(result);
        }

        /// <summary>
        /// 新版行编辑：右侧抽屉里放 <see cref="Controls.LineDrawerForm"/>，页面只负责开关抽屉和收结果。
        /// 表单本身（产品带参 / 单位算法 / 尺寸 / 校验）都在控件里，不再堆在这个页面。
        /// </summary>
        private async Task<bool> EditLineAsync(OrderLineV2 existing, bool isNew)
        {
            var products = OrderEntryUsageStore.OrderForEntry(OrderProductCatalog.Load(true));
            var form = new Controls.LineDrawerForm(products, existing);
            _shotForm = form;

            OrderLineV2 pending = null;
            int drawerResult = -1;
            try
            {
                // 抽屉（非模态）：弹窗里 ComboBox 下拉会被当成点外面直接关掉，这里换成右侧面板
                LineDrawerColumn.Width = new GridLength(580);
                LineDrawerPrimary.Content = "保存";
                LineDrawerTitle.Text = isNew ? "新增明细" : "编辑明细";
                LineDrawerDelete.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
                LineDrawerHost.Content = new ScrollViewer
                {
                    Content = form.View,
                    MaxHeight = FormPropertySettings.DialogMaxHeight,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                _drawerSave = () => form.TryBuild(out pending);
                _drawerResult = new TaskCompletionSource<int>();
                LineDrawer.Visibility = Visibility.Visible;
                drawerResult = await _drawerResult.Task;
            }
            catch
            {
                CloseLineDrawer(-1);
                return false;
            }
            if (drawerResult == 2 && existing != null)
            {
                Lines.Remove(existing);
                AfterLineChange();
                return true;
            }
            if (drawerResult != 1 || pending == null) return false;

            if (existing != null)
            {
                int index = Lines.IndexOf(existing);
                if (index >= 0)
                {
                    Lines.RemoveAt(index);
                    Lines.Insert(index, pending);
                }
                else Lines.Add(pending);
            }
            else
            {
                Lines.Add(pending);
            }
            LineList.SelectedItem = pending;

            var appliedPlan = form.AppliedPlan;
            if (appliedPlan != null
                && string.Equals(appliedPlan.Item, pending.Item, StringComparison.OrdinalIgnoreCase)
                && string.Equals(appliedPlan.Spec, pending.Spec, StringComparison.OrdinalIgnoreCase)
                && string.Equals(UnitRules.Normalize(appliedPlan.Unit), UnitRules.Normalize(pending.Unit), StringComparison.OrdinalIgnoreCase))
                OrderEntryUsageStore.Record(appliedPlan);
            AfterLineChange();
            return true;
        }

        private async void OnQuote(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_editingQuote != null) { await SaveQuoteEdit(); return; }
                if (_editingJob != null)
                {
                    await Tip("正在修改工单", "这张工单请用右侧「保存修改」回写；要另存报价请先取消修改。");
                    return;
                }

                var lines = ValidLines(out string error);
                if (error.Length > 0) { await Tip("还不能存报价", error); return; }

                string customer = SelectedCustomerName();
                decimal subtotal = lines.Sum(l => l.Amount);
                decimal amount = Math.Max(0m, subtotal - _discount);

                string violation = BusinessViolation(customer, amount, 0m, false);
                if (violation.Length > 0) { await Tip("报价未通过校验", violation); return; }

                string project = lines[0].Item;

                var q = new Quote
                {
                    No = QuoteFlow.NextQuoteNo(),
                    Customer = customer,
                    Contact = SelectedContactName(),
                    Phone = (PhoneBox?.Text ?? "").Trim(),
                    Item = project,
                    // 与工单共用同一套摘要口径
                    Spec = Services.OrderText.BuildOrderDescription(lines),
                    Qty = Math.Max(1, (int)Math.Round(lines[0].BillableQty)),
                    Unit = lines[0].BillableUnit,
                    Amount = amount,
                    RushFee = 0m,
                    Discount = _discount,
                    Status = "待确认",
                    CreatedAt = SelectedOrderCreatedAt(),
                    ValidUntil = Services.OrderText.StoreDate(DateTime.Now.AddDays(7)),
                    Owner = SelectedOwnerName(),
                    Note = (NoteBox?.Text ?? "").Trim(),
                    // 单据头快照：报价时问清的字段一起存，转工单时不用再靠客户档案临时补
                    Store = "总店",
                    Pickup = SelectedText(PickupBox),
                    Settlement = SelectedText(SettlementBox),
                    Delivery = Services.OrderText.StoreDateTime(SelectedDeliveryAt()),
                    IsRush = (RushBox?.SelectedIndex ?? 0) >= 1
                };
                foreach (var l in lines) q.Lines.Add(l.ToJobLine());

                TnyerpDb.SaveQuote(q);
                SampleData.Quotes.Insert(0, q);
                SampleData.RaiseQuotesChanged();
                Audit.Log("报价", "新版混合计价存报价", q.No,
                    customer + " · " + q.ItemText + " · " + q.AmountText
                    + " · 有效期至 " + Services.OrderText.ShowDate(q.ValidUntil));

                var dialog = new ContentDialog
                {
                    XamlRoot = this.XamlRoot,
                    Title = "已存报价 " + q.No,
                    Content = customer + " · " + q.ItemText
                              + "\n报价金额 " + q.AmountText + " · 有效期至 " + Services.OrderText.ShowDate(q.ValidUntil)
                              + "\n\n尚未生成工单。客户确认制作后，到「报价管理」选中该笔，点「转为工单」即可。",
                    PrimaryButtonText = "去报价管理",
                    CloseButtonText = "继续开单"
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    if (App.MainWindowRef != null) App.MainWindowRef.GoTo("quotes");
                    else Frame.Navigate(typeof(QuotePage));
                }
            }
            catch (Exception ex)
            {
                await Tip("存报价失败", ex.Message);
            }
        }

        private async void OnSave(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_editingJob != null) { await SaveJobEdit(); return; }
                if (_editingQuote != null)
                {
                    await Tip("正在修改报价", "左侧「保存修改」回写；转工单在「报价管理」");
                    return;
                }

                var lines = ValidLines(out string error);
                if (error.Length > 0) { await Tip("还不能开单", error); return; }

                string no = QuoteFlow.NextJobNo();
                string customer = SelectedCustomerName();
                decimal subtotal = lines.Sum(l => l.Amount);
                decimal amount = Math.Max(0m, subtotal - _discount);
                decimal paid = Math.Min(_deposit, amount);

                string violation = BusinessViolation(customer, amount, paid, true);
                if (violation.Length > 0) { await Tip("开单未通过校验", violation); return; }

                string project = lines[0].Item;

                var o = new JobOrder
                {
                    No = no,
                    Customer = customer,
                    Contact = SelectedContactName(),
                    Phone = (PhoneBox?.Text ?? "").Trim(),
                    Item = project,
                    // 与报价共用同一套摘要口径，别一边写项目名、一边写算法名。
                    Spec = Services.OrderText.BuildOrderDescription(lines),
                    Qty = Math.Max(1, (int)Math.Round(lines[0].BillableQty)),
                    Unit = lines[0].BillableUnit,
                    Amount = amount,
                    Paid = paid,
                    Status = Services.StageFlow.First,
                    Delivery = Services.OrderText.StoreDateTime(SelectedDeliveryAt()),
                    Owner = SelectedOwnerName(),
                    Store = "总店",
                    Pickup = SelectedText(PickupBox),
                    Settlement = SelectedText(SettlementBox),
                    Note = (NoteBox?.Text ?? "").Trim(),
                    CreatedAt = SelectedOrderCreatedAt(),
                    Discount = _discount,
                    RushFee = 0m,
                    IsRush = (RushBox?.SelectedIndex ?? 0) >= 1
                };
                foreach (var l in lines) o.Lines.Add(l.ToJobLine());

                // 先落库再进内存：数据库失败时不开“重启就消失”的单
                TnyerpDb.SaveOrder(o);
                // 开单页填的预收定金也要留收款流水，否则应收显示已结、流水却是空的。
                if (paid > 0m)
                    TnyerpDb.LogPayment(no, paid, "开单预收", "开单页预收定金（" + o.Settlement + "）");
                SampleData.Orders.Insert(0, o);
                SampleData.RecordCustomerOrder(customer, amount);
                SampleData.AddJobToBoard(o);
                SampleData.RaiseOrdersChanged();
                _lastSavedNo = no;

                string overrideNote = string.Join("；", lines
                    .Where(l => l.ManualOverride)
                    .Select(l => l.Item + " 改口径：" + l.OverrideReason));
                Audit.Log("工单", "新版混合计价开单", no,
                    customer + " · " + o.ItemText + " · " + o.AmountText
                    + " · 成本 ¥" + lines.Sum(l => l.CostAmount).ToString("N2")
                    + (_discount > 0 ? " · 优惠 ¥" + _discount.ToString("N2") : "")
                    + (o.IsRush ? " · 加急（不加收）" : "")
                    + (overrideNote.Length > 0 ? " · " + overrideNote : ""));

                var dialog = new ContentDialog
                {
                    XamlRoot = this.XamlRoot,
                    Title = "已开单 " + no,
                    Content = customer + " · " + o.Item + (o.IsMulti ? "（" + o.LineCount + " 项）" : "")
                              + "\n合计 " + o.AmountText + " · 已收 " + o.PaidText + " · 待收 " + o.DueText
                              + "\n交期 " + Services.OrderText.ShowDelivery(o.Delivery) + " · 状态「" + Services.StageFlow.First + "」，已进入工单管理。",
                    PrimaryButtonText = "去看工单",
                    CloseButtonText = "继续开单"
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    Frame.Navigate(typeof(JobListPage));
                }
                else
                {
                    ResetDraft();
                }
            }
            catch (Exception ex)
            {
                await Tip("开单失败", ex.Message);
            }
        }

        private async void OnPrint(object sender, RoutedEventArgs e)
        {
            try
            {
                var lines = ValidLines(out string error);
                if (error.Length > 0) { await Tip("还不能打印", error); return; }

                var rows = new List<Services.Receipt.Row>();
                var subLines = new List<string>();
                decimal subtotal = 0m;
                foreach (var line in lines)
                {
                    subtotal += line.Amount;
                    rows.Add(new Services.Receipt.Row(
                        line.Item,
                        line.BillableText + " × " + line.PriceText,
                        "¥" + line.Amount.ToString("N2")));
                    if (!string.IsNullOrWhiteSpace(line.Requisition))
                        subLines.Add("「" + line.Item + "」制作要求：" + line.Requisition.Trim());
                    if (!string.IsNullOrWhiteSpace(line.LineNote))
                        subLines.Add("「" + line.Item + "」备注：" + line.LineNote.Trim());
                }
                if ((RushBox?.SelectedIndex ?? 0) >= 1)
                {
                    rows.Add(new Services.Receipt.Row("加急", "加急制作 · 不加收费用", "—"));
                }

                string customer = SelectedCustomerName();
                string project = lines[0].Item;
                string desc = lines.Count > 1
                    ? project + "（" + lines.Count + " 项）"
                    : project + " / " + (lines[0].Spec ?? "");
                string no = _lastSavedNo ?? "预打样";
                decimal net = Math.Max(0m, subtotal - _discount);
                decimal paid = Math.Min(_deposit, net);

                string file = Services.Receipt.Render(
                    AppConfig.Template.ShopName,
                    AppConfig.Template.ShopLine,
                    no,
                    customer,
                    desc,
                    SelectedOwnerName(),
                    rows,
                    subtotal,
                    _discount,
                    paid,
                    0m,
                    paid > 0 ? "已收定金" : "未收款",
                    AppConfig.Template.ReceiptFooter,
                    subLines);

                Audit.Log("工单", "新版开单打印小票", no, "混合计价预打样 · 待收 ¥" + Math.Max(0m, net - paid).ToString("N2"));
                var dialog = new ContentDialog
                {
                    Title = "小票已生成",
                    Content = "80mm 小票已存到：\n" + file,
                    PrimaryButtonText = "打开小票",
                    CloseButtonText = "关闭",
                    XamlRoot = this.XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
            }
            catch (Exception ex)
            {
                await Tip("小票生成失败", ex.Message);
            }
        }

        private void ResetDraft()
        {
            Lines.Clear();
            ClearSavedNo();
            _editDeliveryAt = default;
            DiscountBox.Text = "0.00";
            SetDepositText("0.00");
            _deposit = 0m;
            NoteBox.Text = "";
            RushBox.SelectedIndex = 0;
            OrderDatePicker.Date = new DateTimeOffset(DateTime.Today);
            DueDatePicker.Date = DateTimeOffset.Now.AddHours(AppConfig.Shop.LeadHours);
            AfterLineChange();
        }

        // ── 整单修改（方案 A）──────────────────────────────────────────────────
        // 列表页不再让人在明细表里逐行改，而是带着单号跳到这里整单改；
        // 保存时沿用原单号原地回写：单号、开单时间、状态、来源报价都不动。

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is OrderEditTarget target && !string.IsNullOrWhiteSpace(target.No))
                LoadForEdit(target);
        }

        private void LoadForEdit(OrderEditTarget target)
        {
            bool quote = string.Equals(target.Kind, OrderEdit.KindQuote, StringComparison.OrdinalIgnoreCase);
            if (quote)
            {
                var q = SampleData.Quotes.FirstOrDefault(x =>
                    string.Equals(x.No, target.No, StringComparison.OrdinalIgnoreCase));
                string block = OrderEdit.QuoteBlock(q);
                if (block.Length > 0)
                {
                    _ = RefuseEdit(OrderEdit.KindQuote, block);
                    return;
                }

                _editingQuote = q;
                _editBefore = OrderEdit.Capture(q);
                FillHeader(q.Customer, q.Contact, q.Phone, q.Owner, q.Settlement, q.Pickup,
                    q.CreatedAt, q.Delivery, q.IsRush, q.Note);
                FillLines(q.Lines);
                if (DateTime.TryParse(q.Delivery, out DateTime qd)) _editDeliveryAt = qd;
                DiscountBox.Text = q.Discount.ToString("N2");
                SetDepositText("0.00", touched: true);
                string banner = "整单修改 · 原报价 " + q.AmountText + " · 有效至 "
                                + Services.OrderText.ShowDate(q.ValidUntil);
                if (q.Status == "已失效")
                    banner += " · 已失效，保存后恢复「待确认」并重新给 7 天有效期";
                else if (q.IsExpired) banner += "（已过期）";
                ApplyEditChrome(OrderEdit.KindQuote, q.No, banner);
            }
            else
            {
                var o = SampleData.Orders.FirstOrDefault(x =>
                    string.Equals(x.No, target.No, StringComparison.OrdinalIgnoreCase));
                string block = OrderEdit.JobBlock(o);
                if (block.Length > 0)
                {
                    _ = RefuseEdit(OrderEdit.KindJob, block);
                    return;
                }

                _editingJob = o;
                _editBefore = OrderEdit.Capture(o);
                FillHeader(o.Customer, o.Contact, o.Phone, o.Owner, o.Settlement, o.Pickup,
                    o.CreatedAt, o.Delivery, o.IsRush, o.Note);
                FillLines(o.Lines);
                if (DateTime.TryParse(o.Delivery, out DateTime od)) _editDeliveryAt = od;
                DiscountBox.Text = o.Discount.ToString("N2");
                SetDepositText(o.Paid.ToString("N2"), touched: true);
                ApplyEditChrome(OrderEdit.KindJob, o.No,
                    "整单修改 · 原金额 " + o.AmountText + " · 已收 " + o.PaidText
                    + (string.IsNullOrWhiteSpace(o.QuoteNo) ? "" : " · 来源报价 " + o.QuoteNo));
            }

            FocusEditedLine(target.LineIndex);
            Recalc();
        }

        /// <summary>单据头填表：客户先取档案，再用单据快照覆盖（当时跟客户确认的就是快照）。</summary>
        private void FillHeader(string customer, string contact, string phone, string owner,
            string settlement, string pickup, string createdAt, string delivery, bool rush, string note)
        {
            string name = string.IsNullOrWhiteSpace(customer) ? "散客" : customer.Trim();
            var profile = _customers.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (profile == null)
            {
                // 客户后来改过名或被停用：仍然按单据上的名字载入，别把原单的客户吃掉
                profile = new Customer
                {
                    Name = name,
                    Settlement = string.IsNullOrWhiteSpace(settlement) ? "现结" : settlement,
                    Tier = "普通"
                };
                _customers.Insert(0, profile);
                CustomerBox.ItemsSource = null;
                CustomerBox.ItemsSource = _customers;
            }
            SelectCustomer(profile);

            ContactBox.Text = contact ?? "";
            PhoneBox.Text = phone ?? "";
            SelectText(SettlementBox, string.IsNullOrWhiteSpace(settlement) ? "现结" : settlement);
            SelectText(PickupBox, string.IsNullOrWhiteSpace(pickup) ? "到店自取" : pickup);

            if (!string.IsNullOrWhiteSpace(owner))
            {
                if (SalespersonBox.ItemsSource is List<string> ops)
                {
                    if (!ops.Contains(owner)) ops.Insert(0, owner);
                    SalespersonBox.ItemsSource = null;
                    SalespersonBox.ItemsSource = ops;
                }
                SalespersonBox.SelectedItem = owner;
            }

            RushBox.SelectedIndex = rush ? 1 : 0;
            OrderDatePicker.Date = AsDay(createdAt) ?? new DateTimeOffset(DateTime.Today);
            DueDatePicker.Date = AsDay(delivery) ?? DateTimeOffset.Now.AddHours(AppConfig.Shop.LeadHours);
            NoteBox.Text = note ?? "";
        }

        private static DateTimeOffset? AsDay(string stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return null;
            return DateTime.TryParse(stored, out DateTime d) ? new DateTimeOffset(d.Date) : (DateTimeOffset?)null;
        }

        private void FillLines(System.Collections.Generic.IEnumerable<JobLine> lines)
        {
            Lines.Clear();
            foreach (var line in OrderEdit.FromJobLines(lines)) Lines.Add(line);
        }

        /// <summary>编辑态的页头与按钮：标题换成「修改 BJ-/WO-」，主按钮换成「保存修改」。</summary>
        private void ApplyEditChrome(string kind, string no, string banner)
        {
            bool quote = kind == OrderEdit.KindQuote;
            PageTitleText.Text = (quote ? "修改报价 " : "修改工单 ") + no;
            EditBannerText.Text = banner;
            EditBanner.Visibility = Visibility.Visible;
            CancelEditButton.Visibility = Visibility.Visible;

            QuoteButton.Visibility = quote ? Visibility.Visible : Visibility.Collapsed;
            SaveButton.Visibility = quote ? Visibility.Collapsed : Visibility.Visible;
            QuoteButton.Content = "保存修改";
            SaveButton.Content = "保存修改";

            // 定金：报价本来就不收；工单的已收在收银台改（那边要落收款流水），这里只展示
            DepositBox.IsReadOnly = true;
            DepositBox.Opacity = 0.75;
            ToolTipService.SetToolTip(DepositBox, quote
                ? "报价不收定金；等客户确认转工单时再录。"
                : "已收金额在「收银台」收退，这里只显示，避免绕过收款流水。");

            _lastSavedNo = no;
        }

        private void FocusEditedLine(int index)
        {
            if (index < 0 || index >= Lines.Count) return;
            var line = Lines[index];
            try
            {
                LineList.SelectedItem = line;
                LineList.ScrollIntoView(line);
            }
            catch { /* 定位失败不影响编辑 */ }
        }

        private async Task RefuseEdit(string kind, string message)
        {
            await Tip("这张单不能整单修改", message);
            BackToList(kind);
        }

        private void BackToList(string kind)
        {
            if (App.MainWindowRef != null)
            {
                if (kind == OrderEdit.KindQuote) App.MainWindowRef.GoToQuotes(null);
                else App.MainWindowRef.GoToJobs(null);
                return;
            }
            if (kind == OrderEdit.KindQuote) Frame.Navigate(typeof(QuotePage));
            else Frame.Navigate(typeof(JobListPage));
        }

        private async void OnCancelEdit(object sender, RoutedEventArgs e)
        {
            if (!IsEditing) return;
            string kind = _editingJob != null ? OrderEdit.KindJob : OrderEdit.KindQuote;
            var diffs = OrderEdit.Diff(_editBefore, CurrentSnapshot());
            if (diffs.Count > 0)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = this.XamlRoot,
                    Title = "放弃这次修改？",
                    Content = "已经改了 " + diffs.Count + " 处（" + OrderEdit.Summarize(diffs, 3)
                              + "），原单不会被改动。",
                    PrimaryButtonText = "放弃修改",
                    CloseButtonText = "继续编辑",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            }
            BackToList(kind);
        }

        /// <summary>把当前表单算成一张草稿单的快照，只用来比对差异。</summary>
        private OrderEdit.Snapshot CurrentSnapshot()
        {
            var lines = Lines.Where(l => l != null).ToList();
            if (_editingJob != null)
            {
                var draft = new JobOrder
                {
                    No = _editingJob.No,
                    Status = _editingJob.Status,
                    CreatedAt = _editingJob.CreatedAt,
                    QuoteNo = _editingJob.QuoteNo,
                    Paid = _editingJob.Paid
                };
                FillDraftHeader(draft, lines);
                return OrderEdit.Capture(draft);
            }
            var quote = new Quote
            {
                No = _editingQuote?.No ?? "",
                Status = _editingQuote?.Status ?? "待确认",
                CreatedAt = _editingQuote?.CreatedAt,
                ValidUntil = _editingQuote?.ValidUntil
            };
            FillDraftHeader(quote, lines);
            return OrderEdit.Capture(quote);
        }

        /// <summary>单头字段统一从表单取，新开单/整单修改/差异比对共用一套口径。</summary>
        private void FillDraftHeader(JobOrder o, List<OrderLineV2> lines)
        {
            decimal subtotal = lines.Sum(l => l.Amount);
            o.Customer = SelectedCustomerName();
            o.Contact = SelectedContactName();
            o.Phone = (PhoneBox?.Text ?? "").Trim();
            o.Item = lines.Count > 0 ? lines[0].Item : "";
            o.Spec = Services.OrderText.BuildOrderDescription(lines);
            o.Qty = lines.Count > 0 ? Math.Max(1, (int)Math.Round(lines[0].BillableQty)) : 1;
            o.Unit = lines.Count > 0 ? lines[0].BillableUnit : "";
            o.Amount = Math.Max(0m, subtotal - _discount);
            o.Discount = _discount;
            o.Delivery = Services.OrderText.StoreDateTime(ResolvedDeliveryAt());
            o.Owner = SelectedOwnerName();
            string settlement = SelectedText(SettlementBox);
            o.Settlement = settlement.Length > 0 ? settlement : o.Settlement;
            o.Pickup = SelectedText(PickupBox);
            o.Note = (NoteBox?.Text ?? "").Trim();
            o.IsRush = (RushBox?.SelectedIndex ?? 0) >= 1;
            o.Lines = lines.Select(l => l.ToJobLine()).ToList();
        }

        private void FillDraftHeader(Quote q, List<OrderLineV2> lines)
        {
            decimal subtotal = lines.Sum(l => l.Amount);
            q.Customer = SelectedCustomerName();
            q.Contact = SelectedContactName();
            q.Phone = (PhoneBox?.Text ?? "").Trim();
            q.Item = lines.Count > 0 ? lines[0].Item : "";
            q.Spec = Services.OrderText.BuildOrderDescription(lines);
            q.Qty = lines.Count > 0 ? Math.Max(1, (int)Math.Round(lines[0].BillableQty)) : 1;
            q.Unit = lines.Count > 0 ? lines[0].BillableUnit : "";
            q.Amount = Math.Max(0m, subtotal - _discount);
            q.Discount = _discount;
            q.Delivery = Services.OrderText.StoreDateTime(ResolvedDeliveryAt());
            q.Owner = SelectedOwnerName();
            string settlement = SelectedText(SettlementBox);
            q.Settlement = settlement.Length > 0 ? settlement : q.Settlement;
            q.Pickup = SelectedText(PickupBox);
            q.Note = (NoteBox?.Text ?? "").Trim();
            q.IsRush = (RushBox?.SelectedIndex ?? 0) >= 1;
            q.Lines = lines.Select(l => l.ToJobLine()).ToList();
        }

        private static void CopyJob(JobOrder src, JobOrder dst)
        {
            dst.Customer = src.Customer;
            dst.Contact = src.Contact;
            dst.Phone = src.Phone;
            dst.Item = src.Item;
            dst.Spec = src.Spec;
            dst.Qty = src.Qty;
            dst.Unit = src.Unit;
            dst.Amount = src.Amount;
            dst.Paid = src.Paid;
            dst.Status = src.Status;
            dst.Delivery = src.Delivery;
            dst.Owner = src.Owner;
            dst.Store = src.Store;
            dst.Pickup = src.Pickup;
            dst.Settlement = src.Settlement;
            dst.Note = src.Note;
            dst.CreatedAt = src.CreatedAt;
            dst.Discount = src.Discount;
            dst.RushFee = src.RushFee;
            dst.IsRush = src.IsRush;
            dst.QuoteNo = src.QuoteNo;
            dst.Lines = src.Lines;
        }

        private static void CopyQuote(Quote src, Quote dst)
        {
            dst.Customer = src.Customer;
            dst.Contact = src.Contact;
            dst.Phone = src.Phone;
            dst.Item = src.Item;
            dst.Spec = src.Spec;
            dst.Qty = src.Qty;
            dst.Unit = src.Unit;
            dst.Amount = src.Amount;
            dst.RushFee = src.RushFee;
            dst.Discount = src.Discount;
            dst.Status = src.Status;
            dst.CreatedAt = src.CreatedAt;
            dst.ValidUntil = src.ValidUntil;
            dst.Owner = src.Owner;
            dst.Note = src.Note;
            dst.JobNo = src.JobNo;
            dst.ConvertedAt = src.ConvertedAt;
            dst.Store = src.Store;
            dst.Pickup = src.Pickup;
            dst.Settlement = src.Settlement;
            dst.Delivery = src.Delivery;
            dst.IsRush = src.IsRush;
            dst.Lines = src.Lines;
        }

        /// <summary>工单整单回写：原单号原地更新头 + 明细 + 应收，状态与开单时间不动。</summary>
        private async Task SaveJobEdit()
        {
            var o = _editingJob;
            if (o == null) return;

            string block = OrderEdit.JobBlock(o);
            if (block.Length > 0)
            {
                await Tip("这张工单不能改", block);
                BackToList(OrderEdit.KindJob);
                return;
            }

            var lines = ValidLines(out string error);
            if (error.Length > 0) { await Tip("还不能保存", error); return; }

            string violation = BusinessViolation(SelectedCustomerName(),
                Math.Max(0m, lines.Sum(l => l.Amount) - _discount), 0m, false);
            if (violation.Length > 0) { await Tip("保存未通过校验", violation); return; }

            var draft = new JobOrder { No = o.No, Status = o.Status, CreatedAt = o.CreatedAt, QuoteNo = o.QuoteNo, Paid = o.Paid };
            FillDraftHeader(draft, lines);

            var risks = OrderEdit.Risks(o, draft.Lines, draft.Amount, SampleData.Outsources);
            if (risks.Any(r => r.Contains("多收")))
            {
                await Tip("先退款再改单", string.Join("\n\n", risks));
                return;
            }

            var diffs = OrderEdit.Diff(_editBefore, OrderEdit.Capture(draft));
            if (diffs.Count == 0)
            {
                await Tip("没有任何改动", "单头、明细、金额都和原单一样，不用保存。");
                return;
            }

            string body = "原金额 " + PricingPolicy.Money(o.Amount) + " → 新金额 " + PricingPolicy.Money(draft.Amount)
                          + " · 明细 " + o.LineCount + " 行 → " + draft.Lines.Count + " 行\n\n"
                          + string.Join("\n", diffs.Take(10))
                          + (diffs.Count > 10 ? "\n…另有 " + (diffs.Count - 10) + " 项变化" : "")
                          + (risks.Count > 0 ? "\n\n要注意：\n" + string.Join("\n", risks) : "")
                          + "\n\n单号仍是 " + o.No + "，开单时间、状态、来源报价都不变。";

            var confirm = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "确认修改 " + o.No + "？",
                Content = body,
                PrimaryButtonText = "保存修改",
                CloseButtonText = "再看看"
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            var backup = new JobOrder { No = o.No };
            CopyJob(o, backup);
            string oldCustomer = o.Customer;
            decimal oldAmount = o.Amount;

            CopyJob(draft, o);
            try
            {
                TnyerpDb.SaveOrder(o);   // 头 + 明细 + 应收，同一事务
            }
            catch (Exception ex)
            {
                CopyJob(backup, o);
                await Tip("保存失败", ex.Message + "\n\n原单没有被改动。");
                return;
            }

            // 客户累计消费按差额走：整单重记会翻倍，不动又和客户档案对不上
            if (string.Equals(oldCustomer, o.Customer, StringComparison.OrdinalIgnoreCase))
            {
                SampleData.AdjustCustomerSpend(o.Customer, o.Amount - oldAmount);
            }
            else
            {
                SampleData.AdjustCustomerSpend(oldCustomer, -oldAmount);
                SampleData.AdjustCustomerSpend(o.Customer, o.Amount);
            }

            SampleData.RefreshBoard();
            SampleData.RaiseOrdersChanged();
            Audit.Log("工单", "整单修改", o.No,
                oldCustomer + " · 原 ¥" + oldAmount.ToString("N2") + " → ¥" + o.Amount.ToString("N2")
                + " · 明细 " + backup.Lines?.Count + " 行 → " + o.LineCount + " 行 · "
                + OrderEdit.Summarize(diffs, 6));

            var done = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "已保存修改 " + o.No,
                Content = o.Customer + " · " + o.ItemText
                          + "\n合计 " + o.AmountText + " · 已收 " + o.PaidText + " · 待收 " + o.DueText
                          + "\n审计记了一条「整单修改」，单号、开单时间、状态都没变。",
                PrimaryButtonText = "回到工单列表",
                CloseButtonText = "留在本页"
            };
            if (await done.ShowAsync() == ContentDialogResult.Primary)
            {
                BackToList(OrderEdit.KindJob);
            }
            else
            {
                // 留在本页继续微调：把这次的结果当成新的基线，避免重复提交同一处改动
                _editBefore = OrderEdit.Capture(o);
                ApplyEditChrome(OrderEdit.KindJob, o.No,
                    "整单修改 · 当前金额 " + o.AmountText + " · 已收 " + o.PaidText
                    + (string.IsNullOrWhiteSpace(o.QuoteNo) ? "" : " · 来源报价 " + o.QuoteNo));
                Recalc();
            }
        }

        /// <summary>报价整单回写：单号、有效期、创建时间、转单信息都不动。</summary>
        private async Task SaveQuoteEdit()
        {
            var q = _editingQuote;
            if (q == null) return;

            string block = OrderEdit.QuoteBlock(q);
            if (block.Length > 0)
            {
                await Tip("这张报价不能改", block);
                BackToList(OrderEdit.KindQuote);
                return;
            }

            var lines = ValidLines(out string error);
            if (error.Length > 0) { await Tip("还不能保存", error); return; }

            string violation = BusinessViolation(SelectedCustomerName(),
                Math.Max(0m, lines.Sum(l => l.Amount) - _discount), 0m, false);
            if (violation.Length > 0) { await Tip("保存未通过校验", violation); return; }

            var draft = new Quote { No = q.No, Status = q.Status, CreatedAt = q.CreatedAt, ValidUntil = q.ValidUntil, JobNo = q.JobNo };
            FillDraftHeader(draft, lines);
            bool reviving = q.Status == "已失效";
            if (reviving) OrderEdit.Revive(draft, DateTime.Today);   // 状态改回待确认，有效期已过就从今天起重新给 7 天

            var diffs = OrderEdit.Diff(_editBefore, OrderEdit.Capture(draft));
            if (diffs.Count == 0)
            {
                await Tip("没有任何改动", "单头、明细、金额都和原报价一样，不用保存。");
                return;
            }

            string body = "原报价 " + PricingPolicy.Money(q.Amount) + " → 新报价 " + PricingPolicy.Money(draft.Amount)
                          + " · 明细 " + q.LineCount + " 行 → " + draft.Lines.Count + " 行\n\n"
                          + string.Join("\n", diffs.Take(10))
                          + (diffs.Count > 10 ? "\n…另有 " + (diffs.Count - 10) + " 项变化" : "")
                          + (reviving
                              ? "\n\n这张报价原来是「已失效」，保存后恢复成「待确认」、有效期顺延到 "
                                + Services.OrderText.ShowDate(draft.ValidUntil) + "，可以直接转工单。"
                              : (q.IsExpired
                                  ? "\n\n这张报价已经过期（有效至 " + Services.OrderText.ShowDate(q.ValidUntil) + "），保存后仍是过期状态，记得跟客户重新确认有效期。"
                                  : ""))
                          + "\n\n单号仍是 " + q.No + "，创建时间、转单信息都不变。";

            var confirm = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "确认修改 " + q.No + "？",
                Content = body,
                PrimaryButtonText = "保存修改",
                CloseButtonText = "再看看"
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            var backup = new Quote { No = q.No };
            CopyQuote(q, backup);
            CopyQuote(draft, q);
            try
            {
                TnyerpDb.UpdateQuote(q);
            }
            catch (Exception ex)
            {
                CopyQuote(backup, q);
                await Tip("保存失败", ex.Message + "\n\n原报价没有被改动。");
                return;
            }

            SampleData.RaiseQuotesChanged();
            Audit.Log("报价", "整单修改", q.No,
                q.Customer + " · 原 ¥" + backup.Amount.ToString("N2") + " → ¥" + q.Amount.ToString("N2")
                + " · 明细 " + backup.Lines?.Count + " 行 → " + q.LineCount + " 行 · "
                + OrderEdit.Summarize(diffs, 6));

            var done = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "已保存修改 " + q.No,
                Content = q.Customer + " · " + q.ItemText
                          + "\n报价 " + q.AmountText + " · " + q.Status + " · 有效至 " + Services.OrderText.ShowDate(q.ValidUntil)
                          + (reviving ? "\n原「已失效」已恢复成「待确认」，现在可以直接转工单。" : "")
                          + "\n审计记了一条「整单修改」，单号、创建时间都没变。",
                PrimaryButtonText = "回到报价管理",
                CloseButtonText = "留在本页"
            };
            if (await done.ShowAsync() == ContentDialogResult.Primary)
            {
                BackToList(OrderEdit.KindQuote);
            }
            else
            {
                _editBefore = OrderEdit.Capture(q);
                ApplyEditChrome(OrderEdit.KindQuote, q.No,
                    "整单修改 · 当前报价 " + q.AmountText + " · 有效至 " + Services.OrderText.ShowDate(q.ValidUntil));
                Recalc();
            }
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

