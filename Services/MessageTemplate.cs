using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>把模板里的中文变量替换成当前单据数据。</summary>
    public static class MessageTemplate
    {
        public static string Pickup(JobOrder o)
        {
            string text = AppConfig.Template.PickupMessage ?? "";
            return text
                .Replace("{客户}", o.Customer ?? "")
                .Replace("｛客户｝", o.Customer ?? "")
                .Replace("{项目}", o.ItemText ?? "")
                .Replace("｛项目｝", o.ItemText ?? "")
                .Replace("{单号}", o.No ?? "")
                .Replace("｛单号｝", o.No ?? "")
                .Replace("{地址}", AppConfig.Template.ShopLine ?? "")
                .Replace("｛地址｝", AppConfig.Template.ShopLine ?? "")
                .Replace("{保留天数}", AppConfig.Shop.PickupDays.ToString())
                .Replace("｛保留天数｝", AppConfig.Shop.PickupDays.ToString());
        }
    }
}
