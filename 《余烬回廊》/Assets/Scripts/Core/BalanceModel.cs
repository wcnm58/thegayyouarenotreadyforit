using System;

namespace EmberCorridor
{
    /// <summary>
    /// v5.2 难度曲线测算模型（纯逻辑，不参与运行期战斗；供测试与策划表核对）。
    ///
    /// 目的：回答「玩家每一关大概有多强、怪物该长多快」。以首次通关一周目 21 关为参考流程，假设：
    /// - 击杀掉落：每只敌人 12% 概率掉 1 个武器碎片（期望值计算）；通关奖励普通关 6 / 首领关 15；
    /// - 强化石充足（武器升级所需强化石 = 碎片花费 × 2，而掉落远多于需求），因此只看武器碎片；
    /// - 只用开局两把武器（弓箭 / 火枪）「均摊升级」——每级花费线性上涨，均摊是同碎片总量下总 DPS 最高的点法；
    ///   新武器解锁（8 碎片 + 20 强化石 / 把）改变的是战术选择，不计入成长曲线；
    /// - 符石与天赋增伤不计入：它们是这条曲线之上的缓冲，用来让高峰关更从容；
    /// - 防守关按 1.0 只/秒 + 两波精英共 10 只估算击杀数；首领关按约 10 只召唤物估算碎片收入。
    /// 本关的武器倍率取「进入该关时」（即上一关结算奖励已消费后）的等级，因为本关奖励要到通关才入账。
    /// </summary>
    public static class BalanceModel
    {
        public const float ShardDropChance = 0.12f;     // 每次击杀掉落 1 个武器碎片的概率
        public const int NormalClearShards = 6;         // 普通关通关奖励武器碎片
        public const int BossClearShards = 15;          // 首领关通关奖励武器碎片
        public const float MaterialDropAvg = 1.15f;     // 每只敌人平均强化石掉落（冲锋兵 / 射手 1、盾兵 2）
        public const float DefendKillsPerSecond = 1.0f; // 防守关平均击杀速率（受同屏上限与清怪速度约束）
        public const int DefendEliteKills = 10;         // 防守关 50% / 85% 两波精英（各 3 盾兵 + 2 冲锋兵）
        public const int BossMinionKills = 10;          // 首领战期间约击杀的召唤物数量
        public const float BowDpsWeight = 29.75f;       // 弓箭 Lv1 持续 DPS（含装填）
        public const float MusketDpsWeight = 32.9f;     // 火枪 Lv1 持续 DPS（含装填）
        public const float BaselineEnemyHp = 50f;       // 基准怪物（冲锋兵）Lv1 血量
        private const float BossBarCount = 3f;

        private static bool _built;
        private static float[] _weaponMult;
        private static int[] _bowLv;
        private static int[] _musketLv;
        private static float[] _cumShards;
        private static float[] _cumMaterials;

        /// <summary>该关预期击杀数：推进关 = 名册总数；防守关 = 时长 × 1.0/s + 10 只精英；首领关 = 约 10 只召唤物。</summary>
        public static int ExpectedKills(int levelIndex)
        {
            LevelDef d = LevelDatabase.Levels[levelIndex];
            if (d.type == LevelType.Advance) return d.spawns.Count;
            if (d.type == LevelType.Defend) return (int)Math.Round(d.defendDuration * DefendKillsPerSecond) + DefendEliteKills;
            return BossMinionKills;
        }

        private static void EnsureBuilt()
        {
            if (_built) return;
            int n = LevelDatabase.LevelCount;
            _weaponMult = new float[n];
            _bowLv = new int[n];
            _musketLv = new int[n];
            _cumShards = new float[n];
            _cumMaterials = new float[n];

            float shards = 0f;      // 尚未花掉的武器碎片
            float earnedShards = 0f;
            float earnedMats = 0f;
            int bow = 1, musket = 1;
            for (int i = 0; i < n; i++)
            {
                // 进入本关时的状态（上一关奖励已消费）
                _bowLv[i] = bow;
                _musketLv[i] = musket;
                float db = 1f + MetaProgress.LevelDamageBonus * (bow - 1);
                float dm = 1f + MetaProgress.LevelDamageBonus * (musket - 1);
                _weaponMult[i] = (BowDpsWeight * db + MusketDpsWeight * dm) / (BowDpsWeight + MusketDpsWeight);
                _cumShards[i] = earnedShards;
                _cumMaterials[i] = earnedMats;

                // 本关奖励入账（通关时结算）
                LevelDef d = LevelDatabase.Levels[i];
                int kills = ExpectedKills(i);
                float gainShards = kills * ShardDropChance + (d.IsBossStage ? BossClearShards : NormalClearShards);
                shards += gainShards;
                earnedShards += gainShards;
                earnedMats += kills * MaterialDropAvg + (d.IsBossStage ? 12f : 0f);

                // 在营地均摊升级：买「下一级更便宜」的那把（同价先弓箭），买不起就停
                while (true)
                {
                    int cb = bow < MetaProgress.MaxWeaponLv ? MetaProgress.UpgradeShardCost(bow) : int.MaxValue;
                    int cm = musket < MetaProgress.MaxWeaponLv ? MetaProgress.UpgradeShardCost(musket) : int.MaxValue;
                    int cheapest = Math.Min(cb, cm);
                    if (cheapest == int.MaxValue || shards < cheapest) break;
                    shards -= cheapest;
                    if (cb <= cm) bow++; else musket++;
                }
            }
            _built = true;
        }

        /// <summary>进入该关时的主武器等级（弓箭 / 火枪）。</summary>
        public static void WeaponLevels(int levelIndex, out int bowLv, out int musketLv)
        {
            EnsureBuilt();
            bowLv = _bowLv[levelIndex];
            musketLv = _musketLv[levelIndex];
        }

        /// <summary>进入该关时的武器伤害倍率（弓箭 / 火枪按基础持续 DPS 加权；Lv1 = 1.00，满级 = 1.54）。</summary>
        public static float WeaponMultiplier(int levelIndex)
        {
            EnsureBuilt();
            return _weaponMult[levelIndex];
        }

        /// <summary>进入该关前累计获得的武器碎片（期望值）。</summary>
        public static float CumulativeWeaponShards(int levelIndex)
        {
            EnsureBuilt();
            return _cumShards[levelIndex];
        }

        /// <summary>进入该关前累计获得的强化石（期望值，含首领击杀 12）。</summary>
        public static float CumulativeMaterials(int levelIndex)
        {
            EnsureBuilt();
            return _cumMaterials[levelIndex];
        }

        /// <summary>
        /// 关卡总耐久指数（基准单怪 = 1）：推进 / 防守关 = 杂兵血量倍率 × 预期击杀数；
        /// 首领关 = 3 条血条 × 首领基础血量 × bossHpMul / 50（首领本体倍率与杂兵分离）。
        /// </summary>
        public static float MonsterDurability(int levelIndex)
        {
            LevelDef d = LevelDatabase.Levels[levelIndex];
            if (d.type == LevelType.Climb)
                return BossBarCount * Enemy.BossBaseHp * d.bossHpMul / BaselineEnemyHp;
            return d.enemyHpMul * ExpectedKills(levelIndex);
        }

        /// <summary>「关卡耐久指数 / 武器倍率」—— 等效清关时长指数（越高越难；逐关对比可看出难度曲线起伏）。</summary>
        public static float DifficultyIndex(int levelIndex)
        {
            return MonsterDurability(levelIndex) / WeaponMultiplier(levelIndex);
        }
    }
}
