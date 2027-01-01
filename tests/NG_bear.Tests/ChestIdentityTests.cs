using NG_bear.core.Inventory;
using NG_bear.core.Logging;
using NG_bear.core.Map;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 储物箱视觉身份识别与库存去重（任务书第 9.1 节 T01~T12 + 目标观察/匹配补充用例）。
    /// 全部使用合成数据，不依赖游戏运行。
    /// </summary>
    public class ChestIdentityTests : IDisposable
    {
        private readonly string _dir;
        private readonly InventoryCatalog _catalog;
        private readonly TestLog _log = new();

        public ChestIdentityTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "ng_bear_chest_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _catalog = new InventoryCatalog(Path.Combine(AppContext.BaseDirectory, "Assets", "Inventory", "item_names.json"));
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { /* 忽略清理失败 */ }
        }

        // ================= T01 ~ T12 =================

        [Fact]
        public void T01_TwoIdenticalChests_KeepIndependent()
        {
            var ledger = NewLedger();

            int s1 = OpenSession(ledger, Observation(1), out ChestMatchResult m1, out int c1);
            Scan(ledger, s1, "items_a.png:99 items_b.png:99 . .", ". . . .");
            ledger.EndChestSession(s1);

            int s2 = OpenSession(ledger, Observation(2), out ChestMatchResult m2, out int c2);
            Scan(ledger, s2, "items_a.png:99 items_b.png:99 . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.NewChest, m1.Outcome);
            Assert.Equal(ChestMatchOutcome.NewChest, m2.Outcome);
            Assert.True(c1 > 0 && c2 > 0 && c1 != c2);
            Assert.Equal(2, sum.Chests.Count);
            Assert.Equal(396, sum.TotalQuantity);
            Assert.Empty(sum.Pending);
        }

        [Fact]
        public void T02_SameChestReopened_NoDuplicateInventory()
        {
            var ledger = NewLedger();
            ChestTargetObservation obs = Observation(1);

            int s1 = OpenSession(ledger, obs, out ChestMatchResult m1, out int c1);
            Scan(ledger, s1, "items_a.png:100 . . .", ". . . .");
            ledger.EndChestSession(s1);

            int s2 = OpenSession(ledger, obs, out ChestMatchResult m2, out int c2);
            Scan(ledger, s2, "items_a.png:100 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.NewChest, m1.Outcome);
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Assert.Equal(c1, c2);
            Assert.Single(sum.Chests);
            Assert.Equal(100, sum.TotalQuantity);
            Assert.Empty(sum.Pending);
        }

        [Fact]
        public void T03_SameChestContentChanged_OverwritesSnapshot()
        {
            var ledger = NewLedger();
            ChestTargetObservation obs = Observation(1);

            int s1 = OpenSession(ledger, obs, out _, out int c1);
            Scan(ledger, s1, "items_a.png:100 . . .", ". . . .");
            ledger.EndChestSession(s1);

            int s2 = OpenSession(ledger, obs, out ChestMatchResult m2, out int c2);
            Scan(ledger, s2, "items_a.png:70 items_b.png:5 . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Assert.Equal(c1, c2);
            Assert.Single(sum.Chests);
            Assert.Equal(75, sum.TotalQuantity);       // 70 + 5，不是 100 + 70 + 5
            Assert.Equal(75, sum.Chests[0].TotalQuantity);
        }

        [Fact]
        public void T04_DifferentChestsDifferentContent_StoredIndependently()
        {
            var ledger = NewLedger();

            int s1 = OpenSession(ledger, Observation(1), out _, out int c1);
            Scan(ledger, s1, "items_a.png:99 . . .", ". . . .");
            ledger.EndChestSession(s1);

            int s2 = OpenSession(ledger, Observation(2), out _, out int c2);
            Scan(ledger, s2, "items_b.png:50 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(2, sum.Chests.Count);
            Assert.NotEqual(c1, c2);
            Assert.Equal(149, sum.TotalQuantity);
            Assert.Equal(2, sum.Rows.Count);
            Assert.Equal(99, sum.Rows.Single(r => r.CanonicalName == "items_a.png").Total);
            Assert.Equal(50, sum.Rows.Single(r => r.CanonicalName == "items_b.png").Total);
        }

        [Fact]
        public void T05_SamePlayerPositionDifferentTargets_NotMerged()
        {
            var ledger = NewLedger();

            // 目标特征不同（相邻的两个箱子），但玩家坐标完全相同
            ChestTargetObservation obsA = Observation(1, posX: 100, posY: 20, posZ: 100);
            ChestTargetObservation obsB = Observation(2, posX: 100, posY: 20, posZ: 100);

            int s1 = OpenSession(ledger, obsA, out ChestMatchResult mA, out int c1);
            Scan(ledger, s1, "items_a.png:10 . . .", ". . . .");
            ledger.EndChestSession(s1);

            int s2 = OpenSession(ledger, obsB, out ChestMatchResult mB, out int c2);
            Scan(ledger, s2, "items_a.png:10 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.NewChest, mA.Outcome);
            Assert.Equal(ChestMatchOutcome.NewChest, mB.Outcome);
            Assert.NotEqual(c1, c2);
            Assert.Equal(2, sum.Chests.Count);
            Assert.Equal(20, sum.TotalQuantity);
        }

        [Fact]
        public void T06_PlayerPositionChangedSameChest_MatchesOriginal()
        {
            var ledger = NewLedger();

            int s1 = OpenSession(ledger, Observation(1, posX: 100, posY: 20, posZ: 100), out _, out int c1);
            Scan(ledger, s1, "items_a.png:88 . . .", ". . . .");
            ledger.EndChestSession(s1);

            // 玩家挪了几格（坐标变化），但打开前目标观察一致 → 仍匹配原箱子
            int s2 = OpenSession(ledger, Observation(1, posX: 104, posY: 20, posZ: 102), out ChestMatchResult m2, out int c2);
            Scan(ledger, s2, "items_a.png:88 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Assert.Equal(c1, c2);
            Assert.Single(sum.Chests);
            Assert.Equal(88, sum.TotalQuantity);
        }

        [Fact]
        public void T06b_FarPlayerPositionConflict_IsUncertainNotMerged()
        {
            var ledger = NewLedger();

            int s1 = OpenSession(ledger, Observation(1, posX: 100, posY: 20, posZ: 100), out _, out int c1);
            Scan(ledger, s1, "items_a.png:88 . . .", ". . . .");
            ledger.EndChestSession(s1);

            // 视觉特征相同，但玩家坐标相距很远 → 不合并、也不直接认定新箱（待确认）
            int s2 = OpenSession(ledger, Observation(1, posX: 500, posY: 20, posZ: 500), out ChestMatchResult m2, out int c2);
            Scan(ledger, s2, "items_a.png:12 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.Uncertain, m2.Outcome);
            Assert.Equal("PlayerPositionConflict", m2.Reason);
            Assert.Equal(0, c2);
            Assert.Contains(c1, m2.Candidates);
            Assert.Single(sum.Chests);
            Assert.Equal(88, sum.TotalQuantity);
            Assert.Single(sum.Pending);
            Assert.Equal(12, sum.PendingTotalQuantity);
        }

        [Fact]
        public void T07_UncertainIdentity_DoesNotTouchConfirmedInventory()
        {
            var ledger = NewLedger();
            ChestTargetObservation obs = Observation(1);

            int s1 = OpenSession(ledger, obs, out _, out int c1);
            Scan(ledger, s1, "items_a.png:100 . . .", ". . . .");
            ledger.EndChestSession(s1);

            // 目标观察不可用（打开前没有足够历史帧）→ Uncertain
            ChestTargetObservation unusable = Observation(3, failure: "InsufficientHistoryFrames");
            int s2 = OpenSession(ledger, unusable, out ChestMatchResult m2, out int c2);
            Scan(ledger, s2, "items_b.png:555 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.Uncertain, m2.Outcome);
            Assert.Equal("InsufficientHistoryFrames", m2.Reason);
            Assert.Equal(0, c2);
            Assert.Single(sum.Chests);
            Assert.Equal(c1, sum.Chests[0].Id);
            Assert.Equal(100, sum.TotalQuantity);                 // 已确认库存未被修改
            Assert.DoesNotContain(sum.Rows, r => r.CanonicalName == "items_b.png");
            Assert.Single(sum.Pending);
            Assert.Equal("InsufficientHistoryFrames", sum.Pending[0].Reason);
            Assert.Equal(555, sum.Pending[0].TotalQuantity);
            Assert.Equal(555, sum.PendingTotalQuantity);          // 待确认单独统计
        }

        [Fact]
        public void T07b_AmbiguousCandidates_NotMerged()
        {
            // 账本里已有两个视觉参考几乎一致的箱子（例如历史数据/极端相似场景）；
            // 新观察对两者相似度几乎相同 → 最佳与次佳差距不足 → 不确定，不合并
            string path = Path.Combine(_dir, "ledger_ambiguous.json");
            byte[] target = Pattern(256, 7);
            byte[] sceneA = Pattern(576, 8);
            byte[] sceneB = (byte[])sceneA.Clone();
            sceneB[10] = (byte)(sceneB[10] + 1);
            string ta = Convert.ToBase64String(target);
            string sa = Convert.ToBase64String(sceneA);
            string sb = Convert.ToBase64String(sceneB);

            File.WriteAllText(path, $$"""
            {
              "SchemaVersion": 5,
              "Chests": [
                {
                  "Id": 1, "Label": "储物箱", "IdentityState": "visual", "HasConfirmedSnapshot": true,
                  "FirstSeenAt": "2027-01-01T12:00:00", "UpdatedAt": "2027-01-01T12:00:00",
                  "IdentityReference": { "ObservationId": "Obs_1", "Timestamp": "2027-01-01T12:00:00", "TargetFeatures": "{{ta}}", "SurroundingFeatures": "{{sa}}", "Confidence": 0.95, "SampleFrames": 20, "FailureReason": "" },
                  "Rows": [ { "Tokens": [ "I|items_a.png|10", "E", "E", "E" ] }, { "Tokens": [ "E", "E", "E", "E" ] } ]
                },
                {
                  "Id": 2, "Label": "储物箱", "IdentityState": "visual", "HasConfirmedSnapshot": true,
                  "FirstSeenAt": "2027-01-01T12:00:00", "UpdatedAt": "2027-01-01T12:00:00",
                  "IdentityReference": { "ObservationId": "Obs_2", "Timestamp": "2027-01-01T12:00:00", "TargetFeatures": "{{ta}}", "SurroundingFeatures": "{{sb}}", "Confidence": 0.95, "SampleFrames": 20, "FailureReason": "" },
                  "Rows": [ { "Tokens": [ "I|items_b.png|20", "E", "E", "E" ] }, { "Tokens": [ "E", "E", "E", "E" ] } ]
                }
              ],
              "NextChestId": 3
            }
            """);

            var ledger = new InventoryLedger(path, _catalog, _log);
            Assert.Equal(30, ledger.Summarize().TotalQuantity);

            int session = OpenSession(ledger, CustomObservation(target, sceneA, 100), out ChestMatchResult match, out int chestId);
            Scan(ledger, session, "items_c.png:30 . . .", ". . . .");
            ledger.EndChestSession(session);

            Assert.Equal(ChestMatchOutcome.Uncertain, match.Outcome);
            Assert.Equal("AmbiguousCandidates", match.Reason);
            Assert.Equal(0, chestId);
            Assert.Equal(2, match.Candidates.Count);
            Assert.Contains(1, match.Candidates);
            Assert.Contains(2, match.Candidates);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(30, sum.TotalQuantity);          // 两个已确认箱子都未被修改
            Assert.Equal(2, sum.Chests.Count);
            Assert.Single(sum.Pending);
            Assert.Equal(30, sum.PendingTotalQuantity);
        }

        [Fact]
        public void T08_RepeatedScanOfSameScreen_NoDoubleCount()
        {
            var ledger = NewLedger();

            int s1 = OpenSession(ledger, Observation(1), out _, out _);
            Scan(ledger, s1, "items_a.png:99 items_b.png:1 . .", ". . . .");
            Scan(ledger, s1, "items_a.png:99 items_b.png:1 . .", ". . . .");
            Scan(ledger, s1, "items_a.png:99 items_b.png:1 . .", ". . . .");
            ledger.EndChestSession(s1);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(100, sum.TotalQuantity);
            Assert.Single(sum.Chests);
            Assert.Equal(2, sum.Rows.Count);
            Assert.Empty(sum.Pending);
        }

        [Fact]
        public void T09_CompleteSnapshotWithEmptySlot_ClearsOldItem()
        {
            var ledger = NewLedger();
            ChestTargetObservation obs = Observation(1);

            int s1 = OpenSession(ledger, obs, out _, out _);
            Scan(ledger, s1, "items_a.png:10 items_b.png:20 items_c.png:30 .", ". . . .");
            ledger.EndChestSession(s1);
            Assert.Equal(60, ledger.Summarize().TotalQuantity);

            // 物品 b、c 被取走：完整快照里原位置变成空格 → 旧物品清除
            int s2 = OpenSession(ledger, obs, out ChestMatchResult m2, out _);
            Scan(ledger, s2, "items_a.png:10 . . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Assert.Equal(10, sum.TotalQuantity);
            InventoryLedgerRow only = Assert.Single(sum.Rows);
            Assert.Equal("items_a.png", only.CanonicalName);
            Assert.Equal(10, only.Total);
        }

        [Fact]
        public void T10_LongScanSession_CommitsWhenSettledOrClosed()
        {
            var ledger = NewLedger();
            ChestTargetObservation obs = Observation(1);

            int s1 = OpenSession(ledger, obs, out _, out _);
            Scan(ledger, s1, "items_a.png:10 items_b.png:20 . .", ". . . .");
            ledger.EndChestSession(s1);
            Assert.Equal(30, ledger.Summarize().TotalQuantity);

            // 同一箱子：只看到上方两行（末行仍有物品，未看到箱底空行）→ 扫描时不立即提交，也不产生待确认
            int s2 = OpenSession(ledger, obs, out ChestMatchResult m2, out _);
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Scan(ledger, s2, "items_a.png:10 items_b.png:20 . .", "items_c.png:40 items_d.png:50 . .");

            InventoryLedgerSummary mid = ledger.Summarize();
            Assert.Equal(30, mid.TotalQuantity);                   // 尚未停稳/关箱，先不动已确认快照
            Assert.Empty(mid.Pending);                             // 长线扫描：中途不产生待确认

            // 滚动停下、画面停稳（长线扫描默认完成）→ 提交会话累计行序列
            Assert.True(ledger.TryCommitSessionProgress(s2, DateTime.Now, "ScanSettled"));
            Assert.Equal(120, ledger.Summarize().TotalQuantity);   // 10+20+40+50
            Assert.Empty(ledger.Summarize().Pending);
            Assert.False(ledger.TryCommitSessionProgress(s2, DateTime.Now, "ScanSettled")); // 无新内容不重复提交

            // 继续向下滚到箱底空行再关箱：仍是同一会话，不重复计数
            Scan(ledger, s2, "items_c.png:40 items_d.png:50 . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary done = ledger.Summarize();
            Assert.Equal(120, done.TotalQuantity);
            Assert.Empty(done.Pending);
            Assert.Equal(120, done.Chests[0].TotalQuantity);
        }

        [Fact]
        public void T10b_CloseChestWithoutBottomRow_CommitsScannedRows()
        {
            var ledger = NewLedger();
            ChestTargetObservation obs = Observation(1);

            int s1 = OpenSession(ledger, obs, out _, out _);
            Scan(ledger, s1, "items_a.png:99 items_b.png:99 . .", "items_c.png:1 . . ."); // 末行仍有物品
            ledger.EndChestSession(s1);

            // 未滚动到底部空行直接关闭箱子：默认扫描完成，提交已累计的行
            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(199, sum.TotalQuantity);
            Assert.Single(sum.Chests);
            Assert.Empty(sum.Pending);

            // 再次打开同一箱子重扫同样两行：同一箱、不重复计数
            int s2 = OpenSession(ledger, obs, out ChestMatchResult m2, out _);
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Scan(ledger, s2, "items_a.png:99 items_b.png:99 . .", "items_c.png:1 . . .");
            ledger.EndChestSession(s2);
            Assert.Equal(199, ledger.Summarize().TotalQuantity);
            Assert.Single(ledger.Summarize().Chests);
        }

        [Fact]
        public void T11_SameItemInMultipleSlots_AggregatedCorrectly()
        {
            var ledger = NewLedger();

            int s1 = OpenSession(ledger, Observation(1), out _, out _);
            Scan(ledger, s1, "items_a.png:99 items_a.png:99 items_a.png:1 .", ". . . .");
            ledger.EndChestSession(s1);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(199, sum.TotalQuantity);
            InventoryLedgerRow row = Assert.Single(sum.Rows);
            Assert.Equal(199, row.Total);
            Assert.Equal("3 格", row.StacksText);
            Assert.Contains("2组×99", row.GroupNote);
        }

        [Fact]
        public void T12_LegacyLedger_MigratesWithoutLosingOrMerging()
        {
            string path = Path.Combine(_dir, "legacy_v3.json");
            // v3 格式（无 SchemaVersion、无身份参考、Rows 为 token）
            File.WriteAllText(path, """
            {
              "Bag": null,
              "Chests": [
                {
                  "Id": 1,
                  "Label": "储物箱",
                  "FirstSeenAt": "2027-01-01T06:00:00",
                  "UpdatedAt": "2027-01-01T06:00:01",
                  "Rows": [
                    { "Tokens": [ "I|items_a.png|99", "I|items_b.png|20", "E", "E" ] },
                    { "Tokens": [ "E", "E", "E", "E" ] }
                  ]
                }
              ],
              "NextChestId": 2
            }
            """);

            var ledger = new InventoryLedger(path, _catalog, _log);

            InventoryLedgerSummary legacy = ledger.Summarize();
            Assert.Single(legacy.Chests);
            Assert.Equal(1, legacy.Chests[0].Id);
            Assert.Equal(119, legacy.Chests[0].TotalQuantity);
            Assert.Equal("legacy", legacy.Chests[0].IdentityState);   // 旧记录标记为待关联

            // 旧文件保留备份，迁移后的文件写入版本号
            Assert.True(File.Exists(path + ".pre_v5.bak"));
            Assert.Contains("\"SchemaVersion\": 5", File.ReadAllText(path));

            // 新观察不会自动合并进 legacy 旧记录：创建新箱子，旧记录原样保留
            int s = OpenSession(ledger, Observation(1), out ChestMatchResult m, out int c);
            Assert.Equal(ChestMatchOutcome.NewChest, m.Outcome);
            Assert.NotEqual(1, c);
            Scan(ledger, s, "items_c.png:50 . . .", ". . . .");
            ledger.EndChestSession(s);

            InventoryLedgerSummary after = ledger.Summarize();
            Assert.Equal(2, after.Chests.Count);
            Assert.Equal(169, after.TotalQuantity);   // 119 + 50
        }

        [Fact]
        public void T12b_LegacyV1AndV2_StillReadable()
        {
            string v1 = Path.Combine(_dir, "legacy_v1.json");
            File.WriteAllText(v1, """
            {
              "Sources": {
                "bag": { "Label": "背包", "ScannedAt": "2027-01-01T06:00:00", "Stacks": [ { "Name": "items_a.png", "Row": 0, "Col": 0, "Quantity": 9 } ] },
                "chest": { "Label": "储物箱", "ScannedAt": "2027-01-01T06:00:01", "Stacks": [ { "Name": "items_a.png", "Row": 0, "Col": 0, "Quantity": 99 } ] }
              }
            }
            """);
            InventoryLedgerSummary s1 = new InventoryLedger(v1, _catalog, _log).Summarize();
            Assert.Equal(108, s1.TotalQuantity);
            Assert.Single(s1.Chests);
            Assert.Equal(99, s1.Chests[0].TotalQuantity);
            Assert.Equal("legacy", s1.Chests[0].IdentityState);

            string v2 = Path.Combine(_dir, "legacy_v2.json");
            File.WriteAllText(v2, """
            {
              "Bag": null,
              "ChestBatches": [
                { "Label": "储物箱", "ScannedAt": "2027-01-01T06:00:01", "Stacks": [ { "Name": "items_a.png", "Row": 0, "Col": 0, "Quantity": 99 } ] },
                { "Label": "储物箱", "ScannedAt": "2027-01-01T06:00:02", "Stacks": [ { "Name": "items_a.png", "Row": 0, "Col": 0, "Quantity": 10 } ] }
              ],
              "NextChestId": 3
            }
            """);
            InventoryLedger ledger2 = new InventoryLedger(v2, _catalog, _log);
            InventoryLedgerSummary s2 = ledger2.Summarize();
            Assert.Equal(2, s2.Chests.Count);
            Assert.Equal(109, s2.TotalQuantity);
            Assert.All(s2.Chests, c => Assert.Equal("legacy", c.IdentityState));
            // 箱号计数器不会与旧记录冲突
            Assert.True(ledger2.BeginChestSession(ledger2.AllocateSessionId(), Observation(1), new ChestMatchResult { Outcome = ChestMatchOutcome.NewChest }) >= 3);
        }

        [Fact]
        public void PendingObservation_ManualConfirmAndDismiss()
        {
            var ledger = NewLedger();

            // 已有箱子 c1（完整快照 50）
            ChestTargetObservation obs = Observation(1);
            int s1 = OpenSession(ledger, obs, out _, out int c1);
            Scan(ledger, s1, "items_b.png:50 . . .", ". . . .");
            ledger.EndChestSession(s1);
            Assert.Equal(50, ledger.Summarize().TotalQuantity);

            // 身份不确定（坐标冲突：视觉像 c1 但玩家坐标很远）→ 待确认，候选 #c1
            int s2 = OpenSession(ledger, Observation(1, posX: 500, posY: 20, posZ: 500), out ChestMatchResult m2, out _);
            Assert.Equal(ChestMatchOutcome.Uncertain, m2.Outcome);
            Scan(ledger, s2, "items_b.png:80 . . .", ". . . .");
            ledger.EndChestSession(s2);

            // 身份不确定（目标观察不可用，无候选）→ 待确认
            int s3 = OpenSession(ledger, Observation(3, failure: "TargetNotStable"), out _, out _);
            Scan(ledger, s3, "items_a.png:99 . . .", ". . . .");
            ledger.EndChestSession(s3);

            InventoryLedgerSummary sum = ledger.Summarize();
            Assert.Equal(50, sum.TotalQuantity);
            Assert.Equal(2, sum.Pending.Count);
            InventoryPendingSummary withCandidate = sum.Pending.Single(p => p.TotalQuantity == 80);
            InventoryPendingSummary noCandidate = sum.Pending.Single(p => p.TotalQuantity == 99);
            Assert.Equal("PlayerPositionConflict", withCandidate.Reason);
            Assert.Contains(c1, withCandidate.CandidateChestIds);
            Assert.Empty(noCandidate.CandidateChestIds);

            // 手动「归入 #c1」→ 覆盖该箱快照（50 → 80）
            Assert.Equal(c1, ledger.ConfirmPendingObservation(withCandidate.ObservationId, c1));
            InventoryLedgerSummary afterMerge = ledger.Summarize();
            Assert.Equal(80, afterMerge.TotalQuantity);
            Assert.Equal(80, afterMerge.Chests.Single(c => c.Id == c1).TotalQuantity);
            Assert.Single(afterMerge.Pending);

            // 手动「确认为新箱」
            int newChest = ledger.ConfirmPendingObservation(noCandidate.ObservationId, 0);
            Assert.True(newChest > 0 && newChest != c1);
            InventoryLedgerSummary afterNew = ledger.Summarize();
            Assert.Equal(179, afterNew.TotalQuantity);          // 80 + 99
            Assert.Empty(afterNew.Pending);

            // 忽略
            int s4 = OpenSession(ledger, Observation(5, failure: "NoTargetObservation"), out _, out _);
            Scan(ledger, s4, "items_d.png:7 . . .", ". . . .");
            ledger.EndChestSession(s4);
            Assert.Single(ledger.Summarize().Pending);
            Assert.True(ledger.DismissPendingObservation(ledger.Summarize().Pending[0].ObservationId));
            Assert.Empty(ledger.Summarize().Pending);
            Assert.Equal(179, ledger.Summarize().TotalQuantity);
        }

        [Fact]
        public void Journal_RecordsIncreasesDecreasesWithDate_AndItemUpdatedAt()
        {
            string path = Path.Combine(_dir, "ledger_journal.json");
            var ledger = new InventoryLedger(path, _catalog, _log);
            ChestTargetObservation obs = Observation(1);

            // 1) 新箱子入库 a=10, b=20 → 日志两条增加记录
            int s1 = OpenSession(ledger, obs, out _, out int c1);
            Scan(ledger, s1, "items_a.png:10 items_b.png:20 . .", ". . . .");
            ledger.EndChestSession(s1);

            InventoryLedgerSummary sum1 = ledger.Summarize();
            Assert.Equal(2, sum1.Journal.Count);
            InventoryJournalSummary ja1 = sum1.Journal.Single(j => j.CanonicalName == "items_a.png");
            InventoryJournalSummary jb1 = sum1.Journal.Single(j => j.CanonicalName == "items_b.png");
            Assert.Equal(10, ja1.Delta);
            Assert.Equal(10, ja1.TotalAfter);
            Assert.Equal($"储物箱 #{c1}", ja1.Source);
            Assert.NotEqual(DateTime.MinValue, ja1.Timestamp);
            Assert.Equal(20, jb1.Delta);
            Assert.Equal(20, jb1.TotalAfter);

            DateTime firstSeen = ja1.Timestamp;
            Assert.Equal(firstSeen, sum1.Rows.Single(r => r.CanonicalName == "items_a.png").LastUpdatedAt);

            // 2) 同一箱子内容变化：a 不变、b 20 → 5（减少 15）→ 只记录 b 的减少，带减少后的总数
            int s2 = OpenSession(ledger, obs, out ChestMatchResult m2, out _);
            Assert.Equal(ChestMatchOutcome.Matched, m2.Outcome);
            Scan(ledger, s2, "items_a.png:10 items_b.png:5 . .", ". . . .");
            ledger.EndChestSession(s2);

            InventoryLedgerSummary sum2 = ledger.Summarize();
            Assert.Equal(3, sum2.Journal.Count);
            InventoryJournalSummary latest = sum2.Journal[0];     // 最新在上
            Assert.Equal("items_b.png", latest.CanonicalName);
            Assert.Equal(-15, latest.Delta);
            Assert.Equal(5, latest.TotalAfter);
            Assert.Equal(15, sum2.TotalQuantity);
            // a 没变，最近变动时间仍是第一次入库时间
            Assert.Equal(firstSeen, sum2.Rows.Single(r => r.CanonicalName == "items_a.png").LastUpdatedAt);

            // 3) 背包快照：a=7 → 仓库 a 由 10 → 17（+7，来源「背包」）
            ledger.ApplySessionScan(0, new InventoryScanResult
            {
                Panel = InventoryPanelKind.Bag,
                ScannedAt = DateTime.Now,
                Grids = new[]
                {
                    new InventoryGridScan
                    {
                        GridId = "bag",
                        SourceKey = InventoryLedger.BagSource,
                        SourceLabel = "背包",
                        Cells = ChestGrid("items_a.png:7 . . .").Cells,
                    },
                },
            });

            InventoryLedgerSummary sum3 = ledger.Summarize();
            Assert.Equal(4, sum3.Journal.Count);
            InventoryJournalSummary bagEntry = sum3.Journal[0];
            Assert.Equal("items_a.png", bagEntry.CanonicalName);
            Assert.Equal(7, bagEntry.Delta);
            Assert.Equal(17, bagEntry.TotalAfter);
            Assert.Equal("背包", bagEntry.Source);
            Assert.True(sum3.Rows.Single(r => r.CanonicalName == "items_a.png").LastUpdatedAt >= firstSeen);

            // 4) 持久化后重新加载：日志与最近变动时间保留
            var reloaded = new InventoryLedger(path, _catalog, _log);
            InventoryLedgerSummary persisted = reloaded.Summarize();
            Assert.Equal(4, persisted.Journal.Count);
            Assert.Equal("背包", persisted.Journal[0].Source);
            Assert.Equal(22, persisted.TotalQuantity);            // a 17 + b 5
        }

        [Fact]
        public void Journal_ClearResetsJournal()
        {
            var ledger = NewLedger();
            int s1 = OpenSession(ledger, Observation(1), out _, out _);
            Scan(ledger, s1, "items_a.png:10 . . .", ". . . .");
            ledger.EndChestSession(s1);
            Assert.Single(ledger.Summarize().Journal);

            ledger.Clear();
            InventoryLedgerSummary cleared = ledger.Summarize();
            Assert.Empty(cleared.Journal);
            Assert.Equal(0, cleared.TotalQuantity);
        }

        // ================= 目标观察（打开前历史帧） =================

        [Fact]
        public void HistoryBuffer_BuildsStableTargetObservation()
        {
            using var frame = MakePatternedFrame(320, 180, seed: 11, unstable: false);
            var buffer = new FrameHistoryBuffer();
            long openTick = 100_000;
            for (int i = 0; i < 24; i++)
                buffer.Push(frame, sequence: i, tickMs: openTick - 1250 + i * 50);

            var player = new PlayerCoordinateSnapshot { World = "主世界", X = 6719, Y = 8, Z = 6435, TickMs = openTick };
            ChestTargetObservation obs = buffer.BuildObservation("Obs_0001", new DateTime(2027, 1, 1), openTick, player);

            Assert.True(obs.IsUsable);
            Assert.Equal("", obs.FailureReason);
            Assert.True(obs.Confidence >= 0.99);
            Assert.True(obs.SampleFrames >= 20);
            Assert.Equal(320, obs.FrameWidth);
            Assert.Equal(180, obs.FrameHeight);
            Assert.True(obs.RegionWidth > 0 && obs.RegionHeight > 0);
            // 目标区域以准星（画面中心）为中心
            Assert.InRange(Math.Abs((obs.RegionX + obs.RegionWidth / 2.0) - 160.0), 0.0, 1.5);
            Assert.InRange(Math.Abs((obs.RegionY + obs.RegionHeight / 2.0) - 90.0), 0.0, 1.5);
            Assert.Equal(256, Convert.FromBase64String(obs.TargetFeatures).Length);
            Assert.Equal(576, Convert.FromBase64String(obs.SurroundingFeatures).Length);
            Assert.True(obs.HasPlayerPosition);
            Assert.Equal(6719, obs.PlayerX);
            Assert.Equal("", obs.CameraDirection);                          // 无可靠来源，保持为空
        }

        [Fact]
        public void HistoryBuffer_UnstableView_ReportsTargetNotStable()
        {
            var buffer = new FrameHistoryBuffer();
            long openTick = 200_000;
            using Mat frameA = MakePatternedFrame(320, 180, seed: 21, unstable: false);
            using Mat frameB = MakePatternedFrame(320, 180, seed: 99, unstable: true);
            for (int i = 0; i < 24; i++)
                buffer.Push(i % 2 == 0 ? frameA : frameB, sequence: i, tickMs: openTick - 1250 + i * 50);

            ChestTargetObservation obs = buffer.BuildObservation("Obs_0002", new DateTime(2027, 1, 1), openTick, null);

            Assert.False(obs.IsUsable);
            Assert.Equal("TargetNotStable", obs.FailureReason);
            Assert.True(obs.Confidence < ChestIdentityMatcher.MinObservationConfidence);
            Assert.False(obs.HasPlayerPosition);                            // 没有坐标来源 → 不伪造
            ChestMatchResult match = ChestIdentityMatcher.Match(obs, Array.Empty<InventoryChestRecord>());
            Assert.Equal(ChestMatchOutcome.Uncertain, match.Outcome);
            Assert.Equal("TargetNotStable", match.Reason);
        }

        [Fact]
        public void HistoryBuffer_InsufficientFrames_ReportsFailure()
        {
            var buffer = new FrameHistoryBuffer();
            long openTick = 300_000;
            using Mat frame = MakePatternedFrame(320, 180, seed: 31, unstable: false);
            buffer.Push(frame, sequence: 1, tickMs: openTick - 10); // 落在打开前排除的最近时间段内

            ChestTargetObservation obs = buffer.BuildObservation("Obs_0003", new DateTime(2027, 1, 1), openTick, null);
            Assert.False(obs.IsUsable);
            Assert.Equal("InsufficientHistoryFrames", obs.FailureReason);
            Assert.Equal(0, obs.SampleFrames);
        }

        [Fact]
        public void HistoryBuffer_SameSequenceStoredOnce_AndCapacityBounded()
        {
            var buffer = new FrameHistoryBuffer();
            using Mat frame = MakePatternedFrame(160, 90, seed: 41, unstable: false);
            Assert.True(buffer.Push(frame, sequence: 1, tickMs: 10_000));
            Assert.False(buffer.Push(frame, sequence: 1, tickMs: 10_020));
            Assert.Equal(1, buffer.Count);

            for (int i = 2; i <= 300; i++)
                buffer.Push(frame, sequence: i, tickMs: 10_000 + i * 50);
            Assert.True(buffer.Count <= FrameHistoryBuffer.MaxSamples);
        }

        [Fact]
        public void Matcher_FlatPatches_AreNotComparable()
        {
            byte[] flat = new byte[256];
            byte[] flat2 = new byte[256];
            Array.Fill(flat2, (byte)200);
            Assert.Equal(0.0, ChestIdentityMatcher.PatchSimilarity(flat, flat2));
            Assert.Equal(0.0, ChestIdentityMatcher.Ncc(new byte[576], new byte[576]));
        }

        // ================= 辅助方法 =================

        private InventoryLedger NewLedger(string name = "ledger.json")
            => new(Path.Combine(_dir, name), _catalog, _log);

        private static byte[] Pattern(int length, int seed)
        {
            var rnd = new Random(seed);
            var data = new byte[length];
            for (int i = 0; i < length; i++) data[i] = (byte)(40 + rnd.Next(0, 160));
            return data;
        }

        private static ChestTargetObservation Observation(
            int seed, int? posX = 100, int posY = 20, int posZ = 100, string world = "主世界",
            double confidence = 0.95, string failure = "")
        {
            var obs = new ChestTargetObservation
            {
                ObservationId = $"Obs_{seed:0000}",
                Timestamp = new DateTime(2027, 1, 1, 12, 0, seed % 60),
                FrameWidth = 1904,
                FrameHeight = 1067,
                RegionX = 714,
                RegionY = 320,
                RegionWidth = 256,
                RegionHeight = 256,
                TargetFeatures = Convert.ToBase64String(Pattern(256, seed * 2 + 1)),
                SurroundingFeatures = Convert.ToBase64String(Pattern(576, seed * 2 + 2)),
                Confidence = confidence,
                SampleFrames = 20,
                FailureReason = failure,
            };
            if (posX.HasValue)
            {
                obs.HasPlayerPosition = true;
                obs.PlayerWorld = world;
                obs.PlayerX = posX.Value;
                obs.PlayerY = posY;
                obs.PlayerZ = posZ;
            }
            return obs;
        }

        private static ChestTargetObservation CustomObservation(byte[] target, byte[] scene, int posX)
        {
            return new ChestTargetObservation
            {
                ObservationId = "Obs_custom",
                Timestamp = new DateTime(2027, 1, 1, 12, 0, 0),
                FrameWidth = 1904,
                FrameHeight = 1067,
                RegionX = 714,
                RegionY = 320,
                RegionWidth = 256,
                RegionHeight = 256,
                TargetFeatures = Convert.ToBase64String(target),
                SurroundingFeatures = Convert.ToBase64String(scene),
                Confidence = 0.95,
                SampleFrames = 20,
                HasPlayerPosition = true,
                PlayerWorld = "主世界",
                PlayerX = posX,
                PlayerY = 20,
                PlayerZ = posX,
            };
        }

        private static int OpenSession(InventoryLedger ledger, ChestTargetObservation obs, out ChestMatchResult match, out int chestId)
        {
            int sessionId = ledger.AllocateSessionId();
            match = ledger.MatchChest(obs);
            chestId = ledger.BeginChestSession(sessionId, obs, match);
            return sessionId;
        }

        private static void Scan(InventoryLedger ledger, int sessionId, params string[] rowSpecs)
        {
            ledger.ApplySessionScan(sessionId, new InventoryScanResult
            {
                Panel = InventoryPanelKind.Chest,
                ScannedAt = DateTime.Now,
                Grids = new[] { ChestGrid(rowSpecs) },
            });
        }

        /// <summary>按文本规格构造储物箱网格：每行 4 列，"." = 空, "?" = 未识别, "C" = 遮挡, "name:qty" = 已识别堆叠。</summary>
        private static InventoryGridScan ChestGrid(params string[] rowSpecs)
        {
            var cells = new List<InventoryCellResult>();
            for (int r = 0; r < rowSpecs.Length; r++)
            {
                string[] cols = rowSpecs[r].Split(' ');
                for (int c = 0; c < cols.Length; c++)
                {
                    string t = cols[c];
                    InventoryCellStatus status;
                    string name = "";
                    int? qty = null;
                    if (t == ".")
                    {
                        status = InventoryCellStatus.Empty;
                    }
                    else if (t == "?")
                    {
                        status = InventoryCellStatus.Unknown;
                    }
                    else if (t == "C")
                    {
                        status = InventoryCellStatus.Covered;
                    }
                    else
                    {
                        status = InventoryCellStatus.Ok;
                        int idx = t.LastIndexOf(':');
                        name = t.Substring(0, idx);
                        qty = int.Parse(t.Substring(idx + 1));
                    }
                    cells.Add(new InventoryCellResult
                    {
                        Row = r,
                        Col = c,
                        Status = status,
                        Name = name,
                        CanonicalName = name,
                        Quantity = qty,
                    });
                }
            }
            return new InventoryGridScan
            {
                GridId = InventoryScanner.GridChestRightId,
                SourceKey = InventoryLedger.ChestSource,
                SourceLabel = "储物箱",
                Cells = cells,
            };
        }

        private static Mat MakePatternedFrame(int width, int height, int seed, bool unstable)
        {
            var rnd = new Random(seed);
            var mat = new Mat(height, width, MatType.CV_8UC3);
            var data = new byte[height * width * 3];
            rnd.NextBytes(data);
            System.Runtime.InteropServices.Marshal.Copy(data, 0, mat.Data, data.Length);
            if (unstable)
            {
                // 让中心区域明显不同
                for (int i = 0; i < data.Length; i += 3) data[i] = (byte)(255 - data[i]);
                System.Runtime.InteropServices.Marshal.Copy(data, 0, mat.Data, data.Length);
            }
            return mat;
        }

        private sealed class TestLog : ILogService
        {
            public ObservableCollection<LogEntry> Logs { get; } = new();
            public List<string> Lines { get; } = new();
            public event Action? LogAdded { add { } remove { } }

            public void Log(NG_bear.core.Logging.LogLevel level, string module, string message)
            {
                lock (Lines) Lines.Add($"[{level}] {module}: {message}");
            }

            public void Info(string module, string message) => Log(NG_bear.core.Logging.LogLevel.Info, module, message);
            public void Action(string module, string message) => Log(NG_bear.core.Logging.LogLevel.Action, module, message);
            public void Warning(string module, string message) => Log(NG_bear.core.Logging.LogLevel.Warning, module, message);
            public void Error(string module, string message) => Log(NG_bear.core.Logging.LogLevel.Error, module, message);
            public void Detail(string module, string message) => Log(NG_bear.core.Logging.LogLevel.Detail, module, message);
        }
    }
}
