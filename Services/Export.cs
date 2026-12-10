using System;
using System.IO;
using System.Text;

namespace TNYERP.Services
{
    /// <summary>
    /// 导出落盘小工具：把业务记录追加进 桌面\TNYERP导出 下的 CSV（UTF-8 带 BOM，Excel 双击不乱码）。
    /// 后续接数据库时，这里的 Append 换成写审计表即可，调用方不用改。
    /// </summary>
    public static class Export
    {
        public static string Dir
        {
            get
            {
                string d = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TNYERP导出");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>追加一行；文件不存在时先写表头。返回文件完整路径。</summary>
        public static string AppendCsv(string fileName, string header, params string[] fields)
        {
            string file = Path.Combine(Dir, fileName);
            bool isNew = !File.Exists(file);

            var sb = new StringBuilder();
            if (isNew) sb.AppendLine(header);
            sb.AppendLine(Row(fields));

            File.AppendAllText(file, sb.ToString(), new UTF8Encoding(true));
            return file;
        }

        private static string Q(string v)
        {
            v ??= string.Empty;
            if (v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>把字段批量转义后用逗号拼起来，省得每处都自己调 Quote。</summary>
        public static string Row(params string[] fields)
        {
            var parts = new string[fields.Length];
            for (int i = 0; i < fields.Length; i++) parts[i] = Q(fields[i]);
            return string.Join(",", parts);
        }
    }
}
