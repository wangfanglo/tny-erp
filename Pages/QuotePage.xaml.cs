using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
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
    public sealed partial class QuotePage : Page
    {
        private List<Quote> _all = new();
        private List<Quote> _rows = new();

        public QuotePage()
        {
            this.InitializeComponent();
            _all = SampleData.Quotes.ToList();

            // 上表 / 下明细上下分栏，比例记忆（双击分隔线回默认 0.62）
            var split = PaneSplitter.AttachRows(SplitGrid, "quote-masterdetail", 0.62, 0, 1, 260, 200, 6);
            if (split != null)
            {
                split.IsTabStop = false;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(split, "拖动调整上下分栏");
            }

            PageRoot.SizeChanged += OnPageSizeChanged;
            ApplyResponsiveLayout();

            ApplyFilter();

            SampleData.QuotesChanged += OnQuotesChanged;

            TNYERP.Services.Perm.Attach(this, new Dictionary<string, string>
            {
                { "＋ 新开报价", "quote.create" },
                { "转为工单", "quote.convert" },
                { "标记失效", "quote.void" }
            });
        }

        private static readonly string[] NarrowHiddenColumns = { "qty", "owner" };

        private async void OnExportExcel(object sender, RoutedEventArgs e) =>
            await TableExcel.ExportAsync(this, QuoteTable, "报价单", "报价");

        private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        private void ApplyResponsiveLayout()
        {
            if (PageRoot == null || PageRoot.ActualWidth <= 0) return;
            bool narrow = PageRoot.ActualWidth < 1500;
            if (OwnerColumn != null) OwnerColumn.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnQuotesChanged()
        {
            _all = SampleData.Quotes.ToList();
            ApplyFilter();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _all = SampleData.Quotes.ToList();
            if (e.Parameter is string kw && kw.Length > 0)
            {
                KwBox.Text = kw;
            }
            ApplyFilter();
        }

        private void OnKwChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

        private void ApplyFilter()
        {
            if (QuoteTable == null) return;

            string kw = (KwBox?.Text ?? string.Empty).Trim();
            string status = SelectedText(StatusBox, "全部状态");
            string owner = SelectedText(OwnerBox, "全部业务员");

            _rows = _all.Where(q =>
                (status == "全部状态" || q.Status == status) &&
                (owner == "全部业务员" || q.Owner == owner) &&
                (kw.Length == 0 || q.SearchText.Contains(kw.ToLowerInvariant()))
            ).ToList();

            QuoteTable.ItemsSource = _rows;

            int pending = _all.Count(q => q.Status == "待确认");
            decimal pendingAmount = _all.Where(q => q.Status == "待确认").Sum(q => q.Amount);
            int converted = _all.Count(q => q.Status == "已转工单");
            int valid = _all.Count(q => q.Status != "已失效");
            // 转化率口径：已转 ÷ 有效（有效 = 非「已失效」），与卡片小字一致。
            double rate = valid == 0 ? 0 : converted * 100.0 / valid;

            KpiPending.Text = pending + " 笔";
            KpiAmount.Text = "¥" + pendingAmount.ToString("N2");
            KpiConverted.Text = converted + " 笔";
            KpiRate.Text = rate.ToString("0.#") + "%";
            KpiRateHint.Text = "已转 " + converted + " / 有效 " + valid;

            CountText.Text = "共 " + _rows.Count + " 条 · 报价合计 ¥" + _rows.Sum(q => q.Amount).ToString("N2");

            // 刷新列表会清掉选择，这里把下半区还原到原来那张报价（还在筛选结果里的话）
            if (_detailQuote != null)
            {
                if (_rows.Contains(_detailQuote)) QuoteTable.SelectedItem = _detailQuote;
                else _detailQuote = null;
            }
            RenderDetail();
        }

        private static string SelectedText(ComboBox box, string fallback)
        {
            if (box?.SelectedItem is ComboBoxItem item && item.Content is string s) return s;
            return fallback;
        }

        private async void OnConvert(object sender, RoutedEventArgs e)
        {
            var q = QuoteTable.SelectedItem as Quote;
            if (q == null)
            {
                await Tip("先选一笔报价", "选中报价 → 转为工单");
                return;
            }
            // 闸一：状态 + 有效期（CanConvert 里已含过期判断）
            if (!q.CanConvert)
            {
                await Tip("这笔报价不能转工单", q.ConvertBlockReason);
                return;
            }

            decimal deposit = 0m;
            string warning = "";
            while (true)
            {
                var picked = await AskConvert(q, deposit, warning);
                if (picked == null) return;
                deposit = picked.Value;

                // 闸二、闸三：重读后的状态/有效期、明细最低单价、信用额度（按补录定金后的待收算）
                string error = QuoteConvert.Validate(q, deposit,
                    QuoteFlow.Outstanding(q.Customer),
                    SystemParamStore.Decimal("credit.limit", 10000m),
                    SystemParamStore.Bool("credit.check", true));
                if (error.Length == 0) break;

                await Tip("这笔报价还不能转工单", error);
                if (!q.CanConvert) { ApplyFilter(); return; }   // 过期或状态变了，改定金也没用
                warning = "上次没转成：" + error.Split('\n')[0];
                deposit = 0m;   // 信用超限多半是定金填少了，从 0 重新算一遍给用户改
            }

            var job = QuoteFlow.ToJob(q, deposit);
            try
            {
                // 落库前在同一个事务里用 UPDATE ... WHERE status='待确认' 做并发锁
                TnyerpDb.ConvertQuote(q, job, deposit, Services.OrderText.StoreDateTime(DateTime.Now));
            }
            catch (Exception ex)
            {
                await Tip("转工单失败", ex.Message);
                ApplyFilter();
                return;
            }

            SampleData.Orders.Insert(0, job);
            SampleData.RecordCustomerOrder(job.Customer, job.Amount);
            SampleData.AddJobToBoard(job);
            SyncReceivable(job);

            SampleData.RaiseOrdersChanged();
            SampleData.RaiseQuotesChanged();
            Audit.Log("报价", "转为工单", q.No,
                q.Customer + " · " + q.Item + " · " + q.AmountText
                + (deposit > 0 ? " · 定金 " + PricingPolicy.Money(deposit) : "")
                + " → " + job.No);

            var result = await new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "已转工单 " + job.No,
                Content = q.No + " → " + job.No
                          + "\n" + job.Customer + " · " + job.ItemText
                          + "\n金额 " + job.AmountText
                          + (deposit > 0 ? " · 定金已收 " + PricingPolicy.Money(deposit) : "")
                          + " · 交期 " + Services.OrderText.ShowDelivery(job.Delivery) + " · 状态「" + Services.StageFlow.First + "」"
                          + "\n已进入工单管理，报价保留为已转历史。",
                PrimaryButtonText = "去看工单",
                CloseButtonText = "留在报价"
            }.ShowAsync();

            ApplyFilter();
            if (result == ContentDialogResult.Primary)
            {
                if (App.MainWindowRef != null) App.MainWindowRef.GoTo("jobs");
                else Frame?.Navigate(typeof(JobListPage));
            }
        }

        /// <summary>
        /// 转单确认弹窗：把要写进工单的单据头字段逐条列出来，给一次纠错机会，
        /// 同时补录定金（定金会进工单「已收」并记一笔收款流水）。返回 null 表示取消。
        /// </summary>
        private async Task<decimal?> AskConvert(Quote q, decimal deposit, string warning)
        {
            var panel = new StackPanel { Spacing = 4, MinWidth = 430 };

            void Line(string label, string value)
            {
                var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(92) },
                                                           new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
                row.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.62 });
                var v = new TextBlock { Text = string.IsNullOrWhiteSpace(value) ? "—" : value, FontSize = 12, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(v, 1);
                row.Children.Add(v);
                panel.Children.Add(row);
            }

            Line("客户", q.Customer + (string.IsNullOrWhiteSpace(q.Contact) ? "" : " · " + q.Contact)
                              + (string.IsNullOrWhiteSpace(q.Phone) ? "" : " · " + q.Phone));
            Line("项目", q.ItemText);
            Line("明细", q.LineCount + " 行 · " + q.Lines.Sum(l => l.Amount).ToString("N2") + " 元小计");
            Line("金额", q.AmountText + (q.Discount > 0 ? "（已优惠 " + PricingPolicy.Money(q.Discount) + "）" : ""));
            Line("交期", string.IsNullOrWhiteSpace(q.Delivery) ? "未指定，按门店工时顺推" : Services.OrderText.ShowDelivery(q.Delivery));
            Line("门店 / 取件", (string.IsNullOrWhiteSpace(q.Store) ? "总店" : q.Store) + " / "
                              + (string.IsNullOrWhiteSpace(q.Pickup) ? "到店自取" : q.Pickup));
            Line("结算", string.IsNullOrWhiteSpace(q.Settlement) ? "按客户档案" : q.Settlement);
            Line("业务员", q.Owner);
            Line("有效期", "有效至 " + Services.OrderText.ShowDate(q.ValidUntil));
            if (!string.IsNullOrWhiteSpace(q.Note)) Line("备注", q.Note);
            if (warning.Length > 0)
                panel.Children.Add(new TextBlock
                {
                    Text = warning, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 176, 92, 32)),
                    Margin = new Thickness(0, 6, 0, 0)
                });

            panel.Children.Add(new TextBlock { Text = "本次补录定金（可填 0）", FontSize = 12, Margin = new Thickness(0, 10, 0, 0) });
            var depositBox = new NumberBox
            {
                Value = (double)deposit,
                Minimum = 0,
                Maximum = (double)q.Amount,
                SmallChange = 100,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            panel.Children.Add(depositBox);
            var hint = new TextBlock { Text = "", FontSize = 12, Opacity = 0.62, TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(hint);
            void RefreshHint()
            {
                decimal d = double.IsNaN(depositBox.Value) ? 0m : (decimal)depositBox.Value;
                d = Math.Max(0m, Math.Min(d, q.Amount));
                hint.Text = "转单后工单已收 " + PricingPolicy.Money(d) + "，待收 "
                            + PricingPolicy.Money(Math.Max(0m, q.Amount - d))
                            + (d > 0 ? "；同时记一笔「定金」收款流水。" : "；不记流水。");
            }
            depositBox.ValueChanged += (s, e) => RefreshHint();
            RefreshHint();

            panel.Children.Add(new TextBlock
            {
                Text = "确认后生成工单（状态「" + Services.StageFlow.First + "」），本报价留作「已转工单」历史。",
                FontSize = 12, Opacity = 0.62, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
            });

            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "转为工单 " + q.No,
                Content = new ScrollViewer { Content = panel, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "确认转工单",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;

            decimal value = double.IsNaN(depositBox.Value) ? 0m : (decimal)depositBox.Value;
            return Math.Max(0m, Math.Min(value, q.Amount));
        }

        /// <summary>转单时补录了定金 → 同步内存里的应收台账，财务页不用重开也能看到。</summary>
        private static void SyncReceivable(JobOrder job)
        {
            var row = SampleData.Receivables.FirstOrDefault(r => r.No == job.No && r.Direction == "应收");
            if (row == null)
            {
                if (job.Paid <= 0) return;
                SampleData.Receivables.Insert(0, new LedgerItem
                {
                    No = job.No,
                    Date = job.CreatedAt,
                    Partner = job.Customer,
                    Direction = "应收",
                    Amount = job.Amount,
                    Balance = job.Due,
                    Due = Services.OrderText.StoreDate(DateTime.Today.AddDays((job.Settlement ?? "").Contains("30") ? 30 : 0)),
                    Status = job.Due <= 0 ? "已结" : (job.Paid > 0 ? "部分收款" : "正常")
                });
                return;
            }
            row.Amount = job.Amount;
            row.Balance = job.Due;
            row.Status = job.Due <= 0 ? "已结" : (job.Paid > 0 ? "部分收款" : "正常");
        }

        private async void OnVoid(object sender, RoutedEventArgs e)
        {
            var q = QuoteTable.SelectedItem as Quote;
            if (q == null)
            {
                await Tip("先选一笔报价", "选中报价 → 标记失效");
                return;
            }
            if (!q.CanVoid)
            {
                await Tip("这笔报价不能标记失效", q.No + " 当前状态是「" + q.Status + "」，只有「待确认」的报价可以作废。");
                return;
            }

            var confirm = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "标记失效 " + q.No,
                Content = q.Customer + " · " + q.ItemText + "\n报价 " + q.AmountText
                          + "\n\n标记后不再出现在待确认队列，但仍保留在报价历史中。",
                PrimaryButtonText = "确认失效",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            string oldStatus = q.Status;
            q.Status = "已失效";
            try
            {
                TnyerpDb.UpdateQuote(q);
            }
            catch (Exception ex)
            {
                q.Status = oldStatus;
                await Tip("报价保存失败", ex.Message);
                return;
            }
            SampleData.RaiseQuotesChanged();
            Audit.Log("报价", "报价失效", q.No, q.Customer + " · " + q.Item + " · " + q.AmountText);
            ApplyFilter();
        }

        private void OnRowMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.DataContext is Quote q)
                QuoteTable.SelectedItem = q;
        }

        // ── 下半区：选中报价的明细（只读；要改就整单进开单页）──────────────────
        private Quote _detailQuote;
        private bool _detailEditable;

        private void OnQuoteSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var q = QuoteTable.SelectedItem as Quote;
            // 列表刷新时 TableView 会先报一次空选择，别把下半区闪没了
            if (q == null && _detailQuote != null && _rows.Contains(_detailQuote)) return;
            _detailQuote = q;
            RenderDetail();
        }

        private void RenderDetail()
        {
            var q = _detailQuote;
            if (q == null)
            {
                _detailEditable = false;
                DetailTitle.Text = "明细";
                DetailHint.Text = "点上面一条报价，这里显示它的明细";
                DetailTotal.Text = "";
                DetailTable.ItemsSource = null;
            }
            else
            {
                // 待确认、已失效都能整单改（客户过了有效期回头问价很常见）；已转工单锁定，去改那张工单。
                // 已失效的保存时会把状态改回「待确认」，有效期已过就按今天起重新给 7 天。
                _detailEditable = q.Status == "待确认" || q.Status == "已失效";
                var lines = q.Lines ?? new List<JobLine>();
                DetailTitle.Text = "明细 · " + q.No + " · " + q.Customer + " · " + q.LineCount + " 行";
                DetailHint.Text = !_detailEditable
                    ? (q.Status == "已转工单"
                        ? "已转成工单 " + q.JobNoText + "，这张报价锁定了。要改请到工单管理改那张工单（「" + Services.StageFlow.First + "」时可改）。"
                        : "当前状态「" + q.Status + "」，这张报价不能改。")
                    : (q.Status == "已失效"
                        ? "已标记失效，仍可整单改：客户回头要这单，改完保存会恢复成「待确认」并重新算有效期，接着就能转工单。"
                        : (q.IsExpired
                            ? "已过有效期但还待确认，仍可整单改；有效期不变，保存时会提示跟客户重新确认。"
                            : q.Status + "，可整单改：点「编辑本单」或双击明细行。"));
                DetailTable.ItemsSource = lines;
                DetailTotal.Text = "明细合计 " + PricingPolicy.Money(lines.Sum(l => l.Amount)) + " · 报价 " + q.AmountText;
            }
            EditOrderButton.IsEnabled = _detailEditable;
        }

        private bool RequireDetail()
        {
            if (_detailQuote != null) return true;
            _ = Tip("先选一笔报价", "点上面列表里的一行，下方就会显示这张报价的明细。");
            return false;
        }

        private bool RequireEditable()
        {
            if (!RequireDetail()) return false;
            if (_detailEditable) return true;
            _ = Tip("这张报价不能改", DetailHint.Text);
            return false;
        }

        /// <summary>整单修改：带着报价号跳到开单页，保存时按原单号回写（不再页内逐行改）。</summary>
        private void OnEditOrder(object sender, RoutedEventArgs e)
        {
            if (!RequireEditable()) return;
            OpenEdit(-1);
        }

        private void OnDetailRowDoubleTapped(object sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e) =>
            EditFromDetail(e.Item as JobLine);

        private void OnDetailCellDoubleTapped(object sender, WinUI.TableView.TableViewCellDoubleTappedEventArgs e) =>
            EditFromDetail(e.Item as JobLine);

        private void EditFromDetail(JobLine line)
        {
            if (!RequireEditable()) return;
            int index = line == null ? -1 : (_detailQuote.Lines ?? new List<JobLine>()).IndexOf(line);
            OpenEdit(index);
        }

        private void OpenEdit(int lineIndex)
        {
            if (_detailQuote == null) return;
            var target = new OrderEditTarget(OrderEdit.KindQuote, _detailQuote.No, lineIndex);
            if (App.MainWindowRef != null)
                App.MainWindowRef.EditOrder(target.Kind, target.No, target.LineIndex);
            else
                Frame.Navigate(typeof(NewOrderV2Page), target);
        }
        private void OnRefresh(object sender, RoutedEventArgs e)
        {
            _all = SampleData.Quotes.ToList();
            ApplyFilter();
            Controls.Toast.Show(this, "报价列表已重新加载 · 共 " + _all.Count + " 条");
        }

        private void OnNewQuote(object sender, RoutedEventArgs e)
        {
            if (App.MainWindowRef != null) App.MainWindowRef.GoTo("order2");
            else this.Frame?.Navigate(typeof(NewOrderV2Page));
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
