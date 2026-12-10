using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Pages
{
    public sealed partial class CheckoutPage : Page
    {
        private JobOrder _selected;

        public CheckoutPage()
        {
            this.InitializeComponent();

            // 待结算列表 / 结算面板左右分栏，比例记忆
            PaneSplitter.AttachColumns(CheckoutSplitGrid, "checkout-main", 0.74, 0, 1, 620, 360);

            Reload();

            Perm.Attach(this, new Dictionary<string, string>
            {
                { "确认收款", "checkout.confirm" },
                { "打印小票", "order.receipt" }
            });
        }

        private void Reload()
        {
            var pending = SampleData.Orders.Where(o => o.Due > 0 && !o.IsVoided).OrderBy(o => o.No).ToList();
            PendingTable.ItemsSource = pending;
            PendingCount.Text = pending.Count + " 单 · 待收 ¥" + pending.Sum(o => o.Due).ToString("N2");
            SelectFirst();
        }

        private void SelectFirst()
        {
            var list = PendingTable.ItemsSource as List<JobOrder>;
            if (list != null && list.Count > 0)
            {
                PendingTable.SelectedIndex = 0;
                Bind(list[0]);
            }
            else
            {
                _selected = null;
                EmptyTip.Text = "当前没有待结算工单";
                ResetPanel();
            }
        }

        private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

        private void OnFillDue(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            ReceivedBox.Text = _selected.Due.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private void OnAddCash(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string raw) return;
            double add = double.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : 0;
            double current = double.TryParse(ReceivedBox.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var c) ? c : 0;
            ReceivedBox.Text = (current + add).ToString("0.00", CultureInfo.InvariantCulture);
        }

        private void OnOrderSelected(object sender, SelectionChangedEventArgs e)
        {
            if (PendingTable.SelectedItem is JobOrder order)
            {
                Bind(order);
            }
        }

        private void Bind(JobOrder order)
        {
            _selected = order;
            EmptyTip.Text = "支持部分收款：实收小于应收时，差额继续挂在应收台账。";

            TicketNo.Text = order.No;
            TicketCustomer.Text = order.Customer + " · " + order.Status;
            TicketItem.Text = order.IsMulti ? order.Item + " · " + order.LineCount + " 项" : order.Item + " · " + order.Spec;

            SubtotalText.Text = Money(order.Amount);
            PanelPaid.Text = Money(order.Paid);
            PanelDue.Text = Money(order.Due);
            DiscountText.Text = "-¥0.00";

            ReceivedBox.Text = order.Due.ToString("0.00", CultureInfo.InvariantCulture);
            UpdateChange();
        }

        private void ResetPanel()
        {
            TicketNo.Text = "—";
            TicketCustomer.Text = "—";
            TicketItem.Text = "—";
            SubtotalText.Text = "¥0.00";
            PanelPaid.Text = "¥0.00";
            PanelDue.Text = "¥0.00";
            ReceivedBox.Text = string.Empty;
        }

        private decimal ParseReceived()
        {
            if (decimal.TryParse((ReceivedBox.Text ?? string.Empty).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var v))
            {
                return v;
            }
            return 0m;
        }

        private void OnReceivedChanged(object sender, TextChangedEventArgs e) => UpdateChange();

        private void UpdateChange()
        {
            if (_selected == null) return;
            decimal change = ParseReceived() - _selected.Due;
            ChangeText.Text = Money(change);
            ChangeText.Foreground = change < 0
                ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarnBrush"]
                : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"];
        }

        private async void OnConfirm(object sender, RoutedEventArgs e)
        {
            if (_selected == null)
            {
                await ShowTip("请先选择工单", "左侧还没有选中任何待结算工单。");
                return;
            }

            decimal received = ParseReceived();
            if (received <= 0)
            {
                await ShowTip("实收金额为空", "请输入本次实收金额，或直接点「挂账」保留应收。");
                return;
            }

            decimal applied = Math.Min(received, _selected.Due);
            decimal beforePaid = _selected.Paid;
            string method = (PayBox?.SelectedItem as ComboBoxItem)?.Content as string ?? "微信";
            try
            {
                _selected.Paid += applied;
                TnyerpDb.UpdateOrderHeader(_selected);
                TnyerpDb.UpsertReceivable(_selected);
                TnyerpDb.LogPayment(_selected.No, applied, method, "收银确认收款");
            }
            catch (Exception ex)
            {
                _selected.Paid = beforePaid;
                await ShowTip("收款未保存", "数据库写入失败，本次收款已撤回。\n" + ex.Message);
                return;
            }

            string no = _selected.No;
            decimal remain = _selected.Due;
            Audit.Log("收银", "确认收款", no,
                "本次 " + Money(received) + " · 剩余 " + Money(remain) + " · 付款方式 " + method);

            // 重新绑定，让列表里的「已收 / 待收」立即刷新
            var current = _selected;
            Reload();
            PendingTable.SelectedItem = null;

            await ShowTip("收款成功",
                no + " 本次收到 " + Money(received) + (remain > 0 ? "，剩余 " + Money(remain) + " 仍挂在应收。" : "，工单已结清。"));
        }

        /// <summary>打印小票：按 80mm（576px @203dpi）渲染成图，直接可送热敏机或发微信。</summary>
        private async void OnPrint(object sender, RoutedEventArgs e)
        {
            if (_selected == null)
            {
                await ShowTip("请先选择工单", "选择工单后才能打印小票。");
                return;
            }

            try
            {
                var o = _selected;
                var rows = new List<Receipt.Row>();
                var subLines = new List<string>();
                if (o.Lines != null && o.Lines.Count > 0)
                {
                    // 多项目工单：每个明细一行，单价用该行自己的价（不再拿总额÷数量硬除）
                    foreach (var l in o.Lines)
                    {
                        rows.Add(new Receipt.Row(l.Item, l.QtyText + " × " + l.PriceText, l.AmountText));
                        if (!string.IsNullOrWhiteSpace(l.Requirement))
                            subLines.Add("「" + l.Item + "」制作要求：" + l.Requirement.Trim());
                        if (!string.IsNullOrWhiteSpace(l.LineNote))
                            subLines.Add("「" + l.Item + "」备注：" + l.LineNote.Trim());
                    }
                }
                else
                {
                    decimal unitPrice = o.Qty > 0 ? Math.Round(o.Amount / o.Qty, 2) : o.Amount;
                    rows.Add(new Receipt.Row(o.Item, o.QtyText + " × ¥" + unitPrice.ToString("N2"), o.AmountText));
                }

                string desc = o.IsMulti ? o.Item + "（" + o.LineCount + " 项）" : o.Item + " / " + o.Spec;

                string file = Receipt.Render(
                    AppConfig.Template.ShopName,
                    AppConfig.Template.ShopLine,
                    o.No,
                    o.Customer,
                    desc,
                    o.Owner ?? "—",
                    rows,
                    o.Amount,
                    0m,
                    o.Paid,
                    0m,
                    "微信 / 现金",
                    AppConfig.Template.ReceiptFooter,
                    subLines);

                Audit.Log("收银", "打印小票", o.No, o.Customer + " · " + o.AmountText + " · 80mm");

                var dialog = new ContentDialog
                {
                    Title = "小票已生成",
                    Content = "80mm 小票（576×" + "自适应" + " px）\n" + file,
                    PrimaryButtonText = "打开小票",
                    CloseButtonText = "关闭",
                    XamlRoot = this.XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
                }
            }
            catch (Exception ex)
            {
                await ShowTip("小票生成失败", ex.Message);
            }
        }

        private async System.Threading.Tasks.Task ShowTip(string title, string content)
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

        private static string Money(decimal v) => "¥" + v.ToString("N2");
    }
}
