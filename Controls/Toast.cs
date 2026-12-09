using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace TNYERP.Controls
{
    /// <summary>
    /// 轻量悬浮提示：贴在窗口右下角、不接管鼠标、约 2 秒自动淡出。
    /// 用于「已刷新」「已复制」这类回执——它们不该占用一个必须点「知道了」的模态框。
    /// 需要用户确认的结果（失败、校验拦截）仍然走各页的 Tip 弹窗。
    /// </summary>
    public static class Toast
    {
        private const string HostName = "TnyToast";
        private static readonly TimeSpan Stay = TimeSpan.FromMilliseconds(2200);

        public static void Show(FrameworkElement host, string message, string title = "已刷新")
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (host?.XamlRoot?.Content is not Panel panel) return;

            // 同一时刻只留一条：连点刷新不会叠一摞卡片
            for (int i = panel.Children.Count - 1; i >= 0; i--)
                if (panel.Children[i] is FrameworkElement old && old.Name == HostName)
                    panel.Children.RemoveAt(i);

            var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrWhiteSpace(title))
                stack.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brush("InkBrush")
                });
            stack.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 12,
                Foreground = Brush("Ink2Brush"),
                TextWrapping = TextWrapping.Wrap
            });

            var body = new Grid { ColumnSpacing = 10 };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var accent = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(2),
                Background = Brush("OkBrush")
            };
            Grid.SetColumn(accent, 0);
            Grid.SetColumn(stack, 1);
            body.Children.Add(accent);
            body.Children.Add(stack);

            var card = new Border
            {
                Name = HostName,
                Child = body,
                Background = Brush("CardBrush"),
                BorderBrush = Brush("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 16, 8),
                MaxWidth = 460,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 24, 44),   // 让开底部状态栏
                Opacity = 0,
                IsHitTestVisible = false                // 关键：提示浮在上面，底下的表格照常点
            };

            // 一条 keyframe 曲线完成「淡入 → 停留 → 淡出」；同一 Storyboard 里不能有两条动画抢同一个 Opacity。
            var fade = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 0
            });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160)), Value = 1
            });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160) + Stay), Value = 1
            });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420) + Stay), Value = 0
            });
            Storyboard.SetTarget(fade, card);
            Storyboard.SetTargetProperty(fade, "Opacity");

            // 根 Grid 是「标题栏 / 内容 / 状态栏」三行，直接 Add 会落进第 0 行（标题栏）。
            // 套一层跨全部行列表的透明层，提示才真正贴在整个窗口的右下角。
            var overlay = new Grid { Name = HostName, IsHitTestVisible = false };
            if (panel is Grid grid)
            {
                Grid.SetRow(overlay, 0);
                Grid.SetRowSpan(overlay, Math.Max(1, grid.RowDefinitions.Count));
                Grid.SetColumn(overlay, 0);
                Grid.SetColumnSpan(overlay, Math.Max(1, grid.ColumnDefinitions.Count));
            }
            overlay.Children.Add(card);

            var sb = new Storyboard();
            sb.Children.Add(fade);
            sb.Completed += (_, __) => panel.Children.Remove(overlay);

            panel.Children.Add(overlay);
            sb.Begin();
        }

        private static Brush Brush(string key) =>
            Application.Current.Resources.TryGetValue(key, out object v) && v is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }
}