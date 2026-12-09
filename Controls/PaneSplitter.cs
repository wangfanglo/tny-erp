using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using TNYERP.Services;

namespace TNYERP.Controls
{
    public enum PaneDirection
    {
        Columns,   // 左右分栏：竖分隔条，拖动改列宽
        Rows       // 上下分栏：横分隔条，拖动改行高
    }

    /// <summary>
    /// 全系统通用的分栏边界。只负责两段式 Grid：
    /// 左右分栏改两个 * 列的占比，上下分栏改两个 * 行的占比；
    /// 松手后按 id 写 PaneLayout，下次打开恢复；双击恢复默认比例。
    /// </summary>
    public static class PaneSplitter
    {
        public static PaneDragHandle AttachColumns(Grid host, string id, double defaultRatio,
            int firstIndex = 0, int secondIndex = 1, double minFirst = 320, double minSecond = 280,
            double? offset = null)
            => Attach(host, id, PaneDirection.Columns, defaultRatio, firstIndex, secondIndex, minFirst, minSecond, offset);

        public static PaneDragHandle AttachRows(Grid host, string id, double defaultRatio,
            int firstIndex = 0, int secondIndex = 1, double minFirst = 240, double minSecond = 180,
            double? offset = null)
            => Attach(host, id, PaneDirection.Rows, defaultRatio, firstIndex, secondIndex, minFirst, minSecond, offset);

        private static PaneDragHandle Attach(Grid host, string id, PaneDirection direction, double defaultRatio,
            int firstIndex, int secondIndex, double minFirst, double minSecond, double? offset)
        {
            if (host == null) return null;
            // 分栏空隙本身没有子元素，给宿主一个近透明背景，空隙里的按压才能冒泡到宿主
            if (host.Background == null)
                host.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(24, 255, 255, 255));
            // 线默认落在两栏空隙正中；行间距若由卡片 Margin 撑出（RowSpacing=0），由调用方显式给 offset
            double autoOffset = (direction == PaneDirection.Columns ? host.ColumnSpacing : host.RowSpacing) / 2;
            var handle = new PaneDragHandle(host, id, direction, defaultRatio, firstIndex, secondIndex,
                minFirst, minSecond, offset ?? autoOffset);
            return handle;
        }
    }

    /// <summary>分隔条本体：无握把，只有一条 1px 边界线；边界附近可直接拖，靠近或拖动时线加粗一档提示可拖。</summary>
    public sealed class PaneDragHandle : Grid
    {
        private const double HitSize = 16;        // 热区比 12px 空隙略宽，两侧各压 2px
        private const double HitTolerance = 12;   // 宿主级命中带：按在分隔线 ±12px 内也算拖
        private static readonly Windows.UI.Color LineColor = Windows.UI.Color.FromArgb(0xFF, 0xD8, 0xE3, 0xEE);
        private static readonly Windows.UI.Color HoverLineColor = Windows.UI.Color.FromArgb(0xFF, 0xC3, 0xD2, 0xE2);
        private static readonly Windows.UI.Color Clear = Windows.UI.Color.FromArgb(0, 255, 255, 255);

        private readonly Grid _host;
        private readonly string _id;
        private readonly PaneDirection _direction;
        private readonly int _firstIndex;
        private readonly int _secondIndex;
        private readonly double _defaultRatio;
        private readonly double _minFirst;
        private readonly double _minSecond;
        private readonly double _offset;
        private readonly Border _line;

        private bool _dragging;
        private double _startPointer;
        private double _startFirst;
        private double _startTotal;
        private long _lastPressAt;
        private Windows.Foundation.Point _lastPressPoint;

        public PaneDragHandle(Grid host, string id, PaneDirection direction, double defaultRatio,
            int firstIndex, int secondIndex, double minFirst, double minSecond, double offset = 0)
        {
            _host = host;
            _id = id;
            _direction = direction;
            _firstIndex = Math.Max(0, firstIndex);
            _secondIndex = Math.Max(_firstIndex + 1, secondIndex);
            _defaultRatio = Math.Max(0.15, Math.Min(0.85, defaultRatio));
            _minFirst = Math.Max(80, minFirst);
            _minSecond = Math.Max(80, minSecond);
            _offset = offset;

            Background = new SolidColorBrush(Clear);
            // 双击复位：鼠标路径走自己的按下计时判定，这里再开一条触摸/触控板通道
            IsDoubleTapEnabled = true;
            ProtectedCursor = InputSystemCursor.Create(direction == PaneDirection.Columns
                ? InputSystemCursorShape.SizeWestEast
                : InputSystemCursorShape.SizeNorthSouth);

            if (direction == PaneDirection.Columns)
            {
                Width = HitSize;
                HorizontalAlignment = HorizontalAlignment.Right;
                VerticalAlignment = VerticalAlignment.Stretch;
                Grid.SetColumn(this, _firstIndex);
                Grid.SetColumnSpan(this, 1);
                // 中心点 = 列边界 + offset（默认落在空隙正中）
                Margin = new Thickness(0, 0, -(_offset + HitSize / 2), 0);
            }
            else
            {
                Height = HitSize;
                HorizontalAlignment = HorizontalAlignment.Stretch;
                VerticalAlignment = VerticalAlignment.Bottom;
                Grid.SetRow(this, _firstIndex);
                Grid.SetRowSpan(this, 1);
                Margin = new Thickness(0, 0, 0, -(_offset + HitSize / 2));
            }

            _line = new Border
            {
                Background = new SolidColorBrush(LineColor),
                IsHitTestVisible = false
            };
            if (direction == PaneDirection.Columns)
            {
                _line.Width = 1;
                _line.HorizontalAlignment = HorizontalAlignment.Center;
                _line.VerticalAlignment = VerticalAlignment.Stretch;
            }
            else
            {
                _line.Height = 1;
                _line.HorizontalAlignment = HorizontalAlignment.Stretch;
                _line.VerticalAlignment = VerticalAlignment.Center;
            }
            Children.Add(_line);

            Canvas.SetZIndex(this, 1000);
            ToolTipService.SetToolTip(this, "拖动边界调整分栏 · 双击恢复默认比例");
            host.Children.Add(this);

            host.AddHandler(PointerMovedEvent, new PointerEventHandler(OnHostPointerMoved), true);
            host.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnHostPointerReleased), true);
            host.AddHandler(PointerPressedEvent, new PointerEventHandler(OnHostPointerPressed), true);

            PointerPressed += OnPressed;
            PointerMoved += OnMoved;
            PointerReleased += OnReleased;
            PointerCaptureLost += OnCaptureLost;
            DoubleTapped += OnDoubleTapped;
            PointerEntered += (s, e) => SetLineEmphasis(true);
            PointerExited += (s, e) => { if (!_dragging) SetLineEmphasis(false); };

            ApplyRatio(PaneLayout.Get(id, _defaultRatio));
        }

        /// <summary>靠近或拖动时把线加粗到 2px、颜色深一档；离开即回到 1px 浅线。</summary>
        private void SetLineEmphasis(bool on)
        {
            _line.Background = new SolidColorBrush(on ? HoverLineColor : LineColor);
            if (_direction == PaneDirection.Columns)
                _line.Width = on ? 2 : 1;
            else
                _line.Height = on ? 2 : 1;
        }

        private ColumnDefinition FirstColumn => _host.ColumnDefinitions.Count > _firstIndex
            ? _host.ColumnDefinitions[_firstIndex] : null;
        private ColumnDefinition SecondColumn => _host.ColumnDefinitions.Count > _secondIndex
            ? _host.ColumnDefinitions[_secondIndex] : null;
        private RowDefinition FirstRow => _host.RowDefinitions.Count > _firstIndex
            ? _host.RowDefinitions[_firstIndex] : null;
        private RowDefinition SecondRow => _host.RowDefinitions.Count > _secondIndex
            ? _host.RowDefinitions[_secondIndex] : null;

        private double FirstSize()
        {
            if (_direction == PaneDirection.Columns) return FirstColumn?.ActualWidth ?? 0;
            return FirstRow?.ActualHeight ?? 0;
        }

        private double SecondSize()
        {
            if (_direction == PaneDirection.Columns) return SecondColumn?.ActualWidth ?? 0;
            return SecondRow?.ActualHeight ?? 0;
        }

        private void ApplyRatio(double ratio)
        {
            ratio = Math.Max(0.15, Math.Min(0.85, ratio));
            if (_direction == PaneDirection.Columns)
            {
                if (FirstColumn == null || SecondColumn == null) return;
                FirstColumn.Width = new GridLength(ratio, GridUnitType.Star);
                SecondColumn.Width = new GridLength(1 - ratio, GridUnitType.Star);
            }
            else
            {
                if (FirstRow == null || SecondRow == null) return;
                FirstRow.Height = new GridLength(ratio, GridUnitType.Star);
                SecondRow.Height = new GridLength(1 - ratio, GridUnitType.Star);
            }
        }

        private double CurrentRatio()
        {
            double a = FirstSize();
            double b = SecondSize();
            return a + b > 0 ? a / (a + b) : _defaultRatio;
        }

        private void OnPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(_host);
            if (!point.Properties.IsLeftButtonPressed) return;
            BeginDrag(point.Position, e.Pointer);
            e.Handled = true;
        }

        private void BeginDrag(Windows.Foundation.Point position, Pointer pointer)
        {
            if (_dragging) return;
            _dragging = true;
            SetLineEmphasis(true);
            _startPointer = _direction == PaneDirection.Columns ? position.X : position.Y;
            _startFirst = FirstSize();
            _startTotal = Math.Max(1, FirstSize() + SecondSize());
            CapturePointer(pointer);
        }

        private double DividerPosition()
        {
            double spacing = _direction == PaneDirection.Columns ? _host.ColumnSpacing : _host.RowSpacing;
            double before = 0;
            if (_direction == PaneDirection.Columns)
            {
                for (int i = 0; i < _firstIndex; i++)
                    if (_host.ColumnDefinitions.Count > i) before += _host.ColumnDefinitions[i].ActualWidth + spacing;
                before += (FirstColumn?.ActualWidth ?? 0) + _offset;
            }
            else
            {
                for (int i = 0; i < _firstIndex; i++)
                    if (_host.RowDefinitions.Count > i) before += _host.RowDefinitions[i].ActualHeight + spacing;
                before += (FirstRow?.ActualHeight ?? 0) + _offset;
            }
            return before;
        }


        private void OnMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            UpdateDrag(e.GetCurrentPoint(_host).Position);
            e.Handled = true;
        }

        private void UpdateDrag(Windows.Foundation.Point position)
        {
            double current = _direction == PaneDirection.Columns ? position.X : position.Y;
            double desired = _startFirst + (current - _startPointer);
            double maxFirst = Math.Max(_minFirst, _startTotal - _minSecond);
            desired = Math.Max(_minFirst, Math.Min(maxFirst, desired));
            ApplyRatio(desired / _startTotal);
        }

        private void OnHostPointerMoved(object sender, PointerRoutedEventArgs e) => OnMoved(sender, e);

        private void OnHostPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(_host);
            if (!point.Properties.IsLeftButtonPressed) return;

            double divider = DividerPosition();
            double current = _direction == PaneDirection.Columns ? point.Position.X : point.Position.Y;
            if (Math.Abs(current - divider) > HitTolerance) return;

            // 双击 = 同一位置 500ms 内二次按下。先于拖动判定，避免第二下被当成拖动继续改比例
            if (TryHandleDoubleTap(point.Position))
            {
                CancelDrag(e.Pointer);
                e.Handled = true;
                return;
            }

            // 命中带即使被列表项盖住，只要按在分隔线附近，仍由父网格接管拖动
            BeginDrag(point.Position, e.Pointer);
            e.Handled = true;
        }

        /// <summary>同一位置 500ms 内二次按下记为双击；返回 true 表示已复位，调用方不要再起拖。</summary>
        private bool TryHandleDoubleTap(Windows.Foundation.Point position)
        {
            long now = Environment.TickCount64;
            bool isDouble = _lastPressAt > 0
                && now - _lastPressAt <= 500
                && Math.Abs(position.X - _lastPressPoint.X) <= 8
                && Math.Abs(position.Y - _lastPressPoint.Y) <= 8;

            _lastPressAt = isDouble ? 0 : now;
            _lastPressPoint = position;
            if (!isDouble) return false;

            ResetToDefault();
            return true;
        }

        private void CancelDrag(Pointer pointer)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleasePointerCapture(pointer);
            SetLineEmphasis(false);
        }

        /// <summary>恢复该分栏的默认比例，并把记忆值写回默认，下次打开也回到默认。</summary>
        private void ResetToDefault()
        {
            ApplyRatio(_defaultRatio);
            PaneLayout.Set(_id, _defaultRatio);
        }

        private void OnHostPointerReleased(object sender, PointerRoutedEventArgs e) => OnReleased(sender, e);

        private void OnReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            // 有些输入路径只在松手时给最终坐标，这里兜底再算一次
            UpdateDrag(e.GetCurrentPoint(_host).Position);
            _dragging = false;
            ReleasePointerCapture(e.Pointer);
            SetLineEmphasis(false);
            PaneLayout.Set(_id, CurrentRatio());
            e.Handled = true;
        }

        private void OnCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            SetLineEmphasis(false);
            PaneLayout.Set(_id, CurrentRatio());
        }

        private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            // 触摸/触控板路径：鼠标已在按下阶段处理，这里兜底再复位一次（幂等）
            ResetToDefault();
            e.Handled = true;
        }
    }
}
