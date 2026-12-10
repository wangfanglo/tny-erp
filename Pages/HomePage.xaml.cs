using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.ObjectModel;
using System.Linq;
using TNYERP.Controls;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Pages
{
    public sealed partial class HomePage : Page
    {
        public HomePage()
        {
            this.InitializeComponent();

            // 待办 / 今日排产左右分栏，比例记忆
            PaneSplitter.AttachColumns(HomeSplitGrid, "home-todo-board", 0.56, 0, 1, 420, 340);

            var live = Orders.Where(o => !o.IsVoided).ToList();
            var active = live.Count(o => !Services.StageFlow.IsFinished(o.Status));
            var overdue = SampleData.Board.Count(c => c.IsOverdue && !Services.StageFlow.IsFinished(c.Stage));
            LoadText.Text = $"在制 {active} 单 · 逾期 {overdue} 单";

            HeaderDate.Text = DateTime.Now.ToString("yyyy年M月d日") + " · 数据截至 " + DateTime.Now.ToString("HH:mm");
            RefreshMetrics();
        }

        private void RefreshMetrics()
        {
            var live = Orders.Where(o => !o.IsVoided).ToList();
            int total = live.Count;
            int rush = live.Count(o => o.RushFee > 0 && !Services.StageFlow.IsFinished(o.Status));
            int producing = live.Count(o => !Services.StageFlow.IsFinished(o.Status) && !string.Equals((o.Status ?? "").Trim(), Services.StageFlow.Pickup, StringComparison.OrdinalIgnoreCase));
            int pickup = live.Count(o => string.Equals((o.Status ?? "").Trim(), Services.StageFlow.Pickup, StringComparison.OrdinalIgnoreCase));
            decimal paid = live.Sum(o => o.Paid);

            KpiOrders.Text = total.ToString("N0");
            KpiOrdersHint.Text = "共 " + total + " 单";
            KpiProduction.Text = producing.ToString("N0");
            KpiProductionHint.Text = "其中加急 " + rush + " 单";
            KpiPickup.Text = pickup.ToString("N0");
            KpiPickupHint.Text = Services.StageFlow.Pickup + " " + pickup + " 单";
            KpiRevenue.Text = "¥" + paid.ToString("N2");
            KpiRevenueHint.Text = "累计已收";
        }

        public ObservableCollection<ProductionStage> Stages => SampleData.Stages;

        public ObservableCollection<JobOrder> Orders => SampleData.Orders;

        private void OnOpenJobs(object sender, RoutedEventArgs e)
        {
            App.MainWindowRef?.GoTo("jobs");
        }

        private void OnOpenBoard(object sender, RoutedEventArgs e)
        {
            App.MainWindowRef?.GoTo("board");
        }

        private void OnKpiTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string tag)
                App.MainWindowRef?.GoTo(tag);
        }

        }
}
