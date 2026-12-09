using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;
using WinUI.TableView;

namespace TNYERP.Pages
{
    /// <summary>财务往来：应收/应付台账 + 催收 + 收款/付款 + 期末结账（全部写回数据并落 CSV）。</summary>
    public sealed partial class FinancePage : Page
    {
        private bool _showReceivable = true;
        private bool _responsiveBusy;

        public FinancePage()
        {
            this.InitializeComponent();

            // 应收台账 / 应付台账左右分栏，比例记忆
            PaneSplitter.AttachColumns(FinanceSplitGrid, "finance-ledgers", 0.50, 0, 1, 520, 520);

            RecvTable.ItemsSource = SampleData.Receivables;
            PayTable.ItemsSource = SampleData.Payables;
            RefreshTotals();

            PageRoot.SizeChanged += OnPageSizeChanged;
            ApplyResponsiveLayout();

            Perm.Attach(this, new Dictionary<string, string>
            {
                { "催收", "finance.remind" },
                { "记一笔收款", "finance.receipt" },
                { "付款", "finance.pay" },
                { "期末结账", "finance.close" }
            });
        }

        private async void OnExportReceivable(object sender, RoutedEventArgs e) =>
            await TableExcel.ExportAsync(this, RecvTable, "应收台账", "财务");

        private async void OnExportPayable(object sender, RoutedEventArgs e) =>
            await TableExcel.ExportAsync(this, PayTable, "应付台账", "财务");

        private void OnRecvTabClick(object sender, RoutedEventArgs e) => SelectLedger(true);        private void OnPayTabClick(object sender, RoutedEventArgs e) => SelectLedger(false);

        private void SelectLedger(bool receivable)
        {
            _showReceivable = receivable;
            RecvTabButton.IsChecked = receivable;
            PayTabButton.IsChecked = !receivable;
            ApplyResponsiveLayout();
        }

        private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        private void ApplyResponsiveLayout()
        {
            if (_responsiveBusy || PageRoot == null || PageRoot.ActualWidth <= 0) return;
            _responsiveBusy = true;
            try
            {
                bool narrow = PageRoot.ActualWidth < 1500;
                FinanceTabs.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
                FinanceSplitGrid.ColumnSpacing = narrow ? 0 : 12;
                FinanceSplitGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                FinanceSplitGrid.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 1, GridUnitType.Star);

                if (narrow)
                {
                    RecvCard.Visibility = _showReceivable ? Visibility.Visible : Visibility.Collapsed;
                    PayCard.Visibility = _showReceivable ? Visibility.Collapsed : Visibility.Visible;
                    Grid.SetColumn(_showReceivable ? RecvCard : PayCard, 0);
                    Grid.SetColumn(_showReceivable ? PayCard : RecvCard, 1);
                }
                else
                {
                    RecvCard.Visibility = Visibility.Visible;
                    PayCard.Visibility = Visibility.Visible;
                    Grid.SetColumn(RecvCard, 0);
                    Grid.SetColumn(PayCard, 1);
                }
            }
            finally
            {
                _responsiveBusy = false;
            }
        }

        private void RefreshTotals()
        {
            var recv = SampleData.Receivables;
            var pay = SampleData.Payables;

            decimal rBal = recv.Sum(x => x.Balance);
            decimal overdue = recv.Where(x => x.Status == "逾期").Sum(x => x.Balance);
            decimal collected = recv.Sum(x => x.Amount - x.Balance);

            RecvTotal.Text = "待收 ¥" + rBal.ToString("N2") + " · 逾期 ¥" + overdue.ToString("N2");
            PayTotal.Text = "待付 ¥" + pay.Sum(x => x.Balance).ToString("N2");

            RecvKpi.Text = "¥" + rBal.ToString("N0");
            RecvKpiHint.Text = recv.Count(x => x.Balance > 0) + " 张未结单";

            OverdueKpi.Text = "¥" + overdue.ToString("N0");
            OverdueHint.Text = recv.Count(x => x.Status == "逾期") + " 家超过账期";

            PayKpi.Text = "¥" + pay.Sum(x => x.Balance).ToString("N0");
            PayKpiHint.Text = pay.Count(x => x.Balance > 0) + " 张未结单";

            CollectedKpi.Text = "¥" + collected.ToString("N0");
            CollectedHint.Text = "累计已收 · 未收 " + recv.Count(x => x.Balance > 0) + " 张";
        }

        /// <summary>行内字段（余额/状态文字）改完后，重设 ItemsSource 让 x:Bind 重新求值。</summary>
        private void ReloadLists()
        {
            RecvTable.ItemsSource = null;
            RecvTable.ItemsSource = SampleData.Receivables;
            PayTable.ItemsSource = null;
            PayTable.ItemsSource = SampleData.Payables;
        }

        // ───────────────── 催收
        private void OnRecvRowMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.DataContext is LedgerItem item)
                RecvTable.SelectedItem = item;
        }

        private void OnPayRowMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.DataContext is LedgerItem item)
                PayTable.SelectedItem = item;
        }

        private void OnRecvRowDetailsClick(object sender, RoutedEventArgs e)
        {
            if (RecvTable.SelectedItem is LedgerItem item)
                _ = ShowRecvDetails(item);
        }

        private async void OnRecvRowDoubleTapped(object sender, TableViewRowDoubleTappedEventArgs e)
        {
            if (e.Item is not LedgerItem item) return;
            RecvTable.SelectedItem = item;
            await ShowRecvDetails(item);
        }

        private async System.Threading.Tasks.Task ShowRecvDetails(LedgerItem item)
        {
            var flows = TnyerpDb.LoadPayments(item.No);

            var amount = new DetailBlock("金额")
                .Add("单据金额", item.AmountText)
                .Add("已收", "¥" + (item.Amount - item.Balance).ToString("N2"))
                .Add("未收", item.BalanceText);

            var time = new DetailBlock("时间")
                .Add("台账日期", item.Date)
                .Add("到期日", DueText(item.Due))
                .Add("账龄", AgingText(item.Date));

            var trace = new DetailBlock("往来")
                .Add("最近动作", string.IsNullOrWhiteSpace(item.LastNote) ? "—" : item.LastNote)
                .Add("催收记录", item.RemindCount <= 0 ? "未催收" : "已催 " + item.RemindCount + " 次");

            var pay = new DetailBlock(flows.Count > 0 ? "收款流水" : "收款流水（暂无）");
            if (flows.Count == 0) pay.Add("最近一笔", "还没有收款记录");
            foreach (var f in flows) pay.Add(f.Method.Length > 0 ? f.Method : "收款", f.LineText);

            var actions = new List<DetailAction>();
            if (item.Balance > 0)
            {
                actions.Add(new DetailAction
                {
                    Text = "催收",
                    Run = () => Remind(item)
                });
                actions.Add(new DetailAction
                {
                    Text = "记一笔收款",
                    Primary = true,
                    Run = () => Receipt(item)
                });
            }

            await DetailSheet.Show(this, "应收 " + item.No,
                item.Partner + " · " + DueSpanText(item.Due)
                + (item.RemindCount > 0 ? " · 催 " + item.RemindCount + " 次" : ""),
                new[] { amount, time, trace, pay },
                linkLabel: "打开工单 " + item.No,
                linkAction: () => App.MainWindowRef?.GoToJobs(item.No),
                actions: actions);
        }

        private void OnPayRowDetailsClick(object sender, RoutedEventArgs e)
        {
            if (PayTable.SelectedItem is LedgerItem item)
                _ = ShowPayDetails(item);
        }

        private async void OnPayRowDoubleTapped(object sender, TableViewRowDoubleTappedEventArgs e)
        {
            if (e.Item is not LedgerItem item) return;
            PayTable.SelectedItem = item;
            await ShowPayDetails(item);
        }

        private async System.Threading.Tasks.Task ShowPayDetails(LedgerItem item)
        {
            var flows = TnyerpDb.LoadPayments(item.No);

            var amount = new DetailBlock("金额")
                .Add("单据金额", item.AmountText)
                .Add("已付", "¥" + (item.Amount - item.Balance).ToString("N2"))
                .Add("未付", item.BalanceText);

            var time = new DetailBlock("时间")
                .Add("台账日期", item.Date)
                .Add("到期日", DueText(item.Due))
                .Add("账龄", AgingText(item.Date));

            var trace = new DetailBlock("往来")
                .Add("最近动作", string.IsNullOrWhiteSpace(item.LastNote) ? "—" : item.LastNote);

            var pay = new DetailBlock(flows.Count > 0 ? "付款流水" : "付款流水（暂无）");
            if (flows.Count == 0) pay.Add("最近一笔", "还没有付款记录");
            foreach (var f in flows) pay.Add(f.Method.Length > 0 ? f.Method : "付款", f.LineText);

            var actions = new List<DetailAction>();
            if (item.Balance > 0)
            {
                actions.Add(new DetailAction
                {
                    Text = "付款",
                    Primary = true,
                    Run = () => Pay(item)
                });
            }

            await DetailSheet.Show(this, "应付 " + item.No,
                item.Partner + " · " + DueSpanText(item.Due),
                new[] { amount, time, trace, pay },
                actions: actions);
        }

        // ───────────────── 账期文案：到期还有几天 / 逾期几天 / 账龄
        // 解析与文案都在 Services\ShortDate.cs（可单测）：无年份的月日按「离今天最近的那一年」定年，
        // 不再用「未来 30 天就算去年」猜，跨年时才不会把 01-05 判成本年（账龄虚增 11 个月）。
        private static string DueText(string due) => TNYERP.Services.ShortDate.DueText(due, DateTime.Today);

        private static string DueSpanText(string due) => TNYERP.Services.ShortDate.DueSpanText(due, DateTime.Today);

        private static string AgingText(string date) => TNYERP.Services.ShortDate.AgingText(date, DateTime.Today);

        private async void OnRemind(object sender, RoutedEventArgs e)
            => await Remind(RecvTable.SelectedItem as LedgerItem);

        private async System.Threading.Tasks.Task Remind(LedgerItem row)
        {
            if (row == null) { await Tip("先选中一行", "选中应收 → 催收"); return; }
            if (row.Balance <= 0) { await Tip("无需催收", row.No + " 已结清。"); return; }

            var dialog = new ContentDialog
            {
                Title = "向 " + row.Partner + " 催收",
                Content = "单号：" + row.No
                          + "\n未收金额：" + row.BalanceText
                          + "\n到期日：" + row.Due + "（" + row.Status + "）"
                          + "\n\n本次会记一次催收（短信 + 电话），并在「催收记录.csv」留痕。",
                PrimaryButtonText = "发送催收提醒",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            row.RemindCount++;
            row.LastNote = DateTime.Now.ToString("MM-dd HH:mm") + " 短信 + 电话";
            TnyerpDb.UpdateReceivable(row);

            string file = Export.AppendCsv(
                "催收记录.csv", "时间,单号,客户,未收金额,到期,累计次数,方式",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"), row.No, row.Partner,
                row.Balance.ToString("0.00"), row.Due, row.RemindCount.ToString(), "短信 + 电话");

            ReloadLists();
            Audit.Log("财务", "催收", row.No, row.Partner + " · 第 " + row.RemindCount + " 次 · 未收 ¥" + row.Balance.ToString("N2"));
            await Tip("已催收 · 第 " + row.RemindCount + " 次",
                row.Partner + "（" + row.No + "）\n已记录到：" + file);
        }

        // ───────────────── 收款（应收）
        private async void OnReceipt(object sender, RoutedEventArgs e)
            => await Receipt(RecvTable.SelectedItem as LedgerItem);

        private async System.Threading.Tasks.Task Receipt(LedgerItem row)
        {
            if (row == null) { await Tip("先选中一行", "选中应收 → 记一笔收款"); return; }
            if (row.Balance <= 0) { await Tip("已结清", row.No + " 没有未收金额。"); return; }

            var box = new NumberBox
            {
                Header = "收款金额（元）",
                Value = (double)row.Balance,
                Minimum = 0.01,
                Maximum = (double)row.Balance,
                SmallChange = 1,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                Width = 220
            };
            var panel = new StackPanel { Spacing = 10, Width = 380 };
            panel.Children.Add(new TextBlock { Text = row.Partner + " · " + row.No, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = "未收 " + row.BalanceText + "，到期 " + row.Due, FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"] });
            panel.Children.Add(box);

            var dialog = new ContentDialog
            {
                Title = "记一笔收款",
                Content = panel,
                PrimaryButtonText = "确认收款",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            decimal amt = (decimal)box.Value;
            if (amt <= 0) return;
            if (amt > row.Balance) amt = row.Balance;

            row.Balance -= amt;
            row.Status = row.Balance <= 0 ? "已结" : "部分收款";
            row.LastNote = DateTime.Now.ToString("MM-dd HH:mm") + " 收款 ¥" + amt.ToString("N2");

            // 顺手把工单的「已收」加回去，让收银页与工单页看到同一笔钱
            var order = SampleData.Orders.FirstOrDefault(o => o.No == row.No);
            if (order != null)
            {
                decimal before = order.Paid;
                order.Paid += amt;
                try
                {
                    TnyerpDb.UpdateOrderHeader(order);
                }
                catch (Exception ex)
                {
                    order.Paid = before;
                    await Tip("收款未保存", "数据库写入失败，本次收款已撤回。\n" + ex.Message);
                    return;
                }
            }
            TnyerpDb.UpdateReceivable(row);
            TnyerpDb.LogPayment(row.No, amt, "财务收款", "财务记一笔收款");

            string file = Export.AppendCsv(
                "收付款记录.csv", "时间,方向,单号,对方,金额,剩余,状态,业务员",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"), "收款", row.No, row.Partner,
                amt.ToString("0.00"), row.Balance.ToString("0.00"), row.Status, order?.Owner ?? "—");

            ReloadLists();
            RefreshTotals();
            Audit.Log("财务", "记收款", row.No, row.Partner + " · ¥" + amt.ToString("N2") + " · 剩余 ¥" + row.Balance.ToString("N2"));
            await Tip("已收款 ¥" + amt.ToString("N2"),
                "单号 " + row.No + "，剩余未收 ¥" + row.Balance.ToString("N2") + "\n已记录到：" + file
                + (order != null ? "\n工单已收已同步为 " + order.PaidText : ""));
        }

        // ───────────────── 付款（应付）
        private async void OnPay(object sender, RoutedEventArgs e)
            => await Pay(PayTable.SelectedItem as LedgerItem);

        private async System.Threading.Tasks.Task Pay(LedgerItem row)
        {
            if (row == null) { await Tip("先选中一行", "选中应付 → 付款"); return; }
            if (row.Balance <= 0) { await Tip("已结清", row.No + " 没有未付金额。"); return; }

            var box = new NumberBox
            {
                Header = "付款金额（元）",
                Value = (double)row.Balance,
                Minimum = 0.01,
                Maximum = (double)row.Balance,
                SmallChange = 1,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                Width = 220
            };
            var panel = new StackPanel { Spacing = 10, Width = 380 };
            panel.Children.Add(new TextBlock { Text = row.Partner + " · " + row.No, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = "未付 " + row.BalanceText + "，到期 " + row.Due, FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"] });
            panel.Children.Add(box);

            var dialog = new ContentDialog
            {
                Title = "付款",
                Content = panel,
                PrimaryButtonText = "确认付款",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            decimal amt = (decimal)box.Value;
            if (amt <= 0) return;
            if (amt > row.Balance) amt = row.Balance;

            decimal beforeBalance = row.Balance;
            string beforeStatus = row.Status;
            string beforeNote = row.LastNote;
            row.Balance -= amt;
            row.Status = row.Balance <= 0 ? "已结" : "部分付款";
            row.LastNote = DateTime.Now.ToString("MM-dd HH:mm") + " 付款 ¥" + amt.ToString("N2");
            try
            {
                TnyerpDb.UpdatePayable(row);
            }
            catch (Exception ex)
            {
                row.Balance = beforeBalance;
                row.Status = beforeStatus;
                row.LastNote = beforeNote;
                await Tip("付款未保存", "数据库写入失败，本次付款已撤回。\n" + ex.Message);
                return;
            }

            string file = Export.AppendCsv(
                "收付款记录.csv", "时间,方向,单号,对方,金额,剩余,状态,业务员",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"), "付款", row.No, row.Partner,
                amt.ToString("0.00"), row.Balance.ToString("0.00"), row.Status, "—");

            TnyerpDb.LogPayment(row.No, amt, "财务付款", "应付台账付款");

            ReloadLists();
            RefreshTotals();
            Audit.Log("财务", "付款", row.No, row.Partner + " · ¥" + amt.ToString("N2") + " · 剩余 ¥" + row.Balance.ToString("N2"));
            await Tip("已付款 ¥" + amt.ToString("N2"),
                "单号 " + row.No + "，剩余未付 ¥" + row.Balance.ToString("N2") + "\n已记录到：" + file);
        }

        // ───────────────── 期末结账（生成当日快照，不是弹窗空话）
        private async void OnClose(object sender, RoutedEventArgs e)
        {
            var recv = SampleData.Receivables;
            var pay = SampleData.Payables;
            decimal rBal = recv.Sum(x => x.Balance);
            decimal overdue = recv.Where(x => x.Status == "逾期").Sum(x => x.Balance);
            decimal pBal = pay.Sum(x => x.Balance);

            string file = Export.AppendCsv(
                "日结_" + DateTime.Now.ToString("yyyyMMdd") + ".csv",
                "时间,应收余额,逾期应收,应付余额,未收单数,未付单数,今日收款笔数,今日付款笔数",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                rBal.ToString("0.00"), overdue.ToString("0.00"), pBal.ToString("0.00"),
                recv.Count(x => x.Balance > 0).ToString(), pay.Count(x => x.Balance > 0).ToString(),
                recv.Count(x => x.LastNote != null && x.LastNote.Contains("收款")).ToString(),
                pay.Count(x => x.LastNote != null && x.LastNote.Contains("付款")).ToString());

            Audit.Log("财务", "期末结账", "日结 " + DateTime.Now.ToString("yyyyMMdd"),
                "应收 ¥" + rBal.ToString("N2") + " · 逾期 ¥" + overdue.ToString("N2") + " · 应付 ¥" + pBal.ToString("N2"));
            await Tip("已生成日结快照",
                "应收 ¥" + rBal.ToString("N2") + "（逾期 ¥" + overdue.ToString("N2") + "）"
                + "\n应付 ¥" + pBal.ToString("N2")
                + "\n\n已写入：" + file);
        }

        private async System.Threading.Tasks.Task Tip(string title, string content)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = "好的",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }
    }
}
