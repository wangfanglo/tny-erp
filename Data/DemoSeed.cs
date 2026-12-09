using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// v0.9.40 演示数据「模拟开单」：不手写金额，所有单据都按开单页同一套流程生成——
    /// 明细先组 OrderLineV2（计价方式 / 单位 / 尺寸 / 单价 / 最低单价），
    /// 再用 ToJobLine() 交给现行计价引擎算钱，然后用 SaveOrder 落库（头 + 明细 + 应收一个事务），
    /// 定金写收款流水，最后记客户累计消费、进看板。报价转工单走 ConvertQuote，和页面点「转为工单」同一把锁。
    ///
    /// 触发方式：TNYERP.exe --seed-demo（清空业务表后重新生成一批）。
    /// </summary>
    public static class DemoSeed
    {
        private static string At(int daysAgo, int hour, int minute) =>
            OrderText.StoreDateTime(DateTime.Today.AddDays(-daysAgo).AddHours(hour).AddMinutes(minute));

        private static string Stage(int index) => StageFlow.Stages()[index];

        private static string Due(int daysAhead, int hour, int minute) =>
            OrderText.StoreDateTime(DateTime.Today.AddDays(daysAhead).AddHours(hour).AddMinutes(minute));

        // ───────────── 明细构造：三种计价方式各一个入口 ─────────────

        private static OrderLineV2 Count(string item, string spec, int qty, string unit, decimal price,
            decimal minPrice = 0m, string requirement = "", string note = "")
        {
            var l = new OrderLineV2
            {
                Item = item,
                Spec = spec,
                Mode = "数量",
                Rule = "count",
                Unit = unit,
                PieceUnit = unit,
                Qty = qty,
                Price = price,
                MinPrice = minPrice,
                Requisition = requirement,
                LineNote = note
            };
            l.CapturePreset();
            return l;
        }

        private static OrderLineV2 Area(string item, string spec, int pieces, decimal widthCm, decimal heightCm,
            decimal pricePerM2, decimal minPrice = 0m, string requirement = "", string note = "")
        {
            var l = new OrderLineV2
            {
                Item = item,
                Spec = spec,
                Mode = "面积",
                Rule = "custom_area",
                Unit = "㎡",
                PieceUnit = "张",
                Qty = pieces,
                WidthCm = widthCm,
                HeightCm = heightCm,
                Price = pricePerM2,
                MinPrice = minPrice,
                Requisition = requirement,
                LineNote = note
            };
            l.CapturePreset();
            return l;
        }

        private static OrderLineV2 Length(string item, string spec, int count, decimal lengthCm,
            decimal pricePerM, string requirement = "", string note = "")
        {
            var l = new OrderLineV2
            {
                Item = item,
                Spec = spec,
                Mode = "长度",
                Rule = "actual_length",
                Unit = "米",
                PieceUnit = "条",
                Qty = count,
                LengthCm = lengthCm,
                Price = pricePerM,
                Requisition = requirement,
                LineNote = note
            };
            l.CapturePreset();
            return l;
        }

        // ───────────── 开单：和开单页同一套落库顺序 ─────────────

        private static int _openSeq;

        private static JobOrder Open(string customer, string status, string delivery, string owner,
            decimal paid, decimal discount, string note, bool rush, params OrderLineV2[] lines)
        {
            var profile = SampleData.Customers.FirstOrDefault(c => c.Name == customer);
            decimal amount = Math.Max(0m, lines.Sum(l => l.Amount) - discount);
            string no = QuoteFlow.NextJobNo();
            if (no.Length == 0) throw new InvalidOperationException("工单号规则没配置，取不到新单号。");

            var o = new JobOrder
            {
                No = no,
                Customer = customer,
                Contact = profile?.Contact ?? "",
                Phone = profile?.Phone ?? "",
                Item = lines[0].Item,
                Spec = OrderText.BuildOrderDescription(lines),
                Qty = Math.Max(1, lines[0].Qty),
                Unit = lines[0].BillableUnit,
                Amount = amount,
                Paid = Math.Min(paid, amount),
                Status = status,
                Delivery = delivery,
                Owner = owner,
                Store = "总店",
                Pickup = profile?.Settlement == "内部" ? "自取" : "到店自取",
                Settlement = string.IsNullOrWhiteSpace(profile?.Settlement) ? "现结" : profile.Settlement,
                Note = note,
                CreatedAt = At(Math.Max(0, 9 - _openSeq), 9, 10 + _openSeq),
                Discount = discount,
                RushFee = 0m,
                IsRush = rush
            };
            _openSeq++;
            // 已完成单补结单时间：看板「已完成」泳道按 done_at 判近期，不补会全被折叠
            if (StageFlow.IsFinished(status)) o.DoneAt = At(1, 16, 20);
            foreach (var l in lines) o.Lines.Add(l.ToJobLine());

            TnyerpDb.SaveOrder(o);
            if (o.Paid > 0m)
                TnyerpDb.LogPayment(o.No, o.Paid, "开单预收", "模拟开单预收（" + o.Settlement + "）");
            SampleData.Orders.Insert(0, o);
            SampleData.RecordCustomerOrder(o.Customer, o.Amount);
            return o;
        }

        private static void QuoteOut(string customer, string owner, string status, int validDays,
            string note, params OrderLineV2[] lines)
        {
            var profile = SampleData.Customers.FirstOrDefault(c => c.Name == customer);
            string no = QuoteFlow.NextQuoteNo();
            var q = new Quote
            {
                No = no,
                Customer = customer,
                Contact = profile?.Contact ?? "",
                Phone = profile?.Phone ?? "",
                Item = lines[0].Item,
                Spec = OrderText.BuildOrderDescription(lines),
                Qty = Math.Max(1, lines[0].Qty),
                Unit = lines[0].BillableUnit,
                Amount = Math.Max(0m, lines.Sum(l => l.Amount)),
                Status = status,
                CreatedAt = At(1, 10, 20),
                ValidUntil = OrderText.StoreDate(DateTime.Today.AddDays(validDays)),
                Owner = owner,
                Note = note,
                Store = "总店",
                Pickup = "到店自取",
                Settlement = string.IsNullOrWhiteSpace(profile?.Settlement) ? "现结" : profile.Settlement,
                Delivery = Due(3, 17, 0)
            };
            foreach (var l in lines) q.Lines.Add(l.ToJobLine());
            TnyerpDb.SaveQuote(q);
            SampleData.Quotes.Insert(0, q);
        }

        private static void Outsource(JobOrder job, string item, string vendor, int qty, string unit, decimal unitPrice,
            string expected, string status, int sentDaysAgo, int returnedDaysAgo, int settledDaysAgo, string note)
        {
            var x = OutsourceFlow.Create(job, vendor, qty, unit, unitPrice, expected, note);
            x.Item = item;
            if (sentDaysAgo >= 0) x.SentAt = At(sentDaysAgo, 10, 30).Substring(5);
            if (returnedDaysAgo >= 0) x.ReturnedAt = At(returnedDaysAgo, 16, 10).Substring(5);
            if (settledDaysAgo >= 0) x.SettledAt = At(settledDaysAgo, 17, 40).Substring(5);
            x.Status = status;
            TnyerpDb.UpsertOutsource(x);
            SampleData.Outsources.Insert(0, x);

            if (status == "已结算")
            {
                var payable = new LedgerItem
                {
                    Date = DateTime.Today.AddDays(-settledDaysAgo).ToString("MM-dd"),
                    No = x.No,
                    Partner = vendor,
                    Direction = "应付",
                    Amount = x.Amount,
                    Balance = x.Amount,
                    Due = "现结",
                    Status = "正常"
                };
                TnyerpDb.UpdateReceivable(payable);
                SampleData.Payables.Insert(0, payable);
            }
        }

        /// <summary>清空 → 按现行算法重新录一批（工单 10 张、报价 5 张、外协 5 张）。</summary>
        public static string Run()
        {
            TnyerpDb.WipeBusiness();
            // 清库后客户档案 / 字典要从库里重新读一遍：SampleData 静态构造时库已空，
            // 不重读会导致开单取不到客户联系人、结算方式退回「现结」。
            SampleData.ReloadFromDb();

            // ① 老城茶楼换季菜单：封面 + 内页 + 胶装，印中，已收 2,000（沉睡客户被唤醒）
            var o1 = Open("老城茶楼", Stage(1), Due(4, 17, 0), "张伟", 2000m, 0m,
                "换季菜单 150 本，封面过哑膜，内页菜品图重新排版", false,
                Count("封面打印", "250g 哑粉 + 哑膜 A4", 150, "张", 2.60m),
                Count("彩色复印", "A4 双面 157g 铜版纸", 1800, "张", 1.20m),
                Count("胶装", "40P 以内 A4", 150, "本", 12.00m, 8m, "书脊打胶，封面过哑膜"));

            // ② 城东小学期末试卷：黑白 + 骑马钉 + 包装袋，印后
            var o2 = Open("城东小学", Stage(2), Due(1, 9, 0), "李敏", 0m, 60m,
                "按班级分装，封套标注年级与人数", false,
                Count("黑白打印", "A4 双面 70g 双胶 210×297", 6000, "张", 0.12m),
                Count("骑马钉", "24P 以内 A3 折页", 400, "本", 4.50m),
                Count("包装纸袋", "250g 四色 220×300×90", 400, "个", 0.60m, 0m, "印校名与班级栏"));

            // ③ 恒美装饰画册：封面 + 内页 + 胶装 + 烫金，待取件，已收 3,000
            var o3 = Open("恒美装饰", Stage(3), Due(0, 18, 0), "张伟", 3000m, 50m,
                "封面烫金 logo，内页 128g 铜版，客户自提", false,
                Count("封面打印", "157g 铜版 + 哑膜 A4", 600, "张", 1.20m),
                Count("彩色复印", "A4 单面 128 铜版纸", 3000, "张", 0.45m),
                Count("胶装", "40P 以内 A4", 150, "本", 12.00m, 8m),
                Count("烫金", "A4 单色", 150, "张", 3.20m, 0m, "logo 居中 6×6cm"));

            // ④ 湘江源项目部施工图：A1 面积 + 装订，印中，预付 50%
            var o4 = Open("湘江源项目部", Stage(1), Due(3, 14, 0), "张伟", 0m, 0m,
                "A1 折叠成 A4，按图纸顺序装订，附图纸目录", false,
                Area("工程图纸", "A1 白图 80g 绘图纸", 40, 59.4m, 84.1m, 12.00m, 8m, "折成 A4 手风琴折"),
                Count("骑马钉", "24P 以内 A3 折页", 40, "本", 4.50m));

            // ⑤ 育才幼儿园奖状：已完成，现结
            var o5 = Open("育才幼儿园", StageFlow.Last, Due(-1, 15, 0), "李敏", 400m, 0m,
                "奖状 200 张，按班级分 6 捆", false,
                Count("彩色复印", "A4 单面 128 铜版纸", 200, "张", 2.00m, 0m, "边框套红，留落款位"));

            // ⑥ 妍彩图文自用名片：印前
            var o6 = Open("妍彩图文·自用", StageFlow.First, Due(1, 12, 0), "李敏", 36m, 0m,
                "店内自用，双面覆哑膜", false,
                Count("名片", "90×54 300g 覆膜", 2, "盒", 18.00m));

            // ⑦ 人社局宣传折页：三折页 + 设计，印后，加急，已收 500
            var o7 = Open("炎陵县人社局", Stage(2), Due(0, 16, 0), "李敏", 500m, 0m,
                "三折页，先出 2 份样张送审，通过后整批开印", true,
                Count("彩色复印", "A4 单面 80g 双胶 三折页", 2000, "张", 0.85m, 0m, "压痕三道，折成 1/3"),
                Count("设计排版", "A4 单页", 2, "页", 30.00m, 0m, "按局里模板改版"));

            // ⑧ 恒美装饰门头喷绘：面积计价，印前
            var o8 = Open("恒美装饰", StageFlow.First, Due(2, 9, 0), "张伟", 0m, 0m,
                "门头 6m×1.2m，四角打扣眼，含上门安装", false,
                Area("喷绘", "加厚布 户外", 1, 120m, 600m, 25.00m, 10m, "四角打扣眼，包边"),
                Count("设计排版", "A4 单页", 1, "页", 30.00m));

            // ⑨ 城东小学条幅：长度计价，已完成
            var o9 = Open("城东小学", StageFlow.Last, Due(-2, 11, 0), "张伟", 160m, 0m,
                "8 米两条，缝筒配木棍", false,
                Length("条幅制作", "70cm 宽 写真布 热转印", 2, 800m, 10.00m, "缝筒配木杆"));
            // 演示归档：这张 12 天前就结单了，看板「已完成」泳道默认折叠它，点折叠行才展开
            o9.DoneAt = At(12, 11, 40);
            TnyerpDb.UpdateOrderHeader(o9);

            // ⑩ 报价：步步高超市促销吊旗（待确认，后面走转工单）
            QuoteOut("步步高超市", "李敏", "待确认", 7, "600×420 双面，含悬挂绳",
                Area("喷绘", "普通布 双面", 200, 42m, 60m, 15.00m, 6m, "四角打孔穿绳"),
                Count("同城配送", "市区 ≤10km", 1, "次", 35.00m));
            QuoteOut("城东小学", "李敏", "待确认", 10, "期末卷，含答题卡与分装",
                Count("黑白打印", "A4 双面 70g 双胶", 6000, "张", 0.12m),
                Count("骑马钉", "24P 以内 A3 折页", 400, "本", 4.50m),
                Count("包装纸袋", "250g 四色 220×300×90", 400, "个", 0.60m));
            QuoteOut("恒美装饰", "张伟", "待确认", 7, "门店海报 600×900，户外料",
                Area("喷绘", "普通布 户外", 20, 60m, 90m, 20.00m, 6m, "四周留白 3cm"));
            QuoteOut("育才幼儿园", "李敏", "已失效", -2, "奖状报价已过有效期，需重新核价",
                Count("彩色复印", "A4 单面 128 铜版纸", 200, "张", 2.00m));
            QuoteOut("炎陵县人社局", "李敏", "待确认", 12, "会议手册，80 本，封面过哑膜",
                Count("封面打印", "250g 哑粉 + 哑膜 A4", 80, "张", 2.60m),
                Count("彩色复印", "A4 单面 80g 双胶", 1200, "张", 0.45m),
                Count("胶装", "40P 以内 A4", 80, "本", 12.00m, 8m));

            // ⑪ 报价转工单：和页面「转为工单」同一个事务与并发锁
            var q = SampleData.Quotes.First(x => x.Customer == "步步高超市");
            var job = QuoteFlow.ToJob(q, 300m);
            TnyerpDb.ConvertQuote(q, job, 300m, OrderText.StoreDateTime(DateTime.Today.AddHours(10).AddMinutes(40)));
            SampleData.Orders.Insert(0, job);
            SampleData.RecordCustomerOrder(job.Customer, job.Amount);

            // ⑫ 外协：烫金已结算、胶装已回货、骑马钉已发出（逾期）、覆膜已发出、配送待发出
            Outsource(o3, "画册封面烫金", "鑫源烫金（外协）", 150, "张", 3.20m, Due(-2, 17, 0).Substring(5, 5),
                "已结算", 4, 3, 1, "封面 logo 烫金，A4 单色");
            Outsource(o1, "菜单封面胶装", "恒美装订厂（外协）", 150, "本", 9.00m, Due(-1, 18, 0).Substring(5, 5),
                "已回货", 3, 1, -1, "胶装 150 本，书脊过胶");
            Outsource(o2, "期末试卷骑马钉", "恒美装订厂（外协）", 400, "本", 3.00m, Due(-1, 12, 0).Substring(5, 5),
                "已发出", 2, -1, -1, "骑马钉 400 本，按班分 12 捆");
            Outsource(o3, "画册封面覆膜", "长荣覆膜（外协）", 600, "张", 0.50m, Due(1, 12, 0).Substring(5, 5),
                "已发出", 1, -1, -1, "封面覆哑膜 600 张");
            Outsource(o7, "宣传折页配送", "湘江源配送（外协）", 1, "次", 35.00m, Due(0, 15, 0).Substring(5, 5),
                "待发出", -1, -1, -1, "送人社局 3 楼办公室");

            // 种子直接落库，内存集合里的应收 / 应付要重读一次才和库对上（收银、财务页读内存）
            SampleData.ReloadFromDb();
            SampleData.RaiseOrdersChanged();
            SampleData.RaiseQuotesChanged();
            SampleData.RaiseOutsourcesChanged();

            Audit.Log("系统", "模拟开单", "演示数据",
                "清空业务表后重新生成：工单 " + SampleData.Orders.Count + " 张、报价 " + SampleData.Quotes.Count
                + " 张、外协 " + SampleData.Outsources.Count + " 张");

            return "工单 " + SampleData.Orders.Count + " 张 · 报价 " + SampleData.Quotes.Count
                   + " 张 · 外协 " + SampleData.Outsources.Count + " 张 · 应收 "
                   + SampleData.Receivables.Count(r => r.Direction == "应收") + " 笔";
        }
    }
}