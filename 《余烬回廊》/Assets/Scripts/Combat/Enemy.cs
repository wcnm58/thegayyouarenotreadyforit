using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>敌人种类：冲锋兵（近身）、射手（远程）、盾兵（正面减伤）、Boss（守门巨像）、飞行怪（空中远程）、飞行自爆兵（追踪自爆，仅第三章 / 困难模式）。</summary>
    public enum EnemyKind
    {
        Rusher,
        Shooter,
        Shield,
        Boss,
        Flyer,
        Bomber
    }

    /// <summary>伤害来源。盾兵只对 Gun（玩家枪械）有正面减伤；法术无视盾牌。</summary>
    public enum DamageSource
    {
        Gun,
        Spell,
        Other
    }

    /// <summary>
    /// 敌人 AI + 生命值 + 状态效果（减速 / 冰冻 / 虚弱 / 眩晕）。
    ///
    /// 关键规则：
    /// - 玩家跳跃 / 腾空不会让敌人失去目标：地面敌人与 Boss 照常追击、跳跃和发起招式。
    /// - 冲锋兵 / 盾兵能跳过地面缺口、跳上平台追人；被岩土山嘲讽时会改为攻击岩土山。
    /// - 盾兵转身有 0.7 秒延迟，冲刺绕后才能在它转过来之前打满伤害。
    /// - 近战敌人（冲锋兵 / 盾兵 / Boss）贴身不会立刻掉血：先站定蓄力「前摇」（身体变亮膨胀提示），
    ///   前摇结束仍在攻击距离内才结算伤害，之后进入攻击间隔；前摇期间后撤 / 冰冻 / 眩晕都会打断。
    /// 所有敌人都由 Enemy.Spawn 在运行时创建（纯色方块），不依赖预制体。
    /// </summary>
    public class Enemy : MonoBehaviour
    {
        public static readonly List<Enemy> All = new List<Enemy>();

        /// <summary>当前场上的 Boss（没有则为 null）。</summary>
        public static Enemy Boss { get; private set; }

        /// <summary>
        /// 把出生点收进它所在的平台 / 地面内侧：要求身体两侧各留 0.35 格余量（margin = 半宽 + 0.35）。
        /// 落在缺口里或平台外的出生点会被拉到最近的可站立表面内。
        /// </summary>
        private static void ClampSpawnInsideSurface(ref Vector2 feetPos, float width)
        {
            float margin = width * 0.5f + 0.35f;
            float bestDist = float.MaxValue;
            float bestX = feetPos.x;
            bool found = false;

            List<GroundMarker> all = GroundMarker.All;
            for (int i = 0; i < all.Count; i++)
            {
                GroundMarker g = all[i];
                if (g == null) continue;
                Collider2D c = g.SurfaceCollider;
                if (c == null) continue;
                Bounds b = c.bounds;
                if (Mathf.Abs(b.max.y - feetPos.y) > 0.35f) continue;   // 只考虑脚底这一层高度的表面

                float lo = b.min.x, hi = b.max.x;
                float dist = feetPos.x < lo ? lo - feetPos.x : (feetPos.x > hi ? feetPos.x - hi : 0f);
                if (dist >= bestDist) continue;

                bestDist = dist;
                bestX = (hi - lo) <= margin * 2f
                    ? (lo + hi) * 0.5f                    // 平台太窄放不下余量：直接放正中
                    : Mathf.Clamp(feetPos.x, lo + margin, hi - margin);
                found = true;
            }
            if (found) feetPos.x = bestX;

            // 有边界挡板的关卡（首领关 / 防守关 / 挑战竞技场）：把出生点再收进挡板内侧。
            // 否则首领贴着竞技场边缘召唤时，分身 / 小怪会被刷到挡板外的延伸地面上（玩家过不去也打不到），
            // 分身阶段就会因为还有存活分身留在场外而永远无法恢复本体可选中。
            LevelManager lm = LevelManager.Instance;
            LevelDef def = lm != null ? lm.Def : null;
            if (def != null && (def.type == LevelType.Climb || def.type == LevelType.Defend) && def.width > width + 0.3f)
            {
                float half = width * 0.5f + 0.15f;
                feetPos.x = Mathf.Clamp(feetPos.x, half, def.width - half);
            }
        }

        private const float GravityScale = 3.2f;

        /// <summary>远程敌人（射手）的近身盲区：玩家靠近到这个水平距离内时不会被它攻击（不开火、无接触伤害）。</summary>
        public const float ShooterDeadZone = 3.2f;

        // ---- 基础数值常量（图鉴与测试引用；实际生成时再乘关卡 / 章节倍率）----
        public const float RusherBaseHp = 50f;
        public const float RusherSpeed = 3.2f;
        public const float RusherTouchDamage = 18f;
        public const float RusherWindup = 0.38f;
        public const float RusherInterval = 0.75f;
        public const float ShooterBaseHp = 46f;
        public const float ShooterBulletDamage = 12f;
        public const float ShooterInterval = 1.35f;       // 原 1.9 秒 → 远程攻速加快
        public const float FlyerBaseHp = 36f;
        public const float FlyerSpeed = 2.4f;
        public const float FlyerInterval = 1.5f;          // 飞行怪远程攻击间隔（同样快于旧版射手）
        public const float FlyerHoverHeight = 3.4f;       // 悬停在玩家上方的高度
        public const float FlyerMinDist = 3.4f;           // 与玩家保持的水平距离下限
        public const float FlyerMaxDist = 7.4f;           // 与玩家保持的水平距离上限
        public const float FlyerBobAmplitude = 0.55f;     // 攻击时上下飞行幅度
        public const float FlyerBobSpeed = 9f;            // 上下飞行角速度
        public const float FlyerBobWindow = 0.75f;        // 开火前后进入上下飞的时长
        // ---- 飞行自爆兵（简单模式第三章 / 困难模式所有关卡）----
        public const float BomberBaseHp = 14f;           // 血量极低（基础一枪多即可打掉）
        public const float BomberSpeed = 4.8f;           // 移速快（快于冲锋兵 3.2）
        public const float BomberFuseTime = 0.8f;        // 贴上玩家后停留的引信延迟（秒），期间可躲开
        public const float BomberBlastRadius = 2.4f;     // 自爆范围半径（格）
        public const float BomberBlastDamage = 26f;      // 自爆伤害（玩家与附近怪物都受此伤害，吃关卡倍率）
        public const float SpeedVarianceMin = 0.90f;      // 同种怪移速波动下限（×0.90）
        public const float SpeedVarianceMax = 1.10f;      // 同种怪移速波动上限（×1.10）
        public const float FirstAttackMinMul = 0.75f;     // 首次出手时间 = 攻击间隔 × [0.75, 1.25]
        public const float FirstAttackMaxMul = 1.25f;
        public const float ShieldBaseHp = 80f;
        public const float ShieldSpeed = 1.35f;
        public const float ShieldTouchDamage = 20f;
        public const float ShieldFrontMul = 0.5f;
        public const float ShieldWindup = 0.50f;
        public const float ShieldInterval = 1.00f;
        public const float BossBaseHp = 1060f;            // 单条血条 1060：总血 3180 / 3625 / 4070（章节倍率 1.00 / 1.14 / 1.28）
        public const float BossSpeed = 1.2f;
        public const float BossBaseTouchDamage = 21.6f;   // 18 × 1.2：首领接触伤害提高 20%
        public const float BossSlamDamage = 16.8f;        // 14 × 1.2
        public const float BossBeamDamage = 26.4f;        // 22 × 1.2
        public const float BossBeamKnockbackSpeed = 11f;    // 蓄力冲击波命中：沿冲击波方向的击退速度
        public const float BossBeamKnockbackLift = 3.0f;    // 击退附带的小幅上抬
        public const float BossBeamKnockbackTime = 0.22f;   // 击退持续（失去水平输入控制的时长）
        public const float BossBeamSlowDuration = 2.5f;     // 命中后减速持续时间
        public const float BossBeamSlowFactor = 0.6f;       // 减速倍率：移动速度 ×0.6（−40%）
        public const float BossCloneHpRatio = 0.10f;      // 分身血量 = 单条血条 10%（单条血条翻倍后保持分身可清）

        // ---- 追踪激光（瞄准玩家 → 准星锁定闪烁 → 沿整条路径发射法术激光）----
        public const float BossAimTrackTime = 1.0f;         // 准星跟随玩家移动的时长
        public const float BossAimLockTime = 0.65f;         // 准星停下并闪烁的预警窗口（可冲刺 / 躲开）
        public const float BossAimLaserLength = 40f;        // 激光路径长度（覆盖整个竞技场）
        public const float BossAimLaserHalfWidth = 0.55f;   // 路径命中半宽（与预警带同宽）
        public const float BossAimLaserDamage = 30f;        // 被法术激光击中的伤害
        public const float BossAimLaserOriginOffsetY = 0.35f;
        // ---- 第三章首领追加：单条法术射线后再来一轮三条分散射线 ----
        public const int BossAimTripleRayCount = 3;         // 三条射线
        public const float BossAimTripleSpreadDeg = 18f;    // 三条射线的分散角：中间一条瞄准玩家，两侧各偏 ±18°

        // ---- 烟花炮满级被动「灼烧」----
        public const float FireworkBurnMaxHpPerSec = 0.05f;   // 每秒造成目标最大生命 5% 的灼烧伤害（3 秒共 15%）
        public const float FireworkBurnDuration = 3f;         // 灼烧持续时间（每 0.5 秒结算一次）

        // ---- 首领压制力强化 ----
        public const float BossHitMaxHpBonus = 0.20f;       // 首领每次命中额外造成玩家最大生命 20% 的伤害
        public const int BossMinionCap = 8;                 // 同屏召唤小怪上限（原 4，翻倍）
        public const int BossSummonCount = 4;               // 第一章每次召唤 4 只（原 2，翻倍）
        public const int BossSummonCountLater = 6;          // 第二章及以后每次召唤 6 只（原 3，翻倍）

        private static readonly Color RusherColor = new Color(0.75f, 0.31f, 0.30f, 1f);
        private static readonly Color ShooterColor = new Color(0.54f, 0.44f, 0.66f, 1f);
        private static readonly Color ShieldColor = new Color(0.37f, 0.48f, 0.54f, 1f);
        private static readonly Color FlyerColor = new Color(0.38f, 0.58f, 0.70f, 1f);
        private static readonly Color BomberColor = new Color(0.86f, 0.42f, 0.16f, 1f);
        private static readonly Color BossColor = new Color(0.54f, 0.35f, 0.23f, 1f);

        public EnemyKind Kind { get; private set; }
        public float Width { get; private set; }
        public float Height { get; private set; }
        public Health Health { get { return _health; } }
        public Vector2 Center { get { return (Vector2)transform.position; } }
        /// <summary>真正的首领本体（分身返回 false，不会触发通关 / 计分）。</summary>
        public bool IsBoss { get { return Kind == EnemyKind.Boss && !_isClone; } }
        /// <summary>首领召唤出的分身：外观与首领相同，可被攻击，击杀全部分身后本体现身。</summary>
        public bool IsClone { get { return _isClone; } }
        public bool IsAlive { get { return !_dead && _health != null && !_health.IsDead; } }

        // ---- 首领机制状态（供 HUD / 测试读取）----
        /// <summary>首领当前剩余血条数（多重血条：每条打空后回满进入下一条）。</summary>
        public int BossBarsRemaining { get { return _bossBarsRemaining; } }
        public int BossBarTotal { get { return BossBarCount; } }
        /// <summary>本体是否处于不可选中状态（分身阶段）。</summary>
        public bool IsUntargetable { get { return _untargetable; } }
        /// <summary>当前存活的分身数量。</summary>
        public int ActiveCloneCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _clones.Count; i++)
                {
                    if (_clones[i] != null && _clones[i].IsAlive) n++;
                }
                return n;
            }
        }
        /// <summary>是否正在蓄力（蓄力冲击波预警阶段）。</summary>
        public bool IsChargingBeam { get { return _bossState == BossState.Beam && _bossStateTimer < BossBeamChargeTime; } }
        /// <summary>是否已经完成过至少一次指定机制（测试用）。</summary>
        public bool BossUsedSummon { get { return _bossUsedSummon; } }
        public bool BossUsedClone { get { return _bossUsedClone; } }
        public bool BossUsedBeam { get { return _bossUsedBeam; } }
        public bool BossUsedAimLaser { get { return _bossUsedAimLaser; } }
        /// <summary>第三章首领是否已经放出过一轮三条分散射线。</summary>
        public bool BossUsedTripleLaser { get { return _bossUsedTripleLaser; } }
        /// <summary>当前追踪激光招式的射线数量（1 = 普通单条；3 = 三条分散）。</summary>
        public int AimRayCount { get { return _bossState == BossState.AimLaser ? _aimRayCount : 0; } }
        /// <summary>当前是否处于三条分散射线的瞄准阶段（第三章）。</summary>
        public bool IsAimTripleLaser { get { return _bossState == BossState.AimLaser && _aimRayCount > 1; } }
        /// <summary>是否处于追踪激光招式（追踪 + 锁定两个阶段）。</summary>
        public bool IsAimingLaser { get { return _bossState == BossState.AimLaser; } }
        /// <summary>追踪激光是否已经锁定（准星停止移动并开始闪烁，此时离开光路 / 冲刺可躲）。</summary>
        public bool IsAimLaserLocked { get { return _bossState == BossState.AimLaser && _aimLaserLocked; } }
        /// <summary>激光准星当前世界坐标（追踪阶段跟随玩家，锁定后固定）。</summary>
        public Vector2 AimLaserReticlePos { get { return _aimTarget; } }
        /// <summary>法术激光的发射原点（首领胸口）。</summary>
        public Vector2 AimLaserOrigin { get { return Center + Vector2.up * BossAimLaserOriginOffsetY; } }
        /// <summary>法术激光的发射方向（单位向量，锁定后不变）。</summary>
        public Vector2 AimLaserDir { get { return _aimDir; } }
        /// <summary>追踪激光离发射还剩多少秒。</summary>
        public float AimLaserTimeRemaining
        {
            get
            {
                if (_bossState != BossState.AimLaser) return 0f;
                return Mathf.Max(0f, BossAimTrackTime + BossAimLockTime - _bossStateTimer);
            }
        }
        public bool IsFlyer { get { return Kind == EnemyKind.Flyer; } }
        /// <summary>飞行怪是否正在攻击动作中（小幅上下飞）。</summary>
        public bool IsFlyerBobbing { get { return Kind == EnemyKind.Flyer && _flyerBobbing; } }
        public bool IsBomber { get { return Kind == EnemyKind.Bomber; } }
        /// <summary>飞行自爆兵是否已接触到玩家并停在原地进入引信倒计时。</summary>
        public bool IsBomberAttached { get { return Kind == EnemyKind.Bomber && _bomberAttached; } }
        /// <summary>自爆兵引信剩余时间（未贴附时为 0）。</summary>
        public float BomberFuseRemaining { get { return Kind == EnemyKind.Bomber && _bomberAttached ? Mathf.Max(0f, _bomberFuse) : 0f; } }
        /// <summary>自爆兵是否已引爆。</summary>
        public bool BomberExploded { get { return _bomberExploded; } }

        /// <summary>
        /// 当前关卡是否允许出现飞行自爆兵（推进关名册 / 防守出怪池 / 首领召唤）：简单模式仅第三章（chapter ≥ 2），困难模式所有关卡。
        /// 生存模式不经过这里：按波次单独混入飞行怪与自爆兵（LevelManager.SurvivalWaveEscort / RandomSurvivalKind）。
        /// </summary>
        public static bool BomberAllowedNow
        {
            get
            {
                LevelManager lm = LevelManager.Instance;
                if (lm == null) return false;
                if (lm.HardMode) return true;
                return lm.Def != null && lm.Def.chapter >= 2;
            }
        }
        /// <summary>实际移速（已含同种怪移速波动）。</summary>
        public float MoveSpeed { get { return _speed; } }
        /// <summary>本次生成时的移速波动倍率（0.90 ~ 1.10）。</summary>
        public float SpeedVariance { get { return _speedMul; } }
        public float ShootInterval { get { return _shootInterval; } }
        public float ShootTimerRemaining { get { return _shootTimer; } }
        public bool IsFrozen { get { return _freezeTimer > 0f; } }
        public bool IsSlowed { get { return _slowTimer > 0f; } }
        public bool IsStunned { get { return _stunTimer > 0f; } }
        public bool IsMeleeWindingUp { get { return _meleeWindup > 0f; } }
        public float MeleeWindupRemaining { get { return _meleeWindup; } }
        public float MeleeCooldown { get { return _meleeCd; } }
        public float FreezeRemaining { get { return _freezeTimer; } }
        public int MaterialDrop { get { return _materialDrop; } }

        /// <summary>身体可见轮廓最高点到中心的距离（双角 / 盔徽 / 法球 / 王冠各不相同），头顶血条按它对齐。</summary>
        public float VisualTop
        {
            get
            {
                switch (Kind)
                {
                    case EnemyKind.Rusher: return Height * 0.5f + 0.22f;    // 双角
                    case EnemyKind.Shield: return Height * 0.5f + 0.02f;    // 盔徽
                    case EnemyKind.Shooter: return 0.57f;                   // 法杖法球
                    case EnemyKind.Flyer: return Height * 0.5f + 0.16f;     // 双翼
                    case EnemyKind.Bomber: return Height * 0.5f + 0.08f;    // 尾翼 / 核心
                    case EnemyKind.Boss: return Height * 0.5f + 0.52f;      // 王冠
                    default: return Height * 0.5f;
                }
            }
        }

        // ---- 基础组件 ----
        private Health _health;
        private Rigidbody2D _rb;
        private BoxCollider2D _col;
        private SpriteRenderer _sr;
        private GameObject _shieldVisual;
        private GameObject _iceVisual;
        private Color _baseColor = Color.white;
        private Vector3 _bodyBaseScale = Vector3.one;

        // ---- 近战攻击（冲锋兵 / 盾兵 / Boss 贴身后的前摇与攻击间隔）----
        /// <summary>开始前摇的距离：比实际命中判定略宽一点，留出预警。</summary>
        private const float MeleeReachBonus = 0.10f;
        /// <summary>出手时的命中距离：前摇期间玩家后撤出这个范围就能躲开。</summary>
        private const float MeleeHitBonus = 0.25f;
        /// <summary>前摇被打断 / 挥空后的短硬直。</summary>
        private const float MeleeWhiffRecover = 0.35f;

        // ---- 行走敌人（冲锋兵 / 盾兵）的寻路参数 ----
        /// <summary>起跳初速。解析跳跃高度约 2.94，离散积分实际约 2.80，足够跳上 2.4 的薄平台。</summary>
        private const float WalkJumpVy = 13.6f;
        private static readonly float JumpGravity = 9.81f * GravityScale;
        /// <summary>可以跳上去的最大高度差（留出余量，避免蹭到平台边缘又掉下来）。</summary>
        private const float JumpMaxRise = 2.55f;
        /// <summary>跨越深渊时空中保持的最低水平速度。</summary>
        private const float JumpAirMinSpeed = 4.2f;
        /// <summary>跳跃时允许的最大水平速度。</summary>
        private const float JumpMaxVx = 8.2f;
        /// <summary>不超过这个高度的落差直接走上去，不用起跳。</summary>
        private const float MaxStepUp = 0.42f;

        /// <summary>可站立平台的水平范围与顶面高度（从 GroundMarker 换算）。</summary>
        private struct WalkSurface
        {
            public float left, right, top;
        }

        private readonly List<WalkSurface> _surfaces = new List<WalkSurface>();
        private bool _gapJump;     // 本次跳跃是否为跨越深渊（空中需要保持水平速度）
        private int _jumpDir;      // 起跳方向
        private int _dropDir;      // 玩家在下方时，怪物走下高台的方向（0 = 无）

        // ---- 配置（Spawn 时写入）----
        private float _speed;
        private float _speedMul = 1f;     // 同种怪移速波动倍率
        private float _touchDamage;
        private float _meleeWindupTime = 0.38f;   // 前摇时长（秒）
        private float _meleeInterval = 0.75f;     // 攻击命中后的攻击间隔（秒）
        private float _shootInterval = 1.9f;
        private float _bulletDamage = 12f;
        private float _walkInTargetX = float.NaN;   // 推进关战区：从屏幕右侧外走进画面的目标 x（NaN = 不走进）
        private float _zoneAnchorX = float.NaN;     // 战区射手就位后的站位锚点（被击退离开原位后走回去）
        private float _bulletSpeed = 8f;
        private int _materialDrop = 1;

        // ---- 运行状态 ----
        private bool _dead;
        private float _flashTimer;
        private float _attackTimer;       // 岩土山嘲讽攻击的冷却
        private float _meleeWindup;       // >0 表示正在近战前摇
        private float _meleeWindupTotal;  // 本次前摇的总时长（用于表现进度）
        private float _meleeCd;           // 攻击间隔剩余时间
        private float _shootTimer;
        private float _flyerBobTimer;     // 攻击动作（上下飞）剩余时间
        private float _bobPhase;          // 飞行怪上下飞相位（每只不同）
        private bool _flyerBobbing;       // 当前是否处于攻击上下飞状态

        // ---- 飞行自爆兵 ----
        private bool _bomberAttached;     // 已接触到玩家并停在原地，进入引信倒计时
        private float _bomberFuse;        // 引信剩余时间（秒）
        private bool _bomberExploded;     // 已引爆（供测试 / 表现读取）
        private float _jumpTimer;
        private float _stunTimer;
        private int _facing = -1;
        private float _turnTimer;

        // 灼痕 6 件：余烬灼烧（持续伤害，不触发吸血 / 额外一击 / 灼烧自身）
        private float _burnTimer;
        private float _burnDps;
        private float _burnMaxHpPerSec;   // >0 时灼烧按目标最大生命百分比结算（烟花炮满级被动）
        private float _burnTickTimer;

        // 状态效果
        private float _slowTimer;
        private float _slowFactor = 1f;
        private float _attackSlowTimer;
        private float _attackSlowFactor;   // 0.5 表示攻速减半
        private float _weakTimer;          // 毒药满级被动：造成伤害降低
        private float _freezeTimer;

        // Boss
        public const int BossBarCount = 3;                       // 多重血条：每条血条独立满血
        private const float BossBeamChargeTime = 1.35f;          // 蓄力冲击波蓄力时长（预警窗口）
        private const float BossBeamLength = 13.5f;              // 冲击波横向长度
        private const float BossBeamHalfHeight = 1.9f;           // 冲击波纵向半高（可跳过 / 冲刺穿过）

        private enum BossState { Idle, Charge, Slam, Summon, Clone, Beam, AimLaser }
        private BossState _bossState = BossState.Idle;
        private float _bossStateTimer;
        private float _bossAtkCd = 1.6f;
        private bool _bossJumped;
        private int _chargeDir = 1;

        private float _bossBarHp;               // 单条血条的满血值
        private int _bossBarsRemaining = BossBarCount;
        private float _barBreakTimer;           // 血条被打空后的短暂硬直 / 无敌
        private bool _bossActionDone;           // 当前招式是否已结算（召唤 / 蓄力释放）
        private int _bossActionStep;            // 招式循环序号
        private GameObject _beamWarn;
        private SpriteRenderer _beamWarnSr;
        private int _beamDir = 1;

        private bool _isClone;
        private Enemy _ownerBoss;
        private Vector2 _bossHidePos;           // 分身阶段本体隐匿时的位置（恢复时归位）
        private readonly List<Enemy> _clones = new List<Enemy>();
        private bool _untargetable;
        private bool _bossUsedSummon;
        private bool _bossUsedClone;
        private bool _bossUsedBeam;
        private bool _bossUsedAimLaser;

        // 追踪激光：准星 / 光路预警
        private bool _aimLaserLocked;
        private Vector2 _aimTarget;
        private Vector2 _aimDir = Vector2.right;
        private GameObject _aimReticle;
        private readonly List<SpriteRenderer> _aimReticleSrs = new List<SpriteRenderer>();
        private readonly List<GameObject> _aimWarnRoots = new List<GameObject>();
        private readonly List<SpriteRenderer> _aimWarnLineSrs = new List<SpriteRenderer>();
        private readonly List<SpriteRenderer> _aimWarnCoreSrs = new List<SpriteRenderer>();
        private int _aimRayCount = 1;              // 本次追踪激光的射线数（1 / 3）
        private bool _bossUsedTripleLaser;

        private readonly Collider2D[] _probe = new Collider2D[8];
        private readonly RaycastHit2D[] _rayHits = new RaycastHit2D[8];

        // ------------------------------------------------------------------
        // 工厂：生成一个方块敌人
        // feetPos 是脚底位置（会自动按高度换算成中心点）
        // ------------------------------------------------------------------
        /// <param name="asClone">true 时生成首领分身（不占用 Boss 静态引用、不计分、不掉落，击杀后通知本体）。</param>
        /// <param name="owner">分身所属的首领本体。</param>
        public static Enemy Spawn(EnemyKind kind, Vector2 feetPos, bool asClone = false, Enemy owner = null, float walkInTargetX = float.NaN)
        {
            float hp, speed, w, h, touch;
            int drop;
            Color color;

            switch (kind)
            {
                case EnemyKind.Shooter:
                    hp = ShooterBaseHp; speed = 0f; w = 0.82f; h = 1.10f; touch = ShooterBulletDamage; drop = 1; color = ShooterColor; break;
                case EnemyKind.Shield:
                    hp = ShieldBaseHp; speed = ShieldSpeed; w = 1.00f; h = 1.20f; touch = ShieldTouchDamage; drop = 2; color = ShieldColor; break;
                case EnemyKind.Boss:
                    hp = BossBaseHp; speed = BossSpeed; w = 2.60f; h = 2.80f; touch = BossBaseTouchDamage; drop = 12; color = BossColor; break;
                case EnemyKind.Flyer:
                    hp = FlyerBaseHp; speed = FlyerSpeed; w = 0.86f; h = 0.72f; touch = ShooterBulletDamage; drop = 1; color = FlyerColor; break;
                case EnemyKind.Bomber:
                    hp = BomberBaseHp; speed = BomberSpeed; w = 0.62f; h = 0.58f; touch = BomberBlastDamage; drop = 1; color = BomberColor; break;
                default:
                    hp = RusherBaseHp; speed = RusherSpeed; w = 0.82f; h = 1.00f; touch = RusherTouchDamage; drop = 1; color = RusherColor; break;
            }

            // 关卡难度缩放：章节 / 关卡越靠后，敌人血量和伤害略高
            LevelManager lm = LevelManager.Instance;
            LevelDef lv = lm != null ? lm.Def : null;
            if (lv != null)
            {
                hp *= Mathf.Max(0.1f, lv.enemyHpMul);
                touch *= Mathf.Max(0.1f, lv.enemyDmgMul);
            }
            if (lm != null)
            {
                hp *= Mathf.Max(0.1f, lm.RuntimeEnemyHpMul);
                touch *= Mathf.Max(0.1f, lm.RuntimeEnemyDmgMul);
                if (lm.HardMode) hp *= MetaProgress.HardEnemyHpMul;   // 二周目困难模式：敌人血量 ×1.5
            }

            // 分身：血量按本体单条血条的一小部分，外观偏紫、移速更快，不计分不掉落
            if (asClone && owner != null)
            {
                hp = Mathf.Max(28f, owner._bossBarHp * BossCloneHpRatio);
                speed = 2.2f;
                touch = owner._touchDamage * 0.55f;
                drop = 0;
                color = new Color(0.62f, 0.42f, 0.60f, 1f);
            }

            // 出生点收进平台 / 地面内侧：刷在边缘附近的敌人会被移进来，身体完整站在平台上并留有余量，不会一出生就掉下去
            // 飞行怪 / 飞行自爆兵从空中刷出，不参与地面收拢
            if (kind != EnemyKind.Flyer && kind != EnemyKind.Bomber) ClampSpawnInsideSurface(ref feetPos, w);

            Vector2 center = new Vector2(feetPos.x, feetPos.y + h * 0.5f + 0.03f);

            GameObject go = new GameObject("Enemy_" + kind);
            go.transform.position = new Vector3(center.x, center.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            // 身体视觉放在子物体上，根物体 scale 保持 1，方便子物体独立控制尺寸
            GameObject body = SpriteFactory.CreateVisual(go.transform, "Body", Vector3.zero, w, h, color, 3);
            SpriteRenderer sr = body.GetComponent<SpriteRenderer>();

            BoxCollider2D col = go.AddComponent<BoxCollider2D>();
            col.size = new Vector2(w, h);

            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.gravityScale = GravityScale;
            rb.freezeRotation = true;
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;

            Health health = go.AddComponent<Health>();
            health.Init(hp);

            Enemy e = go.AddComponent<Enemy>();
            e.Kind = kind;
            e.Width = w;
            e.Height = h;
            e._speed = speed;
            e._touchDamage = touch;
            // 同种怪移速小幅波动（±10%）：同批出场的同类怪不会完全同速
            if (kind != EnemyKind.Boss)
            {
                e._speedMul = Random.Range(SpeedVarianceMin, SpeedVarianceMax);
                e._speed *= e._speedMul;
            }
            // 地面射手与飞行怪共用同一套子弹伤害（与关卡伤害倍率同步）
            if (kind == EnemyKind.Shooter || kind == EnemyKind.Flyer) e._bulletDamage = touch;
            e._walkInTargetX = walkInTargetX;
            e._materialDrop = drop;
            e._baseColor = color;
            e._bodyBaseScale = body.transform.localScale;
            e._sr = sr;
            e._col = col;
            e._rb = rb;
            e._health = health;
            e._turnTimer = 0.7f;
            e._facing = -1;
            e._isClone = asClone;
            e._ownerBoss = owner;

            // 远程攻击间隔（射手 / 飞行怪攻速加快）与首次抬手时间：同种怪首次出手有小幅差别（间隔 × 0.75~1.25）
            if (kind == EnemyKind.Shooter) e._shootInterval = ShooterInterval;
            else if (kind == EnemyKind.Flyer) e._shootInterval = FlyerInterval;
            e._shootTimer = e._shootInterval * Random.Range(FirstAttackMinMul, FirstAttackMaxMul);

            // 近战前摇 / 攻击间隔：冲锋兵快而短，盾兵与 Boss 前摇更长、间隔更久
            // 首次抬手同样有小幅随机延迟，避免同种怪齐刷刷同时出手
            switch (kind)
            {
                case EnemyKind.Shield:
                    e._meleeWindupTime = ShieldWindup; e._meleeInterval = ShieldInterval;
                    e._meleeCd = Random.Range(0.05f, 0.35f);
                    break;
                case EnemyKind.Boss: e._meleeWindupTime = 0.55f; e._meleeInterval = 1.00f; break;
                case EnemyKind.Rusher:
                    e._meleeWindupTime = RusherWindup; e._meleeInterval = RusherInterval;
                    e._meleeCd = Random.Range(0.05f, 0.35f);
                    break;
            }

            // 飞行怪：不受重力、在空中悬停飞行；攻击时小幅上下飞（每只相位不同）
            if (kind == EnemyKind.Flyer)
            {
                rb.gravityScale = 0f;
                e._bobPhase = Random.Range(0f, Mathf.PI * 2f);
            }
            // 飞行自爆兵：同样不受重力，直接飞向玩家
            if (kind == EnemyKind.Bomber) rb.gravityScale = 0f;

            if (kind == EnemyKind.Shield) e.CreateShieldVisual();
            if (kind == EnemyKind.Boss)
            {
                if (asClone)
                {
                    e._speed = speed;
                    e._touchDamage = touch;
                    e._materialDrop = 0;
                }
                else
                {
                    Boss = e;
                    e._bossAtkCd = 1.6f;
                    e._bossBarHp = hp;
                    e._bossBarsRemaining = BossBarCount;
                }
            }
            e.CreateLayeredVisuals(kind, w, h);

            e.SetupIgnoredCollisions();
            return e;
        }

        /// <summary>
        /// 敌人分层视觉：影子、发光双眼、按种类区分的特征（冲锋兵双角 / 射手法杖法球 / 盾兵盔徽 / Boss 王冠与核心），
        /// 以及隐藏的冰冻覆盖层（被冻结时显示半透明冰壳）。
        /// </summary>
        private void CreateLayeredVisuals(EnemyKind kind, float w, float h)
        {
            if (kind != EnemyKind.Flyer && kind != EnemyKind.Bomber)
                SpriteFactory.CreateVisual(transform, "Shadow", new Vector3(0f, -h * 0.5f - 0.04f, 0f),
                    w * 1.02f, 0.14f, new Color(0f, 0f, 0f, 0.35f), 1);

            Color eyeCol = kind == EnemyKind.Boss ? new Color(1f, 0.62f, 0.26f, 1f)
                         : kind == EnemyKind.Shooter ? new Color(0.86f, 0.76f, 1f, 1f)
                         : kind == EnemyKind.Flyer ? new Color(0.70f, 0.95f, 1f, 1f)
                         : kind == EnemyKind.Bomber ? new Color(1f, 0.90f, 0.55f, 1f)
                         : kind == EnemyKind.Shield ? new Color(0.72f, 0.90f, 1f, 1f)
                         : new Color(1f, 0.86f, 0.58f, 1f);

            float eyeW = kind == EnemyKind.Boss ? 0.34f : Mathf.Max(0.10f, w * 0.16f);
            float eyeH = kind == EnemyKind.Boss ? 0.28f : Mathf.Max(0.08f, h * 0.11f);
            float eyeY = kind == EnemyKind.Boss ? 0.45f : h * 0.18f;
            float eyeX = kind == EnemyKind.Boss ? 0.55f : w * 0.17f;
            SpriteFactory.CreateVisual(transform, "EyeL", new Vector3(-eyeX, eyeY, 0f), eyeW, eyeH, eyeCol, 5);
            SpriteFactory.CreateVisual(transform, "EyeR", new Vector3(eyeX, eyeY, 0f), eyeW, eyeH, eyeCol, 5);

            switch (kind)
            {
                case EnemyKind.Rusher:
                    Color horn = new Color(0.46f, 0.16f, 0.15f, 1f);
                    SpriteFactory.CreateVisual(transform, "HornL", new Vector3(-w * 0.27f, h * 0.5f + 0.10f, 0f), 0.12f, 0.24f, horn, 2);
                    SpriteFactory.CreateVisual(transform, "HornR", new Vector3(w * 0.27f, h * 0.5f + 0.10f, 0f), 0.12f, 0.24f, horn, 2);
                    SpriteFactory.CreateVisual(transform, "Core", new Vector3(0f, -h * 0.10f, 0f), w * 0.24f, 0.09f,
                        new Color(0.98f, 0.55f, 0.30f, 0.8f), 4);
                    break;

                case EnemyKind.Shooter:
                    SpriteFactory.CreateVisual(transform, "Staff", new Vector3(w * 0.5f + 0.12f, -0.05f, 0f), 0.07f, 0.78f,
                        new Color(0.42f, 0.31f, 0.28f, 1f), 4);
                    SpriteFactory.CreateVisual(transform, "OrbGlow", new Vector3(w * 0.5f + 0.12f, 0.40f, 0f), 0.34f, 0.34f,
                        new Color(0.82f, 0.60f, 1f, 0.26f), 5);
                    SpriteFactory.CreateVisual(transform, "Orb", new Vector3(w * 0.5f + 0.12f, 0.40f, 0f), 0.18f, 0.18f,
                        new Color(0.88f, 0.70f, 1f, 0.95f), 6);
                    break;

                case EnemyKind.Shield:
                    SpriteFactory.CreateVisual(transform, "Crest", new Vector3(0f, h * 0.5f - 0.04f, 0f), w * 0.42f, 0.12f,
                        new Color(0.72f, 0.88f, 1f, 0.9f), 5);
                    break;

                case EnemyKind.Flyer:
                    Color wing = new Color(0.30f, 0.46f, 0.58f, 0.95f);
                    SpriteFactory.CreateVisual(transform, "WingL", new Vector3(-w * 0.5f - 0.16f, 0.04f, 0f), 0.38f, 0.30f, wing, 2);
                    SpriteFactory.CreateVisual(transform, "WingR", new Vector3(w * 0.5f + 0.16f, 0.04f, 0f), 0.38f, 0.30f, wing, 2);
                    SpriteFactory.CreateVisual(transform, "Core", new Vector3(0f, -h * 0.12f, 0f), w * 0.30f, 0.10f,
                        new Color(0.62f, 0.90f, 1f, 0.85f), 4);
                    break;

                case EnemyKind.Bomber:
                    // 小巧的橙色炸弹体：两侧小尾翼 + 中央发亮的炸弹核心
                    Color fin = new Color(0.96f, 0.62f, 0.26f, 0.92f);
                    SpriteFactory.CreateVisual(transform, "WingL", new Vector3(-w * 0.5f - 0.10f, 0.05f, 0f), 0.26f, 0.18f, fin, 2);
                    SpriteFactory.CreateVisual(transform, "WingR", new Vector3(w * 0.5f + 0.10f, 0.05f, 0f), 0.26f, 0.18f, fin, 2);
                    SpriteFactory.CreateVisual(transform, "Core", new Vector3(0f, -h * 0.08f, 0f), w * 0.40f, w * 0.40f,
                        new Color(1f, 0.84f, 0.42f, 0.95f), 4);
                    break;

                case EnemyKind.Boss:
                    Color crown = new Color(0.92f, 0.62f, 0.28f, 0.95f);
                    SpriteFactory.CreateVisual(transform, "CrownM", new Vector3(0f, h * 0.5f + 0.26f, 0f), 0.34f, 0.52f, crown, 4);
                    SpriteFactory.CreateVisual(transform, "CrownL", new Vector3(-0.72f, h * 0.5f + 0.12f, 0f), 0.26f, 0.34f, crown, 4);
                    SpriteFactory.CreateVisual(transform, "CrownR", new Vector3(0.72f, h * 0.5f + 0.12f, 0f), 0.26f, 0.34f, crown, 4);
                    SpriteFactory.CreateVisual(transform, "CoreGlow", new Vector3(0f, -0.15f, 0f), 0.85f, 0.85f,
                        new Color(1f, 0.55f, 0.22f, 0.28f), 4);
                    SpriteFactory.CreateVisual(transform, "Core", new Vector3(0f, -0.15f, 0f), 0.46f, 0.46f,
                        new Color(1f, 0.62f, 0.28f, 0.95f), 5);
                    break;
            }

            // 冰冻覆盖层（默认隐藏）：明显的冰壳 —— 半透明冰蓝填充 + 高亮冰框 + 斜向反光 + 顶部冰晶
            _iceVisual = new GameObject("IceOverlay");
            _iceVisual.transform.SetParent(transform, false);
            Transform ice = _iceVisual.transform;

            float iw = w + 0.24f;
            float ih = h + 0.24f;
            Color iceFill = new Color(0.56f, 0.86f, 1f, 0.46f);
            Color iceEdge = new Color(0.90f, 0.98f, 1f, 0.95f);
            Color iceShine = new Color(1f, 1f, 1f, 0.42f);
            Color iceCrystal = new Color(0.82f, 0.95f, 1f, 0.92f);

            // 冰壳填充
            SpriteFactory.CreateVisual(ice, "Fill", Vector3.zero, iw, ih, iceFill, 8);

            // 四周亮边（比填充更亮的冰框，一眼能看出被冻住）
            float edge = 0.085f;
            SpriteFactory.CreateVisual(ice, "EdgeTop", new Vector3(0f, ih * 0.5f - edge * 0.5f, 0f), iw, edge, iceEdge, 9);
            SpriteFactory.CreateVisual(ice, "EdgeBottom", new Vector3(0f, -ih * 0.5f + edge * 0.5f, 0f), iw, edge, iceEdge, 9);
            SpriteFactory.CreateVisual(ice, "EdgeLeft", new Vector3(-iw * 0.5f + edge * 0.5f, 0f, 0f), edge, ih - edge * 2f, iceEdge, 9);
            SpriteFactory.CreateVisual(ice, "EdgeRight", new Vector3(iw * 0.5f - edge * 0.5f, 0f, 0f), edge, ih - edge * 2f, iceEdge, 9);

            // 斜向反光条
            GameObject shineA = SpriteFactory.CreateVisual(ice, "ShineA", new Vector3(-w * 0.16f, 0f, 0f),
                0.11f, h * 0.62f, iceShine, 9);
            shineA.transform.localRotation = Quaternion.Euler(0f, 0f, -24f);
            GameObject shineB = SpriteFactory.CreateVisual(ice, "ShineB", new Vector3(w * 0.10f, -h * 0.06f, 0f),
                0.06f, h * 0.40f, iceShine, 9);
            shineB.transform.localRotation = Quaternion.Euler(0f, 0f, -24f);

            // 顶部冰晶（旋转 45° 的小菱形，三颗高低错落）
            GameObject c1 = SpriteFactory.CreateVisual(ice, "CrystalL", new Vector3(-w * 0.28f, h * 0.5f + 0.14f, 0f),
                0.17f, 0.17f, iceCrystal, 9);
            c1.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            GameObject c2 = SpriteFactory.CreateVisual(ice, "CrystalM", new Vector3(0f, h * 0.5f + 0.25f, 0f),
                0.22f, 0.22f, iceCrystal, 9);
            c2.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            GameObject c3 = SpriteFactory.CreateVisual(ice, "CrystalR", new Vector3(w * 0.28f, h * 0.5f + 0.10f, 0f),
                0.15f, 0.15f, iceCrystal, 9);
            c3.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);

            _iceVisual.SetActive(false);
        }

        private void CreateShieldVisual()
        {
            // 正面盾板：浅蓝色，位置随朝向翻转，让玩家一眼看出它在防哪边
            _shieldVisual = SpriteFactory.CreateVisual(transform, "Shield",
                new Vector3(-0.46f * Width, 0f, 0f), 0.16f, Height * 0.92f,
                new Color(0.62f, 0.82f, 1f, 0.95f), 4);
        }

        private void UpdateShieldVisual()
        {
            if (_shieldVisual == null) return;
            Vector3 lp = _shieldVisual.transform.localPosition;
            lp.x = 0.46f * Width * (_facing >= 0 ? 1f : -1f);
            _shieldVisual.transform.localPosition = lp;
        }

        /// <summary>玩家与敌人之间不做物理推挤（只靠接触伤害判定），敌人之间也互不碰撞。</summary>
        private void SetupIgnoredCollisions()
        {
            if (_col == null) return;

            PlayerController p = PlayerController.Instance;
            if (p != null && p.BoxCollider != null) Physics2D.IgnoreCollision(_col, p.BoxCollider, true);

            for (int i = 0; i < All.Count; i++)
            {
                Enemy o = All[i];
                if (o != null && o != this && o._col != null) Physics2D.IgnoreCollision(_col, o._col, true);
            }

            // 飞行怪在空中自由飞行：忽略所有地形碰撞（不会撞到平台边缘被卡住），但仍能被子弹 / 范围伤害命中
            if (Kind == EnemyKind.Flyer || Kind == EnemyKind.Bomber)
            {
                List<GroundMarker> grounds = GroundMarker.All;
                for (int i = 0; i < grounds.Count; i++)
                {
                    GroundMarker g = grounds[i];
                    if (g != null && g.SurfaceCollider != null && g.SurfaceCollider != _col)
                        Physics2D.IgnoreCollision(_col, g.SurfaceCollider, true);
                }
            }
        }

        /// <summary>关卡切换时立即清理（Destroy 是延迟到帧末的，静态列表必须当场清空）。</summary>
        public static void DestroyAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Enemy e = All[i];
                if (e != null) Destroy(e.gameObject);
            }
            All.Clear();
            Boss = null;
        }

        private void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
            if (_health == null) _health = GetComponent<Health>();
            if (_rb == null) _rb = GetComponent<Rigidbody2D>();
            if (_col == null) _col = GetComponent<BoxCollider2D>();
            if (_health != null) _health.OnDied += HandleDied;
        }

        private void OnDisable()
        {
            All.Remove(this);
            if (_health != null) _health.OnDied -= HandleDied;
            if (Boss == this) Boss = null;
        }

        // ------------------------------------------------------------------
        // 伤害 / 状态
        // ------------------------------------------------------------------
        /// <param name="isExtraHit">true 表示这是「额外一击」追加的伤害：不再触发新的额外一击，但仍算命中。</param>
        public void TakeDamage(float amount, DamageSource source = DamageSource.Other, float dirX = 0f, bool isExtraHit = false)
        {
            if (!IsAlive || amount <= 0f) return;

            // 分身阶段：本体不可选中，任何伤害都不生效
            if (_untargetable)
            {
                if (!isExtraHit && FloatingText.All.Count < 40)
                    FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.7f), "无法选中",
                        new Color(0.72f, 0.80f, 1f, 0.9f), 0.7f);
                return;
            }
            // 血条破碎后的短暂硬直：期间无敌
            if (IsBoss && _barBreakTimer > 0f) return;

            // 盾兵：子弹从正面打过来只吃 50% 伤害（法术、连锁闪电不受影响）
            if (Kind == EnemyKind.Shield && source == DamageSource.Gun && dirX != 0f && _facing * dirX < 0f)
            {
                amount *= ShieldFrontMul;
                FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.35f), "正面减伤",
                    new Color(0.62f, 0.82f, 1f, 1f), 0.8f);
            }

            // 首领多重血条：这一击会打空当前血条且还有剩余血条时，不死亡而是击破血条、回满进入下一条
            RuneRuntime runes = RuneRuntime.Instance;
            if (IsBoss && _bossBarsRemaining > 1 && _health.currentHp - amount <= 0f)
            {
                BreakBossBar();
                if (runes != null) runes.OnDamageDealt(this, amount, source, isExtraHit);
                return;
            }

            _health.TakeDamage(amount);
            _flashTimer = 0.10f;

            // 符石回调：吸血、命中减 CD、灼烧、额外一击（Other 不触发）
            if (runes != null) runes.OnDamageDealt(this, amount, source, isExtraHit);
        }

        public void ApplySlow(float duration, float factor)
        {
            if (duration <= 0f) return;
            if (_slowTimer <= 0f || factor < _slowFactor) _slowFactor = factor;
            _slowTimer = Mathf.Max(_slowTimer, duration);
        }

        /// <summary>攻速降低：factor = 0.5 表示攻速减半（射击间隔 / 攻击间隔翻倍）。</summary>
        public void ApplyAttackSlow(float duration, float factor)
        {
            if (duration <= 0f) return;
            if (_attackSlowTimer <= 0f || factor > _attackSlowFactor) _attackSlowFactor = factor;
            _attackSlowTimer = Mathf.Max(_attackSlowTimer, duration);
        }

        public void ApplyFreeze(float duration)
        {
            if (duration <= 0f) return;
            if (IsBoss) duration *= 0.5f;   // Boss 冰冻时间减半，否则定身过于致命
            _freezeTimer = Mathf.Max(_freezeTimer, duration);
            CancelMeleeWindup();
            if (_rb != null)
            {
                Vector2 v = _rb.GetVelocity();
                v.x = 0f;
                _rb.SetVelocity(v);
            }
        }

        public void ClearFreeze()
        {
            _freezeTimer = 0f;
        }

        public void ApplyWeak(float duration)
        {
            if (duration <= 0f) return;
            _weakTimer = Mathf.Max(_weakTimer, duration);
        }

        public void ApplyStun(float duration)
        {
            _stunTimer = Mathf.Max(_stunTimer, duration);
            CancelMeleeWindup();
        }

        /// <summary>击退 / 击飞。Boss 免疫位移，但眩晕时间照常（不会让 Boss 长时间定住）。</summary>
        public void ApplyKnockback(float vx, float vy, float stun)
        {
            if (!IsAlive) return;
            if (IsBoss) return;   // Boss 免疫位移与击退附带的眩晕（否则磐岩 / 震爆可以把 Boss 锁住）
            _stunTimer = Mathf.Max(_stunTimer, stun);
            CancelMeleeWindup();
            if (_rb != null) _rb.SetVelocity(new Vector2(vx, vy));
        }

        /// <summary>打断近战前摇（不返还冷却，敌人需重新起手）。</summary>
        private void CancelMeleeWindup()
        {
            _meleeWindup = 0f;
            _meleeWindupTotal = 0f;
        }

        private float SpeedMul { get { return _slowTimer > 0f ? _slowFactor : 1f; } }
        private float AtkSpeedMul { get { return _attackSlowTimer > 0f ? Mathf.Clamp01(1f - _attackSlowFactor) : 1f; } }
        private float OutDamageMul { get { return _weakTimer > 0f ? SpellDatabase.PoisonWeakFactor : 1f; } }

        /// <summary>余烬灼烧：在 duration 秒内总共造成 totalDamage 点灼烧伤害（每次施加刷新持续时间与总伤害）。</summary>
        public void ApplyBurn(float totalDamage, float duration)
        {
            if (!IsAlive || totalDamage <= 0f || duration <= 0f) return;
            _burnDps = totalDamage / duration;
            _burnMaxHpPerSec = 0f;
            _burnTimer = duration;
            if (_burnTickTimer <= 0f) _burnTickTimer = 0.5f;
        }

        /// <summary>烟花炮满级被动：每秒造成目标最大生命 pctPerSec 的灼烧伤害，持续 duration 秒（每 0.5 秒结算一次）。</summary>
        public void ApplyMaxHpBurn(float pctPerSec, float duration)
        {
            if (!IsAlive || pctPerSec <= 0f || duration <= 0f || _health == null) return;
            _burnDps = 0f;
            _burnMaxHpPerSec = pctPerSec;
            _burnTimer = duration;
            if (_burnTickTimer <= 0f) _burnTickTimer = 0.5f;
        }

        public bool IsBurning { get { return _burnTimer > 0f; } }
        public float BurnMaxHpPerSec { get { return _burnTimer > 0f ? _burnMaxHpPerSec : 0f; } }

        private void HandleDied()
        {
            if (_dead) return;
            _dead = true;
            if (IsBoss)
            {
                ClearClones();
                EndBeamWarning();
                EndAimLaserVisuals();
                if (Boss == this) Boss = null;
            }
            if (_isClone && _ownerBoss != null) _ownerBoss.NotifyCloneDied(this);
            if (RuneRuntime.Instance != null) RuneRuntime.Instance.OnEnemyKilled(this);
            if (GameManager.Instance != null) GameManager.Instance.NotifyEnemyKilled(this, Center);
            Destroy(gameObject);
        }

        // ------------------------------------------------------------------
        // 首领机制：多重血条 / 召唤小怪 / 召唤分身（本体不可选中）/ 蓄力攻击
        // ------------------------------------------------------------------
        private void NotifyCloneDied(Enemy clone)
        {
            _clones.Remove(clone);
            if (_untargetable && ActiveCloneCount == 0) RevealFromClones();
        }

        private void ClearClones()
        {
            for (int i = 0; i < _clones.Count; i++)
            {
                Enemy c = _clones[i];
                if (c != null && !c._dead)
                {
                    c._ownerBoss = null;
                    Destroy(c.gameObject);
                }
            }
            _clones.Clear();
        }

        private void RevealFromClones()
        {
            RestoreTargetable();
            FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.95f), "本体现身！",
                new Color(1f, 0.86f, 0.52f, 1f), 1.0f);
            FlashEffect.Spawn(Center, 3.2f, new Color(1f, 0.72f, 0.36f, 0.8f), 0.26f);
            CameraFollow.Shake(0.25f, 0.16f);
        }

        /// <summary>
        /// 恢复本体可选中：回到隐匿前的位置、恢复重力与碰撞体。
        /// 隐匿期间刚体切为 Kinematic（不能只关碰撞体，否则重力会让本体直接穿过地面掉出关卡）。
        /// </summary>
        private void RestoreTargetable()
        {
            _untargetable = false;
            EndAimLaserVisuals();
            transform.position = new Vector3(_bossHidePos.x, _bossHidePos.y, transform.position.z);
            if (_col != null) _col.enabled = true;
            if (_rb != null)
            {
                _rb.bodyType = RigidbodyType2D.Dynamic;
                _rb.SetVelocity(Vector2.zero);
            }
            _bossState = BossState.Idle;
            _bossStateTimer = 0f;
            _bossAtkCd = 1.0f;
            _flashTimer = 0.12f;
        }

        /// <summary>打空一条血条：回满进入下一条，短暂硬直 + 清场（分身 / 预警），并提示剩余血条。</summary>
        private void BreakBossBar()
        {
            _bossBarsRemaining--;
            _health.Init(_bossBarHp);
            _barBreakTimer = 1.5f;
            _flashTimer = 0.16f;
            CancelMeleeWindup();
            EndBeamWarning();
            EndAimLaserVisuals();
            ClearClones();
            if (_untargetable) RestoreTargetable();
            _bossState = BossState.Idle;
            _bossStateTimer = 0f;
            _bossAtkCd = 1.2f;

            FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 1.0f),
                "血条破碎 · 还剩 " + _bossBarsRemaining + " / " + BossBarCount + " 条",
                new Color(1f, 0.78f, 0.42f, 1f), 1.2f);
            FlashEffect.Spawn(Center, 4.4f, new Color(1f, 0.66f, 0.30f, 0.85f), 0.34f);
            CameraFollow.Shake(0.45f, 0.24f);
        }

        /// <summary>直接扣血（灼烧等不经过 TakeDamage 的伤害）：同样遵守多重血条与不可选中规则。</summary>
        private void DealRawDamage(float amount)
        {
            if (amount <= 0f || _health == null || _health.IsDead) return;
            if (_untargetable) return;
            if (IsBoss && _barBreakTimer > 0f) return;
            if (IsBoss && _bossBarsRemaining > 1 && _health.currentHp - amount <= 0f)
            {
                BreakBossBar();
                return;
            }
            _health.TakeDamage(amount);
        }

        private void EndBeamWarning()
        {
            if (_beamWarn != null) Destroy(_beamWarn);
            _beamWarn = null;
            _beamWarnSr = null;
        }

        private void SpawnBossClones()
        {
            if (_clones.Count > 0) ClearClones();
            _untargetable = true;
            _bossUsedClone = true;
            _bossHidePos = transform.position;
            // 隐匿：刚体切为 Kinematic 并关闭碰撞体，本体停在原地不参与任何碰撞 / 伤害
            if (_rb != null)
            {
                _rb.SetVelocity(Vector2.zero);
                _rb.bodyType = RigidbodyType2D.Kinematic;
            }
            if (_col != null) _col.enabled = false;
            _bossState = BossState.Clone;
            _bossStateTimer = 0f;
            CancelMeleeWindup();

            int count = 2 + (DefChapter >= 1 ? 1 : 0);
            float feetY = Center.y - Height * 0.5f;
            float[] offsets = { -5.0f, 3.2f, -9.0f };

            // 有边界挡板时：分身必须排在竞技场内且彼此错开（贴边时偏移点会被收进挡板内侧，
            // 避免多个分身被压到同一点；也避免刷到挡板外导致玩家无法击杀、本体永远不可选中）。
            LevelManager lm = LevelManager.Instance;
            LevelDef lvDef = lm != null ? lm.Def : null;
            bool bounded = lvDef != null && (lvDef.type == LevelType.Climb || lvDef.type == LevelType.Defend) && lvDef.width > Width + 0.3f;
            float minX = bounded ? Width * 0.5f + 0.15f : float.NegativeInfinity;
            float maxX = bounded ? lvDef.width - Width * 0.5f - 0.15f : float.PositiveInfinity;
            float gap = Width + 0.5f;
            for (int i = 0; i < count && i < offsets.Length; i++)
            {
                float x = Center.x + offsets[i];
                if (bounded)
                {
                    x = Mathf.Clamp(x, minX, maxX);
                    if (i > 0)
                    {
                        for (int k = 1; k <= 12; k++)
                        {
                            bool free = true;
                            for (int j = 0; j < _clones.Count; j++)
                            {
                                Enemy c = _clones[j];
                                if (c != null && Mathf.Abs(c.transform.position.x - x) < gap - 0.01f) { free = false; break; }
                            }
                            if (free) break;
                            float shift = Mathf.Ceil(k * 0.5f) * gap * ((k & 1) == 1 ? 1f : -1f);
                            x = Mathf.Clamp(x + shift, minX, maxX);
                        }
                    }
                }
                Enemy clone = Spawn(EnemyKind.Boss, new Vector2(x, feetY), true, this);
                _clones.Add(clone);
            }

            FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.95f), "分身！击杀所有分身才能锁定本体",
                new Color(0.80f, 0.72f, 1f, 1f), 1.2f);
            FlashEffect.Spawn(Center, 3.6f, new Color(0.72f, 0.55f, 1f, 0.8f), 0.28f);
        }

        private int DefChapter
        {
            get
            {
                LevelManager lm = LevelManager.Instance;
                return lm != null && lm.Def != null ? Mathf.Max(0, lm.Def.chapter) : 0;
            }
        }

        private int CountBossMinions()
        {
            int n = 0;
            for (int i = 0; i < All.Count; i++)
            {
                Enemy e = All[i];
                if (e == null || e == this || e._dead) continue;
                if (e.Kind == EnemyKind.Boss) continue;
                n++;
            }
            return n;
        }

        private void SpawnBossMinions()
        {
            _bossUsedSummon = true;
            int room = BossMinionCap - CountBossMinions();
            if (room <= 0) return;
            // 每次召唤数量翻倍：第一章 2 → 4 只，第二章及以后 3 → 6 只；同屏上限同步 4 → 8
            int want = DefChapter >= 1 ? BossSummonCountLater : BossSummonCount;
            int count = Mathf.Min(want, room);
            float feetY = Center.y - Height * 0.5f;
            int dir = _facing >= 0 ? 1 : -1;
            for (int i = 0; i < count; i++)
            {
                // 在首领两侧 / 朝向玩家的一侧落地，由 Enemy.Spawn 收进平台内侧
                float ox = -dir * (2.0f + i * 1.4f);
                EnemyKind kind;
                if (DefChapter >= 1)
                    kind = (i % 3 == 1) ? EnemyKind.Shooter : ((i % 3 == 2) ? EnemyKind.Flyer : EnemyKind.Rusher);
                else
                    kind = (i % 2 == 1) ? EnemyKind.Shooter : EnemyKind.Rusher;   // 第一章不召唤飞行怪
                // 飞行自爆兵：简单模式仅第三章、困难模式所有关卡，每波召唤混入 1 只
                if (BomberAllowedNow && i == count - 1) kind = EnemyKind.Bomber;
                // 飞行怪 / 自爆兵从首领上方高处出现
                float spawnY = kind == EnemyKind.Flyer ? 6.2f + (i % 2) * 0.8f
                             : (kind == EnemyKind.Bomber ? 5.8f + (i % 2) * 0.7f : feetY);
                Enemy minion = Spawn(kind, new Vector2(Center.x + ox, spawnY));
                if (minion != null) minion._materialDrop = 0;
            }
            FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.95f), "召唤爪牙",
                new Color(1f, 0.72f, 0.48f, 1f), 0.9f);
        }

        // ------------------------------------------------------------------
        // 每帧更新
        // ------------------------------------------------------------------
        private void Update()
        {
            if (_dead) return;

            // 掉出关卡下沿（掉进地面缺口 / 被击退到平台外）：直接判定死亡。
            // 否则敌人会永远以存活状态留在屏幕下方，推进关的遭遇战区永远无法清空、关卡卡死。
            if (!IsBoss && transform.position.y < LevelManager.FallDeathY)
            {
                if (_health != null && !_health.IsDead) _health.Kill();
                else HandleDied();
                return;
            }

            float dt = Time.deltaTime;
            UpdateTimers(dt);

            if (_rb == null || _health == null || _health.IsDead) return;

            PlayerController player = PlayerController.Instance;
            bool hasPlayer = player != null && !(player.Health != null && player.Health.IsDead);

            Vector2 v = _rb.GetVelocity();

            // 飞行自爆兵：独立 AI（追踪玩家 → 接触后停在原地引信倒计时 → 自爆），不走近战 / 远程逻辑
            if (Kind == EnemyKind.Bomber)
            {
                UpdateBomber(dt, v, player, hasPlayer);
                UpdateVisual();
                return;
            }

            // 被击飞 / 击退期间不做 AI 控制，保留惯性自然落地
            if (_stunTimer > 0f)
            {
                CancelMeleeWindup();
                UpdateVisual();
                return;
            }

            if (_freezeTimer > 0f)
            {
                CancelMeleeWindup();
                v.x = 0f;
                if (Kind == EnemyKind.Flyer) v.y = 0f;
                _rb.SetVelocity(v);
                UpdateVisual();
                return;
            }

            if (!hasPlayer)
            {
                CancelMeleeWindup();
                v.x = 0f;
                _rb.SetVelocity(v);
                UpdateVisual();
                return;
            }

            Vector2 toPlayer = (Vector2)player.transform.position - Center;

            if (IsBoss)
            {
                UpdateBoss(dt, v, toPlayer, player);
                UpdateMeleeAttack(dt, player);
                UpdateVisual();
                return;
            }

            RockWall rock = RockWall.FindTaunt(Center, SpellDatabase.RockTauntRadius);

            if (Kind == EnemyKind.Flyer) UpdateFlyer(dt, v, toPlayer, player);
            else if (Kind == EnemyKind.Shooter) UpdateShooter(dt, v, toPlayer, player, rock);
            else UpdateWalker(dt, v, toPlayer, player, rock, Kind == EnemyKind.Shield);

            UpdateMeleeAttack(dt, player);
            UpdateVisual();
        }

        private void UpdateTimers(float dt)
        {
            if (_flashTimer > 0f) _flashTimer -= dt;
            if (_attackTimer > 0f) _attackTimer -= dt;
            if (_meleeCd > 0f) _meleeCd -= dt;
            if (_jumpTimer > 0f) _jumpTimer -= dt;
            if (_stunTimer > 0f) _stunTimer -= dt;

            if (_slowTimer > 0f)
            {
                _slowTimer -= dt;
                if (_slowTimer <= 0f) _slowFactor = 1f;
            }
            if (_attackSlowTimer > 0f)
            {
                _attackSlowTimer -= dt;
                if (_attackSlowTimer <= 0f) _attackSlowFactor = 0f;
            }
            if (_freezeTimer > 0f) _freezeTimer -= dt;
            if (_weakTimer > 0f) _weakTimer -= dt;
            if (_barBreakTimer > 0f) _barBreakTimer -= dt;

            // 灼烧持续伤害：每 0.5 秒结算一次，直接扣血（不走 OnDamageDealt，不会自我循环）
            if (_burnTimer > 0f && _health != null && !_health.IsDead)
            {
                float step = Mathf.Min(dt, _burnTimer);
                _burnTimer -= step;
                _burnTickTimer -= step;
                if (_burnTickTimer <= 0.0005f)   // 容忍浮点误差，保证持续结束的最后一跳不会漏掉
                {
                    float tick = _burnMaxHpPerSec > 0f
                        ? _health.maxHp * _burnMaxHpPerSec * 0.5f
                        : Mathf.Max(0f, _burnDps * 0.5f);
                    // 保留帧超出的余量，让灼烧严格按每 0.5 秒结算（3 秒正好 6 跳，不会因帧长漂移吃掉最后一跳）
                    _burnTickTimer += 0.5f;
                    if (_burnTickTimer < 0f) _burnTickTimer = 0.5f;
                    if (tick > 0f)
                    {
                        DealRawDamage(tick);
                        _flashTimer = Mathf.Max(_flashTimer, 0.05f);
                        if (FloatingText.All.Count < 40)
                            FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.4f), "灼烧",
                                new Color(1f, 0.58f, 0.26f, 0.9f), 0.65f);
                    }
                }
            }
        }

        private void UpdateVisual()
        {
            if (_iceVisual != null)
            {
                bool showIce = _freezeTimer > 0f;
                if (_iceVisual.activeSelf != showIce) _iceVisual.SetActive(showIce);
            }
            if (_sr == null) return;

            // 分身阶段：本体隐匿（半透明幽灵态，不可选中）
            if (IsBoss && _untargetable)
            {
                Color ghost = new Color(0.60f, 0.78f, 1f, 0.30f);
                if (_flashTimer > 0f) ghost.a = 0.46f;
                _sr.color = ghost;
                _sr.transform.localScale = _bodyBaseScale;
                return;
            }

            Color c = _baseColor;
            if (_freezeTimer > 0f) c = Color.Lerp(_baseColor, new Color(0.50f, 0.82f, 1f, 1f), 0.82f);
            else if (_slowTimer > 0f) c = Color.Lerp(_baseColor, new Color(0.60f, 0.72f, 0.92f, 1f), 0.28f);

            if (_flashTimer > 0f) c = Color.white;
            _sr.color = c;

            // 近战前摇表现：随着蓄力进度身体逐渐变亮成警示橙黄，并轻微膨胀
            float windupProgress = 0f;
            if (_meleeWindup > 0f && _meleeWindupTotal > 0f && _freezeTimer <= 0f)
                windupProgress = Mathf.Clamp01(1f - _meleeWindup / _meleeWindupTotal);

            if (windupProgress > 0f)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 26f);
                Color warn = new Color(1f, 0.80f, 0.32f, 1f);
                c = Color.Lerp(_sr.color, warn, Mathf.Clamp01(0.40f + 0.45f * windupProgress + 0.15f * pulse));
                if (_flashTimer > 0f) c = Color.white;
                _sr.color = c;
            }

            float grow = 1f + 0.14f * windupProgress;

            // 飞行自爆兵引信：贴身后快速闪烁变红并膨胀，提示即将爆炸（此时离开爆炸范围即可躲避）
            if (Kind == EnemyKind.Bomber && _bomberAttached && _freezeTimer <= 0f)
            {
                float fuseProg = BomberFuseTime > 0f ? Mathf.Clamp01(1f - _bomberFuse / BomberFuseTime) : 1f;
                float fusePulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 42f);
                Color fuseWarn = new Color(1f, 0.52f, 0.24f, 1f);
                c = Color.Lerp(_sr.color, fuseWarn, Mathf.Clamp01(0.35f + 0.45f * fuseProg + 0.20f * fusePulse));
                if (_flashTimer > 0f) c = Color.white;
                _sr.color = c;
                grow = Mathf.Max(grow, 1f + 0.30f * fuseProg + 0.06f * fusePulse);
            }

            // 追踪激光：追踪阶段身体泛紫并逐渐变亮；锁定后转为红紫快速脉动
            if (IsBoss && _bossState == BossState.AimLaser && _freezeTimer <= 0f)
            {
                float prog = _aimLaserLocked ? 1f : Mathf.Clamp01(_bossStateTimer / BossAimTrackTime);
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * (_aimLaserLocked ? 34f : 14f));
                Color warn = _aimLaserLocked ? new Color(1f, 0.34f, 0.52f, 1f) : new Color(0.72f, 0.52f, 1f, 1f);
                c = Color.Lerp(_sr.color, warn, Mathf.Clamp01(0.25f + 0.40f * prog + 0.20f * pulse));
                if (_flashTimer > 0f) c = Color.white;
                _sr.color = c;
                grow = Mathf.Max(grow, 1f + 0.10f * prog + 0.035f * pulse);
            }

            // 蓄力冲击波：身体变红、膨胀并脉动，提示即将释放
            if (IsBoss && _bossState == BossState.Beam && _freezeTimer <= 0f)
            {
                float prog = Mathf.Clamp01(_bossStateTimer / BossBeamChargeTime);
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 30f);
                Color warn = new Color(1f, 0.36f, 0.20f, 1f);
                c = Color.Lerp(_sr.color, warn, Mathf.Clamp01(0.35f + 0.45f * prog + 0.18f * pulse));
                if (_flashTimer > 0f) c = Color.white;
                _sr.color = c;
                grow = Mathf.Max(grow, 1f + 0.18f * prog + 0.04f * pulse);
            }

            Vector3 s = _bodyBaseScale * grow;
            if (_sr.transform.localScale != s) _sr.transform.localScale = s;
        }

        /// <summary>
        /// 首领命中玩家的统一伤害结算：基础伤害（吃关卡伤害倍率）+ 额外 20% 玩家最大生命值伤害。
        /// 合并成一次 Health.TakeDamage，保证受击无敌帧 / 冲刺无敌 / 护盾按整次命中生效，不会出现只吃到基础伤害或被无敌帧吞掉附加伤害。
        /// </summary>
        private bool DealBossHitToPlayer(PlayerController player, float baseDamage, float invulnDuration = 0.6f)
        {
            if (player == null || player.Health == null || player.Health.IsDead) return false;
            float bonus = player.Health.maxHp * BossHitMaxHpBonus;
            return player.Health.TakeDamage(baseDamage * OutDamageMul + bonus, invulnDuration);
        }

        // ------------------------------------------------------------------
        // 近战攻击：进入贴身范围 → 前摇（站定、变亮提示）→ 前摇结束仍在范围内才结算伤害 → 攻击间隔
        // ------------------------------------------------------------------
        private void UpdateMeleeAttack(float dt, PlayerController player)
        {
            if (Kind == EnemyKind.Shooter || Kind == EnemyKind.Flyer || Kind == EnemyKind.Bomber) return;   // 远程 / 自爆敌人：没有近战 / 接触伤害

            if (player == null || player.Health == null || player.Health.IsDead
                || _freezeTimer > 0f || _stunTimer > 0f)
            {
                CancelMeleeWindup();
                return;
            }

            float atkMul = Mathf.Max(0.2f, AtkSpeedMul);

            if (_meleeWindup > 0f)
            {
                _meleeWindup -= dt;
                if (_meleeWindup > 0f) return;

                // 前摇结束：玩家仍站在出手距离内才真正造成伤害
                _meleeWindupTotal = 0f;
                if (InMeleeRange(player, MeleeHitBonus))
                {
                    if (IsBoss) DealBossHitToPlayer(player, _touchDamage);   // 首领近战：基础伤害 + 20% 最大生命
                    else player.Health.TakeDamage(_touchDamage * OutDamageMul, 0.6f);
                    _meleeCd = _meleeInterval / atkMul;
                }
                else
                {
                    _meleeCd = MeleeWhiffRecover;   // 玩家躲开了：挥空，短暂停顿后重新追击
                }
                return;
            }

            if (_meleeCd > 0f) return;               // 攻击间隔中：贴身也不会掉血
            if (IsBoss && (_bossState != BossState.Idle || _untargetable || _barBreakTimer > 0f)) return;   // Boss 招式 / 硬直 / 隐匿期间不另外起手近战

            if (InMeleeRange(player, MeleeReachBonus))
            {
                _meleeWindupTotal = _meleeWindupTime / atkMul;
                _meleeWindup = _meleeWindupTotal;
            }
        }

        private bool InMeleeRange(PlayerController player, float bonus)
        {
            Vector2 d = (Vector2)player.transform.position - Center;
            float hw = PlayerController.Width * 0.5f + Width * 0.5f - 0.05f + bonus;
            float hh = PlayerController.Height * 0.5f + Height * 0.5f - 0.05f + bonus;
            return Mathf.Abs(d.x) < hw && Mathf.Abs(d.y) < hh;
        }

        // ------------------------------------------------------------------
        // 冲锋兵 / 盾兵：追击、跳跃、被嘲讽
        // ------------------------------------------------------------------
        private void UpdateWalker(float dt, Vector2 v, Vector2 toPlayer, PlayerController player, RockWall rock, bool isShield)
        {
            // 近战前摇：站定蓄力，不追、不跳，给玩家后撤 / 打断的窗口
            if (_meleeWindup > 0f)
            {
                v.x = 0f;
                _rb.SetVelocity(v);
                return;
            }

            float dx = toPlayer.x;
            int dir = dx >= 0f ? 1 : -1;

            if (isShield)
            {
                // 盾兵转身有 0.7 秒延迟：冲刺绕后才有输出窗口
                if (_facing != dir)
                {
                    _turnTimer -= dt;
                    if (_turnTimer <= 0f)
                    {
                        _facing = dir;
                        _turnTimer = 0.7f;
                    }
                }
                else
                {
                    _turnTimer = 0.7f;
                }
                UpdateShieldVisual();
            }
            else
            {
                _facing = dir;
            }

            // 刚起跳、还在上升时不能算「踩在地上」：否则起跳后的前几帧仍会被当成在地面，
            // 水平速度会被追击速度覆盖掉，跳不远也跳不上平台
            bool grounded = CheckGroundBelow() && !(_jumpTimer > 0f && v.y > 0.5f);
            bool gapAhead = false;
            bool canDrop = false;

            if (grounded)
            {
                gapAhead = !CheckGroundAhead(dir);
                if (gapAhead)
                {
                    float probeX = transform.position.x + dir * (Width * 0.5f + 0.55f);
                    canDrop = HasGroundBelow(probeX, transform.position.y - Height * 0.5f - 0.2f, 7f);
                }
            }

            float speed = _speed * SpeedMul;

            if (rock != null)
            {
                // 被岩土山嘲讽：走过去攻击它（不会跳崖）
                int rdir = rock.Center.x >= transform.position.x ? 1 : -1;
                float rdx = Mathf.Abs(rock.Center.x - transform.position.x);
                float reach = rock.HalfWidth + Width * 0.5f + 0.45f;
                if (rdx <= reach || (gapAhead && !canDrop))
                {
                    v.x = 0f;
                    if (rdx <= reach + 0.3f && _attackTimer <= 0f)
                    {
                        rock.TakeDamage(SpellDatabase.RockAttackDamage);
                        _attackTimer = 0.8f / Mathf.Max(0.2f, AtkSpeedMul);
                    }
                }
                else
                {
                    v.x = rdir * speed;
                }
                _rb.SetVelocity(v);
                return;
            }

            if (grounded)
            {
                _gapJump = false;
                float feetY = Center.y - Height * 0.5f;
                float playerFeetY = player.transform.position.y - PlayerController.Height * 0.5f;
                bool playerBelow = playerFeetY < feetY - 0.35f;   // 玩家在怪物下方的低层
                bool playerAir = !player.IsGrounded;               // 玩家正在跳跃 / 腾空
                CollectWalkSurfaces();

                WalkSurface cur;
                bool hasCur = FindStandingSurface(feetY, out cur);

                // 玩家在怪物下方的低层、怪物却站在高台上：直接朝平台边缘走，走出平台自然掉落到下层，
                // 否则怪物会一直朝着玩家的 x 坐标在平台上左右原地踏步（卡在玩家正上方）。
                // 记住走下平台的方向：身体一半悬出边缘（hasCur 变 false）时仍沿原方向继续走，直到真正掉落。
                if (playerBelow)
                {
                    if (hasCur)
                    {
                        float px = player.transform.position.x;
                        if (px < cur.left - 0.1f) _dropDir = -1;
                        else if (px > cur.right + 0.1f) _dropDir = 1;
                        else _dropDir = (transform.position.x - cur.left) <= (cur.right - transform.position.x) ? -1 : 1;
                    }
                    else if (_dropDir == 0)
                    {
                        _dropDir = dx >= 0f ? 1 : -1;
                    }
                    dir = _dropDir;
                    _facing = dir;
                    gapAhead = !CheckGroundAhead(dir);
                }
                else
                {
                    _dropDir = 0;
                }

                bool atEdge = hasCur ? IsAtEdge(dir, cur) : gapAhead;
                bool jumped = false;
                bool blocked = false;

                // ---------- 1) 走到平台边缘 / 断口：跨深渊、跳上台阶，跨不过就停在边上 ----------
                if (atEdge)
                {
                    float edgeX = hasCur ? (dir > 0 ? cur.right : cur.left) : transform.position.x + dir * Width * 0.5f;
                    float probeX = transform.position.x + dir * (Width * 0.5f + 0.35f);
                    bool groundBelow = HasGroundBelow(probeX, feetY - 0.05f, 7f);

                    WalkSurface target = new WalkSurface();
                    float gap = 0f;
                    // 只有玩家站在地面（不在空中）、且在怪物上方或同层时才主动起跳
                    bool canJump = false;
                    if (!playerBelow && !playerAir)
                        canJump = FindSurfaceAhead(dir, edgeX, feetY, out target, out gap);

                    if (playerBelow)
                    {
                        // 玩家在下方：直接走出平台范围，自然掉落到下层平台；下方是深渊才停在边缘
                        if (!groundBelow) blocked = true;
                    }
                    else if (playerAir)
                    {
                        // 玩家在空中（跳跃）：怪物不跟着一起跳，也不自己走出平台，停在边缘等玩家落地
                        blocked = true;
                    }
                    else if (canJump)
                    {
                        float rise = target.top - feetY;
                        float vx;
                        if (rise > MaxStepUp)
                        {
                            // 对面 / 前方比脚下高：跳上去
                            if (TryJumpOnto(dir, feetY, target, player.transform.position.x, out vx))
                            {
                                LaunchJump(dir, vx, 0.9f, false, ref v);
                                jumped = true;
                            }
                            else blocked = true;
                        }
                        else if (gap > 0.12f)
                        {
                            // 同高的对面平台：计算能稳稳落在对面平台上的初速度
                            if (TryJumpAcrossGap(dir, feetY, target, out vx))
                            {
                                LaunchJump(dir, vx, 0.8f, true, ref v);
                                jumped = true;
                            }
                            else blocked = true;
                        }
                        // 同高且相邻（gap ≤ 0.12）：直接走过去
                    }
                    else
                    {
                        // 玩家不在下方、面前又跳不过去（或太远）：停在边缘，不自己走出平台掉下去
                        blocked = true;
                    }
                }

                if (jumped)
                {
                    // LaunchJump 已设置好起跳速度
                }
                else if (blocked)
                {
                    v.x = 0f;   // 跨不过去：停在边缘，不白白掉进深渊
                }
                else if (_jumpTimer <= 0f && player.IsGrounded && toPlayer.y > 0.55f)
                {
                    // ---------- 2) 玩家站在上方（平台 / 台阶）：找一块跳得上去的平台追上去 ----------
                    float vx;
                    if (TryFindClimbJump(dir, feetY, player, out vx))
                        LaunchJump(dir, vx, 0.9f, false, ref v);
                    else
                        v.x = dir * speed;
                }
                else
                {
                    v.x = dir * speed;
                }
            }
            else
            {
                // 空中：跨越深渊的跳跃保持最低水平速度；跳上平台的跳跃保持起跳时的水平速度（可以原地起跳）
                if (_gapJump && Mathf.Abs(v.x) < JumpAirMinSpeed) v.x = _jumpDir * JumpAirMinSpeed;
            }

            _rb.SetVelocity(v);

            // 冲锋兵站在可破坏高台上会持续踩踏
            if (grounded && !isShield && _speed > 0f)
            {
                BreakablePlatform bp = FindBreakableGroundBelow();
                if (bp != null) bp.Damage(dt * 1.1f);
            }
        }

        // ------------------------------------------------------------------
        // 行走敌人寻路：基于 GroundMarker 的平台表面分析
        // ------------------------------------------------------------------
        private void CollectWalkSurfaces()
        {
            _surfaces.Clear();
            List<GroundMarker> all = GroundMarker.All;
            for (int i = 0; i < all.Count; i++)
            {
                GroundMarker g = all[i];
                if (g == null) continue;
                BreakablePlatform bp = g.GetComponent<BreakablePlatform>();
                if (bp != null && bp.Broken) continue;
                Collider2D c = g.SurfaceCollider;
                if (c == null) continue;
                Bounds b = c.bounds;
                _surfaces.Add(new WalkSurface { left = b.min.x, right = b.max.x, top = b.max.y });
            }
        }

        /// <summary>找到脚下正踩着的平台表面（顶面高度与脚底接近的）。</summary>
        private bool FindStandingSurface(float feetY, out WalkSurface cur)
        {
            cur = new WalkSurface();
            float cx = transform.position.x;
            float bestDiff = 0.30f;
            bool found = false;
            for (int i = 0; i < _surfaces.Count; i++)
            {
                WalkSurface s = _surfaces[i];
                if (cx < s.left - 0.05f || cx > s.right + 0.05f) continue;
                float diff = Mathf.Abs(s.top - feetY);
                if (diff < bestDiff) { bestDiff = diff; cur = s; found = true; }
            }
            return found;
        }

        /// <summary>身体前缘是否已经贴到当前平台边缘（再往前一步就踩空）。</summary>
        private bool IsAtEdge(int dir, WalkSurface cur)
        {
            float frontX = transform.position.x + dir * (Width * 0.5f + 0.03f);
            return dir > 0 ? frontX >= cur.right - 0.02f : frontX <= cur.left + 0.02f;
        }

        /// <summary>
        /// 在断口另一侧寻找最近的落脚平台：优先同高 / 略低的（可以直接跨过去），
        /// 没有时再考虑跳得上去的高平台。
        /// </summary>
        private bool FindSurfaceAhead(int dir, float edgeX, float feetY, out WalkSurface best, out float bestGap, bool lowOnly = false)
        {
            best = new WalkSurface();
            bestGap = float.MaxValue;
            bool foundLow = false;
            int passes = lowOnly ? 1 : 2;
            for (int pass = 0; pass < passes; pass++)
            {
                for (int i = 0; i < _surfaces.Count; i++)
                {
                    WalkSurface s = _surfaces[i];
                    float rise = s.top - feetY;
                    bool low = rise <= MaxStepUp;
                    if (pass == 0 ? !low : low) continue;
                    if (rise < -0.55f || rise > JumpMaxRise + 0.05f) continue;

                    float gap = dir > 0 ? s.left - edgeX : edgeX - s.right;
                    if (gap < -0.15f) continue;        // 在身后或脚下这块平台内部，不算前方
                    if (gap > 5.6f) continue;          // 太远，跳不过去
                    if (gap < bestGap) { bestGap = Mathf.Max(0f, gap); best = s; foundLow = true; }
                }
                if (foundLow) return true;
            }
            return false;
        }

        /// <summary>从起跳初速解析出下降到高度差 dy 处所需的时间（dy 可为负 = 落点更低）。</summary>
        private static float TimeToLand(float dy, out bool ok)
        {
            float disc = WalkJumpVy * WalkJumpVy - 2f * JumpGravity * dy;
            if (disc <= 0.01f) { ok = false; return 0f; }
            ok = true;
            return (WalkJumpVy + Mathf.Sqrt(disc)) / JumpGravity;
        }

        /// <summary>
        /// 计算跨越水平断口的起跳水平速度：保证落在对面平台上（不短一截掉进深渊，也不冲过头）。
        /// 断口太宽跳不过时返回 false，敌人会停在边缘。
        /// </summary>
        private bool TryJumpAcrossGap(int dir, float feetY, WalkSurface target, out float vx)
        {
            vx = 0f;
            float rise = target.top - feetY;
            bool ok;
            float t = TimeToLand(rise, out ok);
            if (!ok || t <= 0.05f) return false;

            // 起跳点到对面平台近边的水平距离
            float dNear = dir > 0 ? target.left - transform.position.x : transform.position.x - target.right;
            float margin = Mathf.Max(0.22f, Width * 0.30f);
            float usableW = target.right - target.left;
            if (usableW < margin * 2f) margin = usableW * 0.5f;
            float travelMin = dNear + margin;                      // 至少要有一只脚稳稳踩上去
            float travelMax = travelMin + Mathf.Max(0f, usableW - margin * 2f);

            float vMin = Mathf.Max(travelMin / t, JumpAirMinSpeed);
            float vMax = travelMax / t;
            if (vMin > vMax || vMin > JumpMaxVx) return false;

            // 略快于最低要求，落地更干脆
            vx = Mathf.Clamp(vMin + 0.35f, vMin, Mathf.Min(vMax, JumpMaxVx));
            return true;
        }

        /// <summary>
        /// 计算跳上某块更高平台的水平速度（尽量落向 targetX，通常就是玩家所在位置）。
        /// 高度超出跳跃上限或水平距离太远时返回 false。
        /// </summary>
        private bool TryJumpOnto(int dir, float feetY, WalkSurface s, float targetX, out float vx)
        {
            vx = 0f;
            float rise = s.top - feetY;
            if (rise < 0.30f || rise > JumpMaxRise) return false;

            bool ok;
            float t = TimeToLand(rise, out ok);
            if (!ok || t <= 0.05f) return false;

            float margin = Mathf.Max(0.22f, Width * 0.38f);
            float lMin = s.left + margin, lMax = s.right - margin;
            if (lMax < lMin) { lMin = lMax = (s.left + s.right) * 0.5f; }

            float x = transform.position.x;
            float maxTravel = JumpMaxVx * t + 0.001f;
            float from, to;
            if (dir > 0)
            {
                from = Mathf.Max(lMin, x);
                to = Mathf.Min(lMax, x + maxTravel);   // 水平速度有上限：玩家更远时先落在平台上离自己最近的位置
            }
            else
            {
                from = Mathf.Max(lMin, x - maxTravel);
                to = Mathf.Min(lMax, x);
            }
            if (from > to) return false;   // 平台不在前进方向上 / 已经在脚下 / 水平距离太远够不着

            float landing = Mathf.Clamp(targetX, from, to);
            float travel = dir > 0 ? landing - x : x - landing;
            float v = travel / t;
            vx = Mathf.Clamp(v, 0f, JumpMaxVx);
            return true;
        }

        /// <summary>玩家站在上方时，从所有平台里挑一块跳得上去、最接近玩家落脚高度的平台。</summary>
        private bool TryFindClimbJump(int dir, float feetY, PlayerController player, out float vx)
        {
            vx = 0f;
            float pFeetY = player.transform.position.y - PlayerController.Height * 0.5f;
            float px = player.transform.position.x;
            float bestScore = float.MaxValue;
            float bestVx = 0f;
            bool found = false;

            for (int i = 0; i < _surfaces.Count; i++)
            {
                WalkSurface s = _surfaces[i];
                float rise = s.top - feetY;
                if (rise < 0.35f || rise > JumpMaxRise) continue;
                if (s.top > pFeetY + 0.35f) continue;   // 比玩家站的地方还高，不是通向玩家的落脚点

                float v;
                if (!TryJumpOnto(dir, feetY, s, px, out v)) continue;

                // 优先跳到接近玩家高度、离玩家近的平台；同等条件下选矮一点的（更稳）
                float score = Mathf.Abs(s.top - pFeetY) * 2f
                            + Mathf.Abs((s.left + s.right) * 0.5f - px) * 0.25f
                            + rise * 0.10f;
                if (score < bestScore) { bestScore = score; bestVx = v; found = true; }
            }

            if (!found) return false;
            vx = bestVx;
            return true;
        }

        private void LaunchJump(int dir, float vx, float cooldown, bool gapJump, ref Vector2 v)
        {
            v.x = dir * vx;
            v.y = WalkJumpVy;
            _jumpTimer = cooldown;
            _gapJump = gapJump;
            _jumpDir = dir;
        }

        /// <summary>
        /// 射手行走（战区入场 / 被击退后回位）：朝目标 x 走，遇到平台边缘 / 断口时复用近战怪的跨跳逻辑
        /// （只找同高或略低的落脚面，不往高台上跳）；跳不过去就停在边缘，不会直接走进空隙掉出平台。
        /// 返回 true 表示还在行走（尚未就位）；false 表示已到达目标或停在边缘。
        /// </summary>
        private bool UpdateWalkIn(float dt, ref Vector2 v, float targetX)
        {
            float dx = targetX - transform.position.x;
            if (Mathf.Abs(dx) <= 0.2f && CheckGroundBelow()) return false;
            int dir = dx >= 0f ? 1 : -1;
            _facing = dir;
            const float walkSpeed = 2.4f;

            bool grounded = CheckGroundBelow() && !(_jumpTimer > 0f && v.y > 0.5f);
            if (grounded)
            {
                _gapJump = false;
                float feetY = Center.y - Height * 0.5f;
                CollectWalkSurfaces();
                WalkSurface cur;
                bool hasCur = FindStandingSurface(feetY, out cur);
                bool gapAhead = !CheckGroundAhead(dir);
                bool atEdge = hasCur ? IsAtEdge(dir, cur) : gapAhead;

                if (atEdge)
                {
                    float edgeX = hasCur ? (dir > 0 ? cur.right : cur.left) : transform.position.x + dir * Width * 0.5f;
                    WalkSurface target = new WalkSurface();
                    float gap = 0f;
                    bool jumped = false;
                    if (FindSurfaceAhead(dir, edgeX, feetY, out target, out gap, true))
                    {
                        // 目标点本身落在前方空隙里（既不在对面平台上，也不在更远处）：
                        // 直接停在当前边缘，不要跳过去再跳回来（否则会在空隙左右两侧来回跳个不停）
                        bool targetInGap = dir > 0 ? targetX < target.left - 0.05f : targetX > target.right + 0.05f;
                        float rise = target.top - feetY;
                        float vx;
                        if (targetInGap)
                        {
                            // 停在边缘（下面 !jumped 分支处理）
                        }
                        else if (rise > MaxStepUp)
                        {
                            if (TryJumpOnto(dir, feetY, target, targetX, out vx))
                            {
                                LaunchJump(dir, vx, 0.9f, false, ref v);
                                jumped = true;
                            }
                        }
                        else if (gap > 0.12f)
                        {
                            if (TryJumpAcrossGap(dir, feetY, target, out vx))
                            {
                                LaunchJump(dir, vx, 0.8f, true, ref v);
                                jumped = true;
                            }
                        }
                        else
                        {
                            // 同高且相邻：直接走过去
                            v.x = dir * walkSpeed;
                            _rb.SetVelocity(v);
                            return true;
                        }
                    }

                    if (!jumped)
                    {
                        // 前方空隙太宽 / 跳不过去 / 目标就在空隙里：停在边缘，不再往空隙里走，也不来回跳
                        v.x = 0f;
                        _rb.SetVelocity(v);
                        return false;
                    }
                    _rb.SetVelocity(v);
                    return true;
                }

                v.x = dir * walkSpeed;
                _rb.SetVelocity(v);
                return true;
            }

            // 空中：跨越深渊的跳跃保持最低水平速度，保证落在对面平台上
            if (_gapJump && Mathf.Abs(v.x) < JumpAirMinSpeed) v.x = _jumpDir * JumpAirMinSpeed;
            _rb.SetVelocity(v);
            return true;
        }

        // ------------------------------------------------------------------
        // 飞行怪：从屏幕上方 / 右侧高处飞入，悬停在玩家上方保持距离，远程攻击玩家；
        // 子弹伤害与地面射手相同；开火时小幅上下飞（上下正弦摆动）。
        // ------------------------------------------------------------------
        private void UpdateFlyer(float dt, Vector2 v, Vector2 toPlayer, PlayerController player)
        {
            _facing = toPlayer.x >= 0f ? 1 : -1;

            // 悬停高度：玩家头顶上方，夹在可飞行高度内
            float hoverY = Mathf.Clamp(player.transform.position.y + FlyerHoverHeight, 3.0f, 11.5f);

            // 与玩家保持水平距离：太近后撤、太远靠近，距离合适时缓慢游走
            float adx = Mathf.Abs(toPlayer.x);
            float dirX = toPlayer.x >= 0f ? 1f : -1f;
            float moveX;
            if (adx < FlyerMinDist) moveX = -dirX;
            else if (adx > FlyerMaxDist) moveX = dirX;
            else moveX = dirX * 0.12f;

            // 攻击动作：开火前后一段时间内小幅上下飞
            if (_shootTimer <= FlyerBobWindow) _flyerBobTimer = Mathf.Max(_flyerBobTimer, 0.05f);
            _flyerBobbing = _flyerBobTimer > 0f;
            float targetY = hoverY;
            if (_flyerBobTimer > 0f)
            {
                _flyerBobTimer -= dt;
                targetY += Mathf.Sin(Time.time * FlyerBobSpeed + _bobPhase) * FlyerBobAmplitude;
            }

            float mul = SpeedMul;
            v.x = moveX * _speed * mul;
            v.y = Mathf.Clamp((targetY - Center.y) * 3.2f, -3.2f, 3.2f) * mul;
            _rb.SetVelocity(v);

            // 远程攻击
            _shootTimer -= dt;
            if (_shootTimer > 0f) return;

            Vector2 target = (Vector2)player.transform.position;
            Vector2 dirVec = target - Center;
            if (Mathf.Abs(dirVec.x) > 12f || Mathf.Abs(dirVec.y) > 8f)
            {
                _shootTimer = 0.25f;
                return;
            }
            _shootTimer = _shootInterval * Random.Range(0.85f, 1.15f) / Mathf.Max(0.2f, AtkSpeedMul);
            _flyerBobTimer = FlyerBobWindow;
            if (dirVec.sqrMagnitude < 0.0001f) dirVec = Vector2.down;
            dirVec.Normalize();
            Vector2 origin = Center + dirVec * 0.45f;
            Projectile.LaunchEnemy(origin, dirVec, _bulletSpeed, _bulletDamage * OutDamageMul);
        }

        // ------------------------------------------------------------------
        // 飞行自爆兵：高速追踪玩家 → 接触到玩家后停在原地（贴在玩家位置）→ 短暂引信延迟 → 自爆
        // 自爆对范围内的玩家与怪物都造成伤害；引信期间玩家跑出爆炸范围即可躲避
        // ------------------------------------------------------------------
        private void UpdateBomber(float dt, Vector2 v, PlayerController player, bool hasPlayer)
        {
            // 已贴附：停在原地不动，引信倒计时结束后自爆（冰冻 / 眩晕也不打断引信）
            if (_bomberAttached)
            {
                _rb.SetVelocity(Vector2.zero);
                _bomberFuse -= dt;
                if (_bomberFuse <= 0f) DetonateBomber();
                return;
            }

            // 被击退 / 眩晕期间保留惯性（不追踪），与步行敌人一致
            if (_stunTimer > 0f) return;

            // 被冰冻或玩家不在场：停在原地（空中悬停）
            if (_freezeTimer > 0f || !hasPlayer || player == null)
            {
                _rb.SetVelocity(Vector2.zero);
                return;
            }

            Vector2 toPlayer = (Vector2)player.transform.position - Center;
            _facing = toPlayer.x >= 0f ? 1 : -1;

            float dist = toPlayer.magnitude;
            float speed = _speed * SpeedMul;
            v = dist > 0.0001f ? toPlayer / dist * speed : Vector2.zero;
            _rb.SetVelocity(v);

            // 接触到玩家（身体矩形重叠）：停在玩家位置，进入引信倒计时
            if (InBomberContact(player))
            {
                _bomberAttached = true;
                _bomberFuse = BomberFuseTime;
                _rb.SetVelocity(Vector2.zero);
                FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.45f), "自爆倒计时！",
                    new Color(1f, 0.58f, 0.30f, 1f), 0.8f);
            }
        }

        private bool InBomberContact(PlayerController player)
        {
            if (player == null) return false;
            Vector2 d = (Vector2)player.transform.position - Center;
            float hw = PlayerController.Width * 0.5f + Width * 0.5f;
            float hh = PlayerController.Height * 0.5f + Height * 0.5f;
            return Mathf.Abs(d.x) < hw && Mathf.Abs(d.y) < hh;
        }

        /// <summary>自爆：对爆炸半径内的玩家与怪物造成伤害（矩形到圆心的最近距离判定），随后自身死亡。</summary>
        private void DetonateBomber()
        {
            if (_bomberExploded) return;
            _bomberExploded = true;
            Vector2 c = Center;
            float radius = BomberBlastRadius;
            float dmg = _touchDamage;   // 出生时已乘关卡伤害倍率 / 困难倍率

            FlashEffect.Spawn(c, radius * 2f, new Color(1f, 0.58f, 0.26f, 0.85f), 0.28f);
            FloatingText.Spawn(c + Vector2.up * (Height * 0.5f + 0.55f), "自爆！", new Color(1f, 0.62f, 0.32f, 1f), 0.9f);
            CameraFollow.Shake(0.35f, 0.2f);

            // 玩家：只有仍在爆炸范围内才受伤（引信期间离开范围即可躲避）
            PlayerController p = PlayerController.Instance;
            if (p != null && p.Health != null && !p.Health.IsDead)
            {
                Vector2 pc = p.transform.position;
                float dx = Mathf.Max(0f, Mathf.Abs(pc.x - c.x) - PlayerController.Width * 0.5f);
                float dy = Mathf.Max(0f, Mathf.Abs(pc.y - c.y) - PlayerController.Height * 0.5f);
                if (dx * dx + dy * dy <= radius * radius)
                    p.Health.TakeDamage(dmg * OutDamageMul, 0.6f);
            }

            // 附近怪物（含首领 / 分身 / 其它自爆兵）：同样受到自爆伤害
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || e == this || e._dead || !e.IsAlive) continue;
                float dx = Mathf.Max(0f, Mathf.Abs(e.Center.x - c.x) - e.Width * 0.5f);
                float dy = Mathf.Max(0f, Mathf.Abs(e.Center.y - c.y) - e.Height * 0.5f);
                if (dx * dx + dy * dy <= radius * radius)
                    e.TakeDamage(dmg, DamageSource.Other, 0f);
            }

            // 自身引爆死亡：走正常死亡流程（通知击杀 / 清理 / 计分）
            if (_health != null && !_health.IsDead) _health.Kill();
            else HandleDied();
        }

        // ------------------------------------------------------------------
        // 射手：站桩射击（被嘲讽时改为打岩土山）
        // ------------------------------------------------------------------
        private void UpdateShooter(float dt, Vector2 v, Vector2 toPlayer, PlayerController player, RockWall rock)
        {
            // 战区入场：从屏幕右侧外走进画面（遇断口像近战怪一样跨跳，不会直接掉进空隙），走到指定位置后再站定射击
            if (!float.IsNaN(_walkInTargetX))
            {
                if (UpdateWalkIn(dt, ref v, _walkInTargetX)) return;
                _zoneAnchorX = transform.position.x;
                _walkInTargetX = float.NaN;
            }
            else if (!float.IsNaN(_zoneAnchorX) && CheckGroundBelow() && Mathf.Abs(transform.position.x - _zoneAnchorX) > 1.5f)
            {
                // 被击退 / 顶飞离开站位：走回原位（同样会跨跳断口，不会走进空隙）
                if (UpdateWalkIn(dt, ref v, _zoneAnchorX)) return;
                // 走不到原锚点（例如锚点在断口另一侧且跳不过去）：接受当前位置为新锚点，不再反复尝试
                if (Mathf.Abs(transform.position.x - _zoneAnchorX) > 0.5f)
                    _zoneAnchorX = transform.position.x;
            }

            v.x = 0f;
            _rb.SetVelocity(v);

            // 近身盲区：玩家主动贴近射手（没有被岩土山嘲讽时）不会开火
            if (rock == null && Mathf.Abs(toPlayer.x) < ShooterDeadZone && Mathf.Abs(toPlayer.y) < 2.8f)
            {
                return;
            }

            _shootTimer -= dt;
            if (_shootTimer > 0f) return;

            Vector2 target = rock != null ? rock.Center : (Vector2)player.transform.position;
            Vector2 dirVec = target - Center;
            bool inRange = rock != null
                ? dirVec.sqrMagnitude < 12f * 12f
                : (Mathf.Abs(dirVec.x) < 11f && Mathf.Abs(dirVec.y) < 4.5f);
            if (!inRange) return;

            _shootTimer = _shootInterval * Random.Range(0.85f, 1.15f) / Mathf.Max(0.2f, AtkSpeedMul);

            if (dirVec.sqrMagnitude < 0.0001f) dirVec = Vector2.left;
            dirVec.Normalize();

            Vector2 origin = Center + dirVec * 0.55f;
            Projectile.LaunchEnemy(origin, dirVec, _bulletSpeed, _bulletDamage * OutDamageMul);
        }

        // ------------------------------------------------------------------
        // Boss：巡逻 → 冲撞 / 追踪激光 / 蓄力冲击波 / 召唤爪牙 / 砸地 / 召唤分身
        // ------------------------------------------------------------------
        private void UpdateBoss(float dt, Vector2 v, Vector2 toPlayer, PlayerController player)
        {
            _bossStateTimer += dt;
            int dirToPlayer = toPlayer.x >= 0f ? 1 : -1;

            // 分身阶段：本体站定隐匿，由分身作战（Kinematic 刚体不会下落）
            if (_untargetable)
            {
                _rb.SetVelocity(Vector2.zero);
                // 兜底：场上已没有任何存活分身（例如分身被外部清理 / 击杀通知遗漏）时立刻现身，
                // 避免本体永久卡在不可选中状态
                if (ActiveCloneCount == 0) RevealFromClones();
                return;
            }
            // 血条破碎硬直
            if (_barBreakTimer > 0f)
            {
                v.x = 0f;
                _rb.SetVelocity(v);
                return;
            }

            if (_bossState == BossState.Idle)
            {
                _facing = dirToPlayer;
                if (_meleeWindup > 0f)
                {
                    // 近战前摇：站定蓄力，不推进也不发起新招式
                    v.x = 0f;
                }
                else
                {
                    v.x = dirToPlayer * _speed * SpeedMul;
                    bool grounded = CheckGroundBelow();
                    if (grounded && !CheckGroundAhead(dirToPlayer)) v.x = 0f;   // 不走下平台
                    _bossAtkCd -= dt;
                    if (_bossAtkCd <= 0f) BeginNextBossAction(dirToPlayer);
                }
            }
            else if (_bossState == BossState.Charge)
            {
                v.x = _chargeDir * 7.2f * SpeedMul;
                bool grounded = CheckGroundBelow();
                bool atEdge = grounded && !CheckGroundAhead(_chargeDir);
                if (atEdge)
                {
                    v.x = 0f;
                    _bossState = BossState.Idle;
                    _bossAtkCd = 1.4f;
                }
                else if (_bossStateTimer > 0.9f)
                {
                    v.x = 0f;
                    _bossState = BossState.Idle;
                    _bossAtkCd = Random.Range(1.3f, 1.9f);
                }
            }
            else if (_bossState == BossState.Slam)
            {
                if (_bossStateTimer < 0.5f)
                {
                    v.x = 0f;
                    if (!_bossJumped)
                    {
                        v.y = 10.5f;
                        _bossJumped = true;
                    }
                }
                else if (CheckGroundBelow() && _bossStateTimer > 0.55f)
                {
                    // 落地冲击波：伤害玩家并震碎附近的高台
                    Vector2 foot = new Vector2(transform.position.x, transform.position.y - Height * 0.5f);
                    Vector2 pd = (Vector2)player.transform.position - (foot + Vector2.up * 0.5f);
                    if (Mathf.Abs(pd.x) < 5.0f && Mathf.Abs(pd.y) < 2.2f)
                    {
                        DealBossHitToPlayer(player, BossSlamDamage);
                    }
                    FlashEffect.Spawn(foot + Vector2.up * 0.55f, 5.2f, new Color(1f, 0.65f, 0.3f, 0.85f), 0.30f);
                    CameraFollow.Shake(0.45f, 0.25f);
                    BreakablePlatform.DamageAllInRadius(foot, 7.5f, 2f);

                    _bossState = BossState.Idle;
                    _bossAtkCd = Random.Range(1.4f, 2.0f);
                }
            }
            else if (_bossState == BossState.Summon)
            {
                v.x = 0f;
                if (!_bossActionDone && _bossStateTimer >= 0.55f)
                {
                    _bossActionDone = true;
                    SpawnBossMinions();
                }
                if (_bossStateTimer >= 0.85f)
                {
                    _bossState = BossState.Idle;
                    _bossAtkCd = Random.Range(1.2f, 1.8f);
                }
            }
            else if (_bossState == BossState.Beam)
            {
                v.x = 0f;
                // 预警条闪烁
                if (_beamWarnSr != null)
                {
                    float a = 0.16f + 0.14f * Mathf.Abs(Mathf.Sin(Time.time * 16f));
                    _beamWarnSr.color = new Color(1f, 0.32f, 0.20f, a);
                }
                if (!_bossActionDone && _bossStateTimer >= BossBeamChargeTime)
                {
                    _bossActionDone = true;
                    _bossUsedBeam = true;
                    ReleaseBossBeam(player);
                    EndBeamWarning();
                    _bossState = BossState.Idle;
                    _bossAtkCd = Random.Range(1.3f, 1.9f);
                }
            }
            else if (_bossState == BossState.AimLaser)
            {
                v.x = 0f;
                UpdateAimLaserState(player);
            }
            else if (_bossState == BossState.Clone)
            {
                v.x = 0f;
                // 分身全部被击杀时由 NotifyCloneDied → RevealFromClones 恢复
            }

            _rb.SetVelocity(v);
        }

        /// <summary>按固定顺序轮换招式：冲撞 → 追踪激光 → 蓄力冲击波 → 召唤爪牙 → 砸地 → 召唤分身。</summary>
        private void BeginNextBossAction(int dirToPlayer)
        {
            _bossStateTimer = 0f;
            _bossActionDone = false;
            _bossJumped = false;
            _chargeDir = dirToPlayer;

            BossState next;
            switch (_bossActionStep % 6)
            {
                case 0: next = BossState.Charge; break;
                case 1: next = BossState.AimLaser; break;
                case 2: next = BossState.Beam; break;
                case 3: next = BossState.Summon; break;
                case 4: next = BossState.Slam; break;
                default: next = BossState.Clone; break;
            }
            _bossActionStep++;

            // 小怪已满时跳过召唤，改为冲撞
            if (next == BossState.Summon && CountBossMinions() >= BossMinionCap) next = BossState.Charge;

            _bossState = next;

            if (next == BossState.AimLaser)
            {
                BeginBossAimLaser(dirToPlayer);
            }
            else if (next == BossState.Beam)
            {
                _beamDir = dirToPlayer;
                _facing = dirToPlayer;
                CreateBeamWarning(dirToPlayer);
            }
            else if (next == BossState.Clone)
            {
                SpawnBossClones();
            }
            else if (next == BossState.Summon)
            {
                FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.9f), "首领正在召唤…",
                    new Color(1f, 0.70f, 0.42f, 0.9f), 0.8f);
            }
        }

        // ------------------------------------------------------------------
        // 追踪激光：准星跟随玩家 1.0 秒 → 锁定并闪烁 0.65 秒 → 向锁定位置发射贯穿一整条路径的法术激光
        // ------------------------------------------------------------------
        private void BeginBossAimLaser(int dirToPlayer, int rayCount = 1)
        {
            EndAimLaserVisuals();
            _aimRayCount = Mathf.Max(1, rayCount);
            _bossState = BossState.AimLaser;
            _bossStateTimer = 0f;
            _bossActionDone = false;
            _aimLaserLocked = false;
            _facing = dirToPlayer;
            PlayerController pc = PlayerController.Instance;
            _aimTarget = (pc != null && pc.Health != null && !pc.Health.IsDead)
                ? (Vector2)pc.transform.position
                : Center + new Vector2(dirToPlayer * 8f, 0f);
            RefreshAimDir();
            CreateAimLaserVisuals();
            UpdateAimLaserVisuals();
            FloatingText.Spawn(Center + Vector2.up * (Height * 0.5f + 0.95f),
                _aimRayCount >= BossAimTripleRayCount ? "三重射线！" : "瞄准激光…",
                new Color(0.80f, 0.62f, 1f, 1f), 0.9f);
        }

        /// <summary>将单位方向旋转指定角度（度，逆时针为正）。</summary>
        public static Vector2 RotateDirection(Vector2 dir, float degrees)
        {
            float rad = degrees * Mathf.Deg2Rad;
            float c = Mathf.Cos(rad), s = Mathf.Sin(rad);
            return new Vector2(dir.x * c - dir.y * s, dir.x * s + dir.y * c);
        }

        /// <summary>一轮三条分散射线的方向：左、中、右（中间一条为瞄准方向，两侧各偏 ±Spread）。</summary>
        public static Vector2[] AimTripleDirections(Vector2 centerDir)
        {
            return new[]
            {
                RotateDirection(centerDir, -BossAimTripleSpreadDeg),
                centerDir,
                RotateDirection(centerDir, BossAimTripleSpreadDeg)
            };
        }

        /// <summary>本次追踪激光要发射的全部射线方向（单条 = 瞄准方向；三条 = 中间瞄准 + 两侧分散）。</summary>
        public static Vector2[] AimRayDirections(Vector2 centerDir, int rayCount)
        {
            if (rayCount >= BossAimTripleRayCount) return AimTripleDirections(centerDir);
            return new[] { centerDir };
        }

        private void RefreshAimDir()
        {
            Vector2 d = _aimTarget - AimLaserOrigin;
            if (d.sqrMagnitude < 0.04f)
                _aimDir = _facing >= 0 ? Vector2.right : Vector2.left;
            else
                _aimDir = d.normalized;
        }

        private SpriteRenderer AddReticlePart(Vector3 localPos, float w, float h)
        {
            GameObject go = SpriteFactory.CreateVisual(_aimReticle.transform, "ReticlePart", localPos, w, h,
                new Color(0.75f, 0.60f, 1f, 1f), 12);
            SpriteRenderer sr = go.GetComponent<SpriteRenderer>();
            _aimReticleSrs.Add(sr);
            return sr;
        }

        private void CreateAimLaserVisuals()
        {
            // 光路预警：沿每条射线方向贯穿 40 格的宽带 + 中心亮线（宽度与命中判定一致）
            // 单条追踪激光 1 条；第三章的三重射线 3 条（左 / 中 / 右分散）
            int rays = _aimRayCount >= BossAimTripleRayCount ? BossAimTripleRayCount : 1;
            for (int r = 0; r < rays; r++)
            {
                GameObject root = new GameObject("AimLaserWarn" + r);
                root.transform.SetParent(transform, false);
                SpriteRenderer line = SpriteFactory.CreateVisual(root.transform, "Path", Vector3.zero,
                    BossAimLaserLength, BossAimLaserHalfWidth * 2f, new Color(0.72f, 0.55f, 1f, 0.14f), 7).GetComponent<SpriteRenderer>();
                SpriteRenderer core = SpriteFactory.CreateVisual(root.transform, "PathCore", Vector3.zero,
                    BossAimLaserLength, 0.12f, new Color(0.86f, 0.72f, 1f, 0.42f), 8).GetComponent<SpriteRenderer>();
                _aimWarnRoots.Add(root);
                _aimWarnLineSrs.Add(line);
                _aimWarnCoreSrs.Add(core);
            }

            // 准星：外框四边 + 十字延长线 + 中心点
            _aimReticle = new GameObject("AimLaserReticle");
            _aimReticle.transform.SetParent(transform, false);
            _aimReticleSrs.Clear();
            const float half = 0.43f, thick = 0.07f, arm = 0.62f;
            AddReticlePart(new Vector3(0f, half, 0f), half * 2f + thick, thick);
            AddReticlePart(new Vector3(0f, -half, 0f), half * 2f + thick, thick);
            AddReticlePart(new Vector3(-half, 0f), thick, half * 2f - thick);
            AddReticlePart(new Vector3(half, 0f), thick, half * 2f - thick);
            AddReticlePart(new Vector3(-arm, 0f), 0.24f, 0.065f);
            AddReticlePart(new Vector3(arm, 0f), 0.24f, 0.065f);
            AddReticlePart(new Vector3(0f, -arm, 0f), 0.065f, 0.24f);
            AddReticlePart(new Vector3(0f, arm, 0f), 0.065f, 0.24f);
            AddReticlePart(Vector3.zero, 0.14f, 0.14f);
        }

        private void UpdateAimLaserVisuals()
        {
            if (_aimWarnRoots.Count == 0 || _aimReticle == null) return;

            RefreshAimDir();
            Vector3 start = new Vector3(0f, BossAimLaserOriginOffsetY, 0f);

            Color lineCol, coreCol, reticleCol;
            float reticleScale = 1f;
            if (_aimLaserLocked)
            {
                // 锁定后：准星原地不动并快速闪烁，光路同步闪烁提醒「即将发射」
                float lockT = Mathf.Max(0f, _bossStateTimer - BossAimTrackTime);
                float wave = Mathf.Sin(lockT * 30f);
                float blink = wave > 0f ? 1f : 0.30f;
                reticleCol = new Color(1f, 0.30f, 0.46f, blink);
                reticleScale = 1f + 0.14f * Mathf.Abs(wave);
                lineCol = new Color(1f, 0.28f, 0.42f, 0.14f + 0.20f * blink);
                coreCol = new Color(1f, 0.58f, 0.68f, 0.42f + 0.52f * blink);
            }
            else
            {
                // 追踪阶段：紫色准星与半透明光路跟随玩家
                reticleCol = new Color(0.72f, 0.58f, 1f, 0.92f);
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 12f);
                lineCol = new Color(0.72f, 0.55f, 1f, 0.10f + 0.06f * pulse);
                coreCol = new Color(0.84f, 0.72f, 1f, 0.30f + 0.16f * pulse);
            }

            // 每条射线（单条 / 三条分散）各自按当前方向摆放预警光路
            Vector2[] dirs = AimRayDirections(_aimDir, _aimWarnRoots.Count);
            for (int r = 0; r < _aimWarnRoots.Count; r++)
            {
                GameObject root = _aimWarnRoots[r];
                if (root == null) continue;
                Vector2 rd = r < dirs.Length ? dirs[r] : _aimDir;
                Vector3 rd3 = new Vector3(rd.x, rd.y, 0f);
                root.transform.localPosition = start + rd3 * (BossAimLaserLength * 0.5f);
                root.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(rd.y, rd.x) * Mathf.Rad2Deg);
                if (_aimWarnLineSrs[r] != null) _aimWarnLineSrs[r].color = lineCol;
                if (_aimWarnCoreSrs[r] != null) _aimWarnCoreSrs[r].color = coreCol;
            }

            for (int i = 0; i < _aimReticleSrs.Count; i++)
                if (_aimReticleSrs[i] != null) _aimReticleSrs[i].color = reticleCol;
            _aimReticle.transform.localScale = Vector3.one * reticleScale;
            _aimReticle.transform.localPosition = new Vector3(_aimTarget.x - Center.x, _aimTarget.y - Center.y, 0f);
        }

        private void UpdateAimLaserState(PlayerController player)
        {
            if (!_aimLaserLocked)
            {
                // 追踪阶段：准星每帧跟着玩家走
                _aimTarget = (Vector2)player.transform.position;
                if (_bossStateTimer >= BossAimTrackTime)
                {
                    // 锁定：停在玩家此刻位置，进入闪烁预警窗口（之后玩家离开光路即可躲开）
                    _aimLaserLocked = true;
                    UpdateAimLaserVisuals();
                    FloatingText.Spawn(_aimTarget + Vector2.up * 0.95f, "锁定！",
                        new Color(1f, 0.38f, 0.52f, 1f), 0.75f);
                    FlashEffect.Spawn(_aimTarget, 0.95f, new Color(1f, 0.45f, 0.6f, 0.85f), 0.16f);
                    return;
                }
                UpdateAimLaserVisuals();
            }
            else
            {
                UpdateAimLaserVisuals();
                if (_bossStateTimer >= BossAimTrackTime + BossAimLockTime)
                {
                    _bossActionDone = true;
                    _bossUsedAimLaser = true;
                    int firedRays = _aimRayCount;
                    if (firedRays >= BossAimTripleRayCount) _bossUsedTripleLaser = true;
                    FireBossAimLaser(player, firedRays);
                    EndAimLaserVisuals();

                    // 第三章首领：单条追踪激光发射后，紧接一轮三条分散射线（中间一条仍按同样方式瞄准玩家）
                    if (firedRays <= 1 && DefChapter >= 2)
                    {
                        BeginBossAimLaser(_facing, BossAimTripleRayCount);
                        return;
                    }

                    _bossState = BossState.Idle;
                    _bossAtkCd = Random.Range(1.35f, 1.9f);
                }
            }
        }

        /// <summary>点是否位于激光路径内（origin 为发射点，direction 为单位方向，从 origin 向 direction 延伸 length，半宽 halfWidth）。</summary>
        public static bool IsPointOnAimLaser(Vector2 point, Vector2 origin, Vector2 direction, float length, float halfWidth)
        {
            if (length <= 0f || halfWidth <= 0f) return false;
            float sq = direction.sqrMagnitude;
            if (sq < 0.0001f) return false;
            Vector2 dir = direction / Mathf.Sqrt(sq);
            Vector2 rel = point - origin;
            float along = Vector2.Dot(rel, dir);
            if (along < -0.2f || along > length) return false;
            float perp = Mathf.Abs(rel.x * dir.y - rel.y * dir.x);
            return perp <= halfWidth;
        }

        private void FireBossAimLaser(PlayerController player, int rayCount = 1)
        {
            RefreshAimDir();
            Vector2 origin = AimLaserOrigin;
            Vector2[] dirs = AimRayDirections(_aimDir, rayCount);

            // 命中判定：只看发射瞬间玩家是否还在任意一条光路上（锁定后走出光路 / 冲刺无敌都能躲开）；
            // 三条射线同一次命中只结算一次伤害
            bool hit = false;
            if (player != null && player.Health != null && !player.Health.IsDead)
            {
                Vector2 pp = (Vector2)player.transform.position;
                for (int r = 0; r < dirs.Length; r++)
                {
                    if (IsPointOnAimLaser(pp, origin, dirs[r], BossAimLaserLength, BossAimLaserHalfWidth))
                    {
                        hit = true;
                        break;
                    }
                }
            }

            // 激光表现：从首领胸口沿每条射线方向贯穿整条路径，短暂停留后消失
            for (int r = 0; r < dirs.Length; r++) SpawnAimLaserBeam(dirs[r], origin);

            if (hit) DealBossHitToPlayer(player, BossAimLaserDamage);
            FlashEffect.Spawn(origin, 1.4f, new Color(1f, 0.82f, 1f, 0.9f), 0.20f);
            CameraFollow.Shake(0.36f, 0.22f);
        }

        private void SpawnAimLaserBeam(Vector2 dir, Vector2 origin)
        {
            Vector3 start = new Vector3(0f, BossAimLaserOriginOffsetY, 0f);
            Vector3 dir3 = new Vector3(dir.x, dir.y, 0f);
            GameObject beam = new GameObject("BossAimLaserBeam");
            beam.transform.SetParent(transform, false);
            beam.transform.localPosition = start + dir3 * (BossAimLaserLength * 0.5f);
            beam.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg);
            SpriteFactory.CreateVisual(beam.transform, "Glow", Vector3.zero, BossAimLaserLength, 1.35f,
                new Color(0.92f, 0.36f, 0.90f, 0.36f), 9);
            SpriteFactory.CreateVisual(beam.transform, "Core", Vector3.zero, BossAimLaserLength, 0.46f,
                new Color(1f, 0.88f, 1f, 0.98f), 10);
            Destroy(beam, 0.30f);

            for (int i = 0; i < 6; i++)
            {
                Vector2 fp = origin + dir * (1.5f + i * 3.0f);
                FlashEffect.Spawn(fp, 1.1f, new Color(1f, 0.52f, 0.84f, 0.8f), 0.18f);
            }
        }

        private void EndAimLaserVisuals()
        {
            if (_aimReticle != null) Destroy(_aimReticle);
            _aimReticle = null;
            _aimReticleSrs.Clear();
            for (int i = 0; i < _aimWarnRoots.Count; i++)
                if (_aimWarnRoots[i] != null) Destroy(_aimWarnRoots[i]);
            _aimWarnRoots.Clear();
            _aimWarnLineSrs.Clear();
            _aimWarnCoreSrs.Clear();
            _aimLaserLocked = false;
            _aimRayCount = 1;
        }

        private void CreateBeamWarning(int dir)
        {
            EndBeamWarning();
            // 预警带：从首领身前延伸到 13.5 格，高度覆盖站立角色（可跳 / 冲刺穿过）
            float centerX = dir * (BossBeamLength * 0.5f + 0.6f);
            _beamWarn = SpriteFactory.CreateVisual(transform, "BeamWarning",
                new Vector3(centerX, 0.1f, 0f), BossBeamLength, BossBeamHalfHeight * 2f,
                new Color(1f, 0.32f, 0.20f, 0.18f), 6);
            _beamWarnSr = _beamWarn.GetComponent<SpriteRenderer>();
            SpriteFactory.CreateVisual(_beamWarn.transform, "BeamEdgeTop", new Vector3(0f, 0.5f - 0.03f / (BossBeamHalfHeight * 2f), 0f),
                BossBeamLength, 0.07f, new Color(1f, 0.55f, 0.32f, 0.85f), 7);
            SpriteFactory.CreateVisual(_beamWarn.transform, "BeamEdgeBottom", new Vector3(0f, -0.5f + 0.03f / (BossBeamHalfHeight * 2f), 0f),
                BossBeamLength, 0.07f, new Color(1f, 0.55f, 0.32f, 0.85f), 7);
        }

        private void ReleaseBossBeam(PlayerController player)
        {
            float dir = _beamDir;
            Vector2 origin = Center + new Vector2(dir * 0.6f, 0.1f);
            Vector2 laneCenter = origin + new Vector2(dir * BossBeamLength * 0.5f, 0f);

            // 横向冲击波：在预警带范围内的玩家受伤（跳起 / 冲刺穿过 / 躲到首领背后可避开）
            if (player != null && player.Health != null && !player.Health.IsDead)
            {
                Vector2 d = (Vector2)player.transform.position - origin;
                float along = d.x * dir;
                if (along > -0.6f && along < BossBeamLength && Mathf.Abs(d.y) < BossBeamHalfHeight)
                {
                    // 命中（未被冲刺无敌 / 受击无敌吞掉）才附带击退与减速
                    if (DealBossHitToPlayer(player, BossBeamDamage))
                    {
                        player.ApplyKnockback(new Vector2(dir * BossBeamKnockbackSpeed, BossBeamKnockbackLift), BossBeamKnockbackTime);
                        player.ApplySlow(BossBeamSlowDuration, BossBeamSlowFactor);
                        FloatingText.Spawn((Vector2)player.transform.position + Vector2.up * 1.0f, "击退 · 减速",
                            new Color(0.62f, 0.82f, 1f, 1f), 1.0f);
                    }
                }
            }

            for (int i = 0; i < 5; i++)
            {
                Vector2 fp = origin + new Vector2(dir * (1.4f + i * 2.6f), 0f);
                FlashEffect.Spawn(fp, 1.5f, new Color(1f, 0.42f, 0.22f, 0.8f), 0.24f);
            }
            FlashEffect.Spawn(laneCenter, 1.0f, new Color(1f, 0.82f, 0.52f, 0.9f), 0.2f);
            CameraFollow.Shake(0.42f, 0.24f);
        }

        // ------------------------------------------------------------------
        // 地形探测（统一用 GroundMarker 组件，不依赖 Layer / Tag）
        // ------------------------------------------------------------------
        private bool IsGroundCollider(Collider2D c)
        {
            if (c == null || c == _col) return false;
            if (c.isTrigger) return false;
            return c.GetComponent<GroundMarker>() != null;
        }

        private Collider2D OverlapGround(Vector2 point, float radius)
        {
            int n = Physics2D.OverlapCircleNonAlloc(point, radius, _probe);
            if (n < _probe.Length)
            {
                for (int i = 0; i < n; i++)
                {
                    if (IsGroundCollider(_probe[i])) return _probe[i];
                }
                return null;
            }
            // 缓冲区被填满（怪群密集时其他敌人的碰撞体会挤占名额）：回退到全量查询，避免漏掉地面碰撞体
            Collider2D[] all = Physics2D.OverlapCircleAll(point, radius);
            for (int i = 0; i < all.Length; i++)
            {
                if (IsGroundCollider(all[i])) return all[i];
            }
            return null;
        }

        private bool CheckGroundBelow()
        {
            float y = Center.y - Height * 0.5f - 0.03f;
            if (OverlapGround(new Vector2(Center.x, y), 0.10f) != null) return true;
            // 身体只要还有一部分（左右边缘）踩在平台上就算站着，避免悬在平台边角上时被误判成空中
            float off = Width * 0.5f - 0.06f;
            return OverlapGround(new Vector2(Center.x - off, y), 0.10f) != null
                || OverlapGround(new Vector2(Center.x + off, y), 0.10f) != null;
        }

        private bool CheckGroundAhead(int dir)
        {
            Vector2 p = Center + new Vector2(dir * (Width * 0.5f + 0.45f), -Height * 0.5f - 0.03f);
            return OverlapGround(p, 0.12f) != null;
        }

        private bool CheckWallAhead(int dir)
        {
            Vector2 p = Center + new Vector2(dir * (Width * 0.5f + 0.22f), 0f);
            return OverlapGround(p, 0.20f) != null;
        }

        private bool HasGroundBelow(float x, float fromY, float distance)
        {
            int n = Physics2D.RaycastNonAlloc(new Vector2(x, fromY), Vector2.down, _rayHits, distance);
            for (int i = 0; i < n; i++)
            {
                Collider2D c = _rayHits[i].collider;
                if (c == null || c.isTrigger) continue;
                if (c.GetComponent<GroundMarker>() != null) return true;
            }
            return false;
        }

        private BreakablePlatform FindBreakableGroundBelow()
        {
            Vector2 p = Center + new Vector2(0f, -Height * 0.5f - 0.03f);
            Collider2D c = OverlapGround(p, 0.10f);
            if (c == null) return null;
            return c.GetComponent<BreakablePlatform>();
        }
    }
}
