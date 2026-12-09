using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;
using WinUI.TableView;

namespace TNYERP.Pages
{
    public sealed partial class JobListPage : Page
    {
        private List<JobOrder> _all = new();
        private List<JobOrder> _rows = new();

        public JobListPage()
        {
            this.InitializeComponent();
            _all = SampleData.Orders.ToList();
            LoadStageFilter();

            // 上表 / 下明细上下分栏，比例记忆（双击分隔线回默认 0.66）
            var split = PaneSplitter.AttachRows(SplitGrid, "job-masterdetail", 0.66, 0, 1, 260, 200, 6);
            if (split != null)
            {
                split.IsTabStop = false;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(split, "拖动调整上下分栏");
            }

            PageRoot.SizeChanged += OnPageSizeChanged;
            ApplyResponsiveLayout();

            ApplyFilter();

            // 页面缓存（NavigationCacheMode=Required）→ 实例常驻，订阅一次就够；
            // 看板推进工序、收银确认收款都会打到 OnOrdersChanged，本页列表立刻重算。
            SampleData.OrdersChanged += OnOrdersChanged;

            // 页内按钮按角色收口：送货单/导出/新开工单各自一张白名单
            TNYERP.Services.Perm.Attach(this, new Dictionary<string, string>
            {
                { "通知取件", "order.notify" },
                { "打印送货单", "order.delivery" },
                { "导出 Excel", "order.export" },
                { "＋ 新开工单", "order.create" }
            });
        }

        private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        private void ApplyResponsiveLayout()
        {
            if (OwnerColumn == null) return;
            bool narrow = PageRoot.ActualWidth > 0 && PageRoot.ActualWidth < 1500;
            OwnerColumn.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            // 1366 宽时把「来源报价」也收起来，保证行尾 ⋯（行操作）不被挤出可视区
            if (SourceColumn != null)
                SourceColumn.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnOrdersChanged()
        {
            _all = SampleData.Orders.ToList();
            ApplyFilter();
        }

        /// <summary>全局搜索跳转过来时会把关键词作为导航参数传进来。</summary>
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _all = SampleData.Orders.ToList();
            if (e.Parameter is string kw && kw.Length > 0)
            {
                KwBox.Text = kw;
            }
            ApplyFilter();
        }

        private void OnKwChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

        /// <summary>状态下拉＝基础字典「状态及工序」里的生产阶段，和看板泳道同源。</summary>
        private void LoadStageFilter()
        {
            var items = new List<object> { new ComboBoxItem { Content = "全部状态" } };
            foreach (string stage in TNYERP.Services.StageFlow.Stages())
                items.Add(new ComboBoxItem { Content = stage });
            items.Add(new ComboBoxItem { Content = TNYERP.Services.JobVoid.VoidStatus });
            StatusBox.ItemsSource = items;
            StatusBox.SelectedIndex = 0;
        }

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

        private void ApplyFilter()
        {
            if (OrderTable == null) return;

            string kw = (KwBox?.Text ?? string.Empty).Trim();
            string status = SelectedText(StatusBox, "全部状态");

            // 门店下拉只剩「全部门店 / 总店」，没有可过滤的第二家店，先不参与筛选；
            // 将来接多门店时在这里按 Order.StoreId 比对。
            _rows = _all.Where(o =>
                (status == "全部状态" || o.Status == status) &&
                (kw.Length == 0
                 || o.No.Contains(kw, StringComparison.OrdinalIgnoreCase)
                 || o.Customer.Contains(kw)
                 || o.Item.Contains(kw)))
                .ToList();

            OrderTable.ItemsSource = _rows;
            // 金额合计只算有效单：作废单保留在列表里可查，但不能把营收算高
            CountText.Text = "共 " + _rows.Count + " 条 · 金额合计 ¥"
                             + _rows.Where(o => !o.IsVoided).Sum(o => o.Amount).ToString("N2")
                             + (_rows.Any(o => o.IsVoided) ? "（不含作废）" : "");

            // 刷新列表会清掉选择，这里把下半区还原到原来那张工单（还在筛选结果里的话）
            if (_detailOrder != null)
            {
                if (_rows.Contains(_detailOrder)) OrderTable.SelectedItem = _detailOrder;
                else _detailOrder = null;
            }

            // 搜索框里是一个「完整单号」时直接选中它：从详情浮层「打开工单 WO-…」跳过来、
            // 或者手工粘贴单号，都不用再点一行，下半区立刻显示这张单的明细。
            if (kw.Length >= 4)
            {
                var exact = _rows.FirstOrDefault(r => string.Equals(r.No, kw, StringComparison.OrdinalIgnoreCase));
                if (exact != null && !ReferenceEquals(OrderTable.SelectedItem, exact))
                {
                    OrderTable.SelectedItem = exact;
                    _detailOrder = exact;
                    try { OrderTable.ScrollIntoView(exact, ScrollIntoViewAlignment.Default); } catch { /* 滚动失败不影响选中 */ }
                }
            }

            RenderDetail();
        }

        private static string SelectedText(ComboBox box, string fallback)
        {
            if (box?.SelectedItem is ComboBoxItem item && item.Content is string s) return s;
            return fallback;
        }

        private void OnNewOrder(object sender, RoutedEventArgs e)
        {
            this.Frame?.Navigate(typeof(NewOrderV2Page));
        }

        private void OnRowMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.DataContext is JobOrder o)
                OrderTable.SelectedItem = o;
        }

        // ── 下半区：选中工单的明细（只读；要改就整单进开单页）──────────────────
        private JobOrder _detailOrder;
        private bool _detailEditable;

        private void OnOrderSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var o = OrderTable.SelectedItem as JobOrder;
            // 列表刷新时 TableView 会先报一次空选择，别把下半区闪没了
            if (o == null && _detailOrder != null && _rows.Contains(_detailOrder)) return;
            // 换到别的工单时把上一张单的勾选清掉，免得下次误把不相干的行一起外发
            if (_detailOrder != null && !ReferenceEquals(_detailOrder, o))
                foreach (var line in _detailOrder.Lines ?? new List<JobLine>()) line.OutsourcePicked = false;
            _detailOrder = o;
            RenderDetail();
        }

        private void RenderDetail()
        {
            var o = _detailOrder;
            if (o == null)
            {
                _detailEditable = false;
                DetailTitle.Text = "明细";
                DetailHint.Text = "点上面一条工单，这里显示它的明细";
                DetailTotal.Text = "";
                DetailTable.ItemsSource = null;
            }
            else
            {
                // 还没进入生产（第一段「印前」）→ 可整单改；进到印中及以后就锁定；作废单整份只读
                _detailEditable = !o.IsVoided
                    && (string.IsNullOrWhiteSpace(o.Status)
                        || string.Equals(o.Status.Trim(), TNYERP.Services.StageFlow.First, StringComparison.OrdinalIgnoreCase));
                var lines = o.Lines ?? new List<JobLine>();
                DetailTitle.Text = "明细 · " + o.No + " · " + o.Customer + " · " + o.LineCount + " 行";
                if (o.IsVoided)
                {
                    DetailHint.Text = "已作废（原「" + (string.IsNullOrWhiteSpace(o.VoidFrom) ? "—" : o.VoidFrom) + "」）"
                                      + " · " + TNYERP.Services.OrderText.ShowDate(o.VoidedAt)
                                      + " · " + (string.IsNullOrWhiteSpace(o.VoidReason) ? "未填原因" : o.VoidReason)
                                      + "。作废单只读、不进看板、不计营收；要接着做这张单点「恢复作废」，要改钱或明细点「作废并重开」。";
                }
                else if (lines.Count == 0)
                {
                    DetailHint.Text = "这张单没有明细行（老单据或整单直接开的），工单金额 ¥"
                                      + o.Amount.ToString("N2") + " 按单头记；点「编辑本单」到开单页补明细。";
                }
                else
                {
                    DetailHint.Text = _detailEditable
                        ? o.Status + "，可整单改：点「编辑本单」或双击明细行。"
                        : "已到「" + o.Status + "」，金额和明细锁定；改单请「作废并重开」。";
                    // 通知过取件就把时间带出来，补发前一眼看到上次什么时候通知的
                    if (!string.IsNullOrWhiteSpace(o.NotifiedText)) DetailHint.Text += " " + o.NotifiedText + "。";
                }
                DetailTable.ItemsSource = lines;
                DetailTotal.Text = "明细合计 " + PricingPolicy.Money(lines.Sum(l => l.Amount)) + " · 工单 " + o.AmountText;
            }
            EditOrderButton.IsEnabled = _detailEditable;
            // 作废单不进生产也不计营收，就不要再往下派活：外协照发等于只出成本不出收入
            BatchOutsourceButton.IsEnabled = o != null && !o.IsVoided && (o.Lines?.Count ?? 0) > 0;
            VoidOrderButton.IsEnabled = o != null;
            string voidLabel = o != null && o.IsVoided ? "恢复作废" : "作废本单";
            VoidOrderButton.Content = voidLabel;
            // 按钮文案会变，读屏和自动化要跟着改，否则一直念「作废本单」
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(VoidOrderButton, voidLabel);
            ReissueButton.IsEnabled = o != null && !o.IsVoided;
        }

        private bool RequireDetail()
        {
            if (_detailOrder != null) return true;
            _ = Tip("先选一张工单", "点上面列表里的一行，下方就会显示这张工单的明细。");
            return false;
        }

        private bool RequireEditable()
        {
            if (!RequireDetail()) return false;
            if (_detailEditable) return true;
            _ = Tip("这张工单不能改", DetailHint.Text);
            return false;
        }

        /// <summary>整单修改：带着工单号跳到开单页，保存时按原单号回写（不再页内逐行改）。</summary>
        private void OnEditOrder(object sender, RoutedEventArgs e)
        {
            if (!RequireEditable()) return;
            OpenEdit(-1);
        }

        /// <summary>作废 / 恢复作废：作废单保留可查，应收冲平、看板撤卡、未发外协取消。</summary>
        private async void OnVoidOrder(object sender, RoutedEventArgs e)
        {
            var o = (OrderTable?.SelectedItem as JobOrder) ?? _detailOrder;
            if (o == null)
            {
                await Tip("先选一张工单", "选中工单 → 作废本单");
                return;
            }

            if (o.IsVoided)
            {
                var restore = new ContentDialog
                {
                    XamlRoot = this.XamlRoot,
                    Title = "恢复作废 · " + o.No,
                    Content = "恢复后状态回到「" + (string.IsNullOrWhiteSpace(o.VoidFrom) ? TNYERP.Services.StageFlow.First : o.VoidFrom) + "」，"
                              + "应收按「金额 − 已收」重算，看板重新上卡。\n作废原因：" + (string.IsNullOrWhiteSpace(o.VoidReason) ? "未填" : o.VoidReason),
                    PrimaryButtonText = "恢复作废",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await restore.ShowAsync() != ContentDialogResult.Primary) return;
                try
                {
                    SampleData.RestoreVoided(o);
                }
                catch (Exception ex)
                {
                    await Tip("恢复失败", ex.Message);
                    return;
                }
                Audit.Log("工单", "恢复作废", o.No, o.Customer + " · 回到 " + o.Status);
                await Tip("已恢复", o.No + " 已回到「" + o.Status + "」，应收和看板都同步了。");
                return;
            }

            int live = TnyerpDb.CountLiveOutsources(o.No);
            var reasonBox = new TextBox
            {
                Height = 32,
                PlaceholderText = "作废原因（可留空）：客户退单 / 开错单 / 生产报废…",
                Text = ""
            };
            var panel = new StackPanel { Width = 560, Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                Text = o.No + " · " + o.Customer + " · " + o.ItemText,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock
            {
                Text = "作废后：状态记「已作废」（原状态留档）· 应收 " + o.AmountText + " 冲平 · 生产看板撤卡 · 还没发出的外协自动取消 · 客户累计消费回撤。"
                       + (o.Paid > 0 ? "\n已收 " + o.PaidText + " 留在原单上，如需退款请到收款里处理。" : "")
                       + (live > 0 ? "\n注意：这张单还有 " + live + " 张外协已发出/已回货，作废后仍要照常回货结算。" : ""),
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock { Text = "作废原因", FontSize = 11, Opacity = 0.62 });
            panel.Children.Add(reasonBox);

            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "作废工单 · " + o.No,
                Content = panel,
                PrimaryButtonText = "作废本单",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            int cancelled;
            try
            {
                cancelled = SampleData.VoidOrder(o, reasonBox.Text);
            }
            catch (Exception ex)
            {
                await Tip("作废失败", ex.Message);
                return;
            }
            Audit.Log("工单", "作废", o.No,
                o.Customer + " · " + o.AmountText + " · 原 " + (string.IsNullOrWhiteSpace(o.VoidFrom) ? "—" : o.VoidFrom)
                + " · " + (string.IsNullOrWhiteSpace(o.VoidReason) ? "未填原因" : o.VoidReason)
                + (cancelled > 0 ? " · 取消外协 " + cancelled + " 张" : ""));
            await Tip("已作废", o.No + " 已作废，应收冲平、看板撤卡"
                + (cancelled > 0 ? "，" + cancelled + " 张未发出的外协已取消" : "")
                + "。\n原单和明细都保留着，要恢复点「恢复作废」。");
        }

        /// <summary>作废并重开：复制整单明细开新单，原单自动作废并写明去向。</summary>
        private async void OnReissue(object sender, RoutedEventArgs e)
        {
            var o = (OrderTable?.SelectedItem as JobOrder) ?? _detailOrder;
            if (o == null)
            {
                await Tip("先选一张工单", "选中工单 → 作废并重开");
                return;
            }
            if (o.IsVoided)
            {
                await Tip("这张单已经作废了", o.No + " 现在是作废单，只能「恢复作废」，不能再重开。");
                return;
            }

            var reasonBox = new TextBox { Height = 32, Text = "改单重开", PlaceholderText = "重开原因（改数量 / 改价 / 改工艺…）" };
            var panel = new StackPanel { Width = 560, Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                Text = o.No + " → 新单（印前）",
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            panel.Children.Add(new TextBlock
            {
                Text = o.Customer + " · " + o.ItemText + " · " + o.LineCount + " 行明细 · 金额 " + o.AmountText
                       + (o.Paid > 0 ? " · 已收 " + o.PaidText : "") + "\n\n"
                       + "重开后：新单整份复制明细和客户信息、状态回「" + TNYERP.Services.StageFlow.First + "」、来源记「重开自 " + o.No + "」；"
                       + "原单同时作废（应收冲平、看板撤卡）。已收款不复制，留在原单上冲平，新单从 0 起收。",
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock { Text = "重开原因", FontSize = 11, Opacity = 0.62 });
            panel.Children.Add(reasonBox);

            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "作废并重开 · " + o.No,
                Content = panel,
                PrimaryButtonText = "作废并重开",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            JobOrder draft;
            try
            {
                draft = SampleData.ReissueOrder(o, reasonBox.Text);
            }
            catch (Exception ex)
            {
                await Tip("重开失败", ex.Message);
                return;
            }
            Audit.Log("工单", "作废并重开", draft.No,
                "原 " + o.No + " → 新 " + draft.No + " · " + o.Customer + " · " + draft.LineCount + " 行 · " + draft.AmountText);

            // 列表里直接跳到新单，方便接着改
            _all = SampleData.Orders.ToList();
            ApplyFilter();
            if (_rows.Contains(draft)) OrderTable.SelectedItem = draft;
            await Tip("已重开", "原单 " + o.No + " 已作废，新单 " + draft.No
                + " 已开出（" + TNYERP.Services.StageFlow.First + "，带 " + draft.LineCount + " 行明细，金额 " + draft.AmountText + "）。\n"
                + "接着改：点「编辑本单」或双击明细行。");
        }

        private void OnDetailRowDoubleTapped(object sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e) =>
            EditFromDetail(e.Item as JobLine);

        private void OnDetailCellDoubleTapped(object sender, WinUI.TableView.TableViewCellDoubleTappedEventArgs e) =>
            EditFromDetail(e.Item as JobLine);

        private void EditFromDetail(JobLine line)
        {
            if (!RequireEditable()) return;
            int index = line == null ? -1 : (_detailOrder.Lines ?? new List<JobLine>()).IndexOf(line);
            OpenEdit(index);
        }

        private void OpenEdit(int lineIndex)
        {
            if (_detailOrder == null) return;
            var target = new OrderEditTarget(OrderEdit.KindJob, _detailOrder.No, lineIndex);
            if (App.MainWindowRef != null)
                App.MainWindowRef.EditOrder(target.Kind, target.No, target.LineIndex);
            else
                Frame.Navigate(typeof(NewOrderV2Page), target);
        }

        /// <summary>明细行发起外协：只带这一行。多行一起发走上面的「发起外协」按钮。</summary>
        private async void OnOutsourceLine(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement el || el.DataContext is not JobLine line) return;
            await StartOutsource(new List<JobLine> { line });
        }

        /// <summary>批量发起外协：把最左列勾选的明细行一起交给同一个外协厂。</summary>
        private async void OnBatchOutsource(object sender, RoutedEventArgs e)
        {
            if (_detailOrder == null)
            {
                await Tip("先选一张工单", "点上面列表里的一行，下方明细勾选要外发的行。");
                return;
            }
            var picked = (_detailOrder.Lines ?? new List<JobLine>()).Where(l => l.OutsourcePicked).ToList();
            if (picked.Count == 0)
            {
                await Tip("先勾选明细行", "在明细表最左列勾要外发的行（可多选），再点「发起外协」。\n只发一行也可以直接点行尾的「外协」。");
                return;
            }
            await StartOutsource(picked);
        }

        /// <summary>离屏验收：挑一张多行在制工单，直接把发起外协弹窗打开（--shot-detail=outsource-new）。</summary>
        private void ShotOpenBatchOutsource()
        {
            var o = _rows.FirstOrDefault(x => (x.Lines?.Count ?? 0) >= 2 && !TNYERP.Services.StageFlow.IsFinished(x.Status))
                    ?? _rows.FirstOrDefault(x => (x.Lines?.Count ?? 0) >= 2)
                    ?? _rows.FirstOrDefault();
            if (o == null) return;
            OrderTable.SelectedItem = o;
            RenderDetail();
            _ = StartOutsource((o.Lines ?? new List<JobLine>()).ToList());
        }

        private async Task StartOutsource(List<JobLine> lines)
        {
            var o = _detailOrder;
            if (o == null || lines.Count == 0) return;
            // 兜一道：行尾「外协」按钮在作废单上仍然点得动，外协页的新建入口是过滤作废单的，两处口径要一致
            if (o.IsVoided)
            {
                await Tip("这张工单已作废", o.No + " 作废后不进生产、不计营收，也不再对外派活。要接着做请先「恢复作废」。");
                return;
            }
            if (TNYERP.Services.StageFlow.IsFinished(o.Status))
            {
                await Tip("这张工单已完成", o.No + " 已经出货收工，不再发起外协。");
                return;
            }

            var order = await Controls.OutsourceDialog.ShowAsync(this.XamlRoot, o, lines);
            if (order == null) return;

            foreach (var line in lines) line.OutsourcePicked = false;
            await Tip("外协单已建好", order.No + " · " + order.Vendor + " · " + order.LineCountText
                + " · " + order.AmountText
                + "\n状态「待发出」，到「外协管理」点「发出」才算交给外部厂。");
        }

        private void OnRefresh(object sender, RoutedEventArgs e)
        {
            _all = SampleData.Orders.ToList();
            ApplyFilter();
            Controls.Toast.Show(this, "工单列表已重新加载 · 共 " + _all.Count + " 条");
        }

        /// <summary>导出当前筛选结果为 Excel（真正的 .xlsx，金额列可求和）。</summary>
        private async void OnExport(object sender, RoutedEventArgs e) => await ExportCore();

        /// <summary>供命令面板「导出工单 Excel」动作调用。</summary>
        public async System.Threading.Tasks.Task ExportCurrentAsync() => await ExportCore();

        private async System.Threading.Tasks.Task ExportCore()
        {
            try
            {
                var table = ExcelExport.NewTable(
                    ("工单号", typeof(string)), ("客户", typeof(string)), ("项目", typeof(string)),
                    ("数量", typeof(string)), ("金额", typeof(decimal)), ("已收", typeof(string)),
                    ("待收", typeof(string)), ("状态", typeof(string)), ("交期", typeof(string)),
                    ("业务员", typeof(string)));
                foreach (var o in _rows)
                {
                    ExcelExport.AddRow(table, o.No, o.Customer, o.Item, o.QtyText, o.Amount,
                        o.PaidText, o.DueText, o.Status, o.Delivery, o.Owner);
                }

                string file = ExcelExport.Save("工单", table, "工单");
                Audit.Log("工单", "导出工单", "工单 Excel", "共 " + _rows.Count + " 条 · " + Path.GetFileName(file));

                var dialog = new ContentDialog
                {
                    Title = "已导出 " + _rows.Count + " 条",
                    Content = "文件位置：\n" + file + "\n" + ExcelExport.SizeText(file),
                    PrimaryButtonText = "打开所在文件夹",
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
                }
            }
            catch (Exception ex)
            {
                await Tip("导出失败", ex.Message);
            }
        }

        /// <summary>取件通知：按模板生成微信/短信文案，复制到剪贴板并写审计。</summary>
        private async void OnNotifyPickup(object sender, RoutedEventArgs e)
        {
            var o = OrderTable?.SelectedItem as JobOrder;
            if (o == null)
            {
                await Tip("先选一张工单", "选中工单 → 通知取件");
                return;
            }

            // 取件通知的闸门按「阶段序号」判，不写死某个状态名：
            // 待取件 → 正常通知；已完成 → 结单后补发（客户可能已取走，只做提醒）；
            // 印前/印中/印后 → 还在生产，给准确提示，不再含糊地说「还没到取件环节」。
            int stage = TNYERP.Services.StageFlow.IndexOf(o.Status);
            int pickup = TNYERP.Services.StageFlow.IndexOf(TNYERP.Services.StageFlow.Pickup);
            bool finished = TNYERP.Services.StageFlow.IsFinished(o.Status);

            if (stage < 0)
            {
                await Tip("状态不在生产流程里",
                    o.No + " 当前是「" + o.Status + "」，不属于「" + string.Join(" / ", TNYERP.Services.StageFlow.Stages())
                    + "」，请先在开单页把状态改成流程内的阶段。");
                return;
            }

            if (stage < pickup)
            {
                string nextName = TNYERP.Services.StageFlow.Next(o.Status) ?? "下一阶段";
                await Tip("还在生产 · 暂无取件通知",
                    o.No + " 当前是「" + o.Status + "」，还没做完。\n"
                    + "生产推进到「" + TNYERP.Services.StageFlow.Pickup + "」才能通知客户取件；\n"
                    + "要往前推，去「生产看板」把这单推到「" + nextName + "」。");
                return;
            }

            bool makeup = finished;
            string message = Services.MessageTemplate.Pickup(o);
            if (string.IsNullOrWhiteSpace(message)) message = "您的印品已制作完成，请凭单号 " + o.No + " 到店取件。";

            var panel = new StackPanel { Spacing = 8, Width = 520 };
            panel.Children.Add(new TextBlock
            {
                Text = o.Customer + " · " + o.No + " · " + o.ItemText,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock
            {
                Text = makeup
                    ? "这单已「" + o.Status + "」，按补发处理；若客户已取走，可当提醒，或直接关掉。"
                      + (string.IsNullOrWhiteSpace(o.NotifiedText) ? "" : "\n" + o.NotifiedText + "。")
                    : "文案可在「系统设置 → 打印模板 → 取件提醒文案」里修改。"
                      + (string.IsNullOrWhiteSpace(o.NotifiedText) ? "" : "\n" + o.NotifiedText + "，这次会刷新时间。"),
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Ink2Brush"],
                TextWrapping = TextWrapping.Wrap
            });
            var box = new TextBox
            {
                Text = message,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 132,
                MaxHeight = 240
            };
            panel.Children.Add(box);

            var dialog = new ContentDialog
            {
                Title = makeup ? "取件通知 · 补发" : "通知客户取件",
                Content = panel,
                PrimaryButtonText = "复制并标记已通知",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(box.Text ?? message);
            try
            {
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            }
            catch (Exception ex)
            {
                await Tip("复制失败", "剪贴板暂时不可用，请在文本框里手动全选复制。\n" + ex.Message);
                return;
            }

            Audit.Log("工单", makeup ? "补发取件通知" : "通知取件", o.No, o.Customer + " · 复制取件文案 · 保留 " + AppConfig.Shop.PickupDays + " 天");

            // 按钮写着「复制并标记已通知」，就得真把时间记进去：落库 notified_at，
            // 列表底部明细会显示「取件通知 12-08 15:00」，谁通知过、什么时候通知的都有据可查。
            o.MarkNotified(DateTime.Now);
            try
            {
                TnyerpDb.UpdateOrderHeader(o);
            }
            catch (Exception ex)
            {
                await Tip("文案已复制，但通知时间没记上",
                    "剪贴板已经拿到文案，可以照常发给客户。\n通知时间写入失败：" + ex.Message);
                return;
            }

            RenderDetail();
            await Tip(makeup ? "已复制取件通知（补发）" : "已复制取件通知",
                "可以粘贴到微信 / 短信 / 客户群里发给 " + o.Customer + "。\n"
                + "已记「" + o.NotifiedText + "」，写在工单上，底部明细可见。");
        }

        /// <summary>送货单：选中工单 → A5 PNG（带签收栏），落 桌面\TNYERP导出。</summary>
        private async void OnDeliveryNote(object sender, RoutedEventArgs e)
        {
            var o = OrderTable?.SelectedItem as JobOrder;
            if (o == null)
            {
                await Tip("先选一张工单", "选中工单 → 打印送货单");
                return;
            }

            try
            {
                var files = Services.DeliveryNote.Render(o);
                Audit.Log("工单", "打印送货单", o.No,
                    o.Customer + " · " + o.ItemText + " · " + files.Count + " 页 A5");
                string first = files[0];
                var dialog = new ContentDialog
                {
                    Title = files.Count > 1
                        ? "已生成送货单 " + o.No + "（" + files.Count + " 页）"
                        : "已生成送货单 " + o.No,
                    Content = o.Customer + " · "
                              + (o.IsMulti ? o.Item + "（" + o.LineCount + " 项明细）" : o.Item + " · " + o.QtyText)
                              + " · " + o.AmountText
                              + (files.Count > 1 ? "\n明细超过一页，已自动续页（合计/签收只在末页）" : "")
                              + "\n\n文件：" + string.Join("\n", files),
                    PrimaryButtonText = "打开第一页",
                    SecondaryButtonText = "直接打印",
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                };
                var r = await dialog.ShowAsync();
                if (r == ContentDialogResult.Primary)
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(first) { UseShellExecute = true });
                }
                else if (r == ContentDialogResult.Secondary)
                {
                    await ShowPrintDialog(o);
                }
            }
            catch (Exception ex)
            {
                await Tip("生成失败", ex.Message);
            }
        }

        /// <summary>直连打印：选打印机 / 份数 / 纸张策略，可先看预览，也可转成 PDF 电子版；多页自动续纸。</summary>
        private async System.Threading.Tasks.Task ShowPrintDialog(JobOrder o)
        {
            var printers = Services.Printing.Printers();
            if (printers.Count == 0)
            {
                await Tip("没有可用打印机", "系统里没有安装任何打印机，请先装驱动。");
                return;
            }

            // 默认打印机排第一
            string def = Services.Printing.DefaultPrinter();
            if (!string.IsNullOrEmpty(def))
            {
                printers.Remove(def);
                printers.Insert(0, def);
            }

            int pages = Services.DeliveryNote.PageCount(o);
            string printer = !string.IsNullOrEmpty(def) ? def : printers[0];
            int copies = 1;
            bool toPdf = false;
            // 门店只有 A4 纸：默认按 A4 出纸、A5 内容原尺寸居中；A5 纸作为可选项保留
            Services.PaperMode mode = Services.PaperMode.A4Centered;

            while (true)
            {
                var printerBox = new ComboBox
                {
                    ItemsSource = printers,
                    SelectedItem = printer,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                var copiesBox = new NumberBox
                {
                    Value = copies,
                    Minimum = 1,
                    Maximum = 9,
                    SmallChange = 1,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                // 纸张用 RadioButton 而不是 ComboBox：ContentDialog 是模态的，ComboBox 的下拉是独立弹层，
                // 点它会被当成"点到了对话框外面"，弹窗会直接关掉（UIA 自动化时尤其明显）。
                // 门店只有 A4 纸 → A4 居中放第一位并默认选中；A5 只是可选。
                var paperA4 = new RadioButton
                {
                    Content = "A4 居中（默认）：A5 内容按原尺寸居中，四周留白",
                    GroupName = "paperMode",
                    IsChecked = mode == Services.PaperMode.A4Centered
                };
                var paperA5 = new RadioButton
                {
                    Content = "A5 纸优先：驱动有 A5 才用，没有就铺满当前纸",
                    GroupName = "paperMode",
                    IsChecked = mode == Services.PaperMode.FitA5
                };

                var pdfBox = new CheckBox
                {
                    Content = "存为 PDF 文件（走 Microsoft Print to PDF，不真出纸）",
                    IsEnabled = Services.Printing.HasPdfPrinter(),
                    IsChecked = toPdf
                };

                var body = new StackPanel { Spacing = 6, MinWidth = 380 };
                body.Children.Add(new TextBlock
                {
                    Text = o.No + " · " + o.Customer + " · 共 " + pages + " 页（超页数自动续纸）",
                    TextWrapping = TextWrapping.Wrap
                });
                body.Children.Add(new TextBlock { Text = "打印机", Margin = new Thickness(0, 8, 0, 0) });
                body.Children.Add(printerBox);
                body.Children.Add(new TextBlock { Text = "纸张", Margin = new Thickness(0, 6, 0, 0) });
                body.Children.Add(paperA4);
                body.Children.Add(paperA5);
                body.Children.Add(new TextBlock { Text = "份数", Margin = new Thickness(0, 6, 0, 0) });
                body.Children.Add(copiesBox);
                body.Children.Add(pdfBox);

                var dialog = new ContentDialog
                {
                    Title = "打印送货单 " + o.No,
                    Content = body,
                    PrimaryButtonText = "打印",
                    SecondaryButtonText = "预览",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = this.XamlRoot
                };

                var r = await dialog.ShowAsync();
                if (r == ContentDialogResult.None) return;   // 取消

                printer = (printerBox.SelectedItem as string) ?? def;
                copies = (int)Math.Max(1, Math.Min(9, double.IsNaN(copiesBox.Value) ? 1 : copiesBox.Value));
                mode = paperA4.IsChecked == true ? Services.PaperMode.A4Centered : Services.PaperMode.FitA5;
                toPdf = pdfBox.IsChecked == true;

                if (r == ContentDialogResult.Secondary)
                {
                    if (!await ShowPreviewWindow(o, printer, mode)) continue;   // 预览窗口里点了「关闭」→ 回设置
                }

                break;
            }

            string pdfFile = null;
            try
            {
                await System.Threading.Tasks.Task.Run(() =>
                {
                    pdfFile = Services.Printing.Print(o, printer, copies, toPdf, mode, out _);
                });
            }
            catch (Exception ex)
            {
                await Tip("打印失败", "打印机：" + (toPdf ? "Microsoft Print to PDF" : printer)
                                     + "\n\n" + ex.Message);
                return;
            }

            if (toPdf)
            {
                var done = new ContentDialog
                {
                    Title = "已生成 PDF 送货单（" + pages + " 页）",
                    Content = "客户 " + o.Customer + " · " + o.AmountText
                              + (mode == Services.PaperMode.A4Centered ? "（A4 居中）" : "（A5）")
                              + "\n\n文件：" + pdfFile,
                    PrimaryButtonText = "打开 PDF",
                    SecondaryButtonText = "打开所在文件夹",
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                };
                var rr = await done.ShowAsync();
                if (rr == ContentDialogResult.Primary && System.IO.File.Exists(pdfFile))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pdfFile) { UseShellExecute = true });
                else if (rr == ContentDialogResult.Secondary)
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + pdfFile + "\"");
            }
            else
            {
                await Tip("已发送到打印机",
                    "打印机：" + printer + "\n纸张：" + (mode == Services.PaperMode.A4Centered ? "A4 · A5 内容居中" : "自动（优先 A5）")
                    + "\n送货单：" + o.No + "（" + pages + " 页 × " + copies + " 份）"
                    + "\n\n若打印机离线或卡纸，任务会停在系统打印队列里，可在「设置 → 打印机」里查看。");
            }
        }

        /// <summary>打印预览窗口：与出纸同一份绘制代码，含纸张边界、A5 裁切提示、翻页与缩放。返回 true 表示「去打印」。</summary>
        private async System.Threading.Tasks.Task<bool> ShowPreviewWindow(JobOrder o, string printer, Services.PaperMode mode)
        {
            var pages = Services.Printing.Preview(o, mode);
            int idx = 0;

            var img = new Image
            {
                Stretch = Stretch.Uniform,
                Height = 680,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var pageText = new TextBlock
            {
                Text = "第 1 / " + pages.Count + " 页",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 10, 0)
            };
            var prevBtn = new Button { Content = "◀ 上一页", IsEnabled = false };
            var nextBtn = new Button { Content = "下一页 ▶", IsEnabled = pages.Count > 1 };
            var zoomBox = new ComboBox { SelectedIndex = 0, Width = 190 };
            zoomBox.Items.Add("适应窗口");
            zoomBox.Items.Add("100%（接近实际大小）");
            zoomBox.Items.Add("150%");

            void ApplyZoom()
            {
                switch (zoomBox.SelectedIndex)
                {
                    case 1:
                        img.Height = double.NaN;
                        img.Width = pages[idx].Width * 0.64;    // 150dpi 画布 → 96dpi 屏幕
                        break;
                    case 2:
                        img.Height = double.NaN;
                        img.Width = pages[idx].Width * 0.96;
                        break;
                    default:
                        img.Height = 680;
                        img.Width = double.NaN;
                        break;
                }
            }

            async void ShowPage(int i)
            {
                idx = Math.Max(0, Math.Min(i, pages.Count - 1));
                img.Source = await BitmapToImageAsync(pages[idx]);
                pageText.Text = "第 " + (idx + 1) + " / " + pages.Count + " 页";
                prevBtn.IsEnabled = idx > 0;
                nextBtn.IsEnabled = idx < pages.Count - 1;
                ApplyZoom();
            }

            prevBtn.Click += (s, e) => ShowPage(idx - 1);
            nextBtn.Click += (s, e) => ShowPage(idx + 1);
            zoomBox.SelectionChanged += (s, e) => ApplyZoom();

            var info = new TextBlock
            {
                Text = o.No + " · " + o.Customer + " · " + o.SummaryQtyText + " · " + o.AmountText
                       + "\n打印机：" + printer + "　纸张："
                       + (mode == Services.PaperMode.A4Centered ? "A4 · A5 内容原尺寸居中" : "自动（优先 A5）")
                       + "　共 " + pages.Count + " 页",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13
            };

            var paperBorder = new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 236, 241, 246)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(14),
                Child = new ScrollViewer
                {
                    Content = img,
                    Height = 720,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollMode = ScrollMode.Auto,
                    ZoomMode = ZoomMode.Disabled
                }
            };

            var pager = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            pager.Children.Add(prevBtn);
            pager.Children.Add(pageText);
            pager.Children.Add(nextBtn);
            pager.Children.Add(new TextBlock { Text = "缩放", Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            pager.Children.Add(zoomBox);

            var printBtn = new Button { Content = "打印", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            var closeBtn = new Button { Content = "关闭" };
            var bottom = new Grid();
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottom.Children.Add(pager);
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            rightBtns.Children.Add(closeBtn);
            rightBtns.Children.Add(printBtn);
            Grid.SetColumn(rightBtns, 1);
            bottom.Children.Add(rightBtns);

            var root = new Grid { Padding = new Thickness(18), RowSpacing = 12 };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(info);
            Grid.SetRow(paperBorder, 1);
            root.Children.Add(paperBorder);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            var win = new Window { Title = "打印预览 · " + o.No, Content = root };
            win.AppWindow.Resize(new Windows.Graphics.SizeInt32(920, 1000));

            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            win.Closed += (s, e) => tcs.TrySetResult(false);
            printBtn.Click += (s, e) => { tcs.TrySetResult(true); win.Close(); };
            closeBtn.Click += (s, e) => { tcs.TrySetResult(false); win.Close(); };

            ShowPage(0);
            win.Activate();

            bool go = await tcs.Task;
            foreach (var b in pages) b.Dispose();
            return go;
        }

        /// <summary>GDI+ 位图 → XAML ImageSource（走内存流，不落临时文件）。</summary>
        private static async System.Threading.Tasks.Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> BitmapToImageAsync(System.Drawing.Bitmap bmp)
        {
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            byte[] bytes = ms.ToArray();

            var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var dw = new Windows.Storage.Streams.DataWriter(ras.GetOutputStreamAt(0)))
            {
                dw.WriteBytes(bytes);
                await dw.StoreAsync();
                await dw.FlushAsync();
                dw.DetachStream();
            }

            var bi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bi.SetSourceAsync(ras);
            return bi;
        }

        private async Task Tip(string title, string content)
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
