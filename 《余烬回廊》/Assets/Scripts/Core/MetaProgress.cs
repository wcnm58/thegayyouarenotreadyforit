using System;
using System.Collections.Generic;

namespace EmberCorridor
{
    /// <summary>天赋树节点：武器栏位 / 符石槽位 / 最大血量 / 掉落数量。</summary>
    public enum TalentId
    {
        Loadout = 0,   // 武器栏位：2 → 3（武器与法术栏位同时 +1）
        MaxHp = 1,     // 最大血量：100 → 300（每级 +50）
        DropRate = 2,  // 掉落数量：×1 → ×2（每级提高）
        RuneSlot = 3   // 符石槽位：3 → 6（每级 +1，共 3 级）
    }

        /// <summary>局外存档数据（强化石、武器碎片、法术碎片、天赋点、武器 / 法术解锁与升级、符石背包与镶嵌、通关记录、二周目困难模式）。</summary>
        /// <remarks>纯 C# 类，不引用 UnityEngine；读写与校验由 SaveSystem 用文件 JSON（JsonUtility）完成，Normalize 负责非法字段修复。</remarks>
        [Serializable]
        public class MetaProgress
        {
            /// <summary>资源类字段的合法上限：超过视为非法数据，读档时夹回该值。</summary>
            public const int MaxResource = 9999999;

        public const int MaxWeaponLv = 10;        // 每把武器 / 每个法术的强化等级 1..10（HUD 显示为 Lv 1..10，满级 +54% 伤害）
        public const int LevelCount = 21;         // 3 章 × 每章 7 关
        public const int LoadoutSize = 2;         // 武器栏位 / 法术栏位基础容量 2（天赋「武器栏位」满级 +1 → 3）
        public const int MaxLoadoutSize = 3;      // 栏位上限：3 武器 + 3 法术
        public const int WeaponCount = 5;         // 5 把武器（与 WeaponDatabase.Guns 对应）
        public const int SpellCount = 4;          // 4 个法术（与 SpellDatabase.Spells 对应）

        // ---- 武器 / 法术解锁与升级花费 ----
        public const int UnlockShardCost = 8;     // 解锁一件武器 / 法术需要 8 个对应碎片
        public const int UnlockMaterialCost = 20; // 解锁另需 20 强化石
        public const float LevelDamageBonus = 0.06f;   // 每升 1 级伤害 +6%（1 级 +0% → 10 级 +54%）

        // ---- 天赋树 ----
        public const int BaseMaxHp = 100;
        public const int MaxHpPerTalent = 50;     // 最大血量天赋每级 +50（4 级 → 300）
        public const int TalentLoadoutMax = 1;    // 武器栏位天赋满级 1 级（2 → 3）
        public const int TalentHpMax = 4;         // 最大血量天赋满级 4 级（100 → 300）
        public const int TalentDropMax = 2;       // 掉落数量天赋满级 2 级（×1 → ×2）
        public const int TalentRuneSlotMax = 3;   // 符石槽位天赋满级 3 级（3 → 6 槽）
        // 天赋升级花费（按下一级等级计）：栏位 8；符石槽位 4/4/4；血量 5/6/7/8；掉落 6/8 —— 全树共 60 点
        public static readonly int[] TalentLoadoutCosts = { 8 };
        public static readonly int[] TalentRuneSlotCosts = { 4, 4, 4 };
        public static readonly int[] TalentHpCosts = { 5, 6, 7, 8 };
        public static readonly int[] TalentDropCosts = { 6, 8 };
        /// <summary>整棵天赋树升满所需的总天赋点（60）；通关一周目 21 关共获得 24 点，约可点满四成。</summary>
        public const int TalentTreeTotalCost = 60;
        /// <summary>
        /// 通关天赋点：普通关 +1、首领关 +2（一周目首次通关 18 + 6 = 24 点）。
        /// 重复通关规则：仅普通模式首领关与困难模式任意关卡可重复获得；普通模式普通关仅首次通关给点。
        /// </summary>
        public const int TalentPointsNormalLevel = 1;
        public const int TalentPointsBossLevel = 2;

        // ---- 二周目困难模式 ----
        public const float HardEnemyHpMul = 1.5f;       // 困难模式敌人血量 ×1.5
        public const float HardEnemyCountMul = 1.4f;    // 困难模式怪物数量 ×1.4
        public const float HardDropMul = 2f;            // 困难模式掉落数 ×2

        public int materials;         // 强化石
        public int weaponShards;      // 武器碎片
        public int spellShards;       // 法术碎片
        public int talentPoints;      // 天赋点

        // ---- 每把武器 / 每个法术单独计算解锁与升级进度 ----
        public bool[] weaponUnlocked = new bool[WeaponCount];
        public int[] weaponLevels = new int[WeaponCount];
        public bool[] spellUnlocked = new bool[SpellCount];
        public int[] spellLevels = new int[SpellCount];

        // ---- 天赋等级 ----
        public int talentLoadout;
        public int talentHp;
        public int talentDrop;
        public int talentRuneSlot;

        // ---- 二周目困难模式开关（通关全部 21 关后解锁）----
        public bool hardMode;

        /// <summary>符石背包：所有掉落的符石（equipped = 是否已镶嵌）。</summary>
        public List<RuneStone> stones = new List<RuneStone>();

        // ---- 战前准备：武器栏位 / 法术栏位（存 WeaponDatabase.Guns / SpellDatabase.Spells 下标）----
        public List<int> weaponLoadout = new List<int> { 0, 1 };   // 默认：弓箭 + 火枪
        public List<int> spellLoadout = new List<int> { 0, 1 };    // 默认：火球 + 寒霜

        public bool[] cleared = new bool[LevelCount];

        // ---- 挑战模式最佳记录 ----
        public float[] bestRaceTime = new float[LevelCount];   // 每关竞速最佳用时（秒，0 = 无记录）
        public int bestHighScore;          // 高分挑战最高分
        public int bestHighScoreKills;     // 最高分那局的击杀数
        public float bestSurvivalTime;     // 生存模式最久坚持时间（秒）
        public int bestSurvivalWave;       // 生存模式最高波次

        public MetaProgress()
        {
            ResetUnlockDefaults();
        }

        /// <summary>初始解锁状态：默认解锁 弓箭 / 火枪 与 火球 / 寒霜，其余需要解锁。</summary>
        public void ResetUnlockDefaults()
        {
            weaponUnlocked = new bool[WeaponCount];
            weaponLevels = new int[WeaponCount];
            spellUnlocked = new bool[SpellCount];
            spellLevels = new int[SpellCount];
            for (int i = 0; i < WeaponCount; i++) weaponLevels[i] = 1;
            for (int i = 0; i < SpellCount; i++) spellLevels[i] = 1;
            if (WeaponCount > 0) weaponUnlocked[0] = true;
            if (WeaponCount > 1) weaponUnlocked[1] = true;
            if (SpellCount > 0) spellUnlocked[0] = true;
            if (SpellCount > 1) spellUnlocked[1] = true;
        }

        // ------------------------------------------------------------------
        // 武器 / 法术：解锁与独立升级
        // ------------------------------------------------------------------
        public static int UpgradeShardCost(int currentLevel) { return 4 + 2 * Math.Max(0, currentLevel - 1); }       // 4,6,...,20（1→10 共 108）
        public static int UpgradeMaterialCost(int currentLevel) { return 8 + 4 * Math.Max(0, currentLevel - 1); }    // 8,12,...,40（1→10 共 216）

        public bool IsWeaponUnlocked(int id) { return weaponUnlocked != null && id >= 0 && id < WeaponCount && weaponUnlocked[id]; }
        public bool IsSpellUnlocked(int id) { return spellUnlocked != null && id >= 0 && id < SpellCount && spellUnlocked[id]; }
        public int WeaponLevel(int id) { return IsWeaponUnlocked(id) ? Math.Max(1, Math.Min(MaxWeaponLv, weaponLevels[id])) : 0; }
        public int SpellLevel(int id) { return IsSpellUnlocked(id) ? Math.Max(1, Math.Min(MaxWeaponLv, spellLevels[id])) : 0; }
        public bool IsWeaponMaxed(int id) { return IsWeaponUnlocked(id) && WeaponLevel(id) >= MaxWeaponLv; }
        public bool IsSpellMaxed(int id) { return IsSpellUnlocked(id) && SpellLevel(id) >= MaxWeaponLv; }

        /// <summary>某把武器造成的伤害倍率：Lv1 = 1.00，每级 +6%，满级 Lv10 = 1.54。</summary>
        public float WeaponDamageMultiplier(int id)
        {
            if (!IsWeaponUnlocked(id)) return 1f;
            return 1f + LevelDamageBonus * (WeaponLevel(id) - 1);
        }

        /// <summary>某个法术造成的伤害倍率：Lv1 = 1.00，每级 +6%，满级 Lv10 = 1.54。</summary>
        public float SpellDamageMultiplier(int id)
        {
            if (!IsSpellUnlocked(id)) return 1f;
            return 1f + LevelDamageBonus * (SpellLevel(id) - 1);
        }

        public bool CanUnlockWeapon(int id)
        {
            return id >= 0 && id < WeaponCount && !IsWeaponUnlocked(id)
                && weaponShards >= UnlockShardCost && materials >= UnlockMaterialCost;
        }

        public bool TryUnlockWeapon(int id)
        {
            if (!CanUnlockWeapon(id)) return false;
            weaponShards -= UnlockShardCost;
            materials -= UnlockMaterialCost;
            weaponUnlocked[id] = true;
            if (weaponLevels[id] < 1) weaponLevels[id] = 1;
            return true;
        }

        public bool CanUpgradeWeapon(int id)
        {
            if (!IsWeaponUnlocked(id)) return false;
            int lv = WeaponLevel(id);
            if (lv >= MaxWeaponLv) return false;
            return weaponShards >= UpgradeShardCost(lv) && materials >= UpgradeMaterialCost(lv);
        }

        public bool TryUpgradeWeapon(int id)
        {
            if (!CanUpgradeWeapon(id)) return false;
            int lv = WeaponLevel(id);
            weaponShards -= UpgradeShardCost(lv);
            materials -= UpgradeMaterialCost(lv);
            weaponLevels[id] = lv + 1;
            return true;
        }

        public bool CanUnlockSpell(int id)
        {
            return id >= 0 && id < SpellCount && !IsSpellUnlocked(id)
                && spellShards >= UnlockShardCost && materials >= UnlockMaterialCost;
        }

        public bool TryUnlockSpell(int id)
        {
            if (!CanUnlockSpell(id)) return false;
            spellShards -= UnlockShardCost;
            materials -= UnlockMaterialCost;
            spellUnlocked[id] = true;
            if (spellLevels[id] < 1) spellLevels[id] = 1;
            return true;
        }

        public bool CanUpgradeSpell(int id)
        {
            if (!IsSpellUnlocked(id)) return false;
            int lv = SpellLevel(id);
            if (lv >= MaxWeaponLv) return false;
            return spellShards >= UpgradeShardCost(lv) && materials >= UpgradeMaterialCost(lv);
        }

        public bool TryUpgradeSpell(int id)
        {
            if (!CanUpgradeSpell(id)) return false;
            int lv = SpellLevel(id);
            spellShards -= UpgradeShardCost(lv);
            materials -= UpgradeMaterialCost(lv);
            spellLevels[id] = lv + 1;
            return true;
        }

        public int UnlockedWeaponCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < WeaponCount; i++) if (IsWeaponUnlocked(i)) n++;
                return n;
            }
        }

        public int UnlockedSpellCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < SpellCount; i++) if (IsSpellUnlocked(i)) n++;
                return n;
            }
        }

        // ------------------------------------------------------------------
        // 天赋树：武器栏位 / 最大血量 / 掉落数量
        // ------------------------------------------------------------------
        public int TalentLevel(TalentId id)
        {
            switch (id)
            {
                case TalentId.Loadout: return Math.Max(0, Math.Min(TalentLoadoutMax, talentLoadout));
                case TalentId.MaxHp: return Math.Max(0, Math.Min(TalentHpMax, talentHp));
                case TalentId.RuneSlot: return Math.Max(0, Math.Min(TalentRuneSlotMax, talentRuneSlot));
                default: return Math.Max(0, Math.Min(TalentDropMax, talentDrop));
            }
        }

        public int TalentMaxLevel(TalentId id)
        {
            switch (id)
            {
                case TalentId.Loadout: return TalentLoadoutMax;
                case TalentId.MaxHp: return TalentHpMax;
                case TalentId.RuneSlot: return TalentRuneSlotMax;
                default: return TalentDropMax;
            }
        }

        private static int[] TalentCosts(TalentId id)
        {
            switch (id)
            {
                case TalentId.Loadout: return TalentLoadoutCosts;
                case TalentId.MaxHp: return TalentHpCosts;
                case TalentId.RuneSlot: return TalentRuneSlotCosts;
                default: return TalentDropCosts;
            }
        }

        /// <summary>下一级天赋所需天赋点；已满级返回 0。</summary>
        public int TalentNextCost(TalentId id)
        {
            int lv = TalentLevel(id);
            int[] costs = TalentCosts(id);
            if (lv >= costs.Length) return 0;
            return costs[lv];
        }

        public bool CanUpgradeTalent(TalentId id)
        {
            int cost = TalentNextCost(id);
            return cost > 0 && talentPoints >= cost;
        }

        public bool TryUpgradeTalent(TalentId id)
        {
            if (!CanUpgradeTalent(id)) return false;
            int cost = TalentNextCost(id);
            talentPoints -= cost;
            switch (id)
            {
                case TalentId.Loadout: talentLoadout++; break;
                case TalentId.MaxHp: talentHp++; break;
                case TalentId.RuneSlot: talentRuneSlot++; break;
                default: talentDrop++; break;
            }
            return true;
        }

        /// <summary>武器栏位 / 法术栏位容量：基础 2，天赋「武器栏位」满级 3。</summary>
        public int LoadoutCapacity { get { return Math.Min(MaxLoadoutSize, LoadoutSize + (talentLoadout > 0 ? 1 : 0)); } }

        /// <summary>玩家最大生命：基础 100，最大血量天赋每级 +50，满级 300。</summary>
        public int MaxHp { get { return BaseMaxHp + TalentLevel(TalentId.MaxHp) * MaxHpPerTalent; } }

        /// <summary>掉落数量倍率：天赋 0 级 ×1，1 级 ×1.5，2 级 ×2。</summary>
        public float DropMultiplier
        {
            get
            {
                int lv = TalentLevel(TalentId.DropRate);
                if (lv <= 0) return 1f;
                if (lv == 1) return 1.5f;
                return 2f;
            }
        }

        public static string TalentName(TalentId id)
        {
            switch (id)
            {
                case TalentId.Loadout: return "武器栏位";
                case TalentId.MaxHp: return "最大血量";
                case TalentId.RuneSlot: return "符石槽位";
                default: return "掉落数量";
            }
        }

        public string TalentEffectText(TalentId id)
        {
            switch (id)
            {
                case TalentId.Loadout:
                    return "武器 / 法术栏位 " + LoadoutCapacity + " → " + (TalentLevel(id) >= TalentLoadoutMax ? LoadoutCapacity : LoadoutCapacity + 1) + "（满级 3 武器 + 3 法术）";
                case TalentId.MaxHp:
                    return "最大生命 " + MaxHp + " → " + (TalentLevel(id) >= TalentHpMax ? MaxHp : MaxHp + MaxHpPerTalent) + "（满级 300）";
                case TalentId.RuneSlot:
                    return "符石槽位 " + UnlockedSlotCount + " → " + (TalentLevel(id) >= TalentRuneSlotMax ? UnlockedSlotCount : UnlockedSlotCount + 1) + "（满级 6 槽）";
                default:
                    return "掉落数量 ×" + DropMultiplier.ToString("0.##") + " → ×" + (TalentLevel(id) >= TalentDropMax ? DropMultiplier.ToString("0.##") : (TalentLevel(id) == 0 ? "1.5" : "2")) + "（满级翻倍）";
            }
        }

        // ------------------------------------------------------------------
        // 二周目困难模式：通关全部一阶段（21 关）后解锁
        // ------------------------------------------------------------------
        public bool AllCleared
        {
            get
            {
                if (cleared == null || cleared.Length < LevelCount) return false;
                for (int i = 0; i < LevelCount; i++) if (!cleared[i]) return false;
                return true;
            }
        }

        public bool HardModeUnlocked { get { return AllCleared; } }

        public bool HardModeActive { get { return hardMode && HardModeUnlocked; } }

        public bool ToggleHardMode()
        {
            if (!HardModeUnlocked) { hardMode = false; return false; }
            hardMode = !hardMode;
            return hardMode;
        }

        // ------------------------------------------------------------------
        // 符石槽位与背包
        // ------------------------------------------------------------------
        /// <summary>已解锁的符石槽位：开局 3 个；天赋「符石槽位」每级 +1（满级 3 级 → 6 个）。</summary>
        public int UnlockedSlotCount
        {
            get
            {
                int n = RuneDatabase.BaseSlots + TalentLevel(TalentId.RuneSlot);
                if (n > RuneDatabase.MaxSlots) n = RuneDatabase.MaxSlots;
                return n;
            }
        }

        public int EquippedCount
        {
            get
            {
                int n = 0;
                if (stones == null) return 0;
                for (int i = 0; i < stones.Count; i++)
                {
                    if (stones[i] != null && stones[i].equipped) n++;
                }
                return n;
            }
        }

        // ------------------------------------------------------------------
        // 战前准备：武器 / 法术栏位（容量随天赋「武器栏位」2 → 3）
        // ------------------------------------------------------------------
        /// <summary>把任意列表整理成恰好 required 个不重复合法下标（保留已选顺序；不足用默认项补齐，多余忽略）。</summary>
        public static int[] SanitizeLoadout(List<int> list, int total, int defA, int defB)
        {
            return SanitizeLoadout(list, total, defA, defB, LoadoutSize, null);
        }

        public static int[] SanitizeLoadout(List<int> list, int total, int defA, int defB, int capacity, bool[] unlocked)
        {
            if (capacity < 1) capacity = 1;
            if (capacity > MaxLoadoutSize) capacity = MaxLoadoutSize;
            // 有效可选总数：解锁数（unlocked 为 null 时视为全部解锁）
            int avail = 0;
            for (int i = 0; i < total; i++)
                if (unlocked == null || (i < unlocked.Length && unlocked[i])) avail++;
            int size = Math.Min(capacity, Math.Max(1, avail));
            int[] res = new int[size];
            int n = 0;
            if (list != null)
            {
                for (int i = 0; i < list.Count && n < size; i++)
                {
                    int id = list[i];
                    if (id < 0 || id >= total) continue;
                    if (unlocked != null && (id >= unlocked.Length || !unlocked[id])) continue;
                    bool dup = false;
                    for (int k = 0; k < n; k++) if (res[k] == id) { dup = true; break; }
                    if (dup) continue;
                    res[n++] = id;
                }
            }
            int[] defs = { defA, defB };
            for (int i = 0; i < defs.Length && n < size; i++)
            {
                int id = defs[i];
                if (id < 0 || id >= total) continue;
                if (unlocked != null && (id >= unlocked.Length || !unlocked[id])) continue;
                bool dup = false;
                for (int k = 0; k < n; k++) if (res[k] == id) { dup = true; break; }
                if (dup) continue;
                res[n++] = id;
            }
            // 还不足（默认项也非法 / 未解锁）：用任意已解锁项补齐
            for (int id = 0; id < total && n < size; id++)
            {
                if (unlocked != null && (id >= unlocked.Length || !unlocked[id])) continue;
                bool dup = false;
                for (int k = 0; k < n; k++) if (res[k] == id) { dup = true; break; }
                if (!dup) res[n++] = id;
            }
            if (n != size)
            {
                int[] trimmed = new int[n];
                Array.Copy(res, trimmed, n);
                res = trimmed;
            }
            return res;
        }

        /// <summary>武器栏位需要选满的数量：min(栏位容量, 已解锁武器数)。</summary>
        public int WeaponRequiredCount { get { return Math.Min(LoadoutCapacity, Math.Max(1, UnlockedWeaponCount)); } }
        public int SpellRequiredCount { get { return Math.Min(LoadoutCapacity, Math.Max(1, UnlockedSpellCount)); } }

        /// <summary>当前生效的武器栏位（已解锁且不重复，数量 = WeaponRequiredCount）。</summary>
        public int[] GetWeaponLoadout()
        {
            return SanitizeLoadout(weaponLoadout, WeaponDatabase.Guns.Length, 0, 1, LoadoutCapacity, weaponUnlocked);
        }

        /// <summary>当前生效的法术栏位（已解锁且不重复，数量 = SpellRequiredCount）。</summary>
        public int[] GetSpellLoadout()
        {
            return SanitizeLoadout(spellLoadout, SpellDatabase.Spells.Length, 0, 1, LoadoutCapacity, spellUnlocked);
        }

        /// <summary>当前选中的有效数量（准备界面用：只统计已解锁、不重复的项）。</summary>
        public static int ValidLoadoutCount(List<int> list, int total)
        {
            return ValidLoadoutCount(list, total, null);
        }

        public static int ValidLoadoutCount(List<int> list, int total, bool[] unlocked)
        {
            if (list == null) return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                int id = list[i];
                if (id < 0 || id >= total) continue;
                if (unlocked != null && (id >= unlocked.Length || !unlocked[id])) continue;
                bool dup = false;
                for (int k = 0; k < i; k++) if (list[k] == id) { dup = true; break; }
                if (!dup) n++;
            }
            return n;
        }

        public int SelectedWeaponCount { get { return ValidLoadoutCount(weaponLoadout, WeaponDatabase.Guns.Length, weaponUnlocked); } }
        public int SelectedSpellCount { get { return ValidLoadoutCount(spellLoadout, SpellDatabase.Spells.Length, spellUnlocked); } }
        public bool WeaponLoadoutComplete { get { return SelectedWeaponCount == WeaponRequiredCount; } }
        public bool SpellLoadoutComplete { get { return SelectedSpellCount == SpellRequiredCount; } }
        public bool LoadoutComplete { get { return WeaponLoadoutComplete && SpellLoadoutComplete; } }

        /// <summary>
        /// 切换一个武器 / 法术栏位选择：已选 → 取消；未选且未满 → 加入；未选但已满或未解锁 → 返回 false（不改变）。
        /// </summary>
        public static bool ToggleLoadoutEntry(List<int> list, int id, int total, int capacity = LoadoutSize, bool[] unlocked = null)
        {
            if (list == null || id < 0 || id >= total) return false;
            if (unlocked != null && (id >= unlocked.Length || !unlocked[id])) return false;
            list.RemoveAll(v => v < 0 || v >= total || (unlocked != null && (v >= unlocked.Length || !unlocked[v])));
            if (list.Contains(id)) { list.Remove(id); return true; }
            if (list.Count >= capacity) return false;
            list.Add(id);
            return true;
        }

        public bool ToggleWeaponLoadout(int weaponId)
        {
            if (weaponLoadout == null) weaponLoadout = new List<int>();
            return ToggleLoadoutEntry(weaponLoadout, weaponId, WeaponDatabase.Guns.Length, LoadoutCapacity, weaponUnlocked);
        }

        public bool ToggleSpellLoadout(int spellId)
        {
            if (spellLoadout == null) spellLoadout = new List<int>();
            return ToggleLoadoutEntry(spellLoadout, spellId, SpellDatabase.Spells.Length, LoadoutCapacity, spellUnlocked);
        }

        /// <summary>掉落 / 奖励获得一颗符石（背包无上限）。</summary>
        public bool AddStone(RuneStone stone)
        {
            if (stone == null || RuneDatabase.IndexOf(stone.id) < 0) return false;
            if (stones == null) stones = new List<RuneStone>();
            stone.rarity = stone.RarityIndex;
            stone.valueMul = RuneDatabase.NormalizeValueMul(stone.valueMul);
            stones.Add(stone);
            return true;
        }

        /// <summary>把背包第 index 颗符石镶进空槽；槽位已满或已镶嵌则失败。</summary>
        public bool EquipStone(int index)
        {
            if (stones == null || index < 0 || index >= stones.Count) return false;
            RuneStone st = stones[index];
            if (st == null || st.equipped) return false;
            if (EquippedCount >= UnlockedSlotCount) return false;
            st.equipped = true;
            return true;
        }

        public bool UnequipStone(int index)
        {
            if (stones == null || index < 0 || index >= stones.Count) return false;
            RuneStone st = stones[index];
            if (st == null || !st.equipped) return false;
            st.equipped = false;
            return true;
        }

        public bool ToggleEquip(int index)
        {
            if (stones == null || index < 0 || index >= stones.Count || stones[index] == null) return false;
            return stones[index].equipped ? UnequipStone(index) : EquipStone(index);
        }

        /// <summary>分解所有未镶嵌的白 / 绿 / 蓝符石，转化为强化石，返回获得的强化石数量。</summary>
        public int SalvageBasicStones()
        {
            if (stones == null) return 0;
            int gained = 0;
            for (int i = stones.Count - 1; i >= 0; i--)
            {
                RuneStone st = stones[i];
                if (st == null) { stones.RemoveAt(i); continue; }
                if (st.equipped) continue;
                if (st.RarityIndex > (int)RuneRarity.Blue) continue;
                gained += RuneDatabase.SalvageValue[st.RarityIndex];
                stones.RemoveAt(i);
            }
            materials += gained;
            return gained;
        }

        /// <summary>统计未镶嵌的白 / 绿 / 蓝符石数量与可分解获得的强化石。</summary>
        public void CountBasicSalvage(out int count, out int value)
        {
            count = 0;
            value = 0;
            if (stones == null) return;
            for (int i = 0; i < stones.Count; i++)
            {
                RuneStone st = stones[i];
                if (st == null || st.equipped) continue;
                if (st.RarityIndex > (int)RuneRarity.Blue) continue;
                count++;
                value += RuneDatabase.SalvageValue[st.RarityIndex];
            }
        }

        /// <summary>统计未镶嵌的紫 / 橙符石数量与可分解获得的强化石。</summary>
        public void CountRareSalvage(out int count, out int value)
        {
            count = 0;
            value = 0;
            if (stones == null) return;
            for (int i = 0; i < stones.Count; i++)
            {
                RuneStone st = stones[i];
                if (st == null || st.equipped) continue;
                if (st.RarityIndex < (int)RuneRarity.Purple) continue;
                count++;
                value += RuneDatabase.SalvageValue[st.RarityIndex];
            }
        }

        /// <summary>
        /// 分解选中的未镶嵌紫 / 橙符石（强化符石），转化为强化石，返回获得的强化石数量。
        /// 只处理 selected 里的符石；已镶嵌、非紫 / 橙或不在 selected 中的都不会被分解。
        /// </summary>
        public int SalvageRareStones(ICollection<RuneStone> selected)
        {
            if (stones == null || selected == null || selected.Count == 0) return 0;
            int gained = 0;
            for (int i = stones.Count - 1; i >= 0; i--)
            {
                RuneStone st = stones[i];
                if (st == null) { stones.RemoveAt(i); continue; }
                if (st.equipped) continue;
                if (st.RarityIndex < (int)RuneRarity.Purple) continue;
                if (!selected.Contains(st)) continue;
                gained += RuneDatabase.SalvageValue[st.RarityIndex];
                stones.RemoveAt(i);
            }
            materials += gained;
            return gained;
        }

        /// <summary>
        /// 仓库筛选 + 排序后的原始下标列表：category / rarity 为 -1 表示不限制，两个条件同时生效（AND）。
        /// </summary>
        public List<int> FilterStoneIndices(int category, int rarity, int sortMode)
        {
            List<int> all = SortedStoneIndices(sortMode);
            List<int> list = new List<int>();
            for (int i = 0; i < all.Count; i++)
            {
                int idx = all[i];
                RuneStone st = stones[idx];
                if (st == null) continue;
                RuneDef def = RuneDatabase.DefOf(st.id);
                if (category >= 0 && (def == null || (int)def.category != category)) continue;
                if (rarity >= 0 && st.RarityIndex != rarity) continue;
                list.Add(idx);
            }
            return list;
        }

        /// <summary>
        /// 背包排序后的原始下标列表。
        /// sortMode：0 = 默认（获得顺序）；1 = 按种类（攻击→生存→功能，同种类内稀有度从高到低）；
        /// 2 = 按稀有度（橙→白，同稀有度内按种类）。
        /// </summary>
        public List<int> SortedStoneIndices(int sortMode)
        {
            List<int> order = new List<int>();
            if (stones == null) return order;
            for (int i = 0; i < stones.Count; i++)
            {
                if (stones[i] != null) order.Add(i);
            }
            if (sortMode == 1)
            {
                order.Sort((a, b) =>
                {
                    RuneDef da = RuneDatabase.DefOf(stones[a].id);
                    RuneDef db = RuneDatabase.DefOf(stones[b].id);
                    int ca = da != null ? (int)da.category : 99;
                    int cb = db != null ? (int)db.category : 99;
                    if (ca != cb) return ca.CompareTo(cb);
                    int ra = stones[a].RarityIndex, rb = stones[b].RarityIndex;
                    if (ra != rb) return rb.CompareTo(ra);
                    return a.CompareTo(b);
                });
            }
            else if (sortMode == 2)
            {
                order.Sort((a, b) =>
                {
                    int ra = stones[a].RarityIndex, rb = stones[b].RarityIndex;
                    if (ra != rb) return rb.CompareTo(ra);
                    RuneDef da = RuneDatabase.DefOf(stones[a].id);
                    RuneDef db = RuneDatabase.DefOf(stones[b].id);
                    int ca = da != null ? (int)da.category : 99;
                    int cb = db != null ? (int)db.category : 99;
                    if (ca != cb) return ca.CompareTo(cb);
                    return a.CompareTo(b);
                });
            }
            return order;
        }

        /// <summary>按当前已镶嵌符石与正在使用的武器，计算整套符石加成。</summary>
        public RuneLoadout BuildLoadout(int activeGunIndex)
        {
            return RuneLoadout.Build(this, activeGunIndex);
        }

        // ------------------------------------------------------------------
        // 挑战模式记录提交（返回 true 表示刷新了纪录）
        // ------------------------------------------------------------------
        public bool SubmitRaceTime(int levelIndex, float time, out bool newRecord)
        {
            newRecord = false;
            if (levelIndex < 0 || levelIndex >= LevelCount || time <= 0f) return false;
            float old = bestRaceTime[levelIndex];
            if (old <= 0f || time < old - 0.0001f)
            {
                bestRaceTime[levelIndex] = time;
                newRecord = true;
                return true;
            }
            return false;
        }

        public bool SubmitHighScore(int score, int kills, out bool newRecord)
        {
            newRecord = false;
            if (score <= 0) return false;
            if (score > bestHighScore)
            {
                bestHighScore = score;
                bestHighScoreKills = kills;
                newRecord = true;
                return true;
            }
            return false;
        }

        public bool SubmitSurvival(float time, int wave, out bool newRecord)
        {
            newRecord = false;
            if (time <= 0f) return false;
            if (time > bestSurvivalTime + 0.001f)
            {
                bestSurvivalTime = time;
                if (wave > bestSurvivalWave) bestSurvivalWave = wave;
                newRecord = true;
                return true;
            }
            if (wave > bestSurvivalWave) bestSurvivalWave = wave;
            return false;
        }

        public float GetBestRaceTime(int levelIndex)
        {
            if (levelIndex < 0 || levelIndex >= LevelCount || bestRaceTime == null) return 0f;
            return bestRaceTime[levelIndex];
        }

        public bool IsCleared(int levelIndex)
        {
            return levelIndex >= 0 && levelIndex < cleared.Length && cleared[levelIndex];
        }

        public void MarkCleared(int levelIndex)
        {
            if (levelIndex >= 0 && levelIndex < cleared.Length) cleared[levelIndex] = true;
        }

        /// <summary>
        /// 原型阶段：21 关全部开放，玩家可以在 3×7 选关界面自由选择任意关卡体验。
        /// （正式版若要做线性解锁，只需把这里改回按通关进度判断即可。）
        /// </summary>
        public bool IsUnlocked(int levelIndex)
        {
            return levelIndex >= 0 && levelIndex < LevelCount;
        }

        /// <summary>读档后检查并修正非法数据（JsonUtility 对缺失字段会给默认值 / null）。返回发现并修复的非法字段数量（0 = 数据合法）。</summary>
        public int Normalize()
        {
            int repairs = 0;

            materials = ClampRepair(materials, 0, MaxResource, ref repairs);
            weaponShards = ClampRepair(weaponShards, 0, MaxResource, ref repairs);
            spellShards = ClampRepair(spellShards, 0, MaxResource, ref repairs);
            talentPoints = ClampRepair(talentPoints, 0, MaxResource, ref repairs);

            // 武器 / 法术解锁与等级数组（旧存档缺字段时：补齐长度并回到初始解锁 0 / 1）
            bool[] oldWU = weaponUnlocked;
            int[] oldWL = weaponLevels;
            bool[] oldSU = spellUnlocked;
            int[] oldSL = spellLevels;
            weaponUnlocked = new bool[WeaponCount];
            weaponLevels = new int[WeaponCount];
            spellUnlocked = new bool[SpellCount];
            spellLevels = new int[SpellCount];
            bool hasOldWeapons = oldWU != null && oldWU.Length == WeaponCount;
            bool hasOldSpells = oldSU != null && oldSU.Length == SpellCount;
            if (oldWU != null && !hasOldWeapons) repairs++;          // 数组长度非法
            if (oldSU != null && !hasOldSpells) repairs++;
            for (int i = 0; i < WeaponCount; i++)
            {
                weaponUnlocked[i] = hasOldWeapons ? oldWU[i] : (i == 0 || i == 1);
                int lv = (oldWL != null && i < oldWL.Length) ? oldWL[i] : 1;
                int fixedLv = Math.Max(1, Math.Min(MaxWeaponLv, lv));
                if (fixedLv != lv) repairs++;                        // 等级越界
                weaponLevels[i] = fixedLv;
            }
            for (int i = 0; i < SpellCount; i++)
            {
                spellUnlocked[i] = hasOldSpells ? oldSU[i] : (i == 0 || i == 1);
                int lv = (oldSL != null && i < oldSL.Length) ? oldSL[i] : 1;
                int fixedLv = Math.Max(1, Math.Min(MaxWeaponLv, lv));
                if (fixedLv != lv) repairs++;
                spellLevels[i] = fixedLv;
            }
            // 至少保证默认武器 / 法术可用（旧存档 / 异常数据兜底）
            if (!weaponUnlocked[0] && !weaponUnlocked[1]) { weaponUnlocked[0] = true; repairs++; }
            if (!spellUnlocked[0] && !spellUnlocked[1]) { spellUnlocked[0] = true; repairs++; }

            talentLoadout = ClampRepair(talentLoadout, 0, TalentLoadoutMax, ref repairs);
            talentHp = ClampRepair(talentHp, 0, TalentHpMax, ref repairs);
            talentDrop = ClampRepair(talentDrop, 0, TalentDropMax, ref repairs);
            talentRuneSlot = ClampRepair(talentRuneSlot, 0, TalentRuneSlotMax, ref repairs);

            // 武器 / 法术栏位：按当前容量与已解锁项整理（旧存档缺字段时回落到默认）
            List<int> oldWeaponLoadout = weaponLoadout;
            List<int> oldSpellLoadout = spellLoadout;
            weaponLoadout = new List<int>(SanitizeLoadout(weaponLoadout, WeaponDatabase.Guns.Length, 0, 1, LoadoutCapacity, weaponUnlocked));
            spellLoadout = new List<int>(SanitizeLoadout(spellLoadout, SpellDatabase.Spells.Length, 0, 1, LoadoutCapacity, spellUnlocked));
            if (!SameIntList(oldWeaponLoadout, weaponLoadout)) repairs++;   // 重复 / 越界 / 未解锁 / 超容量
            if (!SameIntList(oldSpellLoadout, spellLoadout)) repairs++;

            if (stones == null) { stones = new List<RuneStone>(); repairs++; }
            for (int i = stones.Count - 1; i >= 0; i--)
            {
                RuneStone st = stones[i];
                if (st == null || RuneDatabase.IndexOf(st.id) < 0) { stones.RemoveAt(i); repairs++; continue; }   // 未知符石
                int r = st.RarityIndex;
                if (st.rarity != r) { st.rarity = r; repairs++; }
                float mulBefore = st.valueMul;
                st.valueMul = RuneDatabase.NormalizeValueMul(st.valueMul);   // 旧存档（0）回到中间值，越界夹回 ±10%
                if (float.IsNaN(mulBefore) || Math.Abs(mulBefore - st.valueMul) > 0.0001f) repairs++;
            }
            if (cleared == null || cleared.Length != LevelCount)
            {
                bool[] fixedArr = new bool[LevelCount];
                if (cleared != null)
                {
                    for (int i = 0; i < cleared.Length && i < LevelCount; i++) fixedArr[i] = cleared[i];
                }
                cleared = fixedArr;
                repairs++;
            }

            // 困难模式：未解锁时强制关闭
            if (!HardModeUnlocked && hardMode) { hardMode = false; repairs++; }

            // 挑战记录数组兼容旧存档 / 异常数据
            if (bestRaceTime == null || bestRaceTime.Length != LevelCount)
            {
                float[] fixedTimes = new float[LevelCount];
                if (bestRaceTime != null)
                {
                    for (int i = 0; i < bestRaceTime.Length && i < LevelCount; i++) fixedTimes[i] = bestRaceTime[i];
                }
                bestRaceTime = fixedTimes;
                repairs++;
            }
            for (int i = 0; i < bestRaceTime.Length; i++)
            {
                if (bestRaceTime[i] < 0f || float.IsNaN(bestRaceTime[i]) || float.IsInfinity(bestRaceTime[i]))
                {
                    bestRaceTime[i] = 0f;
                    repairs++;
                }
            }
            if (bestHighScore < 0) { bestHighScore = 0; repairs++; }
            if (bestHighScoreKills < 0) { bestHighScoreKills = 0; repairs++; }
            if (bestSurvivalTime < 0f || float.IsNaN(bestSurvivalTime) || float.IsInfinity(bestSurvivalTime)) { bestSurvivalTime = 0f; repairs++; }
            if (bestSurvivalWave < 0) { bestSurvivalWave = 0; repairs++; }

            // 镶嵌数量不能超过已解锁槽位（旧存档 / 异常数据兜底）
            int slots = UnlockedSlotCount;
            int eq = 0;
            for (int i = 0; i < stones.Count; i++)
            {
                RuneStone st = stones[i];
                if (st == null || !st.equipped) continue;
                eq++;
                if (eq > slots) { st.equipped = false; repairs++; }
            }
            return repairs;
        }

        private static int ClampRepair(int value, int min, int max, ref int repairs)
        {
            int fixedValue = Math.Max(min, Math.Min(max, value));
            if (fixedValue != value) repairs++;
            return fixedValue;
        }

        private static bool SameIntList(List<int> a, List<int> b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
