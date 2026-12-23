using System;

namespace EmberCorridor
{
    public enum SpellId
    {
        Fireball = 0, // 火球：直接的范围爆发
        Frost = 1,    // 寒霜：减速 → 冰山冰冻 → 解冻伤害
        Rock = 2,     // 磐岩：岩土山阻挡 + 嘲讽
        Poison = 3    // 毒药：持续伤害 + 减速
    }

    [Serializable]
    public class SpellDef
    {
        public SpellId id;
        public string code;
        public string displayName;
        public float cooldown;
        public string description;
    }

    /// <summary>
    /// 法术数据表与数值常量（全部集中在这里，方便调平衡）。
    /// 满级被动在武器强化到 +9（weaponLv == 10）时自动生效，不需要额外解锁。
    /// </summary>
    public static class SpellDatabase
    {
        public static readonly SpellDef[] Spells =
        {
            new SpellDef { id = SpellId.Fireball, code = "fire", displayName = "火球", cooldown = 2.5f,
                description = "在准星位置爆炸，造成范围伤害" },
            new SpellDef { id = SpellId.Frost, code = "frost", displayName = "寒霜", cooldown = 6.5f,
                description = "范围减速，随后生成冰山冰冻敌人；冰冻结束时造成伤害" },
            new SpellDef { id = SpellId.Rock, code = "rock", displayName = "磐岩", cooldown = 7.0f,
                description = "生成岩土山阻挡并嘲讽附近敌人；持续时间结束或被打碎后消失" },
            new SpellDef { id = SpellId.Poison, code = "poison", displayName = "毒药", cooldown = 5.0f,
                description = "生成毒云，持续伤害并降低敌人移速" }
        };

        // ---------------- 投掷法术（法术瓶沿抛物线飞行） ----------------
        public const float ThrowGravity = 10.8f;          // 法术瓶的抛物线重力加速度（与炸药 9.81 × 1.1 基本一致）

        // ---------------- 火球 ----------------
        public const float FireballDelay = 0.08f;
        public const float FireballDamage = 46f;
        public const float FireballRadius = 2.8f;

        // ---------------- 寒霜 ----------------
        public const float FrostDelay = 0.45f;            // 兼容旧调用：非投掷直接结算时的延迟
        public const float FrostSlowRadius = 3.4f;
        public const float FrostSlowDuration = 1.3f;
        public const float FrostSlowFactor = 0.5f;
        public const float FrostFormDelay = 0.35f;        // 冰山成形时间
        public const float FrostFreezeRadius = 3.0f;
        public const float FrostFreezeDuration = 2.6f;
        public const float FrostBossFreezeDuration = 0.9f;   // v4.7：Boss 冰冻固定 0.9 秒（原为普通时长 ×0.5 = 1.3 秒）
        public const float FrostEndDamage = 26f;          // 冰冻结束时的伤害
        public const float IcebergMaxHp = 60f;            // 满级被动：冰山可被攻击
        public const float IcebergBreakDamage = 52f;      // 提前碎冰：双倍伤害（26 × 2）
        public const float IcebergBreakSlowDuration = 3f;
        public const float IcebergBreakSlowFactor = 0.5f; // 移速 −50%，攻速 −50%

        // ---------------- 磐岩 ----------------
        public const float RockDelay = 0.5f;
        public const int RockMaxCount = 2;                 // v4.7：同时最多存在 2 个岩土山，超出时移除最早生成的
        public const float RockHp = 70f;
        public const float RockDuration = 8f;
        public const float RockWidth = 1.8f;
        public const float RockHeight = 2.4f;
        public const float RockTauntRadius = 7.0f;        // 敌人被嘲讽的距离
        public const float RockAttackDamage = 7f;         // 敌人每次攻击岩土山的伤害
        public const float RockBreakDamage = 34f;         // 满级被动：岩土山被毁时的范围伤害
        public const float RockKnockRadius = 2.8f;        // 满级被动：生成时的击飞半径
        public const float RockKnockUpSpeed = 8.5f;
        public const float RockKnockStun = 0.5f;

        // ---------------- 毒药 ----------------
        public const float PoisonDelay = 0.4f;
        public const float PoisonRadius = 3.0f;
        public const float PoisonDuration = 5f;
        public const float PoisonTickInterval = 0.45f;
        public const float PoisonTickDamage = 9f;
        public const float PoisonSlowFactor = 0.65f;      // 移速 −35%
        public const float PoisonSlowRefresh = 0.35f;
        public const float PoisonRampMaxMultiplier = 1.6f; // v4.7：满级被动毒伤随时间最高 1.6 倍（原 2 倍）
        public const float PoisonWeakFactor = 0.6f;       // 满级被动：敌人造成的伤害 −40%
        public const int PoisonMaxClouds = 1;             // v4.7：同一时间只保留 1 团毒云（新毒云替换旧毒云，毒伤不独立叠加）
    }
}
