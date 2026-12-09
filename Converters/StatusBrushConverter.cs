using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace TNYERP.Converters
{
    /// <summary>
    /// 工单状态 → 颜色。parameter="fg" 取文字色，否则取底色。
    /// </summary>
    public class StatusBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            string status = value as string ?? string.Empty;
            bool foreground = (parameter as string) == "fg";

            Color bg, fg;
            switch (status)
            {
                case "印前":
                case "待确认":
                    bg = Color.FromArgb(255, 234, 243, 251); fg = Color.FromArgb(255, 31, 111, 178); break;
                case "已作废":
                    bg = Color.FromArgb(255, 240, 240, 240); fg = Color.FromArgb(255, 122, 128, 136); break;
                case "印中":
                    bg = Color.FromArgb(255, 255, 242, 228); fg = Color.FromArgb(255, 217, 132, 35); break;
                case "印后":
                    bg = Color.FromArgb(255, 240, 245, 232); fg = Color.FromArgb(255, 91, 140, 42); break;
                case "待取件":
                    bg = Color.FromArgb(255, 253, 235, 234); fg = Color.FromArgb(255, 201, 59, 54); break;
                case "已完成":
                case "已转工单":
                case "充足":
                case "已结":
                case "已结清":
                case "启用":
                case "已入库":
                case "已回货":
                case "已结算":
                case "在职":
                    bg = Color.FromArgb(255, 233, 246, 240); fg = Color.FromArgb(255, 46, 158, 107); break;
                case "临期":
                case "偏低":
                case "部分已收":
                case "沉睡":
                case "停用":
                case "待审":
                case "部分入库":
                case "待发出":
                    bg = Color.FromArgb(255, 255, 242, 228); fg = Color.FromArgb(255, 217, 132, 35); break;
                case "逾期":
                case "缺货":
                case "未收款":
                case "已驳回":
                case "已取消":
                    bg = Color.FromArgb(255, 253, 235, 234); fg = Color.FromArgb(255, 201, 59, 54); break;
                case "高价值":
                case "正常":
                case "已下单":
                case "已发出":
                    bg = Color.FromArgb(255, 234, 243, 251); fg = Color.FromArgb(255, 31, 111, 178); break;
                default:
                    // 阶段名改过（字典里自定义了名称）时按阶段序号配色，别一律变灰
                    switch (TNYERP.Services.StageFlow.IndexOf(status))
                    {
                        case 0: bg = Color.FromArgb(255, 234, 243, 251); fg = Color.FromArgb(255, 31, 111, 178); break;
                        case 1: bg = Color.FromArgb(255, 255, 242, 228); fg = Color.FromArgb(255, 217, 132, 35); break;
                        case 2: bg = Color.FromArgb(255, 240, 245, 232); fg = Color.FromArgb(255, 91, 140, 42); break;
                        case 3: bg = Color.FromArgb(255, 253, 235, 234); fg = Color.FromArgb(255, 201, 59, 54); break;
                        case 4: bg = Color.FromArgb(255, 233, 246, 240); fg = Color.FromArgb(255, 46, 158, 107); break;
                        default:
                            bg = Color.FromArgb(255, 240, 243, 246); fg = Color.FromArgb(255, 74, 108, 134); break;
                    }
                    break;
            }

            return new SolidColorBrush(foreground ? fg : bg);
        }

        /// <summary>单向绑定用：反向转换不参与任何 UI 回写，原样返回即可。</summary>
        public object ConvertBack(object value, Type targetType, object parameter, string language) => value;
    }
}
