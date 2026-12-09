using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Controls
{
    /// <summary>
    /// 发起外协弹窗：一次可带一张工单的一行或多行明细，每行自己选算费方式（数量/面积/长度），
    /// 底部实时合计。工单管理「明细行 → 发起外协」和外协管理「新建外协」都用这一个弹窗，
    /// 免得两个入口两套算法。
    /// </summary>
    public static class OutsourceDialog
    {
        /// <summary>离屏验收用：最近一次弹出的对话框（正常使用不受影响）。</summary>
        public static ContentDialog LastDialog { get; private set; }
        /// <summary>弹出并保存。成功返回已落库的外协单，取消或用户放弃返回 null。</summary>
        public static async System.Threading.Tasks.Task<OutsourceOrder> ShowAsync(
            XamlRoot root, JobOrder job, IList<JobLine> jobLines, string presetVendor = null)
        {
            if (root == null || job == null) return null;
            var picked = (jobLines ?? new List<JobLine>()).ToList();
            if (picked.Count == 0) return null;

            var editors = new List<LineEditor>();
            var vendors = DictionaryStore.Values("outsource");
            if (vendors.Count == 0) vendors = new List<string> { "恒美装订厂（外协）", "鑫荣烫金（外协）" };

            var vendorBox = new ComboBox
            {
                ItemsSource = vendors,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 34,
                // 默认不选：整单只给一家厂，默认选中第一家很容易顺手把活发错人，必须自己点一下
                PlaceholderText = "选外协厂"
            };
            if (!string.IsNullOrWhiteSpace(presetVendor) && vendors.Contains(presetVendor))
                vendorBox.SelectedItem = presetVendor;

            var expected = new TextBox
            {
                Text = DateTime.Now.AddDays(2).ToString("MM-dd") + " 18:00",
                Height = 34,
                PlaceholderText = "MM-dd HH:mm"
            };
            var note = new TextBox { Height = 34, PlaceholderText = "外协要求 / 回货注意事项（可不填）" };

            var totalText = new TextBlock
            {
                Text = "¥0.00",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["BrandBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };

            var rowsHost = new StackPanel { Spacing = 0 };

            void RefreshTotal()
            {
                decimal total = 0;
                foreach (var e in editors) total += e.Line.Amount;
                totalText.Text = "¥" + total.ToString("N2");
            }

            var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 0, 0, 4) };
            AddColumns(head, 170, 72, 64, 64, 64, 72, 80);
            AddHeader(head, 0, "项目 / 明细行");
            AddHeader(head, 1, "算费方式");
            AddHeader(head, 2, "件数");
            AddHeader(head, 3, "长边cm");
            AddHeader(head, 4, "短边cm");
            AddHeader(head, 5, "外协单价");
            AddHeader(head, 6, "小计");

            int row = 0;
            foreach (var line in picked)
            {
                row++;
                // 正常路径传的是工单明细里的行引用，序号 = 在工单里的位置；
                // 无明细工单会临时造一行（不在 job.Lines 里），IndexOf 返回 -1，
                // 这时按顺序给号——否则 line_index 落 0，弹窗标题不显示「第 N 行」，
                // 且 SentPieces 按 LineIndex 比历史外发量会全部对不上，重复外协提示失效。
                int index = job?.Lines != null ? job.Lines.IndexOf(line) + 1 : 0;
                if (index <= 0) index = row;
                var editor = new LineEditor(line, index, RefreshTotal);
                editors.Add(editor);
                rowsHost.Children.Add(editor.Root);
            }

            var body = new StackPanel { Spacing = 8, Width = 700 };
            body.Children.Add(new TextBlock
            {
                Text = job.No + " · " + job.Customer + " · 已选 " + picked.Count + " 行明细",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("Ink2Brush")
            });

            var top = new Grid { ColumnSpacing = 10 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            top.Children.Add(Cell("外协厂（整单交给这一家）", vendorBox));
            var expectedCell = Cell("预计回货", expected);
            Grid.SetColumn(expectedCell, 1);
            top.Children.Add(expectedCell);
            body.Children.Add(top);

            body.Children.Add(new TextBlock
            {
                Text = "外协备注", FontSize = 11, Foreground = Brush("Ink3Brush"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            body.Children.Add(note);

            body.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["TableHeaderBrush"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 2),
                Margin = new Thickness(0, 6, 0, 0),
                Child = head
            });
            body.Children.Add(new ScrollViewer
            {
                Content = rowsHost,
                MaxHeight = 300,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Disabled
            });

            var foot = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var footHint = new TextBlock
            {
                Text = "数量＝件数×单价｜面积＝长×宽÷10000×件数×单价/㎡｜长度＝长边÷100×件数×单价/米",
                FontSize = 11,
                Foreground = Brush("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            foot.Children.Add(footHint);
            Grid.SetColumn(totalText, 1);
            foot.Children.Add(totalText);
            body.Children.Add(foot);

            RefreshTotal();

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "发起外协 · " + job.No,
                Content = new ScrollViewer
                {
                    Content = body,
                    MaxHeight = 620,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                PrimaryButtonText = editors.Count > 1 ? "创建外协单（" + editors.Count + " 行）" : "创建外协单",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Resources["ContentDialogMaxWidth"] = 820d;
            LastDialog = dialog;

            // 允许临时把某几行剔掉（比如只发其中两行），但至少留一行，否则这单没内容
            foreach (var editor in editors)
            {
                var self = editor;
                self.RemoveRequested = target =>
                {
                    if (editors.Count <= 1) return;
                    editors.Remove(target);
                    rowsHost.Children.Remove(target.Root);
                    dialog.PrimaryButtonText = editors.Count > 1
                        ? "创建外协单（" + editors.Count + " 行）"
                        : "创建外协单";
                    RefreshTotal();
                };
            }

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;

            // ── 落库前的校验：宁可拦一次，也别生成一张算错的钱单 ──
            string vendor = vendorBox.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(vendor))
                return await Fail(root, "请选择外协厂", "整张外协单只对一家厂，回货和结算都按它记账。");

            foreach (var editor in editors)
            {
                var line = editor.Line;
                if (line.PieceQty <= 0)
                    return await Fail(root, "件数必须大于 0", "「" + Label(line) + "」这行没填件数。");
                if (line.Mode == OutsourceBilling.Area && (line.LenCm <= 0 || line.WidCm <= 0))
                    return await Fail(root, "面积要长和宽", "「" + Label(line) + "」选了面积算费，长边和短边都得填。");
                if (line.Mode == OutsourceBilling.Length && line.LenCm <= 0)
                    return await Fail(root, "长度要长边", "「" + Label(line) + "」选了长度算费，长边得填。");
                if (line.UnitPrice <= 0)
                    return await Fail(root, "外协单价必须大于 0", "「" + Label(line) + "」还没填和外面厂谈好的单价。");
            }

            // 软提示：这一行发出去的件数已经够了，还继续就可能是重复外协（允许，只是提醒）
            var over = editors.Where(e => e.Line.PieceQty >
                Math.Max(0, JobPieceQty(job, e.Line) - SentPieces(job.No, e.Line))).ToList();
            if (over.Count > 0)
            {
                string names = string.Join("、", over.Select(e => Label(e.Line)).Take(3));
                var warn = new ContentDialog
                {
                    XamlRoot = root,
                    Title = "件数超过这一行剩下的量",
                    Content = names + (over.Count > 3 ? " 等" : "") + " 发出去的件数已经超过工单这行还剩的量，"
                              + "可能是重复外协，也可能是返工补做。\n确认无误就继续，系统不会拦。",
                    PrimaryButtonText = "继续创建",
                    CloseButtonText = "回去改",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await warn.ShowAsync() != ContentDialogResult.Primary) return null;
            }

            var lines = editors.Select(e => e.Line).ToList();
            var order = OutsourceFlow.Create(job, vendor, lines,
                (expected.Text ?? "").Trim(),
                (note.Text ?? "").Trim());
            try
            {
                TnyerpDb.UpsertOutsource(order);
            }
            catch (Exception ex)
            {
                return await Fail(root, "外协单未保存", ex.Message);
            }

            SampleData.Outsources.Insert(0, order);
            SampleData.RaiseOutsourcesChanged();
            Audit.Log("外协", lines.Count > 1 ? "多行发起外协" : "明细行发起外协", order.No,
                order.JobNo + " · " + order.Customer + " · " + order.ItemText
                + " · " + order.Vendor + " · " + order.LineCountText + " · " + order.AmountText
                + " · 预计 " + order.ExpectedAt);
            return order;
        }

        /// <summary>这一行在工单里一共多少件，用来判「发多了没」。
        /// v0.9.70 起先按 job_line_id 找行，找不到才退回行号（老数据 id 为 0）。</summary>
        private static int JobPieceQty(JobOrder job, OutsourceLine line)
        {
            var hit = OutsourceBilling.FindJobLine(job?.Lines, line.JobLineId, line.LineIndex);
            return hit != null ? Math.Max(0, hit.Qty) : Math.Max(0, line.PieceQty);
        }

        /// <summary>这一行已经发出去多少件（不含已取消的单）。按 job_line_id 比，
        /// 工单删行/改行序也不会串数；只有老数据（id=0）才退回行号。</summary>
        private static int SentPieces(string jobNo, OutsourceLine line) =>
            OutsourceBilling.SentPieces(SampleData.Outsources, jobNo, line.JobLineId, line.LineIndex);

        private static string Label(OutsourceLine line)
        {
            return string.IsNullOrWhiteSpace(line.Spec) ? line.Item : line.Item + " " + line.Spec;
        }

        private static async System.Threading.Tasks.Task<OutsourceOrder> Fail(XamlRoot root, string title, string message)
        {
            await new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = message,
                CloseButtonText = "知道了"
            }.ShowAsync();
            return null;
        }

        private static void AddColumns(Grid grid, params double[] widths)
        {
            foreach (double w in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        private static void AddHeader(Grid grid, int column, string text)
        {
            var block = new TextBlock
            {
                Text = text, FontSize = 11, Foreground = Brush("Ink3Brush"),
                VerticalAlignment = VerticalAlignment.Bottom
            };
            Grid.SetColumn(block, column);
            grid.Children.Add(block);
        }

        private static StackPanel Cell(string label, FrameworkElement content)
        {
            var box = new StackPanel { Spacing = 3 };
            box.Children.Add(new TextBlock
            {
                Text = label, FontSize = 11, Foreground = Brush("Ink3Brush")
            });
            box.Children.Add(content);
            return box;
        }

        /// <summary>取主题画刷：弹窗内容是临时搭的，显式给前景色才不会被外层主题吃掉。</summary>
        private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

        internal static double Num(NumberBox box)
        {
            if (box == null) return 0;
            if (!double.IsNaN(box.Value)) return box.Value;
            return double.TryParse((box.Text ?? "").Trim(), out double v) ? v : 0;
        }

        /// <summary>一行明细的编辑块：改任何一格都重算这一行的计费量与金额。</summary>
        private sealed class LineEditor
        {
            public OutsourceLine Line { get; }
            public FrameworkElement Root { get; }

            /// <summary>点行尾「✕」要把这行从这次外协里去掉（外协页新建时会用到）。</summary>
            public Action<LineEditor> RemoveRequested { get; set; }

            private readonly Grid _grid;
            private readonly ComboBox _mode;
            private readonly NumberBox _pieces;
            private readonly NumberBox _len;
            private readonly NumberBox _wid;
            private readonly NumberBox _price;
            private readonly TextBlock _basis;
            private readonly TextBlock _sub;
            private readonly Action _changed;

            public LineEditor(JobLine jobLine, int lineIndex, Action changed)
            {
                _changed = changed;
                var draft = OutsourceBilling.FromJobLine(jobLine, lineIndex);
                Line = draft;

                _mode = new ComboBox
                {
                    ItemsSource = OutsourceBilling.Modes.ToList(),
                    SelectedItem = draft.Mode,
                    Height = 30,
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                _pieces = Box(draft.PieceQty, 0, 999999, 1);
                _len = Box((double)draft.LenCm, 0, 100000, 1);
                _wid = Box((double)draft.WidCm, 0, 100000, 1);
                _price = Box((double)draft.UnitPrice, 0, 99999, 0.5);
                _price.PlaceholderText = "外协单价";

                _basis = new TextBlock
                {
                    FontSize = 11, Foreground = Brush("Ink3Brush"), TextWrapping = TextWrapping.Wrap
                };
                _sub = new TextBlock
                {
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brush("InkBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                };

                var name = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                name.Children.Add(new TextBlock
                {
                    Text = (draft.LineIndex > 0 ? "第 " + draft.LineIndex + " 行 · " : "") + draft.Item,
                    FontSize = 13,
                    Foreground = Brush("InkBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                name.Children.Add(_basis);

                _grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 8, 10, 8) };
                AddColumns(_grid, 170, 72, 64, 64, 64, 72, 80);
                _grid.Children.Add(name);
                Put(1, _mode);
                Put(2, _pieces);
                Put(3, _len);
                Put(4, _wid);
                Put(5, _price);
                Put(6, _sub);

                var remove = new Button
                {
                    Content = "✕",
                    FontSize = 11,
                    Width = 22,
                    Height = 22,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Foreground = (Brush)Application.Current.Resources["Ink3Brush"],
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(remove, "这行不发了");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "移除这一行");
                remove.Click += (s, e) => RemoveRequested?.Invoke(this);
                Grid.SetColumn(remove, 7);
                _grid.Children.Add(remove);

                Root = new Border
                {
                    Child = _grid,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = (Brush)Application.Current.Resources["LineBrush"]
                };

                _mode.SelectionChanged += (s, e) => Recalc();
                _pieces.ValueChanged += (s, e) => Recalc();
                _len.ValueChanged += (s, e) => Recalc();
                _wid.ValueChanged += (s, e) => Recalc();
                _price.ValueChanged += (s, e) => Recalc();
                Recalc();
            }

            private void Put(int column, FrameworkElement element)
            {
                Grid.SetColumn(element, column);
                _grid.Children.Add(element);
            }

            private void Recalc()
            {
                Line.Mode = _mode.SelectedItem as string ?? OutsourceBilling.Count;
                Line.PieceQty = (int)Math.Round(Num(_pieces));
                Line.LenCm = (decimal)Math.Round(Num(_len), 2);
                Line.WidCm = (decimal)Math.Round(Num(_wid), 2);
                Line.UnitPrice = (decimal)Math.Round(Num(_price), 2);
                OutsourceBilling.Recalc(Line);

                bool needLen = Line.Mode != OutsourceBilling.Count;
                bool needWid = Line.Mode == OutsourceBilling.Area;
                _len.IsEnabled = needLen;
                _wid.IsEnabled = needWid;
                _len.Opacity = needLen ? 1 : 0.4;
                _wid.Opacity = needWid ? 1 : 0.4;

                // 数量型的件数就是计费量，再跟一句「→ 3 件」是废话
                _basis.Text = Line.Mode == OutsourceBilling.Count
                    ? ShortBasis()
                    : ShortBasis() + " → " + Line.BillText;
                _sub.Text = Line.AmountText;
                _changed?.Invoke();
            }

            /// <summary>弹窗里位置窄，尺寸算式写成「60×42 × 200张」就够，数量型干脆只写件数。</summary>
            private string ShortBasis()
            {
                string pieces = Line.PieceQty + Line.PieceUnit;
                if (Line.Mode == OutsourceBilling.Area)
                    return Line.LenCm.ToString("0.##") + "×" + Line.WidCm.ToString("0.##") + " × " + pieces;
                if (Line.Mode == OutsourceBilling.Length)
                    return "长 " + Line.LenCm.ToString("0.##") + " × " + pieces;
                return pieces;
            }

            private static NumberBox Box(double value, double min, double max, double step)
            {
                return new NumberBox
                {
                    Value = value,
                    Minimum = min,
                    Maximum = max,
                    SmallChange = step,
                    Height = 30,
                    FontSize = 12,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
                };
            }
        }
    }
}