using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNYERP.Services;
using WinUI.TableView;

namespace TNYERP.Controls
{
    /// <summary>
    /// 通用表格导出：按当前 TableView 的可见列、当前 ItemsSource 直接生成 xlsx。
    /// 列顺序、表头、筛选结果都与屏幕上一致；模板列取 OperationContentBinding 的属性路径。
    /// </summary>
    public static class TableExcel
    {
        public sealed class Result
        {
            public string File;
            public int Rows;
        }

        public static Result Save(TableView table, string baseName)
        {
            if (table == null) throw new InvalidOperationException("表格未就绪");
            if (table.ItemsSource == null) throw new InvalidOperationException("当前没有可导出的数据");

            var visible = new List<(string Header, string Path)>();
            foreach (var col in table.Columns)
            {
                if (col.Visibility != Visibility.Visible) continue;
                string path = ReadString(col, "ClipboardContentBindingPropertyPath");
                if (string.IsNullOrWhiteSpace(path)) path = ReadString(col, "OperationContentBindingPropertyPath");
                if (string.IsNullOrWhiteSpace(path)) path = ReadString(col, "PropertyPath");
                if (string.IsNullOrWhiteSpace(path)) path = ReadString(col, "SortMemberPath");
                if (string.IsNullOrWhiteSpace(path))
                {
                    object binding = ReadObject(col, "Binding");
                    if (binding != null) path = ReadString(binding, "Path");
                }
                if (string.IsNullOrWhiteSpace(path)) continue;
                string header = col.Header?.ToString() ?? path;
                visible.Add((header, path));
            }
            if (visible.Count == 0) throw new InvalidOperationException("没有可导出的可见列");

            var rows = new List<object>();
            if (table.ItemsSource is System.Collections.IEnumerable source)
                foreach (var row in source) rows.Add(row);
            var types = new Type[visible.Count];
            for (int c = 0; c < visible.Count; c++)
            {
                types[c] = typeof(string);
                foreach (var row in rows)
                {
                    object v = GetPath(row, visible[c].Path);
                    if (v == null) continue;
                    Type t = v.GetType();
                    if (t == typeof(decimal) || t == typeof(double) || t == typeof(float)
                        || t == typeof(int) || t == typeof(long) || t == typeof(short))
                        types[c] = typeof(decimal);
                    else
                        types[c] = typeof(string);
                    break;
                }
            }

            var dt = new DataTable();
            foreach (var c in visible) dt.Columns.Add(c.Header, types[visible.IndexOf(c)]);

            foreach (var row in rows)
            {
                var dr = dt.NewRow();
                for (int c = 0; c < visible.Count; c++)
                {
                    object v = GetPath(row, visible[c].Path);
                    if (v == null) { dr[c] = DBNull.Value; continue; }
                    if (types[c] == typeof(decimal))
                        dr[c] = Convert.ToDecimal(v, System.Globalization.CultureInfo.InvariantCulture);
                    else
                        dr[c] = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
                }
                dt.Rows.Add(dr);
            }

            return new Result { File = ExcelExport.Save(baseName, dt, baseName), Rows = rows.Count };
        }

        public static async System.Threading.Tasks.Task ExportAsync(
            FrameworkElement owner, TableView table, string baseName, string auditModule)
        {
            try
            {
                var r = Save(table, baseName);
                Audit.Log(auditModule, "导出 Excel", baseName,
                    "共 " + r.Rows + " 条 · " + System.IO.Path.GetFileName(r.File));

                var dialog = new ContentDialog
                {
                    Title = "已导出 " + r.Rows + " 条",
                    Content = "文件位置：\n" + r.File + "\n" + ExcelExport.SizeText(r.File),
                    PrimaryButtonText = "打开所在文件夹",
                    CloseButtonText = "知道了",
                    XamlRoot = owner.XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + r.File + "\"");
            }
            catch (Exception ex)
            {
                await new ContentDialog
                {
                    Title = "导出失败",
                    Content = ex.Message,
                    CloseButtonText = "知道了",
                    XamlRoot = owner.XamlRoot
                }.ShowAsync();
            }
        }

        private static object ReadObject(object target, string property)
        {
            if (target == null) return null;
            var prop = target.GetType().GetProperty(property,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            return prop?.GetValue(target);
        }

        private static string ReadString(object target, string property)
        {
            object value = ReadObject(target, property);
            return value == null ? null : value.ToString();
        }

        private static object GetPath(object row, string path)
        {
            object current = row;
            foreach (string part in path.Split('.'))
            {
                if (current == null) return null;
                var prop = current.GetType().GetProperty(part,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (prop == null) return null;
                current = prop.GetValue(current);
            }
            return current;
        }
    }
}
