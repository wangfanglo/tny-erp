using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 送货单：A5（148×210mm @150dpi = 874×1240），带客户签收栏。
    /// 明细超过一页容量时自动分页：每页重复抬头与表头、右上角标「第 x / y 页」，
    /// 合计、备注、签收栏只出现在最后一页；P1 12 行、后续页 14 行、末页再留一行合计。
    /// 与小票同样走 GDI+，不引排版库；PNG 落盘后可打印或发给客户。
    /// </summary>
    public static class DeliveryNote
    {
        private const int W = 874;          // 148mm @150dpi
        private const int H = 1240;         // 210mm @150dpi
        private const int M = 56;           // 页边距
        private const int CW = W - M * 2;   // 内容宽 762
        private const int RowH = 46;        // 明细行高
        private const int HeadH = 36;       // 表头高
        private const int Bottom = 930;     // 明细可画到的下限（备注/签收栏之上）

        private static readonly Color Brand = Color.FromArgb(0x1F, 0x6F, 0xB2);
        private static readonly Color Ink = Color.FromArgb(0x16, 0x32, 0x4A);
        private static readonly Color Ink2 = Color.FromArgb(0x4A, 0x6C, 0x86);
        private static readonly Color Ink3 = Color.FromArgb(0x7A, 0x98, 0xB2);
        private static readonly Color Line = Color.FromArgb(0xDC, 0xE7, 0xF1);
        private static readonly Color HeadBg = Color.FromArgb(0xF7, 0xFA, 0xFD);

        private static Font F(float size, FontStyle style = FontStyle.Regular)
            => new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);

        /// <summary>渲染一单的所有页，返回落盘的 PNG 路径列表（单页时文件名不带页码后缀）。</summary>
        public static List<string> Render(JobOrder o)
        {
            string dir = Export.Dir;
            string stamp = DateTime.Now.ToString("HHmmss");
            var rows = BuildRows(o);
            var pages = Paginate(rows);
            int total = pages.Count;

            var files = new List<string>();
            for (int i = 0; i < pages.Count; i++)
            {
                string file = Path.Combine(dir,
                    total == 1
                        ? "送货单_" + o.No + "_" + stamp + ".png"
                        : "送货单_" + o.No + "_" + stamp + "_p" + (i + 1) + ".png");
                DrawPage(o, pages[i], i, total, file);
                files.Add(file);
            }
            return files;
        }

        /// <summary>按页容量切分：首页表头靠下（12 行上限）、续页更紧（14 行），末页要留出合计行。</summary>
        private static List<List<DR>> Paginate(List<DR> rows)
        {
            var pages = new List<List<DR>>();
            int idx = 0;
            while (idx < rows.Count)
            {
                int tableTop = pages.Count == 0 ? 340 : 246;   // 表头画完之后的第一行 y
                int cap = (Bottom - tableTop) / RowH;          // 首页 12、续页 14
                int remaining = rows.Count - idx;
                int take;
                if (remaining > cap) take = cap;               // 后面还有 → 排满
                else if (remaining < cap) take = remaining;    // 末页 → 合计行放得下
                else take = cap - 1;                           // 刚好排满 → 留一行到末页配合计
                pages.Add(rows.GetRange(idx, take));
                idx += take;
            }
            if (pages.Count == 0) pages.Add(new List<DR>());
            return pages;
        }

        private static void DrawPage(JobOrder o, List<DR> rows, int pageIndex, int totalPages, string file)
        {
            using var bmp = new Bitmap(W, H);
            using var g = Graphics.FromImage(bmp);
            DrawContent(g, o, rows, pageIndex, totalPages);
            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }

        /// <summary>页数（供打印机分页用；与 PNG 渲染同一套分页规则）。</summary>
        public static int PageCount(JobOrder o) => Paginate(BuildRows(o)).Count;

        /// <summary>把第 pageIndex 页（0 起）画到任意 Graphics —— 打印与预览共用同一份绘制代码。</summary>
        internal static void PaintPage(Graphics g, JobOrder o, int pageIndex)
        {
            var pages = Paginate(BuildRows(o));
            int idx = Math.Max(0, Math.Min(pageIndex, pages.Count - 1));
            DrawContent(g, o, pages[idx], idx, pages.Count);
        }

        internal static int PageWidth => W;
        internal static int PageHeight => H;

        private static void DrawContent(Graphics g, JobOrder o, List<DR> rows, int pageIndex, int totalPages)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.White);

            bool first = pageIndex == 0;
            bool last = pageIndex == totalPages - 1;

            int y = DrawHeader(g, o, pageIndex, totalPages);
            y = DrawTableHeader(g, y);

            int[] cw = { 250, 300, 90, 122 };
            int[] cx = { M, M + 250, M + 550, M + 640 };

            using (var pen = new Pen(Line, 1))
            using (var fb = F(11))
            using (var fbb = F(11, FontStyle.Bold))
            {
                foreach (var r in rows)
                {
                    g.DrawRectangle(pen, M, y, CW, RowH);
                    Draw(g, r.Item, cx[0] + 12, y + 14, fb, Ink);
                    Draw(g, r.Spec, cx[1] + 12, y + 14, fb, Ink);
                    Draw(g, r.Qty, cx[2] + 12, y + 14, fb, Ink);
                    Draw(g, r.Amount, W - M - 12, y + 14, fbb, Ink, right: true);
                    y += RowH;
                }
            }

            if (last)
            {
                // ── 合计行（只在末页，浅底强调）
                using (var b = new SolidBrush(HeadBg)) g.FillRectangle(b, M, y, CW, RowH);
                using (var pen = new Pen(Line, 1)) g.DrawRectangle(pen, M, y, CW, RowH);
                using (var f = F(12, FontStyle.Bold))
                {
                    Draw(g, "合计（大写）", M + 12, y + 12, f, Ink3);
                    Draw(g, CnUpper(o.Amount), M + 118, y + 12, f, Ink);
                    Draw(g, "¥" + o.Amount.ToString("N2"), W - M - 12, y + 12, F(14, FontStyle.Bold), Brand, right: true);
                }
                y += RowH;

                // 预留空白明细行：填到备注区之上，像真实单据那样整页可手写
                using (var pen = new Pen(Line, 1))
                {
                    for (int i = 0; y + RowH <= Bottom; i++)
                    {
                        g.DrawRectangle(pen, M, y, CW, RowH);
                        y += RowH;
                    }
                }

                // 备注与签收栏贴页底：备注锚在分隔线上，避免明细少时中间留一大块空白
                int sigTop = H - 84 - 24 - 118;
                int sepY = sigTop - 84;
                using (var pen = new Pen(Line, 1)) g.DrawLine(pen, M, Math.Max(y, sepY), W - M, Math.Max(y, sepY));
                using (var f = F(9.5f))
                {
                    Draw(g, AppConfig.Template.DeliveryTerms, M, sepY + 22, f, Ink3);
                    Draw(g, "付款方式：" + o.PayStatus + "    未收金额：" + o.DueText, M, sepY + 44, f, Ink3);
                }

                DrawSignature(g);
            }
            else
            {
                // ── 非末页：明细到此为止，底部提示转下页
                using (var pen = new Pen(Line, 1)) g.DrawLine(pen, M, Bottom, W - M, Bottom);
                using (var f = F(9.5f))
                {
                    Draw(g, "本页明细未完 · 续见第 " + (pageIndex + 2) + " 页（共 " + totalPages + " 页）",
                        M, Bottom + 22, f, Ink2);
                    Draw(g, "小计接续至末页", W - M, Bottom + 22, f, Ink3, right: true);
                }
            }

            DrawFooter(g, pageIndex, totalPages);
        }

        /// <summary>抬头：首页放完整标题 + 四组客户信息；续页压缩成一行，但保留单号与页码。</summary>
        private static int DrawHeader(Graphics g, JobOrder o, int pageIndex, int totalPages)
        {
            int y = M;

            using (var f = F(21, FontStyle.Bold)) Draw(g, AppConfig.Template.ShopName, M, y, f, Ink);
            using (var f = F(9.5f))
            {
                Draw(g, AppConfig.Template.ShopLine, W - M, y + 4, f, Ink3, right: true);
                Draw(g, "送货单 No. " + o.No + "    第 " + (pageIndex + 1) + " / " + totalPages + " 页",
                    W - M, y + 24, f, Ink3, right: true);
            }
            y += 48;

            using (var pen = new Pen(Brand, 2.2f)) g.DrawLine(pen, M, y, W - M, y);
            y += 26;

            if (pageIndex == 0)
            {
                // 右上角二维码：内容就是工单号，扫码枪直接扫进工单搜索框。
                using (var qf = F(7.5f)) Draw(g, "扫码查单", W - M, y - 20, qf, Ink3, right: true);
                using (var qr = OrderQr.Render(o.No, 58)) g.DrawImage(qr, W - M - 58, y - 4, 58, 58);
            }

            if (pageIndex == 0)
            {
                using (var f = F(24, FontStyle.Bold)) Draw(g, "送  货  单", W / 2, y, f, Ink, center: true);
                y += 58;

                int lx = M, rx = M + 402;
                y = Pair(g, "客户", o.Customer, lx, y);
                PairRight(g, "数量", o.SummaryQtyText, rx, y - 26);
                y = Pair(g, "工单号", o.No, lx, y);
                PairRight(g, "交期", o.Delivery, rx, y - 26);
                y = Pair(g, "项目", o.IsMulti ? o.Item + "（" + o.LineCount + " 项）" : o.Item, lx, y);
                PairRight(g, "业务员", o.Owner, rx, y - 26);
                y = Pair(g, "规格", o.Spec, lx, y);
                PairRight(g, "单据日期", DateTime.Now.ToString("yyyy-MM-dd"), rx, y - 26);
                y += 12;
            }
            else
            {
                using (var f = F(19, FontStyle.Bold)) Draw(g, "送  货  单（续页）", W / 2, y, f, Ink, center: true);
                y += 46;

                using (var f = F(11))
                using (var f2 = F(9.5f))
                {
                    Draw(g, "客户", M, y + 2, f2, Ink3);
                    Draw(g, o.Customer, M + 48, y, f, Ink);
                    Draw(g, "工单号", M + 232, y + 2, f2, Ink3);
                    Draw(g, o.No, M + 288, y, f, Ink);
                    Draw(g, "项目", M + 480, y + 2, f2, Ink3);
                    Draw(g, o.IsMulti ? o.Item + "（" + o.LineCount + " 项）" : o.Item, M + 524, y, f, Ink);
                }
                y += 26;
                y += 10;
            }

            return y;
        }

        private static int DrawTableHeader(Graphics g, int y)
        {
            int[] cx = { M, M + 250, M + 550, M + 640 };

            using (var b = new SolidBrush(HeadBg)) g.FillRectangle(b, M, y, CW, HeadH);
            using (var pen = new Pen(Line, 1)) g.DrawRectangle(pen, M, y, CW, HeadH);
            using (var f = F(10.5f, FontStyle.Bold))
            {
                Draw(g, "项目", cx[0] + 12, y + 10, f, Ink);
                Draw(g, "规格 / 工艺", cx[1] + 12, y + 10, f, Ink);
                Draw(g, "数量", cx[2] + 12, y + 10, f, Ink);
                Draw(g, "金额", cx[3] + 12, y + 10, f, Ink);
            }
            return y + HeadH;
        }

        private static void DrawSignature(Graphics g)
        {
            // 签收栏贴页底，符合真实单据的签字位置
            int y = H - 84 - 24 - 118;
            using (var pen = new Pen(Line, 1)) g.DrawRectangle(pen, M, y, CW, 118);
            using (var f = F(11))
            {
                Draw(g, "客户签收（签字 / 盖章）：", M + 18, y + 18, f, Ink);
                Draw(g, "日期：", M + 470, y + 18, f, Ink);
                Draw(g, "____________________________", M + 490, y + 16, f, Ink3);
                using var pen2 = new Pen(Line, 1);
                g.DrawLine(pen2, M + 18, y + 66, M + 400, y + 66);
                using (var f2 = F(9)) Draw(g, "送货人：", M + 18, y + 78, f2, Ink3);
                using (var f2 = F(9)) Draw(g, "客户联系电话：", M + 470, y + 78, f2, Ink3);
            }
        }

        private static void DrawFooter(Graphics g, int pageIndex, int totalPages)
        {
            using (var pen = new Pen(Brand, 1.4f)) g.DrawLine(pen, M, H - 84, W - M, H - 84);
            using (var f = F(9))
            {
                Draw(g, AppConfig.Template.DeliveryFooter, M, H - 66, f, Ink3);
                Draw(g, "第 " + (pageIndex + 1) + " / " + totalPages + " 页 · 打印时间 "
                        + DateTime.Now.ToString("yyyy-MM-dd HH:mm"), W - M, H - 66, f, Ink3, right: true);
            }
        }

        private sealed class DR
        {
            public string Item, Spec, Qty, Amount;
        }

        /// <summary>明细来源：有 Lines 就逐行，没有就退回单行（老数据/单项目工单照样能打）。</summary>
        private static List<DR> BuildRows(JobOrder o)
        {
            var list = new List<DR>();
            if (o.Lines != null && o.Lines.Count > 0)
            {
                foreach (var l in o.Lines)
                    list.Add(new DR { Item = l.Item, Spec = l.Spec, Qty = l.QtyText, Amount = l.AmountText });
            }
            else
            {
                list.Add(new DR { Item = o.Item, Spec = o.Spec, Qty = o.QtyText, Amount = o.AmountText });
            }
            return list;
        }

        /// <summary>金额大写（送货单惯例），只处理到分。</summary>
        public static string CnUpper(decimal v)
        {
            string[] d1 = { "零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖" };
            string[] unit = { "", "拾", "佰", "仟", "万", "拾", "佰", "仟", "亿" };
            string[] small = { "角", "分" };

            long yuan = (long)Math.Floor(v);
            int jiao = (int)Math.Floor((v - yuan) * 10);
            int fen = (int)Math.Round((v - yuan) * 100) % 10;

            var sb = new System.Text.StringBuilder();
            string s = yuan.ToString();
            bool zero = false;
            for (int i = 0; i < s.Length; i++)
            {
                int d = s[i] - '0';
                int pos = s.Length - i - 1;
                if (d == 0)
                {
                    zero = true;
                    if (pos == 4) sb.Append("万");
                }
                else
                {
                    if (zero && sb.Length > 0) sb.Append("零");
                    zero = false;
                    sb.Append(d1[d]).Append(unit[pos]);
                }
            }
            sb.Append("元");
            if (jiao == 0 && fen == 0) sb.Append("整");
            else
            {
                if (jiao > 0) sb.Append(d1[jiao]).Append(small[0]);
                if (fen > 0) sb.Append(d1[fen]).Append(small[1]);
            }
            return sb.ToString();
        }

        // ── 绘制小工具
        private static void Draw(Graphics g, string s, int x, int y, Font f, Color c, bool right = false, bool center = false)
        {
            using var brush = new SolidBrush(c);
            if (!right && !center)
            {
                g.DrawString(s, f, brush, x, y);
                return;
            }
            var fmt = new StringFormat();
            fmt.Alignment = right ? StringAlignment.Far : StringAlignment.Center;
            fmt.Trimming = StringTrimming.EllipsisCharacter;
            fmt.FormatFlags = StringFormatFlags.NoWrap;
            var rect = new RectangleF(right ? x - 300 : x - 200, y, right ? 300 : 400, f.GetHeight(g) + 6);
            g.DrawString(s, f, brush, rect, fmt);
        }

        private static int Pair(Graphics g, string label, string value, int x, int y)
        {
            using (var f = F(9.5f)) Draw(g, label, x, y + 2, f, Ink3);
            using (var f = F(11)) Draw(g, value ?? "—", x + 72, y, f, Ink);
            return y + 26;
        }

        private static void PairRight(Graphics g, string label, string value, int x, int y)
        {
            using (var f = F(9.5f)) Draw(g, label, x, y + 2, f, Ink3);
            using (var f = F(11)) Draw(g, value ?? "—", x + 72, y, f, Ink);
        }
    }
}
