namespace EmberCorridor
{
    /// <summary>
    /// 枪械静态数值表（弓箭 / 火枪 / 火炮 / 炸药 / 烟花炮）。
    /// 调手感只改这里的数字，不需要动任何逻辑代码。
    /// 装填规则（v4.5）：reloadTime 是整匣（空弹匣补满）的装填时长；实际装填时长 = reloadTime × 已用子弹数 / 弹匣上限，
    /// 即剩余未使用子弹越多、装填越快；装填过程中仍可用剩余子弹开火（开火会取消本次装填）。
    /// 1 unit ≈ 16 像素（对应策划书里 480×270 的画面基准）。
    /// </summary>
    public static class WeaponDatabase
    {
        public static readonly WeaponDef[] Guns =
        {
            // 1. 弓箭：无限弹药 · 穿透索敌（v5.7：射击间隔 0.15s → 0.50s，取消装填/无限弹药，只受发射间隔限制）
            new WeaponDef
            {
                id = "bow", displayName = "弓箭", kind = ProjectileKind.Arrow,
                damage = 6f, fireInterval = 0.50f, magSize = 12,
                reloadTime = 0f, reloadDelay = 0f, noReload = true,
                projectileSpeed = 26f, spreadDeg = 1.5f,
                splashRadius = 0f, splashDamage = 0f,
                gravityScale = 0f, lifetime = 1.0f, projectileRadius = 0.14f
            },

            // 2. 火枪：单体 · 射速中等（默认基准枪）
            new WeaponDef
            {
                id = "musket", displayName = "火枪", kind = ProjectileKind.Bullet,
                damage = 14f, fireInterval = 0.30f, magSize = 6,
                reloadTime = 0.75f, reloadDelay = 0.40f,
                projectileSpeed = 23f, spreadDeg = 2.5f,
                splashRadius = 0f, splashDamage = 0f,
                gravityScale = 0f, lifetime = 1.1f, projectileRadius = 0.15f
            },

            // 3. 火炮：单体高伤 + 小范围溅射，攻速慢
            new WeaponDef
            {
                id = "cannon", displayName = "火炮", kind = ProjectileKind.Shell,
                damage = 30f, fireInterval = 0.85f, magSize = 2,
                reloadTime = 1.40f, reloadDelay = 0.60f,
                projectileSpeed = 16f, spreadDeg = 3.0f,
                splashRadius = 2.2f, splashDamage = 12f,
                gravityScale = 0f, lifetime = 1.4f, projectileRadius = 0.22f
            },

            // 4. 炸药：抛物线投掷 · 高伤害 · 大范围爆炸
            new WeaponDef
            {
                id = "bomb", displayName = "炸药", kind = ProjectileKind.Bomb,
                damage = 50f, fireInterval = 0.60f, magSize = 1,
                reloadTime = 2.30f, reloadDelay = 0.40f,
                projectileSpeed = 17f, spreadDeg = 0f,
                splashRadius = 2.8f, splashDamage = 0f, // 0：范围内所有敌人均吃 damage（56）
                gravityScale = 1.1f, lifetime = 2.2f, projectileRadius = 0.22f
            },

            // 5. 烟花炮：直线穿透 · 实时遍历弹道，命中后前方无敌人立刻爆炸；路径伤害与爆炸伤害均为基础伤害的一半（44 → 22）
            // 对单：单发 22 / 持续 19.6 DPS，低于所有对单武器（炸药 21.7 / 火炮 26.7 / 弓箭 31.7 / 火枪 37.3）；
            // 对群：每个被命中的敌人各吃 22，2 个目标即 39.1 DPS，高于最强对单武器火枪（37.3）
            // 射速 / 弹匣 / 装填节奏与火炮完全一致（CD 0.85s）；射程 = projectileSpeed × lifetime = 25.2 格
            new WeaponDef
            {
                id = "firework", displayName = "烟花炮", kind = ProjectileKind.Firework,
                damage = 44f, fireInterval = 0.85f, magSize = 2,
                reloadTime = 1.40f, reloadDelay = 0.60f,
                projectileSpeed = 18f, spreadDeg = 0f,
                splashRadius = 1.8f, splashDamage = 0f,
                gravityScale = 0f, lifetime = 1.4f, projectileRadius = 0.28f
            }
        };

        /// <summary>
        /// 存档兼容用的稳定武器 ID 顺序（与 Guns 下标一一对应）。
        /// 旧存档的 weaponUnlocked / weaponLevels / weaponLoadout 都按数组下标存储：
        /// 以后新增武器只能追加到末尾，绝不能调整 Guns 顺序或改动已有武器的 id，否则旧存档的解锁 / 等级 / 装备会错位。
        /// （测试 94 锁定该映射；若将来要重排，必须在 SaveSystem 迁移里先按 id 重映射下标。）
        /// </summary>
        public static readonly string[] StableIds = { "bow", "musket", "cannon", "bomb", "firework" };

        // ---- v5.6 弓箭满级被动（Lv10）：主箭可无限穿透、命中首个目标 150% 伤害；
        //      每次射击额外射出 2 支无限穿透箭矢（各 100% 普通箭矢伤害），与主箭成上下 30° 分散 ----
        public const float BowMaxPassiveFirstHitMul = 1.5f;
        public const float BowMaxPassiveSpreadDeg = 30f;
        public const float BowMaxPassiveExtraCount = 2f;
        public const float BowMaxPassiveExtraDamageMul = 1f;

        /// <summary>按稳定武器 ID 查下标（找不到返回 -1）。</summary>
        public static int IndexOfId(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < Guns.Length; i++)
            {
                if (Guns[i].id == id) return i;
            }
            return -1;
        }

        /// <summary>按武器下标取稳定 ID（越界返回空字符串）。</summary>
        public static string IdAt(int index)
        {
            if (index < 0 || index >= Guns.Length) return "";
            return Guns[index].id;
        }

        public static WeaponDef ById(string id)
        {
            for (int i = 0; i < Guns.Length; i++)
            {
                if (Guns[i].id == id) return Guns[i];
            }
            return Guns[1];
        }
    }
}
