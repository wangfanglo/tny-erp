using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;
using TNYERP.Data;

namespace TNYERP.Pages
{
    public sealed partial class BoardPage : Page
    {
        private BoardCard _dragCard;
        private bool _overdueOnly;
        private bool _showArchivedDone;   // 已完成泳道是否展开「更早的已完成单」
        private int _archivedDone;        // 当前被折叠的已完成单张数

        public BoardPage()
        {
            this.InitializeComponent();

            ColPending = new ObservableCollection<BoardCard>();
            ColPrinting = new ObservableCollection<BoardCard>();
            ColPost = new ObservableCollection<BoardCard>();
            ColPickup = new ObservableCollection<BoardCard>();
            ColDone = new ObservableCollection<BoardCard>();

            RebuildBoard();

            Loaded += OnBoardLoaded;
            Unloaded += OnBoardUnloaded;

            TNYERP.Services.Perm.Attach(this, new System.Collections.Generic.Dictionary<string, string>
            {
                { "推进一步 →", "board.advance" }
            });
        }

        private void OnBoardLoaded(object sender, RoutedEventArgs e)
        {
            SampleData.BoardChanged -= OnBoardChanged;
            SampleData.BoardChanged += OnBoardChanged;
            RebuildBoard();
        }

        private void OnBoardUnloaded(object sender, RoutedEventArgs e) =>
            SampleData.BoardChanged -= OnBoardChanged;

        private void OnBoardChanged() => RebuildBoard();

        public ObservableCollection<BoardCard> ColPending { get; }
        public ObservableCollection<BoardCard> ColPrinting { get; }
        public ObservableCollection<BoardCard> ColPost { get; }
        public ObservableCollection<BoardCard> ColPickup { get; }
        public ObservableCollection<BoardCard> ColDone { get; }

        private void RebuildBoard()
        {
            ApplyStageNames();
            var stages = TNYERP.Services.StageFlow.Stages();
            FillLane(ColPending, stages[0]);
            FillLane(ColPrinting, stages[1]);
            FillLane(ColPost, stages[2]);
            FillLane(ColPickup, stages[3]);
            FillLane(ColDone, stages[4]);
            RefreshCounts();
        }

        /// <summary>泳道标题和拖放识别用的 Tag 都取自基础字典「状态及工序」，改名后看板立即跟着变。</summary>
        private void ApplyStageNames()
        {
            var stages = TNYERP.Services.StageFlow.Stages();
            var lanes = new (Border Lane, TextBlock Title)[] { (Lane1, LaneTitle1), (Lane2, LaneTitle2), (Lane3, LaneTitle3), (Lane4, LaneTitle4), (Lane5, LaneTitle5) };
            for (int i = 0; i < lanes.Length && i < stages.Count; i++)
            {
                lanes[i].Lane.Tag = stages[i];
                lanes[i].Title.Text = stages[i];
            }
        }

        private void FillLane(ObservableCollection<BoardCard> lane, string stage)
        {
            lane.Clear();
            var cards = SampleData.Board.Where(c => c.Stage == stage && (!_overdueOnly || c.IsOverdue)).ToList();

            // 「已完成」泳道会越积越多：近 N 天结单的常显，更早的收成一行折叠，
            // 老数据没有 done_at 也一并折叠（点折叠行能全部展开，不会丢单）。
            if (stage == TNYERP.Services.StageFlow.Last)
            {
                TNYERP.Services.DoneArchive.Split(cards, c => c.DoneAt, DateTime.Today,
                    out var recent, out var older);
                _archivedDone = older.Count;
                foreach (var card in _showArchivedDone ? cards : recent) lane.Add(card);
                UpdateArchivedToggle();
                return;
            }

            foreach (var card in cards) lane.Add(card);
        }

        /// <summary>折叠行：只在「已完成」泳道、且确实有更早的单时出现。</summary>
        private void UpdateArchivedToggle()
        {
            if (ArchivedToggle == null) return;
            if (_archivedDone <= 0)
            {
                ArchivedToggle.Visibility = Visibility.Collapsed;
                return;
            }

            ArchivedToggle.Visibility = Visibility.Visible;
            ArchivedToggle.Content = _showArchivedDone
                ? "收起更早的已完成单（" + _archivedDone + " 张）"
                : "另有 " + _archivedDone + " 张更早的已完成单 · 展开";
        }

        private void OnToggleArchived(object sender, RoutedEventArgs e)
        {
            _showArchivedDone = !_showArchivedDone;
            RebuildBoard();
        }

        private void OnOverdueFilterChanged(object sender, RoutedEventArgs e)
        {
            _overdueOnly = OverdueOnlyToggle.IsChecked == true;
            RebuildBoard();
        }

        /// <summary>拿起卡片：记住被拖的是哪一张，同时把单号放进数据包（支持拖到外部程序）。</summary>
        private void OnCardDragStarting(UIElement sender, DragStartingEventArgs args)
        {
            var card = (sender as FrameworkElement)?.DataContext as BoardCard;
            _dragCard = card;
            Diag("DragStarting " + (card?.No ?? "null"));
            if (card != null)
            {
                args.Data.SetText(card.No);
                args.Data.RequestedOperation = DataPackageOperation.Move;
            }
        }

        /// <summary>悬停在泳道上方：接受移动。</summary>
        private void OnLaneDragOver(object sender, DragEventArgs e)
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.Caption = "改到这里";
            Diag("DragOver " + ((sender as FrameworkElement)?.Tag as string));
        }

        /// <summary>投放到泳道：把卡片从原泳道搬到目标泳道并改写工序状态。</summary>
        private void OnLaneDrop(object sender, DragEventArgs e)
        {
            var target = (sender as FrameworkElement)?.Tag as string;
            var card = _dragCard;
            _dragCard = null;
            Diag("Drop target=" + target + " card=" + (card?.No ?? "null"));

            if (card == null || string.IsNullOrEmpty(target) || card.Stage == target)
            {
                return;
            }

            var from = LaneOf(card.Stage);
            var to = LaneOf(target);
            if (from == null || to == null) return;

            from.Remove(card);
            card.Stage = target;
            to.Add(card);
            RefreshCounts();
            SyncOrder(card);
            TNYERP.Services.Audit.Log("看板", "调整工序", card.No, "改到 " + target);
        }

        /// <summary>卡片右下角「推进一步」：按 印前 → 印中 → 印后 → 待取件 → 已完成 前进一格。</summary>
        private void OnNextStage(object sender, RoutedEventArgs e)
        {
            var card = (sender as FrameworkElement)?.DataContext as BoardCard;
            if (card == null) return;
            // 模板里的按钮在虚拟化后可能没被 Gate 扫到，这里再兜一层：无权限直接不动
            if (!TNYERP.Services.Perm.Can("board.advance")) return;

            string next = TNYERP.Services.StageFlow.Next(card.Stage);
            if (string.IsNullOrEmpty(next)) return; // 已完成不再前进

            var from = LaneOf(card.Stage);
            var to = LaneOf(next);
            if (from == null || to == null) return;

            from.Remove(card);
            card.Stage = next;
            to.Add(card);
            RefreshCounts();
            SyncOrder(card);
            TNYERP.Services.Audit.Log("看板", "推进工序", card.No, "→ " + next);
            Diag("Next " + card.No + " -> " + next);

            // 到了最后一段（已完成）就把按钮收起来，避免点了没反应
            if (next == TNYERP.Services.StageFlow.Last && sender is Button b)
            {
                b.Visibility = Visibility.Collapsed;
            }
        }

        private ObservableCollection<BoardCard> LaneOf(string stage)
        {
            switch (TNYERP.Services.StageFlow.IndexOf(stage))
            {
                case 0: return ColPending;
                case 1: return ColPrinting;
                case 2: return ColPost;
                case 3: return ColPickup;
                case 4: return ColDone;
                default: return null;
            }
        }

        /// <summary>看板推进工序后写回工单表（同一内存集合，工单页/工作台会看到新状态）。</summary>
        private static void SyncOrder(BoardCard card)
        {
            var order = SampleData.Orders.FirstOrDefault(o => o.No == card.No);
            if (order == null || order.Status == card.Stage) return;

            string old = order.Status;
            // 状态和结单时间一起走：进「已完成」记 done_at，退回前面阶段清掉
            order.SetStage(card.Stage, DateTime.Now);
            card.DoneAt = order.DoneAt;
            Diag("Order " + order.No + " " + old + " -> " + order.Status);

            // 状态立即写穿，重启后看板 / 工单状态不倒退
            TnyerpDb.UpdateOrderHeader(order);

            // 通知已打开的工单页：状态变了，重算列表
            SampleData.RaiseOrdersChanged();
        }

        private void RefreshCounts()
        {
            CountPending.Text = ColPending.Count.ToString();
            CountPrinting.Text = ColPrinting.Count.ToString();
            CountPost.Text = ColPost.Count.ToString();
            CountPickup.Text = ColPickup.Count.ToString();
            // 已完成显示「可见 / 合计」，被折叠的张数一眼能看到，不至于以为单丢了
            CountDone.Text = _archivedDone > 0 && !_showArchivedDone
                ? ColDone.Count + " / " + (ColDone.Count + _archivedDone)
                : ColDone.Count.ToString();
            var overdue = SampleData.Board.Count(c => c.IsOverdue && c.Stage != TNYERP.Services.StageFlow.Last);
            OverdueOnlyToggle.Content = "只看逾期 " + overdue;
        }

        /// <summary>拖拽链路是纯 GUI 行为，用文件日志定位「哪一步没触发」。</summary>
        private static void Diag(string msg)
        {
            try
            {
                System.IO.File.AppendAllText(
                    TNYERP.Services.AppPaths.LogPath("board.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff ") + msg + Environment.NewLine);
            }
            catch { }
        }
    }
}
