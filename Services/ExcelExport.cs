using System;
using System.Data;
using System.IO;
using MiniExcelLibs;

namespace TNYERP.Services
{
    /// <summary>
    /// Excel 报表导出：统一走 MiniExcel，输出真正的 .xlsx（不是 CSV 改后缀）。
    /// 列顺序由 DataTable 决定，金额列可保持 decimal，Excel 里能直接求和。
    /// </summary>
    public static class ExcelExport
    {
        public static string Dir => Export.Dir;

        public static DataTable NewTable(params (string Header, Type Type)[] columns)
        {
            var table = new DataTable();
            foreach (var c in columns) table.Columns.Add(c.Header, c.Type ?? typeof(string));
            return table;
        }

        public static void AddRow(DataTable table, params object[] values)
        {
            var row = table.NewRow();
            for (int i = 0; i < values.Length && i < table.Columns.Count; i++)
                row[i] = values[i] ?? DBNull.Value;
            table.Rows.Add(row);
        }

        /// <summary>落盘到 桌面\TNYERP导出，返回完整路径。</summary>
        public static string Save(string baseName, DataTable table, string sheetName = "数据")
        {
            Directory.CreateDirectory(Dir);
            string safe = string.Join("_", (baseName ?? "导出").Split(Path.GetInvalidFileNameChars()));
            string file = Path.Combine(Dir,
                safe + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xlsx");

            MiniExcel.SaveAs(file, table, printHeader: true, sheetName: sheetName);
            return file;
        }

        /// <summary>按调用方选好的路径写 xlsx（FileSavePicker 等场景）。</summary>
        public static void SaveTo(string file, DataTable table, string sheetName = "数据")
        {
            MiniExcel.SaveAs(file, table, printHeader: true, sheetName: sheetName);
        }

        public static string SizeText(string file)
        {
            try
            {
                long len = new FileInfo(file).Length;
                return len >= 1024 * 1024
                    ? (len / 1024.0 / 1024.0).ToString("0.0") + " MB"
                    : Math.Max(1, len / 1024).ToString() + " KB";
            }
            catch { return string.Empty; }
        }
    }
}
