using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace NG_bear.core.Inventory
{
    /// <summary>箱子身份匹配结果类别（对应任务书第二阶段）。</summary>
    public enum ChestMatchOutcome
    {
        /// <summary>证据不足：不合并、不新建确认箱子，保存为待确认观察。</summary>
        Uncertain = 0,
        /// <summary>有足够证据确认是已有箱子。</summary>
        Matched = 1,
        /// <summary>有足够证据确认目标是另一个不同的箱子。</summary>
        NewChest = 2,
    }

    /// <summary>
    /// 打开储物箱前，从历史帧里提取的准星目标观察。持久化到账本，作为该箱子的视觉参考。
    /// 没有可靠来源的字段保持为空（不伪造）：相机朝向当前无来源恒为空；
    /// 玩家坐标来自坐标识别器（若不可用则 HasPlayerPosition = false）。
    /// </summary>
    public sealed class ChestTargetObservation
    {
        public string ObservationId { get; set; } = "";
        public DateTime Timestamp { get; set; }
        public int FrameWidth { get; set; }
        public int FrameHeight { get; set; }

        /// <summary>准星目标区域（实际帧客户区像素坐标 x,y,w,h）。</summary>
        public int RegionX { get; set; }
        public int RegionY { get; set; }
        public int RegionWidth { get; set; }
        public int RegionHeight { get; set; }

        /// <summary>目标区域 16×16 灰度描述子（Base64）。</summary>
        public string TargetFeatures { get; set; } = "";
        /// <summary>周围场景 32×18 灰度缩略（Base64）。</summary>
        public string SurroundingFeatures { get; set; } = "";

        /// <summary>玩家坐标（仅辅助证据，绝不单独作为箱子身份依据）。</summary>
        public bool HasPlayerPosition { get; set; }
        public string PlayerWorld { get; set; } = "";
        public int PlayerX { get; set; }
        public int PlayerY { get; set; }
        public int PlayerZ { get; set; }

        /// <summary>当前打开的储物箱世界坐标（由箱子位置插件直接导入；无插件时为空）。</summary>
        public bool HasChestPosition { get; set; }
        public int ChestX { get; set; }
        public int ChestY { get; set; }
        public int ChestZ { get; set; }

        /// <summary>相机朝向：当前没有可靠来源，恒为空字符串。</summary>
        public string CameraDirection { get; set; } = "";

        /// <summary>
        /// 目标观察置信度（0~1）：打开前历史窗口内，目标区域与参考帧保持一致的帧占比。
        /// 不是人为评分，直接反映目标在打开瞬间是否稳定可见。
        /// </summary>
        public double Confidence { get; set; }
        /// <summary>参与计算的历史帧数量。</summary>
        public int SampleFrames { get; set; }

        /// <summary>无法形成有效目标观察的原因；空字符串 = 有效。</summary>
        public string FailureReason { get; set; } = "";

        [JsonIgnore]
        public bool IsUsable => FailureReason.Length == 0 && TargetFeatures.Length > 0;

        /// <summary>复制一份用于写入箱子参考（避免与运行时会话对象共享引用）。</summary>
        public ChestTargetObservation Clone() => new()
        {
            ObservationId = ObservationId,
            Timestamp = Timestamp,
            FrameWidth = FrameWidth,
            FrameHeight = FrameHeight,
            RegionX = RegionX,
            RegionY = RegionY,
            RegionWidth = RegionWidth,
            RegionHeight = RegionHeight,
            TargetFeatures = TargetFeatures,
            SurroundingFeatures = SurroundingFeatures,
            HasPlayerPosition = HasPlayerPosition,
            PlayerWorld = PlayerWorld,
            PlayerX = PlayerX,
            PlayerY = PlayerY,
            PlayerZ = PlayerZ,
            HasChestPosition = HasChestPosition,
            ChestX = ChestX,
            ChestY = ChestY,
            ChestZ = ChestZ,
            CameraDirection = CameraDirection,
            Confidence = Confidence,
            SampleFrames = SampleFrames,
            FailureReason = FailureReason,
        };
    }

    /// <summary>一次箱子身份匹配的结论（用于会话决策与日志）。</summary>
    public sealed class ChestMatchResult
    {
        public ChestMatchOutcome Outcome { get; init; }
        /// <summary>Matched 时为已有箱子编号；NewChest/Uncertain 时为 0。</summary>
        public int ChestId { get; init; }
        /// <summary>可能的候选箱子编号（Uncertain 时保留，供后续观察再次匹配）。</summary>
        public IReadOnlyList<int> Candidates { get; init; } = Array.Empty<int>();
        public double Confidence { get; init; }
        public double TargetSimilarity { get; init; }
        public double SceneSimilarity { get; init; }
        public string Evidence { get; init; } = "";
        /// <summary>Uncertain 的原因（如 InsufficientVisualEvidence / TargetNotStable）。</summary>
        public string Reason { get; init; } = "";

        public string OutcomeText => Outcome switch
        {
            ChestMatchOutcome.Matched => "Matched",
            ChestMatchOutcome.NewChest => "NewChest",
            _ => "Uncertain",
        };
    }

    /// <summary>
    /// 基于视觉证据的储物箱身份匹配。
    ///
    /// 证据使用规则（对应任务书 4.1 / 4.4）：
    ///   · 只使用「打开前准星目标观察」的视觉特征：准星目标区域（第一视觉证据）+ 周围场景缩略（环境证据）；
    ///   · 玩家坐标只做「一致性排除」：两边坐标都可用且相距很远时直接排除该候选；绝不因坐标相同/接近就判定同一箱子；
    ///   · 绝不使用箱子内部物品（内容/数量）作为身份依据；
    ///   · 旧数据（没有视觉参考的 legacy 记录）不参与自动匹配，永远不会被自动合并；
    ///   · 证据不足（观察不可用 / 不稳定 / 仅存在模糊候选 / 最佳与次佳差距不足）一律返回 Uncertain，不猜测。
    /// </summary>
    public static class ChestIdentityMatcher
    {
        /// <summary>目标观察置信度下限：低于它视为目标不稳定（快速转动视角等）。</summary>
        public const double MinObservationConfidence = 0.60;
        /// <summary>Matched：目标区域 NCC 下限。</summary>
        public const double TargetMatchMin = 0.90;
        /// <summary>Matched：周围场景 NCC 下限。</summary>
        public const double SceneMatchMin = 0.85;
        /// <summary>可能同一箱（候选门槛）：目标区域 NCC 下限。</summary>
        public const double TargetPossibleMin = 0.55;
        /// <summary>可能同一箱（候选门槛）：周围场景 NCC 下限。</summary>
        public const double ScenePossibleMin = 0.50;
        /// <summary>Matched 要求最佳候选与次佳候选的综合分差下限。</summary>
        public const double CandidateMargin = 0.03;
        /// <summary>两边玩家坐标都有且水平/垂直差超过该值（格）→ 不可能是同一个箱子。</summary>
        public const int PlayerPositionFar = 16;

        private const int PatchSide = 16;
        private const int PatchBytes = PatchSide * PatchSide;

        public static ChestMatchResult Match(ChestTargetObservation? observation, IReadOnlyList<InventoryChestRecord>? chests)
        {
            if (observation == null)
                return Uncertain("NoTargetObservation", "None", 0, 0, Array.Empty<int>());

            // 有箱子位置时：同一坐标直接认定为同一箱子（位置优先于视觉，即使没有历史帧也能识别）
            if (observation.HasChestPosition && chests != null)
            {
                foreach (InventoryChestRecord? chest in chests)
                {
                    if (chest == null || chest.IdentityReference == null) continue;
                    ChestTargetObservation reference = chest.IdentityReference;
                    if (!reference.HasChestPosition) continue;
                    if (reference.ChestX == observation.ChestX &&
                        reference.ChestY == observation.ChestY &&
                        reference.ChestZ == observation.ChestZ)
                    {
                        return new ChestMatchResult
                        {
                            Outcome = ChestMatchOutcome.Matched,
                            ChestId = chest.Id,
                            Confidence = 1.0,
                            TargetSimilarity = 1.0,
                            SceneSimilarity = 1.0,
                            Evidence = "ChestPosition",
                        };
                    }
                }
            }

            if (!observation.IsUsable)
            {
                // 位置已知且没有同坐标箱子：位置本身就是可靠身份，直接判新箱
                if (observation.HasChestPosition)
                {
                    return new ChestMatchResult
                    {
                        Outcome = ChestMatchOutcome.NewChest,
                        Evidence = "ChestPositionNew",
                    };
                }
                return Uncertain(observation.FailureReason.Length > 0 ? observation.FailureReason : "NoTargetObservation",
                    "None", 0, 0, Array.Empty<int>());
            }

            if (observation.Confidence < MinObservationConfidence)
            {
                if (observation.HasChestPosition)
                {
                    return new ChestMatchResult
                    {
                        Outcome = ChestMatchOutcome.NewChest,
                        Evidence = "ChestPositionNew",
                    };
                }
                return Uncertain("LowObservationConfidence", "TargetStability", 0, 0, Array.Empty<int>());
            }

            byte[]? target = Decode(observation.TargetFeatures);
            byte[]? scene = Decode(observation.SurroundingFeatures);
            if (target == null || target.Length != PatchBytes || scene == null)
            {
                if (observation.HasChestPosition)
                {
                    return new ChestMatchResult
                    {
                        Outcome = ChestMatchOutcome.NewChest,
                        Evidence = "ChestPositionNew",
                    };
                }
                return Uncertain("InvalidObservationFeatures", "None", 0, 0, Array.Empty<int>());
            }

            var scored = new List<CandidateScore>();      // 位置不冲突的候选（可参与 Matched / 可能候选）
            var farScored = new List<CandidateScore>();   // 视觉相似但玩家坐标相距过远：不合并也不直接判新箱
            if (chests != null)
            {
                foreach (InventoryChestRecord? chest in chests)
                {
                    if (chest == null || chest.IdentityReference == null || !chest.IdentityReference.IsUsable) continue;
                    // 位置已知且与本次不同：一定是不同箱子，不参与视觉匹配
                    if (observation.HasChestPosition && chest.IdentityReference.HasChestPosition &&
                        (chest.IdentityReference.ChestX != observation.ChestX ||
                         chest.IdentityReference.ChestY != observation.ChestY ||
                         chest.IdentityReference.ChestZ != observation.ChestZ))
                        continue;

                    byte[]? refTarget = Decode(chest.IdentityReference.TargetFeatures);
                    byte[]? refScene = Decode(chest.IdentityReference.SurroundingFeatures);
                    if (refTarget == null || refTarget.Length != PatchBytes || refScene == null) continue;
                    if (scene.Length != refScene.Length) continue;

                    double t = PatchSimilarity(target, refTarget);
                    double s = Ncc(scene, refScene);
                    var score = new CandidateScore(chest.Id, t, s);
                    if (IsPlayerPositionFar(observation, chest.IdentityReference)) farScored.Add(score);
                    else scored.Add(score);
                }
            }

            if (scored.Count == 0 && farScored.Count == 0)
            {
                // 观察有效、且没有任何可比较的视觉参考（旧记录不参与比较）→ 新箱子
                return new ChestMatchResult
                {
                    Outcome = ChestMatchOutcome.NewChest,
                    Evidence = "NoSimilarReference",
                    TargetSimilarity = 0,
                    SceneSimilarity = 0,
                };
            }

            if (scored.Count > 0)
            {
                scored.Sort((a, b) =>
                {
                    int cmp = b.Score.CompareTo(a.Score);
                    return cmp != 0 ? cmp : a.ChestId.CompareTo(b.ChestId);
                });

                CandidateScore best = scored[0];
                double margin = scored.Count == 1 ? double.MaxValue : best.Score - scored[1].Score;

                if (best.Target >= TargetMatchMin && best.Scene >= SceneMatchMin && margin >= CandidateMargin)
                {
                    return new ChestMatchResult
                    {
                        Outcome = ChestMatchOutcome.Matched,
                        ChestId = best.ChestId,
                        Confidence = best.Score,
                        TargetSimilarity = best.Target,
                        SceneSimilarity = best.Scene,
                        Evidence = "TargetPatch+SurroundingScene",
                    };
                }

                var possible = new List<int>();
                foreach (CandidateScore c in scored)
                {
                    if (c.Target >= TargetPossibleMin && c.Scene >= ScenePossibleMin) possible.Add(c.ChestId);
                }

                if (possible.Count > 0)
                {
                    // 有候选但证据不足 / 存在竞争候选 → 不合并，保留候选与观察记录
                    return new ChestMatchResult
                    {
                        Outcome = ChestMatchOutcome.Uncertain,
                        Candidates = possible,
                        Confidence = best.Score,
                        TargetSimilarity = best.Target,
                        SceneSimilarity = best.Scene,
                        Evidence = "TargetPatch+SurroundingScene",
                        Reason = margin < CandidateMargin && best.Target >= TargetMatchMin && best.Scene >= SceneMatchMin
                            ? "AmbiguousCandidates"
                            : "InsufficientVisualEvidence",
                    };
                }
            }

            // 视觉上与某个已有箱子很像，但玩家坐标相距过远（辅助约束冲突）→ 不合并，也不直接认定新箱
            var conflict = new List<int>();
            double conflictScore = 0, conflictT = 0, conflictS = 0;
            foreach (CandidateScore c in farScored)
            {
                if (c.Target < TargetMatchMin || c.Scene < SceneMatchMin) continue;
                conflict.Add(c.ChestId);
                if (c.Score > conflictScore)
                {
                    conflictScore = c.Score;
                    conflictT = c.Target;
                    conflictS = c.Scene;
                }
            }
            if (conflict.Count > 0)
            {
                return new ChestMatchResult
                {
                    Outcome = ChestMatchOutcome.Uncertain,
                    Candidates = conflict,
                    Confidence = conflictScore,
                    TargetSimilarity = conflictT,
                    SceneSimilarity = conflictS,
                    Evidence = "TargetPatch+SurroundingScene",
                    Reason = "PlayerPositionConflict",
                };
            }

            // 观察有效，且与所有已有视觉参考明确不同 → 新箱子
            double bestTarget = 0, bestScene = 0, bestScore = 0;
            foreach (CandidateScore c in scored.Concat(farScored))
            {
                if (c.Score > bestScore)
                {
                    bestScore = c.Score;
                    bestTarget = c.Target;
                    bestScene = c.Scene;
                }
            }
            return new ChestMatchResult
            {
                Outcome = ChestMatchOutcome.NewChest,
                Confidence = bestScore,
                TargetSimilarity = bestTarget,
                SceneSimilarity = bestScene,
                Evidence = "NoSimilarReference",
            };
        }

        private static ChestMatchResult Uncertain(string reason, string evidence, double confidence, double bestScore, IReadOnlyList<int> candidates)
            => new()
            {
                Outcome = ChestMatchOutcome.Uncertain,
                Candidates = candidates,
                Confidence = confidence,
                Evidence = evidence,
                Reason = reason,
            };

        /// <summary>玩家坐标远距离排除（辅助约束，不是身份依据）：世界不同或距离超过阈值 → 直接排除。</summary>
        private static bool IsPlayerPositionFar(ChestTargetObservation a, ChestTargetObservation b)
        {
            if (!a.HasPlayerPosition || !b.HasPlayerPosition) return false;
            if (!string.IsNullOrEmpty(a.PlayerWorld) && !string.IsNullOrEmpty(b.PlayerWorld)
                && !string.Equals(a.PlayerWorld, b.PlayerWorld, StringComparison.Ordinal))
                return true;
            return Math.Abs(a.PlayerX - b.PlayerX) > PlayerPositionFar
                || Math.Abs(a.PlayerY - b.PlayerY) > PlayerPositionFar
                || Math.Abs(a.PlayerZ - b.PlayerZ) > PlayerPositionFar;
        }

        public static byte[]? Decode(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            try
            {
                return Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        /// 目标区域相似度：16×16 灰度描述子允许 ±1 像素平移后取最大 NCC（容忍轻微视角 / 像素抖动）。
        /// 任一方没有纹理（方差过小）时返回 0，视为不可比较。
        /// </summary>
        public static double PatchSimilarity(byte[]? a, byte[]? b)
        {
            if (a == null || b == null || a.Length != PatchBytes || b.Length != PatchBytes) return 0;

            double best = 0;
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    double v = NccShifted(a, b, dx, dy, PatchSide);
                    if (v > best) best = v;
                }
            }
            return best;
        }

        /// <summary>零均值归一化互相关；任一方方差过小（无纹理 / 纯色）返回 0。</summary>
        public static double Ncc(byte[]? a, byte[]? b)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0) return 0;
            return NccCore(a, b, a.Length);
        }

        private static double NccShifted(byte[] a, byte[] b, int dx, int dy, int side)
        {
            int w = side - Math.Abs(dx);
            int h = side - Math.Abs(dy);
            if (w <= 0 || h <= 0) return 0;

            int ax = dx > 0 ? dx : 0;
            int bx = dx > 0 ? 0 : -dx;
            int ay = dy > 0 ? dy : 0;
            int by = dy > 0 ? 0 : -dy;

            double sumA = 0, sumB = 0, sumAA = 0, sumBB = 0, sumAB = 0;
            int n = w * h;
            for (int y = 0; y < h; y++)
            {
                int rowA = (ay + y) * side;
                int rowB = (by + y) * side;
                for (int x = 0; x < w; x++)
                {
                    double va = a[rowA + ax + x];
                    double vb = b[rowB + bx + x];
                    sumA += va;
                    sumB += vb;
                    sumAA += va * va;
                    sumBB += vb * vb;
                    sumAB += va * vb;
                }
            }
            return FinishNcc(n, sumA, sumB, sumAA, sumBB, sumAB);
        }

        private static double NccCore(byte[] a, byte[] b, int n)
        {
            double sumA = 0, sumB = 0, sumAA = 0, sumBB = 0, sumAB = 0;
            for (int i = 0; i < n; i++)
            {
                double va = a[i];
                double vb = b[i];
                sumA += va;
                sumB += vb;
                sumAA += va * va;
                sumBB += vb * vb;
                sumAB += va * vb;
            }
            return FinishNcc(n, sumA, sumB, sumAA, sumBB, sumAB);
        }

        private static double FinishNcc(int n, double sumA, double sumB, double sumAA, double sumBB, double sumAB)
        {
            double varA = sumAA - sumA * sumA / n;
            double varB = sumBB - sumB * sumB / n;
            // 方差过小（无纹理 / 纯色块）时相似度没有意义：返回 0，避免把两片纯色误判为同一目标
            if (varA < 1e-3 || varB < 1e-3) return 0;
            double denom = Math.Sqrt(varA * varB);
            if (denom <= 1e-9) return 0;
            return (sumAB - sumA * sumB / n) / denom;
        }

        private readonly struct CandidateScore
        {
            public CandidateScore(int chestId, double target, double scene)
            {
                ChestId = chestId;
                Target = target;
                Scene = scene;
                Score = target * 0.5 + scene * 0.5;
            }

            public int ChestId { get; }
            public double Target { get; }
            public double Scene { get; }
            public double Score { get; }
        }
    }
}
