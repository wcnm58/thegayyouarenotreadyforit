using System;

namespace EmberCorridor
{
    /// <summary>
    /// 弹道类型。它决定 Projectile 的移动方式与命中后的表现。
    /// </summary>
    public enum ProjectileKind
    {
        Arrow,   // 弓箭：直线、高速、无重力
        Bullet,  // 火枪：直线、中速
        Shell,   // 火炮：直线；命中敌人时小范围溅射
        Bomb,    // 炸药：抛物线（受重力）；落地 / 命中时大范围爆炸
        Firework // 烟花炮：直线穿透；实时遍历弹道，命中后前方无敌人立刻爆炸；单发对单 22，每个被命中的敌人各吃一次
    }

    /// <summary>
    /// 一把武器的「静态数据」——相当于策划表里的一行。
    /// 注意：这里不引用任何 UnityEngine 类型，所以可以脱离 Unity 做单元测试。
    /// 弹药、装填、冷却这些「运行时状态」放在 WeaponRuntime 里。
    /// </summary>
    [Serializable]
    public class WeaponDef
    {
        public string id;              // 内部 ID（日志 / 存档用）
        public string displayName;     // HUD 显示的中文名
        public ProjectileKind kind;    // 弹道类型

        public float damage;           // 主目标伤害；对炸药来说是爆炸伤害
        public float fireInterval;     // 两发之间的最小间隔（秒）——决定射速
        public int magSize;            // 弹匣容量

        public float reloadTime;       // 整匣装填时间（秒）：空弹匣补满整匣的时长；装填时长按「已使用子弹数」等比缩短（每发 = reloadTime / 弹匣上限，剩余子弹越多越快）
        public float reloadDelay;      // 未打空时，停火多久后自动开始装填（秒）

        public float projectileSpeed;  // 弹速（Unity 世界单位 / 秒）
        public float spreadDeg;        // 随机散布角（度）
        public float splashRadius;     // 溅射 / 爆炸半径（0 = 无溅射）
        public float splashDamage;     // 溅射伤害（炸药填 0，表示范围内所有人都吃 damage）
        public float gravityScale;     // 弹道重力倍率（0 = 完全直线）
        public float lifetime;         // 弹道最长存活时间（秒），超时自爆或消失
        public float projectileRadius; // 命中判定半径（世界单位）
        /// <summary>v5.7：无限弹药 / 取消装填（弓箭）：不消耗弹匣、不进入装填，只受 fireInterval 限制。</summary>
        public bool noReload;
    }
}
