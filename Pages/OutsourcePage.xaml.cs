using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Input;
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
    public sealed partial class OutsourcePage : Page
    {
        private List<OutsourceOrder> _all = new();
        private List<OutsourceOrder> _rows = new();

        public OutsourcePage()
        {
            this.InitializeComponent();

            PageRoot.SizeChanged += OnPageSizeChanged;
            ApplyResponsiveLayout();

            RefreshVendors();
            _all = SampleData.Outsources.ToList();
            ApplyFilter();

            SampleData.OutsourcesChanged += OnOutsourcesChanged;
            DictionaryStore.Changed += RefreshVendors;

            Perm.Attach(this, new Dictionary<string, string>
            {
                { "＋ 新建外协", "outsource.create" },
                { "发出", "outsource.send" },
                { "回货", "outsource.return" },
                { "结算", "outsource.settle" },
                { "取消外协", "outsource.cancel" }
            });
        }

        private void OnOutsourcesChanged()
        {
            _all = SampleData.Outsources.ToList();
            ApplyFilter();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RefreshVendors();
            _all = SampleData.Outsources.ToList();
            ApplyFilter();
        }

        private void RefreshVendors()
        {
            if (VendorBox == null) return;
            string current = SelectedText(VendorBox, "全部外协厂");
            var vendors = DictionaryStore.Values("outsource");
            var items = new List<string> { "全部外协厂" };
            items.AddRange(vendors);
            VendorBox.ItemsSource = items;
            int index = items.IndexOf(current);
            VendorBox.SelectedIndex = index < 0 ? 0 : index;
        }

        private void OnKwChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

        /// <summary>
        /// 导出 Excel：按「明细行」展开，不是按外协单——财务对账要的是每一行怎么算的，
        /// 以前直接导表格只有「期末试卷 等 2 项」，三行明细和算式全丢。行构造见 OutsourceExport。
        /// </summary>
        private async void OnExportExcel(object sender, RoutedEventArgs e)
        {
            if (_rows.Count == 0)
            {
                await Tip("没有可导出的外协", "先调整上面的筛选条件，或新建一笔外协。");
                return;
            }

            try
            {
                var table = OutsourceExport.Build(_rows);
                int rows = OutsourceExport.RowCountOf(_rows);

                string file = ExcelExport.Save("外协", table, "外协明细");
                Audit.Log("外协", "导出外协", "外协 Excel",
                    "共 " + _rows.Count + " 单 / " + rows + " 行 · " + Path.GetFileName(file));

                var dialog = new ContentDialog
                {
                    Title = "已导出 " + _rows.Count + " 单 · " + rows + " 行明细",
                    Content = "每行一条明细，金额列可求和。\n文件位置：\n" + file + "\n" + ExcelExport.SizeText(file),
                    PrimaryButtonText = "打开所在文件夹",
                    CloseButtonText = "知道了",
                    XamlRoot = this.XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
            }
            catch (Exception ex)
            {
                await Tip("导出失败", ex.Message);
            }
        }
private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        /// <summary>
        /// 1366 下先收客户 / 发出 / 备注，保住「计费量 + 金额 + 预计回货」——
        /// 外协页最常看的就是「这单多少钱、几号回」，钱列被挤掉等于白开这页。
        /// </summary>
        private void ApplyResponsiveLayout()
        {
            if (PageRoot == null || PageRoot.ActualWidth <= 0) return;
            bool narrow = PageRoot.ActualWidth < 1500;
            foreach (var column in new[] { CustomerColumn, SentColumn, NoteColumn })
            {
                if (column == null) continue;
                column.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private void ApplyFilter()
        {
            if (OutsourceTable == null) return;

            string kw = (KwBox?.Text ?? string.Empty).Trim();
            string status = SelectedText(StatusBox, "全部状态");
            string vendor = SelectedText(VendorBox, "全部外协厂");
            string keepNo = Selected()?.No;

            _rows = _all.Where(o =>
                (status == "全部状态" || o.Status == status) &&
                (vendor == "全部外协厂" || o.Vendor == vendor) &&
                (kw.Length == 0 || o.SearchText.Contains(kw.ToLowerInvariant()))
            ).ToList();

            OutsourceTable.ItemsSource = _rows;
            if (keepNo != null)
            {
                OutsourceTable.SelectedItem = _rows.FirstOrDefault(x => x.No == keepNo);
            }

            int pending = _all.Count(x => x.Status == "待发出");
            int outCount = _all.Count(x => x.Status == "已发出");
            int overdue = _all.Count(x => x.IsOverdue);
            // 「外协费用」只算真的花出去的钱：待发出的单厂还没接活，算进成本会把本月费用虚高
            decimal total = _all.Where(x => x.Status != "已取消" && x.Status != "待发出").Sum(x => x.Amount);
            decimal settled = _all.Where(x => x.Status == "已结算").Sum(x => x.Amount);
            decimal waitPay = _all.Where(x => x.Status == "待发出").Sum(x => x.Amount);
            decimal unpaid = _all.Where(x => x.Status == "已发出" || x.Status == "已回货").Sum(x => x.Amount);

            KpiPending.Text = pending + " 笔";
            KpiOut.Text = outCount + " 笔";
            KpiOverdue.Text = overdue + " 笔";
            KpiAmount.Text = "¥" + total.ToString("N2");
            KpiAmountHint.Text = "已结 ¥" + settled.ToString("N2")
                                 + " · 未结 ¥" + unpaid.ToString("N2")
                                 + " · 待发出 ¥" + waitPay.ToString("N2");

            CountText.Text = "共 " + _rows.Count + " 条 · 已发生 ¥"
                             + _rows.Where(x => x.Status != "已取消" && x.Status != "待发出").Sum(x => x.Amount).ToString("N2");
        }

        private static string SelectedText(ComboBox box, string fallback)
        {
            if (box?.SelectedItem is ComboBoxItem item && item.Content is string s) return s;
            if (box?.SelectedItem is string str) return str;
            return fallback;
        }

        private OutsourceOrder Selected()
        {
            return OutsourceTable.SelectedItem as OutsourceOrder;
        }

        private async void OnNew(object sender, RoutedEventArgs e) => await CreateOutsourceAsync();

        /// <summary>新建外协：先选一张在制工单，再按行填算费方式（数量/面积/长度），与工单页共用同一个弹窗。</summary>
        private async Task CreateOutsourceAsync()
        {
            var jobs = SampleData.Orders.Where(x => !x.IsVoided && !Services.StageFlow.IsFinished(x.Status)).ToList();
            if (jobs.Count == 0)
            {
                await Tip("没有可外协的工单", "工单管理里当前没有在制工单；先开工单，再建外协。");
                return;
            }

            var jobPick = new ComboBox
            {
                ItemsSource = jobs.Select(JobLabel).ToList(),
                SelectedIndex = 0,
                Height = 34,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var pickPanel = new StackPanel { Width = 420, Spacing = 6 };
            pickPanel.Children.Add(Label("关联工单（一张外协单只挂一张工单）"));
            pickPanel.Children.Add(jobPick);
            pickPanel.Children.Add(new TextBlock
            {
                Text = "下一步按这张工单的明细行填外协件数、算费方式和单价；只想发其中几行，可以在下一步把不要的行删掉。",
                FontSize = 12,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap
            });

            var pickDialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "新建外协",
                Content = pickPanel,
                PrimaryButtonText = "下一步：填明细",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await pickDialog.ShowAsync() != ContentDialogResult.Primary) return;

            int index = jobPick.SelectedIndex;
            if (index < 0 || index >= jobs.Count)
            {
                await Tip("请选择工单", "外协单必须挂在一张在制工单上。");
                return;
            }

            await StartOutsourceForJob(jobs[index]);
        }

        /// <summary>选好工单之后：取它的明细行（没有明细就按单头造一行）→ 打开共享外协弹窗。</summary>
        private async Task StartOutsourceForJob(JobOrder job)
        {
            var lines = job.Lines != null && job.Lines.Count > 0
                ? job.Lines.ToList()
                : new List<JobLine>
                {
                    new JobLine
                    {
                        Item = job.Item,
                        Spec = job.Spec,
                        Qty = Math.Max(1, job.Qty),
                        Unit = string.IsNullOrWhiteSpace(job.Unit) ? "件" : job.Unit
                    }
                };

            var order = await Controls.OutsourceDialog.ShowAsync(this.XamlRoot, job, lines);
            if (order == null) return;

            ApplyFilter();
            OutsourceTable.SelectedItem = order;
            OutsourceTable.ScrollIntoView(order);
            Controls.Toast.Show(this, "外协单已建好 · " + order.No + " · " + order.LineCountText + " · " + order.AmountText, "已新建");
        }

        /// <summary>离屏验收：拿一张工单当成「无明细」的老单，走一遍外协页新建路径（只改内存，不落库）。</summary>
        private async void ShotNoLineDialog()
        {
            var src = SampleData.Orders.FirstOrDefault(x => !x.IsVoided);
            if (src == null) return;
            // 克隆一张临时工单再清空明细，绝不碰 SampleData 里的真单：
            // 以后自检后面接保存动作也不会把空明细写回工单。
            var job = new JobOrder
            {
                No = src.No,
                Customer = src.Customer,
                Item = src.Item,
                Spec = src.Spec,
                Qty = src.Qty,
                Unit = src.Unit,
                Amount = src.Amount,
                Status = src.Status,
                Delivery = src.Delivery,
                Owner = src.Owner,
                Contact = src.Contact,
                Phone = src.Phone,
                Store = src.Store,
                Pickup = src.Pickup,
                Settlement = src.Settlement,
                Note = src.Note,
                CreatedAt = src.CreatedAt,
                IsRush = src.IsRush,
                QuoteNo = src.QuoteNo,
                Lines = new List<JobLine>()
            };
            await StartOutsourceForJob(job);
        }

        private async void OnSend(object sender, RoutedEventArgs e)
        {
            var o = Selected();
            if (o == null)
            {
                await Tip("先选一笔外协", "选中外协单 → 发出");
                return;
            }
            if (!o.CanSend)
            {
                await Tip("当前不能发出", o.No + " 状态是「" + o.Status + "」，只有「待发出」的外协单可以发出。");
                return;
            }

            string oldStatus = o.Status;
            string oldSent = o.SentAt;
            o.Status = "已发出";
            o.SentAt = DateTime.Now.ToString("MM-dd HH:mm");
            try
            {
                TnyerpDb.UpsertOutsource(o);
            }
            catch (Exception ex)
            {
                o.Status = oldStatus;
                o.SentAt = oldSent;
                await Tip("发出未保存", ex.Message);
                return;
            }
            SampleData.RaiseOutsourcesChanged();
            Audit.Log("外协", "发出外协", o.No, o.Vendor + " · " + o.QtyText);
        }

        private async void OnReturn(object sender, RoutedEventArgs e)
        {
            var o = Selected();
            if (o == null)
            {
                await Tip("先选一笔外协", "选中已发外协 → 回货");
                return;
            }
            if (!o.CanReturn)
            {
                await Tip("当前不能回货", o.No + " 状态是「" + o.Status + "」，只有「已发出」的外协单可以登记回货。");
                return;
            }

            string oldStatus = o.Status;
            string oldReturned = o.ReturnedAt;
            o.Status = "已回货";
            o.ReturnedAt = DateTime.Now.ToString("MM-dd HH:mm");
            try
            {
                TnyerpDb.UpsertOutsource(o);
            }
            catch (Exception ex)
            {
                o.Status = oldStatus;
                o.ReturnedAt = oldReturned;
                await Tip("回货未保存", ex.Message);
                return;
            }
            SampleData.RaiseOutsourcesChanged();
            Audit.Log("外协", "登记回货", o.No, o.Vendor + " · " + o.QtyText + " 已回");
        }

        private async void OnSettle(object sender, RoutedEventArgs e)
        {
            var o = Selected();
            if (o == null)
            {
                await Tip("先选一笔外协", "选中已回外协 → 结算");
                return;
            }
            if (!o.CanSettle)
            {
                await Tip("当前不能结算", o.No + " 状态是「" + o.Status + "」，只有「已回货」的外协单可以结算。");
                return;
            }

            var confirm = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "结算外协 " + o.No,
                Content = o.Vendor
                          + "\n" + o.JobNo + " / " + o.Customer + " · " + o.ItemText
                          + "\n" + o.LineCountText + " · 合计 " + o.AmountText + "，确认后转为「已结算」并写入应付台账。",
                PrimaryButtonText = "确认结算",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            string oldStatus = o.Status;
            string oldSettled = o.SettledAt;
            var payable = new LedgerItem
            {
                Date = DateTime.Now.ToString("MM-dd"),
                No = o.No,
                Partner = o.Vendor,
                Direction = "应付",
                Amount = o.Amount,
                Balance = o.Amount,
                Due = "现结",
                Status = "正常"
            };
            o.Status = "已结算";
            o.SettledAt = DateTime.Now.ToString("MM-dd HH:mm");
            try
            {
                TnyerpDb.SettleOutsource(o, payable);
            }
            catch (Exception ex)
            {
                o.Status = oldStatus;
                o.SettledAt = oldSettled;
                await Tip("结算未保存", ex.Message);
                return;
            }
            SampleData.Payables.Insert(0, payable);
            SampleData.RaiseOutsourcesChanged();
            Audit.Log("外协", "结算外协", o.No,
                o.Vendor + " · " + o.AmountText + " → 应付台账");
        }

        private async void OnCancel(object sender, RoutedEventArgs e)
        {
            var o = Selected();
            if (o == null)
            {
                await Tip("先选一笔外协", "选中外协单 → 取消外协");
                return;
            }
            if (!o.CanCancel)
            {
                await Tip("当前不能取消", o.No + " 状态是「" + o.Status + "」，只有待发出或已发出的外协单可以取消。");
                return;
            }

            var reasonBox = new TextBox
            {
                Height = 34,
                PlaceholderText = "取消原因（例：客户临时改稿 / 厂里排不进 / 发错了）"
            };
            var cancelPanel = new StackPanel { Width = 400, Spacing = 6 };
            cancelPanel.Children.Add(new TextBlock
            {
                Text = o.Vendor + " · " + o.AmountText
                       + "\n取消后仍保留记录，但不再流转，也不会进应付台账。",
                TextWrapping = TextWrapping.Wrap
            });
            cancelPanel.Children.Add(reasonBox);

            var confirm = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "取消外协 " + o.No,
                Content = cancelPanel,
                PrimaryButtonText = "确认取消",
                CloseButtonText = "返回",
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            string oldStatus = o.Status;
            string oldCancelAt = o.CancelAt;
            string oldCancelReason = o.CancelReason;
            o.Status = "已取消";
            o.CancelAt = DateTime.Now.ToString("MM-dd HH:mm");
            o.CancelReason = (reasonBox.Text ?? "").Trim();
            try
            {
                TnyerpDb.UpsertOutsource(o);
            }
            catch (Exception ex)
            {
                o.Status = oldStatus;
                o.CancelAt = oldCancelAt;
                o.CancelReason = oldCancelReason;
                await Tip("取消未保存", ex.Message);
                return;
            }
            SampleData.RaiseOutsourcesChanged();
            Audit.Log("外协", "取消外协", o.No, o.JobNo
                + (string.IsNullOrWhiteSpace(o.CancelReason) ? "" : " · " + o.CancelReason));
        }

        /// <summary>
        /// 改备注：已发出 / 已回货 / 已结算的单不能加行改价，但厂里改口、客户换要求这种事天天有，
        /// 只给它开「备注 + 预计回货」两个字面字段，不碰明细和金额。
        /// </summary>
        private async void OnEditNote(object sender, RoutedEventArgs e)
        {
            var o = Selected();
            if (o == null)
            {
                await Tip("先选一笔外协", "选中外协单 → 改备注");
                return;
            }

            var noteBox = new TextBox
            {
                Text = o.Note ?? "",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 88,
                PlaceholderText = "外协要求 / 回货注意事项"
            };
            var expectedBox = new TextBox
            {
                Text = o.ExpectedAt ?? "",
                Height = 34,
                PlaceholderText = "MM-dd HH:mm"
            };
            var panel = new StackPanel { Width = 400, Spacing = 6 };
            panel.Children.Add(Label("外协备注"));
            panel.Children.Add(noteBox);
            panel.Children.Add(Label("预计回货"));
            panel.Children.Add(expectedBox);
            panel.Children.Add(new TextBlock
            {
                Text = "只改这两项文字，明细行、算费和金额都不会动。",
                FontSize = 12,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "改备注 · " + o.No,
                Content = panel,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            string oldNote = o.Note;
            string oldExpected = o.ExpectedAt;
            o.Note = (noteBox.Text ?? "").Trim();
            o.ExpectedAt = (expectedBox.Text ?? "").Trim();
            try
            {
                TnyerpDb.UpsertOutsource(o);   // 明细原样带着，upsert 里的空明细护栏也用不上
            }
            catch (Exception ex)
            {
                o.Note = oldNote;
                o.ExpectedAt = oldExpected;
                await Tip("备注未保存", ex.Message);
                return;
            }
            SampleData.RaiseOutsourcesChanged();
            Audit.Log("外协", "改备注", o.No,
                "预计 " + (string.IsNullOrWhiteSpace(o.ExpectedAt) ? "—" : o.ExpectedAt)
                + (string.IsNullOrWhiteSpace(o.Note) ? "" : " · " + o.Note));
            Controls.Toast.Show(this, "备注已保存 · " + o.No, "已更新");
        }

        /// <summary>离屏验收：用内存里的两行外协单渲染详情浮层（不写库），看「单头 + 明细」长什么样。</summary>
        private void ShotMultiLineDetail()
        {
            var demo = new OutsourceOrder
            {
                No = "WX-2612-9001",
                JobNo = "WO-2612-0001",
                Customer = "炎陵县教育局",
                Item = "期末试卷",
                Vendor = "恒美装订厂（外协）",
                Status = "已发出",
                Owner = "饶静",
                CreatedAt = "12-08 09:12",
                SentAt = "12-08 10:05",
                ExpectedAt = "12-10 18:00",
                Note = "试卷要锁线胶装，海报卷筒不折",
                Qty = 403,
                Unit = "份",
                Lines = new List<OutsourceLine>
                {
                    new()
                    {
                        OutNo = "WX-2612-9001", LineIndex = 1, Item = "期末试卷", Spec = "A3 双面 80g",
                        Mode = "数量", PieceQty = 400, PieceUnit = "份",
                        BillQty = 400, BillUnit = "份", UnitPrice = 0.35m,
                        Note = "锁线胶装"
                    },
                    new()
                    {
                        OutNo = "WX-2612-9001", LineIndex = 2, Item = "宣传海报", Spec = "60×90cm",
                        Mode = "面积", PieceQty = 3, PieceUnit = "张", LenCm = 90, WidCm = 60,
                        BillQty = 1.62m, BillUnit = "㎡", UnitPrice = 12m
                    }
                }
            };
            _ = ShowOutsourceDetails(demo);
        }

        /// <summary>
        /// 离屏验收：8 行明细的详情浮层（内存数据，不写库），看明细限高之后
        /// 进度是不是还在第一屏、动作条是不是还露着。
        /// </summary>
        private void ShotManyLinesDetail()
        {
            var demo = new OutsourceOrder
            {
                No = "WX-2612-9002",
                JobNo = "WO-2612-0001",
                Customer = "炎陵县教育局",
                Item = "期末试卷",
                Vendor = "恒美装订厂（外协）",
                Status = "已发出",
                Owner = "饶静",
                CreatedAt = "12-08 09:12",
                SentAt = "12-08 10:05",
                ExpectedAt = "12-10 18:00",
                Note = "试卷要锁线胶装，海报卷筒不折",
                Qty = 403,
                Unit = "份",
                Lines = new List<OutsourceLine>()
            };

            // 故意把三种算法、长备注、空规格都铺进来，8 行足够把明细框撑到限高以上
            var seeds = new (string Item, string Spec, string Mode, int Qty, string Unit, decimal L, decimal W, decimal Price, string Note)[]
            {
                ("期末试卷", "A3 双面 80g", "数量", 400, "份", 0, 0, 0.35m, "锁线胶装"),
                ("宣传海报", "60×90cm", "面积", 3, "张", 90, 60, 12m, ""),
                ("横幅", "800×60cm", "长度", 4, "条", 800, 0, 6.5m, "两头留白 10cm"),
                ("档案袋", "A4 牛皮", "数量", 200, "个", 0, 0, 1.2m, ""),
                ("展板", "120×80cm", "面积", 6, "块", 120, 80, 18m, "覆膜，四角打孔"),
                ("绶带", "180cm", "长度", 12, "条", 180, 0, 4m, "烫金"),
                ("荣誉证书", "A4 内芯", "数量", 60, "本", 0, 0, 3.5m, ""),
                ("易拉宝", "80×200cm", "面积", 2, "个", 200, 80, 25m, "含支架")
            };

            for (int i = 0; i < seeds.Length; i++)
            {
                var s = seeds[i];
                var line = new OutsourceLine
                {
                    OutNo = demo.No, LineIndex = i + 1, Item = s.Item, Spec = s.Spec,
                    Mode = s.Mode, PieceQty = s.Qty, PieceUnit = s.Unit,
                    LenCm = s.L, WidCm = s.W, UnitPrice = s.Price, Note = s.Note
                };
                OutsourceBilling.Recalc(line);
                demo.Lines.Add(line);
            }

            _ = ShowOutsourceDetails(demo);
        }

        private void OnRowMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.DataContext is OutsourceOrder o)
                OutsourceTable.SelectedItem = o;
        }

        private void OnRowDetailsClick(object sender, RoutedEventArgs e)
        {
            if (OutsourceTable.SelectedItem is OutsourceOrder o)
                _ = ShowOutsourceDetails(o);
        }

        /// <summary>右键菜单按当前行状态置灰（行尾 ⋯ 用的是模板里的 x:Bind，右键菜单只能在这里刷）。</summary>
        private void OnRowContextMenuOpening(object sender, object e)
        {
            ApplyMenuState(OutsourceTable.SelectedItem as OutsourceOrder);
        }

        private void ApplyMenuState(OutsourceOrder o)
        {
            void Set(MenuFlyoutItem item, bool on)
            {
                item.IsEnabled = on;
                item.Opacity = on ? 1 : 0.4;   // 中灰不够明显，压到 0.4 一眼能看出不可点
            }

            Set(CtxDetailsItem, o != null);
            Set(CtxNoteItem, o != null && o.CanEditNote);
            Set(CtxSendItem, o != null && o.CanSend);
            Set(CtxReturnItem, o != null && o.CanReturn);
            Set(CtxSettleItem, o != null && o.CanSettle);
            Set(CtxCancelItem, o != null && o.CanCancel);
        }

        private async void OnRowDoubleTapped(object sender, TableViewRowDoubleTappedEventArgs e)
        {
            if (e.Item is not OutsourceOrder o) return;
            OutsourceTable.SelectedItem = o;
            await ShowOutsourceDetails(o);
        }

        private async System.Threading.Tasks.Task ShowOutsourceDetails(OutsourceOrder o)
        {
            var info = new DetailBlock("基础")
                .Add("外协号", o.No)
                .AddIf("关联工单", o.JobNo)
                .Add("客户", o.Customer)
                .AddIf("项目", o.ItemText)
                .Add("外协厂", o.VendorText)
                .Add("行数", o.LineCountText)
                .Add("经办人", o.Owner);

            var money = new DetailBlock("计费与金额") { Column = 1 }
                .Add("计费量", o.QtySummaryText)
                .Add("单价", o.UnitPriceText)
                .Add("合计", o.AmountText);

            var blocks = new List<DetailBlock> { info, money };

            // 明细子表：每行一行字，讲清「怎么算的 → 出多少钱」，结算时一眼能对
            if (o.Lines != null && o.Lines.Count > 0)
            {
                // 行号是「发起当时」的快照：工单删行 / 调序后会对不上现在的工单，
                // 对账以项目名为准。这句话放块尾做一行说明，标题塞不下会被截断。
                var detail = new DetailBlock(o.Lines.Count > 5
                        ? "外协明细 · " + o.Lines.Count + " 行 · 框内滚动查看"
                        : o.Lines.Count > 1 ? "外协明细 · " + o.Lines.Count + " 行" : "外协明细")
                {
                    Column = -1,   // 通栏：每行要塞下「规格 + 算式 + 金额」，半屏宽会断成三行
                    MaxHeight = 200   // 限高内滚：10 行明细也不会把下面的说明和动作顶下去
                };
                foreach (var line in o.Lines)
                {
                    string head = "第 " + (line.LineIndex > 0 ? line.LineIndex : 1) + " 行";
                    string what = line.Item + (string.IsNullOrWhiteSpace(line.Spec) ? "" : " " + line.Spec);
                    // 数量型「件数」和「计费量」是同一个数，写两遍啰嗦；面积/长度才把换算过程写出来
                    string math = line.Mode == "数量"
                        ? line.BasisText + " × " + line.PriceText + " = " + line.AmountText
                        : line.BasisText + " → " + line.BillText + " × " + line.PriceText + " = " + line.AmountText;
                    detail.Add(head, what + " · " + math
                                     + (string.IsNullOrWhiteSpace(line.Note) ? "" : " · " + line.Note));
                }
                blocks.Add(detail);
                if (o.Lines.Count > 1)
                    blocks.Add(new DetailBlock { Column = -1 }
                        .Add("说明", "行号为发起当时的工单行号，工单删行或调序后会错位，核对时以项目名为准。"));
            }
            if (!string.IsNullOrWhiteSpace(o.Note))
                blocks.Add(new DetailBlock { Column = 1 }.Add("备注", o.Note));
            if (o.Status == "已取消")
            {
                blocks.Add(new DetailBlock { Column = 1 }
                    .Add("取消时间", string.IsNullOrWhiteSpace(o.CancelAt) ? "—" : o.CancelAt)
                    .Add("取消原因", string.IsNullOrWhiteSpace(o.CancelReason) ? "未填" : o.CancelReason));
            }

            var steps = new List<DetailStep>
            {
                new() { Name = "创建", Time = o.CreatedAt },
                new() { Name = "发出", Time = o.SentAt },
                new() { Name = "预计回货", Time = o.ExpectedAt },
                new() { Name = "回货", Time = o.ReturnedAt },
                new() { Name = "结算", Time = o.SettledAt }
            };

            // 按状态点亮时间线：之前的节点打勾，当前节点高亮，预计回货这一天过了就标红
            int current = o.Status switch
            {
                "待发出" => 1,   // 当前停在「发出」
                "已发出" => 2,   // 当前停在「预计回货」
                "已回货" => 4,   // 当前停在「结算」
                "已结算" => 5,   // 全部走完
                _ => 1
            };

            if (o.Status == "已取消")
            {
                steps = new List<DetailStep>
                {
                    new() { Name = "创建", Time = o.CreatedAt, State = DetailStepState.Done },
                    // 以前这里拿备注文字顶时间位，有备注就把「试卷要锁线胶装」显示在时间列；
                    // v0.9.63 起取消单独记时间，老单没有 cancel_at 就显示 —，不再借备注
                    new() { Name = "已取消", Time = string.IsNullOrWhiteSpace(o.CancelAt) ? "—" : o.CancelAt, State = DetailStepState.Overdue }
                };
            }
            else
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    if (i < current) steps[i].State = DetailStepState.Done;
                    else if (i == current) steps[i].State = DetailStepState.Current;
                    else steps[i].State = DetailStepState.Pending;
                }

                if (o.Status == "已发出" && o.IsOverdue)
                {
                    steps[2].State = DetailStepState.Overdue;
                    steps[2].Note = "已逾期";   // 横向进度里红点不够醒目，补一行小字
                }
            }

            var actions = new List<DetailAction>();
            if (o.CanSend) actions.Add(new DetailAction { Text = "发出", Primary = true, Run = () => Route(o, OnSend) });
            if (o.CanReturn) actions.Add(new DetailAction { Text = "回货", Primary = true, Run = () => Route(o, OnReturn) });
            if (o.CanSettle) actions.Add(new DetailAction { Text = "结算", Primary = true, Run = () => Route(o, OnSettle) });
            actions.Add(new DetailAction { Text = "改备注", Run = () => Route(o, OnEditNote) });
            if (o.CanCancel) actions.Add(new DetailAction { Text = "取消外协", Danger = true, Run = () => Route(o, OnCancel) });

            await DetailSheet.Show(this, "外协 " + o.No,
                o.Customer + (string.IsNullOrWhiteSpace(o.Item) ? "" : " · " + o.ItemText) + " · " + o.Status,
                blocks,
                steps,
                linkLabel: string.IsNullOrWhiteSpace(o.JobNo) ? null : "打开工单 " + o.JobNo,
                linkAction: string.IsNullOrWhiteSpace(o.JobNo) ? null : () => App.MainWindowRef?.GoToJobs(o.JobNo),
                actions: actions,
                stepsOnTop: true,        // 进度放最上：双击进来先看「到哪一步、几号回」
                stepsHorizontal: true);  // 横向一排，比纵向省 100 多像素，明细多也不挤
        }

        /// <summary>详情浮层里点动作：先选中这一行，再走列表上的同一套逻辑（闸门、审计、落库都不另写）。</summary>
        private Task Route(OutsourceOrder o, Action<object, RoutedEventArgs> handler)
        {
            OutsourceTable.SelectedItem = o;
            handler(this, new RoutedEventArgs());
            return Task.CompletedTask;
        }

        private void OnRefresh(object sender, RoutedEventArgs e)
        {
            _all = SampleData.Outsources.ToList();
            ApplyFilter();
            Controls.Toast.Show(this, "外协列表已重新加载 · 共 " + _all.Count + " 条");
        }

        private static string JobLabel(JobOrder o)
        {
            return o.No + " " + o.Customer;
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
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
