using System;

namespace EmberCorridor
{
    /// <summary>图鉴：枪械 / 法术 / 怪物 / 首领 / 符石 的展示数据（数值尽量直接引用各数据库与常量，避免与实际战斗脱节）。</summary>
    public class CodexEntry
    {
        public string name;
        public string tag;
        public string summary;
        public string[] stats;
        public string[] moves;   // 首领专属：招式列表（可为 null）
    }

    public static class CodexDatabase
    {
        public static readonly CodexEntry[] Weapons = BuildWeapons();
        public static readonly CodexEntry[] Spells = BuildSpells();
        public static readonly CodexEntry[] Monsters = BuildMonsters();
        public static readonly CodexEntry[] Bosses = BuildBosses();
        public static readonly CodexEntry[] Runes = BuildRunes();

        private static string N(float v) { return v.ToString("0.#"); }
        private static string F2(float v) { return v.ToString("0.00"); }

        // ------------------------------------------------------------------
        // 枪械（数值直接取自 WeaponDatabase）
        // ------------------------------------------------------------------
        private static CodexEntry[] BuildWeapons()
        {
            WeaponDef bow = WeaponDatabase.Guns[0];
            WeaponDef musket = WeaponDatabase.Guns[1];
            WeaponDef cannon = WeaponDatabase.Guns[2];
            WeaponDef bomb = WeaponDatabase.Guns[3];
            WeaponDef firework = WeaponDatabase.Guns[4];

            return new[]
            {
                new CodexEntry
                {
                    name = bow.displayName,
                    tag = "1 键 · 无限弹药 · 穿透索敌",
                    summary = "无限弹药、无需装填的弓箭：取消装填时间限制，只受 0.50 秒射击间隔限制，单发伤害低；箭矢会被盾兵正面挡下大部分伤害。满级被动（v5.7）：「无限穿透 + 索敌」——箭矢可无限穿透，主箭命中首个目标 150% 伤害，每次射击额外射出 2 支无限穿透箭矢（各 100% 伤害、与主箭成上下 30°）；未命中过敌人的箭矢会在屏幕内拐弯追踪离初始弹道最近的敌人（与初始弹道夹角最多 90°，超出按 90° 方向直线飞出屏幕，飞出屏幕后不再追踪）。",
                    stats = new[]
                    {
                        "单发伤害    " + N(bow.damage),
                        "射击间隔    " + F2(bow.fireInterval) + " 秒（约 " + (1f / bow.fireInterval).ToString("0.0") + " 发/秒；弹药充足时）",
                        "弹药 / 装填    无限弹药 · 无需装填（取消装填时间限制，只受射击间隔限制）",
                        "弹速 / 散布    " + N(bow.projectileSpeed) + " / " + N(bow.spreadDeg) + "°",
                        "满级被动（v5.7）    箭矢可无限穿透（同一发对同一敌人只结算一次）；主箭命中首个目标 " + N(WeaponDatabase.BowMaxPassiveFirstHitMul * 100f) + "% 伤害；每次射击额外射出 " + WeaponDatabase.BowMaxPassiveExtraCount + " 支无限穿透箭矢（各为普通箭矢 " + N(WeaponDatabase.BowMaxPassiveExtraDamageMul * 100f) + "% 伤害），与主箭成上下 " + N(WeaponDatabase.BowMaxPassiveSpreadDeg) + "° 角分散",
                        "索敌（满级被动）    未命中过敌人的箭矢在屏幕内自动拐弯追踪：优先选择离初始弹道最近（与初始弹道夹角最小）的敌人；与初始弹道夹角最多 ±" + N(Projectile.BowHomingMaxTurnDeg) + "°（超出按 90° 方向直线飞出屏幕），转向速度 " + N(Projectile.BowHomingTurnRate) + "°/秒；已命中过敌人或飞出屏幕的箭不再追踪",
                        "攻击套加成    4 件：弓箭射速 +15%；6 件「箭雨」：每第 5 发额外射出 2 支散射箭（各 60% 伤害）"
                    }
                },
                new CodexEntry
                {
                    name = musket.displayName,
                    tag = "2 键 · 单体均衡",
                    summary = "攻速与伤害均衡的基准枪械，弹道稳定，是大多数战斗的默认选择。",
                    stats = new[]
                    {
                        "单发伤害    " + N(musket.damage),
                        "射击间隔    " + F2(musket.fireInterval) + " 秒（约 " + (1f / musket.fireInterval).ToString("0.0") + " 发/秒）",
                        "弹匣容量    " + musket.magSize + " 发",
                        "装填时间    整匣 " + F2(musket.reloadTime) + " 秒（每发 " + F2(musket.reloadTime / musket.magSize) + " 秒；剩余子弹越多越快，装填中可用剩余子弹）",
                        "弹速 / 散布    " + N(musket.projectileSpeed) + " / " + N(musket.spreadDeg) + "°",
                        "攻击套加成    4 件：弹匣 +2、装填时间 −15%；6 件「贯穿」：子弹穿透敌人（每多穿 1 个伤害 −25%，最多 3 个）"
                    }
                },
                new CodexEntry
                {
                    name = cannon.displayName,
                    tag = "3 键 · 高伤溅射",
                    summary = "单发伤害高、弹匣小、装填慢；命中时对小范围敌人造成溅射，适合打密集敌群与盾兵侧面。",
                    stats = new[]
                    {
                        "单发伤害    " + N(cannon.damage),
                        "射击间隔    " + F2(cannon.fireInterval) + " 秒",
                        "弹匣容量    " + cannon.magSize + " 发",
                        "装填时间    整匣 " + F2(cannon.reloadTime) + " 秒（每发 " + F2(cannon.reloadTime / cannon.magSize) + " 秒；剩余子弹越多越快，装填中可用剩余子弹）",
                        "弹速 / 散布    " + N(cannon.projectileSpeed) + " / " + N(cannon.spreadDeg) + "°",
                        "溅射半径 / 伤害    " + N(cannon.splashRadius) + " 格 / " + N(cannon.splashDamage),
                        "攻击套加成    4 件：溅射范围 +25%；6 件「震荡」：溅射命中击退并眩晕 0.5 秒（首领改为减速 30%，持续 2 秒）"
                    }
                },
                new CodexEntry
                {
                    name = bomb.displayName,
                    tag = "4 键 · 抛物线爆破",
                    summary = "沿抛物线投掷，精确穿过准星后落到平台上爆炸；爆炸范围内所有敌人吃全额伤害，并能炸裂可破坏高台。",
                    stats = new[]
                    {
                        "爆炸伤害    " + N(bomb.damage) + "（范围内全额）",
                        "投掷间隔    " + F2(bomb.fireInterval) + " 秒",
                        "弹匣容量    " + bomb.magSize + " 发",
                        "装填时间    整匣 " + F2(bomb.reloadTime) + " 秒（单发装填；装填中可用剩余子弹）",
                        "爆炸半径    " + N(bomb.splashRadius) + " 格 · 抛物线重力 ×" + N(bomb.gravityScale),
                        "破台    每发削减可破坏高台 1.5 点耐久（总耐久 3，两发炸塌；脚下正踩的高台除外）",
                        "攻击套加成    4 件：爆炸范围 +25%；6 件「二次爆破」：爆炸 0.4 秒后原地再爆炸一次（50% 伤害、70% 范围）"
                    }
                },
                new CodexEntry
                {
                    name = firework.displayName,
                    tag = "战前栏位 · 直线穿透",
                    summary = "直线飞行的穿透烟花：实时遍历前方弹道，对路径上的敌人造成范围伤害；每穿透 1 个敌人，后续穿透伤害降低 10%（最低保留初始伤害的 30%），爆炸伤害不变。每次命中后的下一次遍历若前方弹道已无敌人，立刻原地爆炸并伤害周围敌人。射速与火炮相同（间隔 0.85 秒）。",
                    stats = new[]
                    {
                        "爆炸伤害    " + N(firework.damage * Projectile.FireworkDamageMul) + "（终点 / 提前爆炸固定伤害，不受穿透削减影响；对半径 " + N(firework.splashRadius * 1.25f) + " 格内尚未被本发命中的敌人结算）",
                        "路径伤害    " + N(firework.damage * Projectile.FireworkDamageMul) + "（初始伤害；命中路径敌人时对其半径 " + N(firework.splashRadius) + " 格范围结算，同一发不重复命中同一敌人）",
                        "穿透衰减    路径穿透伤害每穿透 1 个敌人 −10%（22 → 19.8 → 17.82 → … → 6.6 封底，最低保留初始伤害的 30%）；终点 / 提前爆炸与连环爆伤害不变",
                        "射击间隔    " + F2(firework.fireInterval) + " 秒（与火炮相同）",
                        "弹匣容量    " + firework.magSize + " 发 · 整匣装填 " + F2(firework.reloadTime) + " 秒（每发 " + F2(firework.reloadTime / firework.magSize) + " 秒；剩余越多越快，装填中可用剩余子弹）",
                        "弹道    直线穿透 · 射速 " + N(firework.projectileSpeed) + " 格/秒 · 射程 " + N(firework.projectileSpeed * firework.lifetime) + " 格 · 无散布",
                        "爆炸判定    命中后下一帧遍历剩余弹道；前方无未命中敌人 → 立刻原地爆炸（范围 ×1.25）；整条弹道未命中任何敌人则飞到射程终点爆炸",
                        "满级被动（火器 +9）    灼烧命中的敌人（路径范围伤害或爆炸）：每秒造成其最大生命 " + N(Enemy.FireworkBurnMaxHpPerSec * 100f) + "% 的伤害，持续 " + N(Enemy.FireworkBurnDuration) + " 秒（每 0.5 秒结算一次）"
                    }
                }
            };
        }

        // ------------------------------------------------------------------
        // 法术（数值直接取自 SpellDatabase）
        // ------------------------------------------------------------------
        private static CodexEntry[] BuildSpells()
        {
            SpellDef[] d = SpellDatabase.Spells;
            return new[]
            {
                new CodexEntry
                {
                    name = d[0].displayName,
                    tag = "Q 轮换 · 直接爆发",
                    summary = "在准星位置直接引爆，范围伤害；可隔着平台炸到高台上的敌人，是清群与补刀的主力法术。",
                    stats = new[]
                    {
                        "冷却    " + N(d[0].cooldown) + " 秒",
                        "伤害    " + N(SpellDatabase.FireballDamage),
                        "爆炸半径    " + N(SpellDatabase.FireballRadius) + " 格",
                        "伤害倍率    与枪械共用（火器强化 + 符石增伤）"
                    }
                },
                new CodexEntry
                {
                    name = d[1].displayName,
                    tag = "Q 轮换 · 控场冻结",
                    summary = "先范围减速，随后生成冰山冰冻敌人；冰冻结束时结算伤害。被冰冻的敌人不移动也不攻击。",
                    stats = new[]
                    {
                        "冷却    " + N(d[1].cooldown) + " 秒",
                        "减速    半径 " + N(SpellDatabase.FrostSlowRadius) + " 格 · " + N(SpellDatabase.FrostSlowDuration) + " 秒 · 移速 ×" + N(SpellDatabase.FrostSlowFactor),
                        "冰冻    半径 " + N(SpellDatabase.FrostFreezeRadius) + " 格 · " + N(SpellDatabase.FrostFreezeDuration) + " 秒（首领固定 " + N(SpellDatabase.FrostBossFreezeDuration) + " 秒）",
                        "解冻伤害    " + N(SpellDatabase.FrostEndDamage),
                        "满级被动（火器 +9）    冰山可被攻击（" + N(SpellDatabase.IcebergMaxHp) + " 血），提前击碎造成 " + N(SpellDatabase.IcebergBreakDamage) + " 伤害并长时间减速"
                    }
                },
                new CodexEntry
                {
                    name = d[2].displayName,
                    tag = "Q 轮换 · 阻挡嘲讽",
                    summary = "生成岩土山阻挡敌人并嘲讽附近敌人（首领除外）；持续时间结束或被打碎后消失。",
                    stats = new[]
                    {
                        "冷却    " + N(d[2].cooldown) + " 秒",
                        "岩土山    生命 " + N(SpellDatabase.RockHp) + " · 持续 " + N(SpellDatabase.RockDuration) + " 秒 · 高 " + N(SpellDatabase.RockHeight) + " 格",
                        "数量上限    同时最多 " + SpellDatabase.RockMaxCount + " 个（超出时移除最早生成的岩土山）",
                        "嘲讽半径    " + N(SpellDatabase.RockTauntRadius) + " 格",
                        "满级被动（火器 +9）    生成时击飞 " + N(SpellDatabase.RockKnockRadius) + " 格内敌人并眩晕 " + N(SpellDatabase.RockKnockStun) + " 秒；被毁时造成 " + N(SpellDatabase.RockBreakDamage) + " 范围伤害"
                    }
                },
                new CodexEntry
                {
                    name = d[3].displayName,
                    tag = "Q 轮换 · 持续区域",
                    summary = "生成毒云，持续对范围内敌人造成伤害并降低移速；适合封锁路口与消耗首领。",
                    stats = new[]
                    {
                        "冷却    " + N(d[3].cooldown) + " 秒",
                        "毒云    半径 " + N(SpellDatabase.PoisonRadius) + " 格 · 持续 " + N(SpellDatabase.PoisonDuration) + " 秒",
                        "伤害    每 " + N(SpellDatabase.PoisonTickInterval) + " 秒 " + N(SpellDatabase.PoisonTickDamage) + " 点",
                        "减速    移速 ×" + N(SpellDatabase.PoisonSlowFactor) + "（−" + N((1f - SpellDatabase.PoisonSlowFactor) * 100f) + "%）",
                        "满级被动（火器 +9）    毒伤随时间最高 " + N(SpellDatabase.PoisonRampMaxMultiplier) + " 倍，并使中毒敌人造成的伤害 −" + N((1f - SpellDatabase.PoisonWeakFactor) * 100f) + "%",
                        "毒云数量    同一时间只保留 1 团（再次施放替换旧毒云，毒伤不独立叠加）"
                    }
                }
            };
        }

        // ------------------------------------------------------------------
        // 怪物（基础数值取自 Enemy.Spawn，实际还会乘以章节倍率）
        // ------------------------------------------------------------------
        private static CodexEntry[] BuildMonsters()
        {
            return new[]
            {
                new CodexEntry
                {
                    name = "冲锋兵",
                    tag = "近战 · 追击",
                    summary = "最常见的近战杂兵，成群出现；会跳过地面深渊、跳上平台追击玩家。贴身时先站定蓄力前摇（身体变亮膨胀），前摇结束仍在攻击范围内才造成伤害；后撤、冰冻、眩晕都能打断。",
                    stats = new[]
                    {
                        "生命    " + N(Enemy.RusherBaseHp),
                        "移速    " + N(Enemy.RusherSpeed),
                        "近战伤害    " + N(Enemy.RusherTouchDamage),
                        "前摇 / 攻击间隔    " + F2(Enemy.RusherWindup) + " 秒 / " + F2(Enemy.RusherInterval) + " 秒",
                        "掉落    1 强化石"
                    }
                },
                new CodexEntry
                {
                    name = "射手",
                    tag = "远程 · 站桩",
                    summary = "站在高台或地面远程开火，子弹伤害不高但持续骚扰。玩家贴近到 3.2 格内时不会攻击（近身盲区），也没有接触伤害，可用冲刺贴近处理。同类敌人移速与首次出手时间都有小幅随机差别。",
                    stats = new[]
                    {
                        "生命    " + N(Enemy.ShooterBaseHp),
                        "移速    0（原地站桩）",
                        "子弹伤害    " + N(Enemy.ShooterBulletDamage) + " · 间隔约 " + N(Enemy.ShooterInterval) + " 秒",
                        "近身盲区    " + N(Enemy.ShooterDeadZone) + " 格",
                        "首次出手    攻击间隔 × " + N(Enemy.FirstAttackMinMul * 100f) + "% ~ " + N(Enemy.FirstAttackMaxMul * 100f) + "% 随机",
                        "掉落    1 强化石"
                    }
                },
                new CodexEntry
                {
                    name = "盾兵",
                    tag = "近战 · 正面减伤",
                    summary = "举盾正面挡下 " + N((1f - Enemy.ShieldFrontMul) * 100f) + "% 枪械伤害（只吃 " + N(Enemy.ShieldFrontMul * 100f) + "%），法术无视盾牌；转身有 0.7 秒延迟，冲刺绕到背后可以打满伤害。同样带前摇与攻击间隔。",
                    stats = new[]
                    {
                        "生命    " + N(Enemy.ShieldBaseHp),
                        "移速    " + N(Enemy.ShieldSpeed),
                        "近战伤害    " + N(Enemy.ShieldTouchDamage),
                        "正面减伤    枪械伤害 ×" + N(Enemy.ShieldFrontMul) + "（仅正面 · 法术不受影响）",
                        "转身延迟    0.7 秒",
                        "前摇 / 攻击间隔    " + F2(Enemy.ShieldWindup) + " 秒 / " + F2(Enemy.ShieldInterval) + " 秒",
                        "掉落    2 强化石"
                    }
                },
                new CodexEntry
                {
                    name = "飞行怪",
                    tag = "远程 · 空中",
                    summary = "从屏幕上方或右侧高于平台的位置飞入，悬停在玩家上方并保持距离，远程攻击玩家；子弹伤害与地面射手相同。开火时会小幅上下飞行，需要预判落点。",
                    stats = new[]
                    {
                        "生命    " + N(Enemy.FlyerBaseHp),
                        "飞行速度    " + N(Enemy.FlyerSpeed) + "（同种 ±10% 波动）",
                        "子弹伤害    " + N(Enemy.ShooterBulletDamage) + " · 间隔约 " + N(Enemy.FlyerInterval) + " 秒（与地面射手相同）",
                        "悬停    " + N(Enemy.FlyerHoverHeight) + " 格高 · 与玩家保持 " + N(Enemy.FlyerMinDist) + "~" + N(Enemy.FlyerMaxDist) + " 格水平距离",
                        "攻击动作    开火时小幅上下飞（幅度约 " + N(Enemy.FlyerBobAmplitude) + " 格）",
                        "掉落    1 强化石"
                    }
                },
                new CodexEntry
                {
                    name = "飞行自爆兵",
                    tag = "空中 · 自爆",
                    summary = "血量极低、移速很快的小型飞行炸弹，会直扑玩家。接触到玩家后停在原地进入引信延迟（闪烁变红并膨胀），延迟结束后自爆，对范围内的玩家与附近怪物都造成伤害。引信期间离开爆炸范围即可躲避；被击落时同样会立刻自爆（v5.5），击杀它时也要留意别站在爆炸范围内。仅出现在简单模式第三章与困难模式所有关卡。",
                    stats = new[]
                    {
                        "生命    " + N(Enemy.BomberBaseHp) + "（极低）",
                        "飞行速度    " + N(Enemy.BomberSpeed) + "（同种 ±10% 波动；快于冲锋兵）",
                        "自爆伤害    " + N(Enemy.BomberBlastDamage) + " · 范围半径 " + N(Enemy.BomberBlastRadius) + " 格（玩家与附近怪物都受伤）",
                        "引信延迟    " + N(Enemy.BomberFuseTime) + " 秒（接触后停在玩家位置，期间可跑出爆炸范围躲避）",
                        "出现关卡    简单模式第三章 / 困难模式所有关卡",
                        "掉落    1 强化石"
                    }
                }
            };
        }

        // ------------------------------------------------------------------
        // 首领（数值取自 Enemy 的首领常量）
        // ------------------------------------------------------------------
        private static CodexEntry[] BuildBosses()
        {
            string[] moves =
            {
                "多重血条    3 条独立血条，打空一条回满进入下一条；血条破碎瞬间 1.2 秒硬直无敌，并清空场上分身与预警",
                "冲撞    沿地面高速突进（7.2 格/秒，持续 0.9 秒）",
                "砸地    跃起后落地造成范围伤害并震碎附近可破坏高台",
                "蓄力冲击波    站定蓄力 1.35 秒并显示 13.5×3.8 格红色预警带，蓄满释放横向冲击波；起跳、冲刺穿过或绕后可躲开",
                "追踪激光    准星跟随玩家 " + N(Enemy.BossAimTrackTime) + " 秒，随后停下并闪烁 " + N(Enemy.BossAimLockTime) + " 秒，向锁定位置发射贯穿整条路径的法术激光（伤害 " + N(Enemy.BossAimLaserDamage) + "）；锁定后侧移离开光路或冲刺无敌均可躲开",
                "召唤爪牙    站定 0.55 秒在身侧召唤冲锋兵 / 射手，每次 " + Enemy.BossSummonCount + " 只（第二章起 " + Enemy.BossSummonCountLater + " 只），同屏上限 " + Enemy.BossMinionCap + " 只（满了改为冲撞）",
                "召唤分身    召唤 2–3 个分身（血量 = 单条血条 " + N(Enemy.BossCloneHpRatio * 100f) + "%，会远程射击），本体进入不可选中状态但仍会继续追踪激光 / 蓄力冲击波 / 近战；击杀全部分身后本体现身"
            };

            string[] statsFor(int ch)
            {
                float hpMul = 1f + 0.14f * ch;
                float dmgMul = 1f + 0.10f * ch;
                return new[]
                {
                    "生命    3 条 × " + N(Enemy.BossBaseHp) + "（本章 ×" + F2(hpMul) + " → 单条 " + N(Enemy.BossBaseHp * hpMul) + "）",
                    "接触伤害    " + N(Enemy.BossBaseTouchDamage) + "（本章 ×" + F2(dmgMul) + " → " + N(Enemy.BossBaseTouchDamage * dmgMul) + "）",
                    "砸地伤害    " + N(Enemy.BossSlamDamage * dmgMul) + " · 蓄力冲击波 " + N(Enemy.BossBeamDamage * dmgMul) + " · 追踪激光 " + N(Enemy.BossAimLaserDamage * dmgMul),
                    "命中附加    首领每次命中额外造成玩家最大生命 " + N(Enemy.BossHitMaxHpBonus * 100f) + "% 的伤害（近战 / 砸地 / 冲击波 / 激光均生效）",
                    "召唤物    冲锋兵 / 射手（每次 " + Enemy.BossSummonCount + " 只，第二章起 " + Enemy.BossSummonCountLater + " 只，同屏上限 " + Enemy.BossMinionCap + "） · 分身 2–3 个（" + N(Enemy.BossCloneHpRatio * 100f) + "% 单条血量）",
                    "移速    " + N(Enemy.BossSpeed) + " 格/秒 · 冲撞 7.2 格/秒"
                };
            }

            return new[]
            {
                new CodexEntry
                {
                    name = LevelDatabase.BossNames[0],
                    tag = "第一章首领 · 灰烬外庭",
                    summary = "守门巨像。招式循环完整、节奏清晰，是理解首领机制的教学战：先认准预警，再用冲刺或跳跃躲开。",
                    stats = statsFor(0),
                    moves = moves
                },
                new CodexEntry
                {
                    name = LevelDatabase.BossNames[1],
                    tag = "第二章首领 · 锻炉深处",
                    summary = "锻炉之主。血量与伤害都比第一章更高，压迫感更强；正式版将追加护盾 / 破盾形态切换。",
                    stats = statsFor(1),
                    moves = moves
                },
                new CodexEntry
                {
                    name = LevelDatabase.BossNames[2],
                    tag = "第三章首领 · 余烬之核",
                    summary = "裂隙化身。当前流程的最终考验，数值最高；正式版将追加必须用冲刺穿越的弹幕墙与更多分身。",
                    stats = statsFor(2),
                    moves = moves
                }
            };
        }

        // ------------------------------------------------------------------
        // 符石（15 种，统一归入攻击 / 生存 / 功能三类；套装效果按大类紫+ 2 / 4 / 6 件触发）
        // ------------------------------------------------------------------
        private static CodexEntry[] BuildRunes()
        {
            CodexEntry[] arr = new CodexEntry[RuneDatabase.Count];
            int maxPct = (int)Math.Round(RuneDatabase.ValueMaxProbability * 100.0);

            for (int d = 0; d < RuneDatabase.Count; d++)
            {
                RuneDef def = RuneDatabase.Defs[d];
                bool weapon = def.weaponIndex >= 0;
                string weaponName = weapon ? WeaponDatabase.Guns[def.weaponIndex].displayName : "";
                string catTxt = RuneDatabase.CategoryNames[(int)def.category] + "类";
                string setName = RuneDatabase.SetNameOf(def.category);

                string summary = catTxt + "符石。"
                    + (weapon ? "仅在使用「" + weaponName + "」时生效并计入攻击类件数；" : "")
                    + def.statText + "。同种同稀有度每颗在中间值 ±10% 内正态波动，数值保留两位小数；"
                    + ((def.id == "zhuohen" || weapon) ? "重复装备同种增伤符石时，第 2 颗起每颗收益 ×" + N(RuneLoadout.DuplicateDamageDecay) + "（递减叠加）；" : "")
                    + "紫及以上同类符石 2 / 4 / 6 件触发" + setName + "（同类任意符石混搭均计件）。";

                string[] stats = new string[RuneDatabase.RarityNames.Length + 2];
                for (int r = 0; r < RuneDatabase.RarityNames.Length; r++)
                {
                    stats[r] = RuneDatabase.RarityNames[r] + "（" + RuneDatabase.RarityFullNames[r] + "）    "
                             + RuneDatabase.ValueText(def, r) + "   ·   波动 " + RuneDatabase.ValueRangeText(def, r)
                             + (r >= (int)RuneRarity.Purple ? "   ·   计入套装件数" : "   ·   不计套装件数");
                }
                stats[RuneDatabase.RarityNames.Length] =
                    "数值波动    ±10% 正态分布（高于 / 低于中间值各 50%）；最大值（+10%）与最小值（−10%）概率各 "
                    + maxPct + "%，其余按正态分位数落在区间内";
                stats[RuneDatabase.RarityNames.Length + 1] =
                    "套装计件    白 / 绿 / 蓝只提供数值；紫 / 橙按大类（" + catTxt + "）计件，同类任意符石混搭累计 2 / 4 / 6 件触发" + setName;

                string[] moves;
                if (weapon)
                {
                    moves = new[]
                    {
                        "绑定武器    仅当前使用「" + weaponName + "」时生效并计入攻击类件数，换武器自动失效；白 / 绿 / 蓝只提供数值",
                        "2 件：" + RuneDatabase.SetText(def.category, 2),
                        "4 件：" + RuneDatabase.SetText(def.category, 4),
                        "6 件：" + RuneDatabase.SetText(def.category, 6)
                    };
                }
                else
                {
                    moves = new[]
                    {
                        "2 件：" + RuneDatabase.SetText(def.category, 2),
                        "4 件：" + RuneDatabase.SetText(def.category, 4),
                        "6 件：" + RuneDatabase.SetText(def.category, 6)
                    };
                }

                arr[d] = new CodexEntry
                {
                    name = def.name,
                    tag = catTxt + (weapon ? " · 绑定 " + weaponName : " · 通用符石"),
                    summary = summary,
                    stats = stats,
                    moves = moves
                };
            }
            return arr;
        }
    }
}
