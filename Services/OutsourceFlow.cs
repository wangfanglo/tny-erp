using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 外协单号与创建。单号 WX-yymm-xxxx，和外协页面/工单保持同一套演示编号规则。
    /// v0.9.59 起外协单是「单头 + 明细行」：一张单只挂一张工单，但可以带这张单的多行明细。
    /// </summary>
    public static class OutsourceFlow
    {
        public static string NextNo() => NumberingRules.NextNo("outsource");

        /// <summary>老签名保留：给种子数据和「只有一个数」的旧调用用，内部包成一条明细。</summary>
        public static OutsourceOrder Create(JobOrder job, string vendor,
            int qty, string unit, decimal unitPrice, string expectedAt, string note)
        {
            string pieceUnit = string.IsNullOrWhiteSpace(unit) ? "件" : unit.Trim();
            int pieces = qty > 0 ? qty : 1;
            var line = new OutsourceLine
            {
                LineIndex = 1,
                Item = job?.Item ?? "",
                Mode = OutsourceBilling.Count,
                PieceQty = pieces,
                PieceUnit = pieceUnit,
                BillQty = pieces,
                BillUnit = pieceUnit,
                UnitPrice = unitPrice
            };
            return Create(job, vendor, new List<OutsourceLine> { line }, expectedAt, note);
        }

        /// <summary>多行外协：一次把这张工单的若干明细行交给同一个外协厂。</summary>
        public static OutsourceOrder Create(JobOrder job, string vendor,
            IEnumerable<OutsourceLine> lines, string expectedAt, string note)
        {
            var list = (lines ?? Enumerable.Empty<OutsourceLine>())
                .Where(x => x != null)
                .Select(Normalize)
                .ToList();
            if (list.Count == 0) list.Add(Normalize(new OutsourceLine { PieceQty = 1, PieceUnit = "件" }));

            // 兜底给号：调用方没带行号（比如无明细工单临时造的一行）就按顺序补，
            // 免得 line_index 落 0——库里虽然会把 0 改成序号，但内存对象和 SentPieces 的比对会先错。
            for (int i = 0; i < list.Count; i++)
                if (list[i].LineIndex <= 0) list[i].LineIndex = i + 1;

            string firstItem = list[0].Item;
            if (string.IsNullOrWhiteSpace(firstItem)) firstItem = job?.Item ?? "";

            var order = new OutsourceOrder
            {
                No = NextNo(),
                JobNo = job?.No ?? "",
                Customer = job?.Customer ?? "",
                Item = firstItem,
                Vendor = vendor ?? "",
                // 单头这几个字段是首行镜像 / 汇总，只为老列表与老库里没迁移的行兜底；
                // 金额一律按明细合计（OutsourceOrder.Amount 已改成 TotalAmount）。
                Qty = list.Sum(x => x.PieceQty),
                Unit = list[0].PieceUnit,
                UnitPrice = list.Count == 1 ? list[0].UnitPrice : 0m,
                ExpectedAt = expectedAt ?? "",
                Status = "待发出",
                Owner = CurrentOwner(),
                CreatedAt = DateTime.Now.ToString("MM-dd HH:mm"),
                Note = note ?? "",
                Lines = list
            };
            foreach (var line in order.Lines) line.OutNo = order.No;
            return order;
        }

        /// <summary>明细必须带出计费量：老数据 / 手工凑的行没算过就按当前算法补上。</summary>
        public static OutsourceLine Normalize(OutsourceLine line)
        {
            if (line.BillQty <= 0 || string.IsNullOrWhiteSpace(line.BillUnit))
                OutsourceBilling.Recalc(line);
            return line;
        }

        public static string CurrentOwner()
        {
            var employee = AppConfig.Employees.FirstOrDefault(e => e.Active && e.Role == Perm.RoleName);
            return employee?.Name ?? "系统";
        }
    }
}