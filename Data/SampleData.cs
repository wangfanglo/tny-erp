using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// v0.1 的内存示例数据。真实项目里这一层应换成 API/本地库的仓储实现，
    /// 界面只依赖 ObservableCollection 与属性名，替换时不用改 XAML。
    /// </summary>
    public static class SampleData
    {
        /// <summary>示例单据时间：相对今天生成，落库一律绝对日期（yyyy-MM-dd HH:mm）。</summary>
        private static string At(int daysAgo, int hour, int minute) =>
            OrderText.StoreDateTime(DateTime.Today.AddDays(-daysAgo).AddHours(hour).AddMinutes(minute));

        /// <summary>示例到期日：相对今天生成，只有日期（yyyy-MM-dd）。</summary>
        private static string On(int daysAgo) => OrderText.StoreDate(DateTime.Today.AddDays(-daysAgo));
        /// <summary>
        /// QW-P0-1a：启动时把工单 / 客户 / 应收从 SQLite 读回。
        /// 演示模式关闭且库为空时不保留任何业务种子；价目表作为基础配置仍保留。
        /// </summary>
        static SampleData()
        {
            try
            {
                TnyerpDb.Initialize();
                ItemCatalog.Normalize(Prices);
                TnyerpDb.EnsurePrices(Prices);
                if (AppConfig.Shop.DemoMode) TnyerpDb.EnsureContacts(SeedContacts());
                ProductTreeStore.SyncFromPrices(Prices);

                if (TnyerpDb.HasBusinessData())
                {
                    TnyerpDb.LoadAll(Orders, Customers, Receivables);
                    TnyerpDb.LoadBusiness(Quotes, Stock, Purchases, Outsources, Payables);
                    if (AppConfig.Shop.DemoMode && Customers.Count == 0) SeedEmptyCustomers();
                    RecalcTotalsFromLines();
                    RebuildBoardFromOrders();
                    RebuildStagesFromOrders();
                }
                else if (AppConfig.Shop.DemoMode)
                {
                    TnyerpDb.SaveSeed(Orders, Customers, Receivables, Quotes, Stock, Purchases,
                        Outsources, Payables);
                    RebuildBoardFromOrders();
                    RebuildStagesFromOrders();
                }
                else
                {
                    ClearAllBusiness();
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("初始化业务数据库", ex);
                ClearAllBusiness();
            }
        }

        /// <summary>
        /// 老演示单据的单头金额是按旧阶梯算法（TIER_FACTOR）写的，明细行按现行口径（计价量 × 单价、
        /// 最低单价兜底）重算后会跟单头对不上。启动时按「明细合计 − 优惠」把单头对齐一次，
        /// 有变化才写库，原值→新值记到 logs\recalc.log，随时能核对。
        /// </summary>
        private static void RecalcTotalsFromLines()
        {
            int orders = 0, quotes = 0;
            var log = new System.Text.StringBuilder();
            log.AppendLine("=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " 单头金额按明细重算 ===");

            foreach (var o in Orders)
            {
                if (o.IsVoided || o.Lines == null || o.Lines.Count == 0) continue;
                decimal net = Math.Max(0m, o.Lines.Sum(l => l.Amount) - o.Discount);
                if (Math.Abs(net - o.Amount) < 0.005m) continue;
                log.AppendLine("工单 " + o.No + "：" + o.Amount.ToString("N2") + " → " + net.ToString("N2")
                               + "（" + o.LineCount + " 行）");
                o.Amount = net;
                TnyerpDb.UpdateOrderAmount(o);
                orders++;
            }

            foreach (var q in Quotes)
            {
                if (q.Lines == null || q.Lines.Count == 0) continue;
                decimal net = Math.Max(0m, q.Lines.Sum(l => l.Amount) - q.Discount);
                if (Math.Abs(net - q.Amount) < 0.005m) continue;
                log.AppendLine("报价 " + q.No + "：" + q.Amount.ToString("N2") + " → " + net.ToString("N2")
                               + "（" + q.LineCount + " 行）");
                q.Amount = net;
                TnyerpDb.UpdateQuoteAmount(q.No, net);
                quotes++;
            }

            if (orders + quotes == 0) return;
            try
            {
                string dir = System.IO.Path.Combine(Services.AppPaths.RootDir, "logs");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "recalc.log"), log.ToString());
            }
            catch { /* 日志写不了不影响金额对齐 */ }
        }

        /// <summary>演示库已有其它业务数据但客户表为空时补种子，避免客户档案永远 0 家。</summary>
        private static void SeedEmptyCustomers()
        {
            foreach (var c in SeedCustomers())
            {
                try
                {
                    TnyerpDb.InsertCustomer(c);
                    Customers.Add(c);
                }
                catch (Exception ex)
                {
                    StorageAlert.Report("补种客户 " + c.Name, ex);
                }
            }
        }

        private static void ClearAllBusiness()        {
            Orders.Clear();
            Customers.Clear();
            Quotes.Clear();
            Board.Clear();
            Outsources.Clear();
            Stock.Clear();
            Purchases.Clear();
            Receivables.Clear();
            Payables.Clear();
            CurrentLines.Clear();
            Stages.Clear();
        }

        /// <summary>看板与「今日排产」都由工单状态派生，不另存一份假进度。</summary>
        private static void RebuildStagesFromOrders()
        {
            Stages.Clear();
            var active = Orders.Where(o => o.Status != Services.StageFlow.Last && !o.IsVoided).ToList();
            if (active.Count == 0) return;

            foreach (string stage in Services.StageFlow.Stages())
            {
                int done = active.Count(o => string.Equals(o.Status, stage, StringComparison.OrdinalIgnoreCase));
                if (done > 0) Stages.Add(new ProductionStage { Name = stage, Done = done, Total = active.Count });
            }
        }

        private static BoardCard CardFor(JobOrder o)
        {
            string item = o.IsMulti ? o.Item + " · " + o.LineCount + " 项" : o.Item + " " + o.Qty + " " + o.Unit;
            return new BoardCard
            {
                No = o.No,
                Customer = o.Customer,
                Item = item.Trim(),
                Stage = string.IsNullOrWhiteSpace(o.Status) ? "印前" : o.Status,
                Due = o.Delivery,
                Tag = o.RushFee > 0 ? "加急" : "",
                Owner = o.Owner,
                DoneAt = o.DoneAt
            };
        }

        private static void RebuildBoardFromOrders()
        {
            Board.Clear();
            // 作废单不占看板：原卡撤掉，单据仍留在工单列表里可查
            foreach (var o in Orders.Where(x => !x.IsVoided)) Board.Add(CardFor(o));
        }

        /// <summary>明细被改后让看板卡片跟着刷新（件数、项目摘要），不用重开页面。</summary>
        public static void RefreshBoard() => RebuildBoardFromOrders();

        /// <summary>
        /// 整批重建后从库里重新读一遍（v0.9.40 演示数据用）。
        /// 直接写入库的单据不会自动进内存集合，应收/应付尤其明显——重读一次账才和库对上。
        /// </summary>
        public static void ReloadFromDb()
        {
            Orders.Clear();
            Customers.Clear();
            Receivables.Clear();
            Quotes.Clear();
            Outsources.Clear();
            Payables.Clear();
            Board.Clear();
            TnyerpDb.LoadAll(Orders, Customers, Receivables);
            TnyerpDb.LoadBusiness(Quotes, Stock, Purchases, Outsources, Payables);
            RebuildBoardFromOrders();
            RebuildStagesFromOrders();
        }

        /// <summary>开单后更新客户累计消费与最近下单，按规则重算分级，写穿到 SQLite。</summary>
        public static void RecordCustomerOrder(string customer, decimal amount)
        {
            var c = Customers.FirstOrDefault(x => x.Name == customer);
            if (c == null) return;
            c.Spend += amount;
            c.LastOrder = DateTime.Now.ToString("yyyy-MM-dd");
            CustomerTier.Refresh(c);
            TnyerpDb.UpdateCustomer(c);
        }

        /// <summary>
        /// 整单修改时按差额调整客户累计消费：改单不能重记一笔（会翻倍），也不能不动（对不上账）。
        /// 传负数即回撤。
        /// </summary>
        public static void AdjustCustomerSpend(string customer, decimal delta)
        {
            if (Math.Abs(delta) < 0.005m) return;
            var c = Customers.FirstOrDefault(x => x.Name == customer);
            if (c == null) return;
            c.Spend = Math.Max(0m, c.Spend + delta);
            CustomerTier.Refresh(c);
            try { TnyerpDb.UpdateCustomer(c); }
            catch (Exception ex) { StorageAlert.Report("调整客户累计消费 " + customer, ex); }
        }

        /// <summary>工单数据变动（看板推进、收银确认收款）时触发，供已打开的工单页实时刷新。</summary>
        public static event System.Action OrdersChanged;

        public static void RaiseOrdersChanged()
        {
            RebuildStagesFromOrders();
            try { OrdersChanged?.Invoke(); } catch { /* 单个订阅者失败不影响其它 */ }
        }

        // ───────────── 作废 / 反作废 / 作废并重开（v0.9.39）─────────────

        /// <summary>
        /// 作废一张工单：状态记「已作废」、应收冲平、还没发出的外协一起取消、看板撤卡、
        /// 客户累计消费回撤。原单和明细都保留，随时可以反作废复活。
        /// 返回被一起取消的外协单张数。
        /// </summary>
        public static int VoidOrder(JobOrder o, string reason)
        {
            string block = Services.JobVoid.Block(o);
            if (block.Length > 0) throw new InvalidOperationException(block);

            Services.JobVoid.Void(o, reason, DateTime.Now);
            TnyerpDb.UpdateOrderHeader(o);
            TnyerpDb.VoidReceivable(o);

            int cancelled = TnyerpDb.CancelPendingOutsources(o.No);
            foreach (var x in Outsources.Where(x => x.JobNo == o.No && x.Status == "待发出"))
                x.Status = "已取消";
            if (cancelled > 0) RaiseOutsourcesChanged();

            AdjustCustomerSpend(o.Customer, -o.Amount);
            RebuildBoardFromOrders();
            RaiseOrdersChanged();
            return cancelled;
        }

        /// <summary>反作废：状态复原、应收按「金额 − 已收」重算、客户消费加回、看板重新上卡。</summary>
        public static void RestoreVoided(JobOrder o)
        {
            if (o == null || !o.IsVoided) return;
            Services.JobVoid.Restore(o);
            TnyerpDb.UpdateOrderHeader(o);
            TnyerpDb.RestoreReceivable(o);
            AdjustCustomerSpend(o.Customer, o.Amount);
            RebuildBoardFromOrders();
            RaiseOrdersChanged();
        }

        /// <summary>
        /// 作废并重开：取新单号 → 复制整单（含明细）→ 新单落库回印前 → 原单作废并写明去向。
        /// 已收款不复制：钱留在原单上冲平，新单从 0 起收，避免同一笔钱收两遍。
        /// </summary>
        public static JobOrder ReissueOrder(JobOrder src, string reason)
        {
            string block = Services.JobVoid.Block(src);
            if (block.Length > 0) throw new InvalidOperationException(block);

            string newNo = Services.NumberingRules.NextNo("job");
            if (string.IsNullOrWhiteSpace(newNo))
                throw new InvalidOperationException("工单号规则没配置，取不到新单号。");

            var draft = Services.JobVoid.Reissue(src, newNo, DateTime.Now, reason);
            TnyerpDb.SaveOrder(draft);
            Orders.Insert(0, draft);

            Services.JobVoid.Void(src, Services.JobVoid.ReissueNote(draft.No, reason), DateTime.Now);
            TnyerpDb.UpdateOrderHeader(src);
            TnyerpDb.VoidReceivable(src);
            TnyerpDb.CancelPendingOutsources(src.No);
            foreach (var x in Outsources.Where(x => x.JobNo == src.No && x.Status == "待发出"))
                x.Status = "已取消";

            // 客户累计消费不变：原单回撤、新单补上，同一笔生意只算一次
            RebuildBoardFromOrders();
            RaiseOrdersChanged();
            RaiseOutsourcesChanged();
            return draft;
        }

        /// <summary>多项目工单：金额不由手写，而是按明细行的计价结果汇总，保证「合计 = 各行之和」。</summary>
        private static JobOrder Multi(string no, string customer, string item, string spec, decimal paid,
            string status, string delivery, string owner, params JobLine[] lines)
        {
            var o = new JobOrder
            {
                No = no,
                Customer = customer,
                Item = item,
                Spec = spec,
                Paid = paid,
                Status = status,
                Delivery = delivery,
                Owner = owner
            };
            foreach (var l in lines) o.Lines.Add(l);
            o.Qty = o.Lines[0].Qty;
            o.Unit = o.Lines[0].Unit;
            decimal sum = 0m;
            foreach (var l in o.Lines) sum += l.Amount;
            o.Amount = sum;
            return o;
        }

        public static ObservableCollection<JobOrder> Orders { get; } = new()
        {            // 15 项明细的长单：专门用来验证送货单自动分页（P1 12 行 + P2 3 行 + 合计/签收）
            Multi("WO-2611-0188", "炎陵县教育局", "校本教材", "封面 / 内页 / 装订 / 配送 15 项", 1000.00m, "印中", "11-30 10:00", "张伟",
                new JobLine { Item = "封面", Spec = "250g 铜版 + 哑膜", Measure = "按张", Unit = "张", Faces = 1, Qty = 300, Price = 2.60m },
                new JobLine { Item = "内页", Spec = "80g 双胶 双面", Measure = "按印面", Unit = "面", Faces = 2, Qty = 4800, Price = 0.40m },
                new JobLine { Item = "扉页", Spec = "157g 哑粉 单面", Measure = "按张", Unit = "张", Faces = 1, Qty = 300, Price = 1.20m },
                new JobLine { Item = "目录", Spec = "80g 双胶 单面", Measure = "按张", Unit = "张", Faces = 1, Qty = 300, Price = 0.35m },
                new JobLine { Item = "插页", Spec = "128g 铜版 双面", Measure = "按印面", Unit = "面", Faces = 2, Qty = 600, Price = 0.65m },
                new JobLine { Item = "封底", Spec = "250g 铜版 + 哑膜", Measure = "按张", Unit = "张", Faces = 1, Qty = 300, Price = 2.60m },
                new JobLine { Item = "胶装", Spec = "胶装 40P 以内", Measure = "按本", Unit = "本", Faces = 1, Qty = 150, Price = 12.00m, MinCharge = 300m },
                new JobLine { Item = "裁切", Spec = "A4 → A5 成品", Measure = "按本", Unit = "本", Faces = 1, Qty = 150, Price = 0.60m },
                new JobLine { Item = "打孔", Spec = "三孔装订位", Measure = "按本", Unit = "本", Faces = 1, Qty = 150, Price = 0.30m },
                new JobLine { Item = "包装", Spec = "牛皮纸 每 10 本一包", Measure = "按件", Unit = "件", Faces = 1, Qty = 15, Price = 8.00m },
                new JobLine { Item = "配送", Spec = "县城内 送货上门", Measure = "按次", Unit = "次", Faces = 1, Qty = 1, Price = 60.00m },
                new JobLine { Item = "加急", Spec = "24 小时出货", Measure = "按单", Unit = "单", Faces = 1, Qty = 1, Price = 150.00m },
                new JobLine { Item = "校色", Spec = "数码打样 跟色", Measure = "按次", Unit = "次", Faces = 1, Qty = 2, Price = 40.00m },
                new JobLine { Item = "数码打样", Spec = "A3 单页 157g", Measure = "按张", Unit = "张", Faces = 1, Qty = 20, Price = 12.00m },
                new JobLine { Item = "送稿", Spec = "上门取送原稿", Measure = "按次", Unit = "次", Faces = 1, Qty = 1, Price = 30.00m }),
            Multi("WO-2611-0186", "城东小学", "期末试卷", "试卷 / 答题卡 / 装订", 0m, "待取件", "11-28 16:00", "李敏",
                new JobLine { Item = "试卷", Spec = "A3 双面 70g", Measure = "按张", Unit = "张", Faces = 2, Qty = 1200, Price = 0.85m },
                new JobLine { Item = "答题卡", Spec = "A4 单面 80g", Measure = "按张", Unit = "张", Faces = 1, Qty = 1200, Price = 0.55m },
                new JobLine { Item = "装订", Spec = "骑马钉 每份 3 张", Measure = "按份", Unit = "份", Faces = 1, Qty = 400, Price = 0.50m, MinCharge = 0m }),
            new JobOrder { No = "WO-2611-0185", Customer = "恒美装饰", Item = "门店海报", Spec = "600×900 户外", Qty = 24, Unit = "张", Amount = 672.00m, Paid = 200.00m, Status = "印后", Delivery = "11-28 14:00", Owner = "王芳龙" },
            Multi("WO-2611-0184", "湘江源项目部", "施工图册", "封面 / 图页 / 胶装", 500.00m, "印中", "11-29 10:00", "李敏",
                new JobLine { Item = "封面", Spec = "250g 白卡 + 哑膜", Measure = "按张", Unit = "张", Faces = 1, Qty = 60, Price = 3.20m },
                new JobLine { Item = "图页", Spec = "80g 双胶 双面 40P", Measure = "按印面", Unit = "面", Faces = 2, Qty = 2400, Price = 0.42m },
                new JobLine { Item = "胶装", Spec = "胶装 40P 以内", Measure = "按本", Unit = "本", Faces = 1, Qty = 30, Price = 12.00m, MinCharge = 300m }),
            new JobOrder { No = "WO-2611-0183", Customer = "炎陵县人社局", Item = "宣传折页", Spec = "A4 三折 157g", Qty = 2000, Unit = "份", Amount = 1860.00m, Paid = 0m, Status = "印中", Delivery = "11-29 12:00", Owner = "张伟" },
            new JobOrder { No = "WO-2611-0182", Customer = "妍彩图文·自用", Item = "名片", Spec = "90×54 300g 覆膜", Qty = 20, Unit = "盒", Amount = 360.00m, Paid = 360.00m, Status = "印前", Delivery = "11-28 18:00", Owner = "王芳龙" },
            new JobOrder { No = "WO-2611-0181", Customer = "步步高超市", Item = "促销吊旗", Spec = "420×600 双面", Qty = 60, Unit = "张", Amount = 900.00m, Paid = 0m, Status = "印前", Delivery = "11-29 15:00", Owner = "李敏" },
            new JobOrder { No = "WO-2611-0180", Customer = "城东小学", Item = "奖状", Spec = "A4 200g 烫金", Qty = 200, Unit = "张", Amount = 560.00m, Paid = 560.00m, Status = "已完成", Delivery = "11-27 17:00", Owner = "张伟" },
            Multi("WO-2611-0179", "恒美装饰", "画册", "封面 / 内页 / 骑马钉", 3150.00m, "已完成", "11-27 11:00", "王芳龙",
                new JobLine { Item = "封面", Spec = "250g 哑粉 + 哑膜", Measure = "按张", Unit = "张", Faces = 1, Qty = 150, Price = 2.80m },
                new JobLine { Item = "内页", Spec = "157g 哑粉 双面 24P", Measure = "按印面", Unit = "面", Faces = 2, Qty = 3600, Price = 0.40m },
                new JobLine { Item = "骑马钉", Spec = "骑马钉 24P", Measure = "按本", Unit = "本", Faces = 1, Qty = 150, Price = 1.50m, MinCharge = 0m }),
        };

        /// <summary>报价单：客户尚未确认制作需求时先放这里，确认后再转工单。</summary>
        public static ObservableCollection<Quote> Quotes { get; } = new()
        {
            new Quote
            {
                No = "BJ-2611-0008", Customer = "城东小学", Contact = "王主任", Phone = "139****8812",
                Item = "期末试卷", Spec = "试卷 / 答题卡 / 装订", Qty = 1200, Unit = "张",
                Amount = 1789.93m, Discount = 120m, Status = "待确认",
                CreatedAt = At(8, 9, 20), ValidUntil = On(-1), Owner = "李敏",
                Note = "客户要求先看打样，确认后再开印",
                Lines =
                {
                    new JobLine { Item = "试卷", Spec = "A3 双面 70g", Measure = "按张", Unit = "张", Faces = 2, Qty = 1200, Price = 0.85m },
                    new JobLine { Item = "答题卡", Spec = "A4 单面 80g", Measure = "按张", Unit = "张", Faces = 1, Qty = 1200, Price = 0.55m },
                    new JobLine { Item = "装订", Spec = "骑马钉 每份 3 张", Measure = "按份", Unit = "份", Faces = 1, Qty = 400, Price = 0.50m }
                }
            },
            new Quote
            {
                No = "BJ-2611-0007", Customer = "恒美装饰", Contact = "刘经理", Phone = "138****6607",
                Item = "门店海报", Spec = "600×900 户外", Qty = 24, Unit = "张",
                Amount = 552.00m, Discount = 120m, Status = "待确认",
                CreatedAt = At(9, 16, 10), ValidUntil = On(-2), Owner = "王芳龙",
                Note = "客户还在比价，先按 24 张报价",
                Lines =
                {
                    new JobLine { Item = "门店海报", Spec = "600×900 户外", Measure = "按张", Unit = "张", Faces = 1, Qty = 24, Price = 28.00m }
                }
            },
            new Quote
            {
                No = "BJ-2611-0006", Customer = "步步高超市", Contact = "张店长", Phone = "137****9910",
                Item = "促销吊旗", Spec = "420×600 双面", Qty = 60, Unit = "张",
                Amount = 780.00m, Discount = 120m, Status = "已转工单",
                CreatedAt = At(10, 10, 40), ValidUntil = On(-3), Owner = "李敏",
                JobNo = "WO-2611-0181", ConvertedAt = At(10, 15, 20),
                Lines =
                {
                    new JobLine { Item = "促销吊旗", Spec = "420×600 双面", Measure = "按张", Unit = "张", Faces = 1, Qty = 60, Price = 15.00m }
                }
            },
            new Quote
            {
                No = "BJ-2611-0005", Customer = "育才幼儿园", Contact = "周老师", Phone = "158****2143",
                Item = "奖状", Spec = "A4 200g", Qty = 200, Unit = "张",
                Amount = 440.00m, Discount = 120m, Status = "已失效",
                CreatedAt = At(11, 11, 30), ValidUntil = On(-4), Owner = "张伟",
                Note = "客户改到别家制作，报价作废",
                Lines =
                {
                    new JobLine { Item = "奖状", Spec = "A4 200g", Measure = "按张", Unit = "张", Faces = 1, Qty = 200, Price = 2.80m }
                }
            }
        };

        public static event System.Action QuotesChanged;

        public static void RaiseQuotesChanged()
        {
            try { QuotesChanged?.Invoke(); } catch { /* 单个订阅者失败不影响其它 */ }
        }

        public static event System.Action BoardChanged;

        public static void RaiseBoardChanged()
        {
            try { BoardChanged?.Invoke(); } catch { /* 单个订阅者失败不影响其它 */ }
        }

        /// <summary>
        /// 新工单进入生产看板「印前」：开单保存、报价转工单都必须走这里，
        /// 避免工单表和看板各存一份、流程断链。同一单号只保留一张卡。
        /// </summary>
        public static void AddJobToBoard(JobOrder o)
        {
            if (o == null || string.IsNullOrWhiteSpace(o.No)) return;
            if (Board.Any(c => c.No == o.No)) return;

            Board.Insert(0, CardFor(o));
            RaiseBoardChanged();
        }

        // ============ 外协单 ============
        public static ObservableCollection<OutsourceOrder> Outsources { get; } = new()
        {
            new OutsourceOrder
            {
                No = "WX-2611-0004", JobNo = "WO-2611-0184", Customer = "湘江源项目部",
                Item = "施工图册", Vendor = "恒美装订厂（外协）",
                Qty = 30, Unit = "本", UnitPrice = 12.00m, ExpectedAt = "11-29 12:00",
                SentAt = "11-28 09:10", Status = "已发出", Owner = "李敏",
                CreatedAt = "11-28 09:05", Note = "图册 40P 以内，回货后抽检装订边"
            },
            new OutsourceOrder
            {
                No = "WX-2611-0003", JobNo = "WO-2611-0186", Customer = "城东小学",
                Item = "期末试卷", Vendor = "恒美装订厂（外协）",
                Qty = 400, Unit = "份", UnitPrice = 0.50m, ExpectedAt = "11-28 15:00",
                SentAt = "11-28 08:30", ReturnedAt = "11-28 11:20", Status = "已回货", Owner = "李敏",
                CreatedAt = "11-28 08:20", Note = "每份 3 张，回货 400 份已点数"
            },
            new OutsourceOrder
            {
                No = "WX-2611-0002", JobNo = "WO-2611-0185", Customer = "恒美装饰",
                Item = "门店海报", Vendor = "长荣覆膜（外协）",
                Qty = 24, Unit = "张", UnitPrice = 8.00m, ExpectedAt = "11-29 10:00",
                Status = "待发出", Owner = "王芳龙",
                CreatedAt = "11-27 17:40", Note = "600×900 户外，要求哑膜"
            },
            new OutsourceOrder
            {
                No = "WX-2611-0001", JobNo = "WO-2611-0179", Customer = "恒美装饰",
                Item = "画册", Vendor = "鑫源烫金（外协）",
                Qty = 150, Unit = "本", UnitPrice = 3.50m, ExpectedAt = "11-27 16:00",
                SentAt = "11-26 14:00", ReturnedAt = "11-27 15:10", SettledAt = "11-28 09:00",
                Status = "已结算", Owner = "王芳龙",
                CreatedAt = "11-26 13:40", Note = "封面烫金，已转应付台账"
            }
        };

        public static event System.Action OutsourcesChanged;

        public static void RaiseOutsourcesChanged()
        {
            try { OutsourcesChanged?.Invoke(); } catch { /* 单个订阅者失败不影响其它 */ }
        }

        public static ObservableCollection<JobLine> CurrentLines { get; } = new()
        {
            new JobLine { Item = "封面", Spec = "250g 哑粉 + 哑膜", Measure = "按张", Unit = "张", Faces = 1, Qty = 210, Price = 2.60m },
            new JobLine { Item = "内页", Spec = "80g 双胶 双面", Measure = "按印面", Unit = "面", Faces = 2, Qty = 2400, Price = 0.43m },
            new JobLine { Item = "装订", Spec = "胶装 40P 以内", Measure = "按本", Unit = "本", Faces = 1, Qty = 30, Price = 12.00m, MinCharge = 300m },
        };

        public static ObservableCollection<ProductionStage> Stages { get; } = new()
        {
            new ProductionStage { Name = "设计排版", Done = 12, Total = 16 },
            new ProductionStage { Name = "数码印刷", Done = 8, Total = 14 },
            new ProductionStage { Name = "印后装订", Done = 5, Total = 9 },
            new ProductionStage { Name = "出货配送", Done = 2, Total = 6 },
        };

        public static ObservableCollection<BoardCard> Board { get; } = new()
        {
            new BoardCard { No = "WO-2611-0182", Customer = "妍彩图文", Item = "名片 20 盒", Stage = "印前", Due = "今天 18:00", Tag = "加急", Owner = "王芳龙" },
            new BoardCard { No = "WO-2611-0181", Customer = "步步高超市", Item = "吊旗 60 张", Stage = "印前", Due = "明天 15:00", Tag = "", Owner = "李敏" },
            new BoardCard { No = "WO-2611-0184", Customer = "湘江源项目部", Item = "施工图册 30 本", Stage = "印中", Due = "明天 10:00", Tag = "外协", Owner = "李敏" },
            new BoardCard { No = "WO-2611-0183", Customer = "炎陵县人社局", Item = "折页 2000 份", Stage = "印中", Due = "明天 12:00", Tag = "", Owner = "张伟" },
            new BoardCard { No = "WO-2611-0185", Customer = "恒美装饰", Item = "海报 24 张", Stage = "印后", Due = "今天 14:00", Tag = "加急", Owner = "王芳龙" },
            new BoardCard { No = "WO-2611-0186", Customer = "城东小学", Item = "试卷 1200 张", Stage = "待取件", Due = "昨天 16:00", Tag = "已通知", Owner = "李敏", IsOverdue = true },
            new BoardCard { No = "WO-2611-0179", Customer = "恒美装饰", Item = "画册 150 本", Stage = "已完成", Due = "昨天 11:00", Tag = "已交付", Owner = "王芳龙" },
        };

        // ============ 客户档案 ============
        public static ObservableCollection<Customer> Customers { get; } = new(SeedCustomers());

        private static List<Customer> SeedCustomers() => new()
        {
            new Customer { Name = "城东小学", Contact = "王主任", Phone = "139****8812", Settlement = "月结 30 天", Tier = "高价值", Spend = 28640m, Stored = 0m, LastOrder = "2026-11-28", CreatedAt = new DateTime(2024, 9, 3) },
            new Customer { Name = "恒美装饰", Contact = "刘经理", Phone = "138****6607", Settlement = "月结 30 天", Tier = "高价值", Spend = 41280m, Stored = 1200m, LastOrder = "2026-11-28", CreatedAt = new DateTime(2023, 6, 18) },
            new Customer { Name = "湘江源项目部", Contact = "陈工", Phone = "150****3321", Settlement = "预付 50%", Tier = "普通", Spend = 15800m, Stored = 0m, LastOrder = "2026-11-28", CreatedAt = new DateTime(2026, 3, 12) },
            new Customer { Name = "炎陵县人社局", Contact = "办公室", Phone = "0731-26****08", Settlement = "月结 30 天", Tier = "高价值", Spend = 36720m, Stored = 0m, LastOrder = "2026-11-28", CreatedAt = new DateTime(2022, 11, 9) },
            new Customer { Name = "步步高超市", Contact = "张店长", Phone = "137****9910", Settlement = "现结", Tier = "普通", Spend = 6240m, Stored = 500m, LastOrder = "2026-11-27", CreatedAt = new DateTime(2025, 4, 21) },
            new Customer { Name = "妍彩图文·自用", Contact = "店面", Phone = "—", Settlement = "内部", Tier = "普通", Spend = 1800m, Stored = 0m, LastOrder = "2026-11-28", CreatedAt = new DateTime(2022, 5, 6) },
            new Customer { Name = "育才幼儿园", Contact = "周老师", Phone = "158****2143", Settlement = "现结", Tier = "普通", Spend = 3180m, Stored = 300m, LastOrder = "2026-10-16", CreatedAt = new DateTime(2025, 8, 30) },
            new Customer { Name = "老城茶楼", Contact = "罗老板", Phone = "135****7788", Settlement = "现结", Tier = "沉睡", Spend = 860m, Stored = 0m, LastOrder = "2026-07-12", CreatedAt = new DateTime(2024, 12, 2) },
        };

        private static List<CustomerContact> SeedContacts() => new()
        {
            new CustomerContact { CustomerName = "城东小学", Name = "王主任", Role = "校长", Phone = "139****8812", Email = "wang@chengdong.edu.cn", IsPrimary = true, Note = "对账找本人", CreatedAt = new DateTime(2024, 9, 3) },
            new CustomerContact { CustomerName = "城东小学", Name = "李会计", Role = "财务", Phone = "138****0021", Email = "li.caiwu@chengdong.edu.cn", Note = "月结发票对接", CreatedAt = new DateTime(2024, 9, 5) },
            new CustomerContact { CustomerName = "城东小学", Name = "张老师", Role = "教务", Phone = "137****5566", Note = "试卷需求对接", CreatedAt = new DateTime(2025, 2, 18) },
            new CustomerContact { CustomerName = "恒美装饰", Name = "刘经理", Role = "项目经理", Phone = "138****6607", Email = "liu@hengmei.cn", IsPrimary = true, Note = "画册 / 海报需求", CreatedAt = new DateTime(2023, 6, 18) },
            new CustomerContact { CustomerName = "恒美装饰", Name = "陈设计", Role = "设计", Phone = "135****9043", Email = "chen.sj@hengmei.cn", Note = "文件与打样确认", CreatedAt = new DateTime(2024, 3, 11) },
            new CustomerContact { CustomerName = "湘江源项目部", Name = "陈工", Role = "工程负责人", Phone = "150****3321", IsPrimary = true, Note = "施工图册对接", CreatedAt = new DateTime(2026, 3, 12) },
            new CustomerContact { CustomerName = "步步高超市", Name = "张店长", Role = "门店店长", Phone = "137****9910", IsPrimary = true, Note = "吊旗 / 促销物料", CreatedAt = new DateTime(2025, 4, 21) },
            new CustomerContact { CustomerName = "老城茶楼", Name = "罗老板", Role = "负责人", Phone = "135****7788", IsPrimary = true, CreatedAt = new DateTime(2024, 12, 2) },
        };

        // ============ 库存采购 ============
        public static ObservableCollection<StockItem> Stock { get; } = new()
        {
            new StockItem { Name = "双胶纸", Spec = "80g A4", Supplier = "华信纸业", Unit = "包", Qty = 12, Safe = 30, Cost = 26.50m },
            new StockItem { Name = "双胶纸", Spec = "70g A3", Supplier = "华信纸业", Unit = "包", Qty = 46, Safe = 30, Cost = 32.80m },
            new StockItem { Name = "铜版纸", Spec = "157g A4", Supplier = "华信纸业", Unit = "包", Qty = 22, Safe = 20, Cost = 48.60m },
            new StockItem { Name = "哑粉纸", Spec = "250g A3+", Supplier = "华信纸业", Unit = "包", Qty = 8, Safe = 15, Cost = 76.00m },
            new StockItem { Name = "皮纹纸", Spec = "180g A4 封面", Supplier = "华信纸业", Unit = "包", Qty = 34, Safe = 12, Cost = 42.00m },
            new StockItem { Name = "碳粉", Spec = "柯美 C1105 黑色", Supplier = "鑫源办公耗材", Unit = "支", Qty = 3, Safe = 4, Cost = 320.00m, OnOrder = 3 },
            new StockItem { Name = "碳粉", Spec = "柯美 C1105 彩色", Supplier = "鑫源办公耗材", Unit = "套", Qty = 1, Safe = 2, Cost = 1280.00m },
            new StockItem { Name = "胶装胶", Spec = "热熔胶 1kg", Supplier = "恒美装订（外协）", Unit = "袋", Qty = 14, Safe = 6, Cost = 58.00m },
            new StockItem { Name = "覆膜膜材", Spec = "哑膜 305mm", Supplier = "长荣耗材", Unit = "卷", Qty = 5, Safe = 3, Cost = 96.00m },
            new StockItem { Name = "A4 复印纸", Spec = "70g 500 张", Supplier = "步步高文具批发", Unit = "箱", Qty = 18, Safe = 20, Cost = 88.00m },
        };

        // ============ 项目产品 / 价格 ============
        // 新装账套不带演示价目：项目产品从 0 条起步，用户用「导入 Excel 产品」
        // 把桌面的产品模板导进来（见 Services\ProductTemplate.cs），再按自己门店改价。
        // 价目为空时开单弹窗仍会显示 6 条内置示例（OrderProductCatalog.Load(true) 的兜底），
        // 但协议价、客户编辑等主数据视图不会再出现这些示例行。
        public static ObservableCollection<PriceItem> Prices { get; } = new();

        public static ObservableCollection<PurchaseOrder> Purchases { get; } = new()
        {
            new PurchaseOrder { No = "PR-2611-0003", Date = "11-26", Item = "双胶纸", Spec = "80g A4", Qty = 120, Unit = "包", Supplier = "华信纸业", Amount = 3180.00m, Status = "待审" },
            new PurchaseOrder { No = "PR-2611-0004", Date = "11-27", Item = "哑粉纸", Spec = "250g A3+", Qty = 40, Unit = "包", Supplier = "华信纸业", Amount = 3040.00m, Status = "待审" },
            new PurchaseOrder { No = "PR-2611-0002", Date = "11-20", Item = "碳粉", Spec = "柯美 C1105 黑色", Qty = 8, Unit = "支", Supplier = "鑫源办公耗材", Amount = 2560.00m, Status = "部分入库", Received = 5 },
        };

        // ============ 应收 / 应付台账 ============
        public static ObservableCollection<LedgerItem> Receivables { get; } = new()
        {
            new LedgerItem { Date = "11-28", No = "WO-2611-0186", Partner = "城东小学", Direction = "应收", Amount = 1380.00m, Balance = 1380.00m, Due = "12-28", Status = "正常" },
            new LedgerItem { Date = "11-28", No = "WO-2611-0183", Partner = "炎陵县人社局", Direction = "应收", Amount = 1860.00m, Balance = 1860.00m, Due = "12-28", Status = "正常" },
            new LedgerItem { Date = "11-27", No = "WO-2611-0180", Partner = "城东小学", Direction = "应收", Amount = 560.00m, Balance = 0m, Due = "12-27", Status = "已结" },
            new LedgerItem { Date = "11-20", No = "WO-2611-0161", Partner = "恒美装饰", Direction = "应收", Amount = 3150.00m, Balance = 3150.00m, Due = "11-30", Status = "临期" },
            new LedgerItem { Date = "10-28", No = "WO-2610-0143", Partner = "步步高超市", Direction = "应收", Amount = 900.00m, Balance = 900.00m, Due = "10-28", Status = "逾期" },
            new LedgerItem { Date = "10-16", No = "WO-2610-0128", Partner = "育才幼儿园", Direction = "应收", Amount = 680.00m, Balance = 680.00m, Due = "10-16", Status = "逾期" },
        };

        public static ObservableCollection<LedgerItem> Payables { get; } = new()
        {
            new LedgerItem { Date = "11-28", No = "PO-2611-0031", Partner = "恒美装订厂（外协）", Direction = "应付", Amount = 2180.00m, Balance = 2180.00m, Due = "12-05", Status = "正常" },
            new LedgerItem { Date = "11-26", No = "PO-2611-0030", Partner = "华信纸业", Direction = "应付", Amount = 6240.00m, Balance = 6240.00m, Due = "11-30", Status = "临期" },
            new LedgerItem { Date = "11-18", No = "PO-2611-0027", Partner = "湘印耗材", Direction = "应付", Amount = 1280.00m, Balance = 1280.00m, Due = "11-18", Status = "逾期" },
            new LedgerItem { Date = "10-31", No = "PO-2610-0022", Partner = "华信纸业", Direction = "应付", Amount = 3980.00m, Balance = 0m, Due = "11-15", Status = "已结" },
        };
    }

    public class ProductionStage
    {
        public string Name { get; set; }
        public int Done { get; set; }
        public int Total { get; set; }
        public double Percent => Total == 0 ? 0 : Done * 100.0 / Total;
        public string CountText => Done + " / " + Total;
    }

    public class BoardCard
    {
        public string No { get; set; }
        public string Customer { get; set; }
        public string Item { get; set; }
        public string Stage { get; set; }
        public string Due { get; set; }
        public string Tag { get; set; }
        public string Owner { get; set; }
        public bool IsOverdue { get; set; }

        /// <summary>结单时间（v0.9.44）：已完成泳道据此判「近期 / 更早」，拖动换泳道时跟着改。</summary>
        public string DoneAt { get; set; }

        public string MetaLine =>
            (Due ?? "") +
            (string.IsNullOrWhiteSpace(Owner) ? "" : " · " + Owner);

        public string OverdueLabel => IsOverdue ? "逾期" : "";
    }
}
