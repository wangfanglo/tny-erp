using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace TNYERP.Controls
{
    /// <summary>详情浮层里的一组字段。</summary>
    public sealed class DetailBlock
    {
        public string Title { get; }

        /// <summary>0 = 左列，1 = 右列，-1 = 整行通栏（明细子表这种一行字很长、挤半屏会断成三行的块）；浮层里只要有一组标了 1，整块就按两列并排画。</summary>
        public int Column { get; set; }

        public List<(string Label, string Value)> Fields { get; } = new();

        /// <summary>
        /// 块内容限高（0 = 不限）。外协明细这种「有几行不由人」的块要限高，
        /// 不然 8 行明细就把下面的进度和「打开工单」全顶到滚动线以下。
        /// </summary>
        public double MaxHeight { get; set; }

        public DetailBlock(string title = "") { Title = title ?? ""; }

        public DetailBlock Add(string label, string value)
        {
            Fields.Add((label ?? "", value ?? ""));
            return this;
        }

        /// <summary>值空着就不占一行（外协「项目」常为空那种）。</summary>
        public DetailBlock AddIf(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) Fields.Add((label ?? "", value));
            return this;
        }
    }

    public enum DetailStepState
    {
        Done,
        Current,
        Pending,
        Overdue
    }

    /// <summary>进度时间线上的一个节点。</summary>
    public sealed class DetailStep
    {
        public string Name { get; set; } = "";
        public string Time { get; set; } = "";
        /// <summary>节点下面的小字补充（外协逾期就是「已逾期」），横向进度里显示在时间下面。</summary>
        public string Note { get; set; } = "";
        public DetailStepState State { get; set; } = DetailStepState.Pending;
    }

    /// <summary>底部动作按钮：点了先关浮层，再跑回调（回调里可以再开确认框）。</summary>
    public sealed class DetailAction
    {
        public string Text { get; set; } = "";
        public bool Primary { get; set; }
        public bool Danger { get; set; }
        public Func<Task> Run { get; set; }
    }

    /// <summary>列表页双击行时使用的轻量详情浮层，避免在 1366 宽度下再挤出一列详情栏。</summary>
    public static class DetailSheet
    {
        /// <summary>离屏验收用：最近一次弹出的浮层内容与对话框（正常使用不受影响）。</summary>
        public static FrameworkElement LastContent { get; private set; }
        public static ContentDialog LastDialog { get; private set; }
        private static Brush Res(string key, Windows.UI.Color fallback)
        {
            var res = Application.Current.Resources;
            if (res.ContainsKey(key) && res[key] is Brush brush) return brush;
            return new SolidColorBrush(fallback);
        }

        private static TextBlock Text(string text, double size, Brush brush = null, bool bold = false, bool wrap = false)
            => new()
            {
                Text = text ?? "",
                FontSize = size,
                Foreground = brush,
                FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            };

        private static FrameworkElement Row(string label, string value, double labelWidth = 104)
        {
            var row = new Grid
            {
                Padding = new Thickness(0, 6, 0, 6),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(labelWidth) },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                }
            };
            row.Children.Add(Text(label, 12, Res("Ink3Brush", Windows.UI.Color.FromArgb(255, 0x6B, 0x84, 0x96))));
            var block = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(value) ? "—" : value,
                FontSize = 12,
                Foreground = Res("InkBrush", Windows.UI.Color.FromArgb(255, 0x16, 0x32, 0x4A)),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            Grid.SetColumn(block, 1);
            row.Children.Add(block);
            return row;
        }

        /// <summary>把一组字段画到容器里：小标题 + 若干「标签 / 值」行。</summary>
        private static void AppendBlock(Panel target, DetailBlock block, double labelWidth)
        {
            if (block.Fields.Count == 0) return;

            // 字段先攒到一个临时面板里：限高的块要整块塞进 ScrollViewer，不能逐行往 target 加
            var content = new StackPanel { Spacing = 0 };

            if (!string.IsNullOrWhiteSpace(block.Title))
            {
                target.Children.Add(new TextBlock
                {
                    Text = block.Title,
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Res("BrandBrush", Windows.UI.Color.FromArgb(255, 0x1F, 0x6F, 0xB2)),
                    Margin = new Thickness(0, target.Children.Count == 0 ? 2 : 14, 0, 2)
                });
            }

            foreach (var (label, value) in block.Fields)
            {
                content.Children.Add(new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.LightGray) { Opacity = 0.3 },
                    Child = Row(label, value, labelWidth)
                });
            }

            // 限高的块（外协明细）自己内部滚，别把整张浮层撑长。
            // 滚动条设 Visible 而不是 Auto：明细在边框处被裁成半行，看着像丢数据，得让人一眼知道框里还有
            if (block.MaxHeight > 0)
            {
                target.Children.Add(new ScrollViewer
                {
                    Content = content,
                    MaxHeight = block.MaxHeight,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Padding = new Thickness(0, 0, 2, 0)
                });
            }
            else
            {
                target.Children.Add(content);
            }
        }

        /// <summary>旧版平铺字段调用：库存等页面继续用。</summary>
        public static Task Show(FrameworkElement host, string title, string subtitle,
            IEnumerable<(string Label, string Value)> fields)
        {
            var block = new DetailBlock();
            foreach (var (label, value) in fields) block.Add(label, value);
            return Show(host, title, subtitle, new[] { block });
        }

        /// <summary>分组字段 + 可选时间线 + 可选关联跳转 + 底部动作。</summary>
        public static async Task Show(FrameworkElement host, string title, string subtitle,
            IReadOnlyList<DetailBlock> blocks,
            IReadOnlyList<DetailStep> steps = null,
            string linkLabel = null, Action linkAction = null,
            IReadOnlyList<DetailAction> actions = null,
            bool stepsOnTop = false, bool stepsHorizontal = false)
        {
            Action pendingLink = null;
            DetailAction pendingAction = null;

            // 同一浮层里两个分组并排（外协的「基础 | 数量金额」）：省一半高度，弹窗不用滚
            bool twoColumn = blocks != null && blocks.Any(b => b.Column == 1);
            double labelWidth = twoColumn ? 64 : 104;

            var panel = new StackPanel
            {
                Spacing = 0,
                MinWidth = twoColumn ? 500 : 460,
                Padding = new Thickness(6, 0, 4, 0)
            };

            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12.5,
                    Foreground = Res("Ink2Brush", Windows.UI.Color.FromArgb(255, 0x4A, 0x6C, 0x86)),
                    Margin = new Thickness(0, 0, 0, 10),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            // 进度块只建一次：置顶（外协，明细多也不怕被顶下去）或垫底（台账详情沿用的老位置）
            FrameworkElement stepsView = null;
            if (steps != null && steps.Count > 0)
            {
                var box = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 0, stepsOnTop ? 8 : 0) };
                box.Children.Add(new TextBlock
                {
                    Text = "进度",
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Res("BrandBrush", Windows.UI.Color.FromArgb(255, 0x1F, 0x6F, 0xB2)),
                    Margin = new Thickness(0, stepsOnTop ? 0 : 14, 0, stepsHorizontal ? 8 : 4)
                });
                box.Children.Add(stepsHorizontal ? BuildStepBar(steps, panel.MinWidth) : BuildTimeline(steps));
                stepsView = box;
                if (stepsOnTop) panel.Children.Add(box);
            }

            if (blocks != null && twoColumn)
            {
                var left = new StackPanel { Spacing = 0 };
                var right = new StackPanel { Spacing = 0, Margin = new Thickness(14, 0, 0, 0) };
                var full = new List<DetailBlock>();

                foreach (var block in blocks)
                {
                    if (block.Column == -1)
                    {
                        full.Add(block);
                        continue;
                    }
                    var target = block.Column == 1 ? right : left;
                    AppendBlock(target, block, labelWidth);
                }

                var grid = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                    }
                };
                grid.Children.Add(left);
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
                panel.Children.Add(grid);

                // 通栏块（外协明细）放在两列之后，按整宽排版，长句不用挤成竖条
                foreach (var block in full) AppendBlock(panel, block, 104);
            }
            else if (blocks != null)
            {
                foreach (var block in blocks) AppendBlock(panel, block, labelWidth);
            }

            if (stepsView != null && !stepsOnTop) panel.Children.Add(stepsView);

            HyperlinkButton linkButton = null;
            if (!string.IsNullOrWhiteSpace(linkLabel) && linkAction != null)
            {
                linkButton = new HyperlinkButton
                {
                    Content = linkLabel,
                    FontSize = 12,
                    Padding = new Thickness(0, 6, 0, 2),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                panel.Children.Add(linkButton);
            }

            var body = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 560,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var layout = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto } } };
            layout.Children.Add(body);

            var dialog = new ContentDialog
            {
                Title = title,
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = host.XamlRoot
            };

            if (actions != null && actions.Count > 0)
            {
                var bar = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Margin = new Thickness(0, 12, 0, 0)
                };
                foreach (var action in actions)
                {
                    var button = new Button
                    {
                        Content = action.Text,
                        MinWidth = 96,
                        Height = 32,
                        FontSize = 12,
                        HorizontalContentAlignment = HorizontalAlignment.Center
                    };
                    if (action.Primary)
                    {
                        button.Background = Res("BrandBrush", Windows.UI.Color.FromArgb(255, 0x1F, 0x6F, 0xB2));
                        button.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
                        button.BorderThickness = new Thickness(0);
                    }
                    else if (action.Danger)
                    {
                        button.Foreground = Res("DangerBrush", Windows.UI.Color.FromArgb(255, 0xC9, 0x3B, 0x36));
                    }

                    var captured = action;
                    button.Click += (_, _) =>
                    {
                        pendingAction = captured;
                        dialog.Hide();
                    };
                    bar.Children.Add(button);
                }

                Grid.SetRow(bar, 1);
                layout.Children.Add(bar);
            }

            dialog.Content = layout;
            LastContent = layout;
            LastDialog = dialog;

            // 链接点击要立刻关浮层再跳：只记 pendingLink 不关窗，用户会以为点了没反应
            if (linkButton != null)
            {
                linkButton.Click += (_, _) =>
                {
                    pendingLink = linkAction;
                    dialog.Hide();
                };
            }

            await dialog.ShowAsync();

            // 关掉浮层之后才跑跳转 / 动作，避免两个 ContentDialog 叠着开
            if (pendingAction?.Run != null) await pendingAction.Run();
            else pendingLink?.Invoke();
        }

        private static FrameworkElement BuildTimeline(IReadOnlyList<DetailStep> steps)
        {
            var brand = Res("BrandBrush", Windows.UI.Color.FromArgb(255, 0x1F, 0x6F, 0xB2));
            var danger = Res("DangerBrush", Windows.UI.Color.FromArgb(255, 0xC9, 0x3B, 0x36));
            var gray = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x9A, 0xAA, 0xB6));

            var wrap = new Border
            {
                BorderThickness = new Thickness(2, 0, 0, 0),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE3, 0xEA, 0xF0)),
                Padding = new Thickness(12, 2, 0, 2)
            };

            var stack = new StackPanel { Spacing = 2 };
            wrap.Child = stack;

            foreach (var step in steps)
            {
                bool done = step.State == DetailStepState.Done;
                bool current = step.State == DetailStepState.Current;
                bool overdue = step.State == DetailStepState.Overdue;

                Brush accent = overdue ? danger : current ? brand : done ? gray : null;
                double opacity = done ? 0.75 : current || overdue ? 1 : 0.45;

                var row = new Grid
                {
                    Padding = new Thickness(0, 5, 0, 5),
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(20) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = GridLength.Auto }
                    }
                };

                var dot = new Ellipse
                {
                    Width = current || overdue ? 9 : 7,
                    Height = current || overdue ? 9 : 7,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = done || current || overdue ? accent : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Stroke = done || current || overdue ? accent : gray,
                    StrokeThickness = 1.2,
                    Opacity = opacity
                };
                row.Children.Add(dot);

                var name = Text(step.Name, 12,
                    accent ?? Res("Ink3Brush", Windows.UI.Color.FromArgb(255, 0x7A, 0x98, 0xB2)),
                    bold: current || overdue);
                name.Opacity = opacity;
                Grid.SetColumn(name, 1);
                row.Children.Add(name);

                var time = Text(string.IsNullOrWhiteSpace(step.Time) ? "—" : step.Time, 11.5,
                    Res("Ink3Brush", Windows.UI.Color.FromArgb(255, 0x6B, 0x84, 0x96)));
                time.Opacity = opacity;
                Grid.SetColumn(time, 2);
                row.Children.Add(time);

                stack.Children.Add(row);
            }

            return wrap;
        }

        /// <summary>
        /// 横向进度条（外协详情用）：一排节点，高约 60px，比纵向省 100 多像素，
        /// 明细行再多也不会把进度顶到滚动线以下。这里不用等分列——取消单只有 2 个节点，
        /// 等分会把两个点拉到两头，改成固定 96px 一格左对齐，节点间距才一致。
        /// </summary>
        private static FrameworkElement BuildStepBar(IReadOnlyList<DetailStep> steps, double availableWidth)
        {
            var brand = Res("BrandBrush", Windows.UI.Color.FromArgb(255, 0x1F, 0x6F, 0xB2));
            var danger = Res("DangerBrush", Windows.UI.Color.FromArgb(255, 0xC9, 0x3B, 0x36));
            var gray = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x9A, 0xAA, 0xB6));
            var hair = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE3, 0xEA, 0xF0));

            const double cellWidth = 96;
            // 节点少（取消单只有 2 个）时把余量摊到间距上也别超过 32px，
            // 否则两个点被拉到浮层两头，中间一条长线，看着像漏了几个节点
            double gap = Math.Min(32, Math.Max(0, (availableWidth - 12 - steps.Count * cellWidth) / Math.Max(1, steps.Count - 1)));
            double width = cellWidth + gap;

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };

            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                bool done = step.State == DetailStepState.Done;
                bool current = step.State == DetailStepState.Current;
                bool overdue = step.State == DetailStepState.Overdue;

                Brush accent = overdue ? danger : current ? brand : done ? gray : null;
                double opacity = done ? 0.75 : current || overdue ? 1 : 0.45;

                var cell = new StackPanel { Width = width, Spacing = 0 };

                // 刻度行：细线贯穿整格 + 圆点压在最左，走到哪一段哪一段上色
                var scale = new Grid { Height = 14 };
                scale.Children.Add(new Border
                {
                    Height = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = done || current || overdue ? (overdue ? danger : brand) : hair,
                    Opacity = done ? 0.5 : done || current || overdue ? 0.85 : 1,
                    Margin = new Thickness(0, 0, i == steps.Count - 1 ? width - 10 : 0, 0)
                });
                scale.Children.Add(new Ellipse
                {
                    Width = current || overdue ? 10 : 8,
                    Height = current || overdue ? 10 : 8,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = done || current || overdue ? accent : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Stroke = done || current || overdue ? accent : gray,
                    StrokeThickness = 1.2,
                    Opacity = opacity
                });
                cell.Children.Add(scale);

                var name = Text(step.Name, 12,
                    accent ?? Res("Ink3Brush", Windows.UI.Color.FromArgb(255, 0x7A, 0x98, 0xB2)),
                    bold: current || overdue);
                name.Opacity = opacity;
                name.Margin = new Thickness(0, 6, 0, 0);
                cell.Children.Add(name);

                var time = Text(string.IsNullOrWhiteSpace(step.Time) ? "—" : step.Time, 11,
                    Res("Ink3Brush", Windows.UI.Color.FromArgb(255, 0x6B, 0x84, 0x96)));
                time.Opacity = opacity;
                time.Margin = new Thickness(0, 2, 0, 0);
                cell.Children.Add(time);

                if (!string.IsNullOrWhiteSpace(step.Note))
                {
                    var note = Text(step.Note, 10.5, overdue ? danger : brand);
                    cell.Children.Add(note);
                }

                row.Children.Add(cell);
            }

            return row;
        }
    }
}