using System.Collections.Generic;
using System.Data;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 外协导出：按「明细行」铺开成一张表，一行一条明细。
    /// 财务对账要看每一行怎么算的（件数、尺寸、计费量、单价、行金额），
    /// 直接导列表只有「期末试卷 等 2 项」这种摘要，等于没导。
    /// </summary>
    public static class OutsourceExport
    {
        public static DataTable Build(IEnumerable<OutsourceOrder> orders)
        {
            var table = ExcelExport.NewTable(
                ("外协单号", typeof(string)), ("关联工单", typeof(string)), ("客户", typeof(string)),
                ("外协厂", typeof(string)), ("状态", typeof(string)),
                ("行号", typeof(string)), ("项目", typeof(string)), ("规格", typeof(string)),
                ("算费方式", typeof(string)), ("件数", typeof(int)), ("实物单位", typeof(string)),
                ("长边cm", typeof(decimal)), ("短边cm", typeof(decimal)),
                ("计费量", typeof(decimal)), ("计费单位", typeof(string)),
                ("外协单价", typeof(decimal)), ("行金额", typeof(decimal)),
                ("预计回货", typeof(string)), ("发出", typeof(string)), ("回货", typeof(string)),
                ("单头备注", typeof(string)), ("行备注", typeof(string)));

            foreach (var o in orders ?? Enumerable.Empty<OutsourceOrder>())
            {
                var lines = LinesOf(o);
                foreach (var line in lines)
                {
                    ExcelExport.AddRow(table, o.No, o.JobNo, o.Customer, o.Vendor, o.Status,
                        line.LineIndex > 0 ? line.LineIndex.ToString() : "", line.Item, line.Spec,
                        line.Mode, line.PieceQty, line.PieceUnit,
                        line.LenCm, line.WidCm, line.BillQty, line.BillUnit,
                        line.UnitPrice, line.Amount,
                        o.ExpectedAt, o.SentAt, o.ReturnedAt, o.Note, line.Note);
                }
            }

            return table;
        }

        /// <summary>明细行数：没有明细的老单按单头兜一条，别导出空行。</summary>
        public static int RowCountOf(IEnumerable<OutsourceOrder> orders) =>
            (orders ?? Enumerable.Empty<OutsourceOrder>()).Sum(o => LinesOf(o).Count);

        private static List<OutsourceLine> LinesOf(OutsourceOrder o)
        {
            if (o.Lines != null && o.Lines.Count > 0) return o.Lines;
            return new List<OutsourceLine>
            {
                new()
                {
                    LineIndex = 1, Item = o.Item, Mode = "数量", PieceQty = o.Qty,
                    PieceUnit = o.Unit, BillQty = o.Qty, BillUnit = o.Unit, UnitPrice = o.UnitPrice
                }
            };
        }
    }
}