using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 通用弹道脚本：弓箭、火枪子弹、火炮炮弹、炸药、敌方子弹全部用它。
    /// 行为由 WeaponDef 数据决定（速度、重力、溅射半径、寿命等）。
    ///
    /// 弹道与平台的规则（按玩法设计）：
    /// - 玩家的箭 / 子弹 / 炮弹「穿过」所有平台和地面（不阻挡弹道）
    /// - 穿过可破坏高台时累计破坏度（1 发 1 点，同一发不重复计数），高台不会挡子弹
    /// - 炸药是抛物线投掷物，落到任意平台 / 地面 / 敌人 / 冰山上就爆炸
    /// - 敌方子弹穿过平台，但会被岩土山挡住
    /// 命中判定用 Physics2D.OverlapCircleNonAlloc，不依赖 Layer / Tag / Prefab。
    /// </summary>
    public class Projectile : MonoBehaviour
    {
        // 复用的检测缓冲区，避免每帧产生垃圾。
        // 缓冲区只是「快路径」：一旦 NonAlloc 结果把缓冲区填满（说明可能还有目标没装下），
        // 统一走 OverlapCircleSafe 回退到全量查询，不会漏结算（生存模式高波次怪多时尤其重要）。
        public const int HitBufferSize = 24;
        public const int ExplodeBufferSize = 64;
        private static readonly Collider2D[] HitBuffer = new Collider2D[HitBufferSize];
        private static readonly Collider2D[] ExplodeBuffer = new Collider2D[ExplodeBufferSize];

        /// <summary>范围查询发生缓冲区溢出并触发全量回退的次数（诊断 / 测试用）。</summary>
        public static int OverlapOverflowCount { get; private set; }
        public static void ResetOverlapStats() { OverlapOverflowCount = 0; }

        /// <summary>
        /// 范围检测的溢出兜底：优先用固定缓冲区 NonAlloc；若返回数量等于缓冲区长度（缓冲区被填满，
        /// 可能还有更多 Collider 没装下），回退到 OverlapCircleAll 取全量结果，避免溢出时漏掉目标。
        /// 返回的数组只在本次调用内有效（静态复用缓冲区或临时数组）。
        /// </summary>
        private static Collider2D[] OverlapCircleSafe(Vector2 pos, float radius, Collider2D[] buffer, out int count)
        {
            int n = Physics2D.OverlapCircleNonAlloc(pos, radius, buffer);
            if (n < buffer.Length)
            {
                count = n;
                return buffer;
            }
            OverlapOverflowCount++;
            Collider2D[] all = Physics2D.OverlapCircleAll(pos, radius);
            count = all.Length;
            return all;
        }

        private Vector2 _velocity;
        private float _gravityPerSec;
        private float _damage;
        private float _splashRadius;
        private float _splashDamage;
        private float _lifetime;
        private float _hitRadius;
        private bool _fromEnemy;
        private ProjectileKind _kind;
        private bool _ice;          // 冰系符文 ≥ 2：命中减速
        private bool _chain;        // 雷系符文 ≥ 2：命中连锁
        private BreakablePlatform _ignorePlat;   // 玩家脚下正踩着的那块高台（朝下打不会打碎自己的台子）
        private readonly HashSet<BreakablePlatform> _hitPlats = new HashSet<BreakablePlatform>();
        private bool _dead;

        // ---- 符石（攻击 4 / 6 件当前武器强化）附加效果 ----
        private float _radiusMul = 1f;           // 爆裂 4 件：爆炸范围倍率
        private bool _stunSplash;                // 震爆 6 件：火炮溅射附带击退 + 眩晕
        private bool _pierce;                    // 贯通 6 件：火枪子弹贯穿
        private int _pierceLeft;                 // 还能再穿透几个敌人
        private bool _infinitePierce;            // v5.6 弓箭满级被动：箭矢无限穿透（每个敌人只结算一次）
        private float _firstHitDamageMul = 1f;   // v5.6：命中首个目标的伤害倍率（主箭 1.5；额外箭矢 / 普通箭 1）
        private bool _firstHitDone;              // 是否已命中过首个目标
        // ---- v5.7 弓箭满级被动「索敌」：未命中过敌人的箭矢在屏幕内自动拐弯追踪场内敌人 ----
        private bool _bowHoming;                 // 本发是否启用索敌
        private Vector2 _bowInitDir = Vector2.right;   // 初始发射方向（90° 限制与目标优先级的基准）
        private Vector2 _bowInitOrigin;          // 初始发射点（判定目标在初始弹道哪一侧，稳定 90° 边界方向）
        private bool _bowHomingStopped;          // 已飞出屏幕：停止索敌，保持当前方向继续飞
        private bool _doubleBomb;                // 爆裂 6 件：二次爆破
        private bool _secondExplosion;           // 本次爆炸是二次爆破（不再继续分裂）
        private readonly HashSet<Enemy> _hitEnemies = new HashSet<Enemy>();

        // ---- 烟花炮：直线穿透 + 弹道遍历爆炸；路径命中与终点爆炸伤害均为基础伤害的 50% ----
        /// <summary>烟花炮伤害系数：路径命中的范围伤害与终点 / 提前爆炸伤害都按基础伤害的 50% 结算。</summary>
        public const float FireworkDamageMul = 0.5f;
        private const float FireworkFinalRadiusMul = 1.25f;   // 终点爆炸范围比基础溅射半径大 25%
        /// <summary>攻击 6 件「连环爆」：终点爆炸后触发的小型二次爆炸（50% 伤害、60% 范围）。</summary>
        public const float FireworkSecondaryDamageMul = 0.5f;
        public const float FireworkSecondaryRadiusMul = 0.6f;
        /// <summary>v5.3 穿透削减：烟花炮每穿透（路径直接命中）1 个敌人，后续穿透伤害 ×0.9（−10%）；爆炸伤害不受影响。</summary>
        public const float FireworkPierceDecay = 0.10f;
        /// <summary>v5.5 穿透削减下限：路径穿透伤害最低保留初始伤害（22）的 30%（原 50%）。</summary>
        public const float FireworkPierceMinMul = 0.30f;
        private bool _fireworkBurn;              // 满级被动：灼烧命中的敌人（每秒 5% 最大生命，3 秒）
        private float _fireworkPathRadiusMul = 1f;   // 攻击 4 件（烟花炮）：路径爆炸范围倍率
        private bool _fireworkSecondary;         // 攻击 6 件（烟花炮）：「连环爆」终点爆炸后的二次爆炸
        private Vector2 _fwDir = Vector2.right;
        private float _fwRemaining;
        private float _fwTotalRange;
        private readonly HashSet<Enemy> _fwHit = new HashSet<Enemy>();
        private readonly List<Enemy> _fwFrameHits = new List<Enemy>();
        private int _fwHitCount;
        private int _fwBlastCount;
        private bool _fwExploded;

        // 抛物线（投掷物）模式：位置用解析公式计算，与 ThrowSolver 预览虚线完全一致
        private bool _ballistic;
        private Vector2 _origin;
        private float _flightTime;
        private float _elapsed;
        private Vector2 _landing;       // 投掷落点（抛物线终点）
        private bool _onGround;         // 落点是否在平台上；false = 掉出平台（飞出关卡后回收，不爆炸）

        public ProjectileKind Kind { get { return _kind; } }
        public float Damage { get { return _damage; } }
        public bool IsFirework { get { return _kind == ProjectileKind.Firework; } }
        /// <summary>v5.6：本发是否无限穿透（弓箭满级被动）。</summary>
        public bool IsInfinitePierce { get { return _infinitePierce; } }
        /// <summary>v5.6：本发命中首个目标的伤害倍率（主箭 1.5，其余 1）。</summary>
        public float FirstHitDamageMul { get { return _firstHitDamageMul; } }
        /// <summary>本发已命中过的敌人数量（无限穿透 / 贯通时用于测试与诊断）。</summary>
        public int PiercedEnemyCount { get { return _hitEnemies.Count; } }
        /// <summary>v5.7：本发是否为弓箭满级被动索敌箭。</summary>
        public bool IsBowHoming { get { return _bowHoming; } }
        /// <summary>v5.7：索敌是否已停止（已飞出屏幕）。</summary>
        public bool IsBowHomingStopped { get { return _bowHomingStopped; } }
        /// <summary>v5.7 弓箭索敌：与初始发射弹道最大夹角（90°）——超过的按 90° 边界方向直线飞出屏幕。</summary>
        public const float BowHomingMaxTurnDeg = 90f;
        /// <summary>v5.7 弓箭索敌：每秒最大转向角（度/秒），决定弧线拐弯的曲率。</summary>
        public const float BowHomingTurnRate = 270f;
        /// <summary>烟花炮最远飞行距离（发射时快照）。</summary>
        public float FireworkTotalRange { get { return _fwTotalRange; } }
        /// <summary>烟花炮剩余飞行距离。</summary>
        public float FireworkRemainingRange { get { return _fwRemaining; } }
        /// <summary>烟花炮路径穿过的敌人次数（每个敌人每发只结算一次）。</summary>
        public int FireworkHitCount { get { return _fwHitCount; } }
        /// <summary>烟花炮已触发的爆炸次数（路径命中的范围爆炸 + 提前 / 射程终点爆炸）。</summary>
        public int FireworkBlastCount { get { return _fwBlastCount; } }
        public bool FireworkExploded { get { return _fwExploded; } }

        private static readonly Color EnemyBulletColor = new Color(0.82f, 0.42f, 1f, 1f);

        /// <summary>玩家发射的弹道。</summary>
        public static Projectile Launch(WeaponDef def, Vector2 origin, Vector2 dir, bool fromEnemy, float damageMul = 1f,
            bool ice = false, bool chain = false, BreakablePlatform ignorePlat = null,
            float splashMul = 1f, float explodeRadiusMul = 1f, bool pierce = false, bool stunSplash = false, bool doubleBomb = false,
            bool fireworkBurn = false, float fireworkPathRadiusMul = 1f, bool fireworkSecondary = false,
            bool infinitePierce = false, float firstHitDamageMul = 1f, bool bowHoming = false)
        {
            GameObject go = new GameObject(fromEnemy ? "EnemyProjectile" : ("Projectile_" + def.id));
            go.transform.position = new Vector3(origin.x, origin.y, 0f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = SpriteFactory.Square;
            sr.sortingOrder = fromEnemy ? 6 : 5;
            sr.color = ColorFor(def.kind, fromEnemy);
            go.transform.localScale = SizeFor(def.kind);
            ParentToRuntime(go);

            Projectile p = go.AddComponent<Projectile>();
            p._velocity = dir.normalized * def.projectileSpeed;
            p._gravityPerSec = 9.81f * def.gravityScale;
            p._damage = def.damage * damageMul;
            p._splashRadius = def.splashRadius * Mathf.Max(0.05f, splashMul);
            p._splashDamage = def.splashDamage * damageMul;
            p._lifetime = def.lifetime;
            p._hitRadius = def.projectileRadius;
            p._fromEnemy = fromEnemy;
            p._kind = def.kind;
            p._ice = ice;
            p._chain = chain;
            p._ignorePlat = ignorePlat;
            p._radiusMul = Mathf.Max(0.05f, explodeRadiusMul);
            p._pierce = pierce;
            p._pierceLeft = pierce ? 3 : 0;
            p._infinitePierce = infinitePierce;
            p._firstHitDamageMul = firstHitDamageMul > 0f ? firstHitDamageMul : 1f;
            p._firstHitDone = false;
            p._bowHoming = bowHoming;
            p._bowInitDir = dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.right;
            p._bowInitOrigin = origin;
            p._bowHomingStopped = false;
            p._stunSplash = stunSplash;
            p._doubleBomb = doubleBomb;
            p._fireworkBurn = fireworkBurn;
            p._fireworkPathRadiusMul = Mathf.Max(0.05f, fireworkPathRadiusMul);
            p._fireworkSecondary = fireworkSecondary;
            if (def.kind == ProjectileKind.Firework)
            {
                p._fwDir = dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.right;
                p._fwTotalRange = def.projectileSpeed * Mathf.Max(0.05f, def.lifetime);   // 最大射程（25.2 格）
                p._fwRemaining = p._fwTotalRange;
            }
            return p;
        }

        /// <summary>敌人发射的子弹（紫色小方块，穿过平台，只伤害玩家，被岩土山阻挡）。</summary>
        public static Projectile LaunchEnemy(Vector2 origin, Vector2 dir, float speed, float damage)
        {
            GameObject go = new GameObject("EnemyProjectile");
            go.transform.position = new Vector3(origin.x, origin.y, 0f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = SpriteFactory.Square;
            sr.sortingOrder = 6;
            sr.color = EnemyBulletColor;
            go.transform.localScale = new Vector3(0.20f, 0.12f, 1f);
            ParentToRuntime(go);

            Projectile p = go.AddComponent<Projectile>();
            p._velocity = dir.normalized * speed;
            p._gravityPerSec = 0f;
            p._damage = damage;
            p._splashRadius = 0f;
            p._splashDamage = 0f;
            p._lifetime = 3f;
            p._hitRadius = 0.14f;
            p._fromEnemy = true;
            p._kind = ProjectileKind.Bullet;
            return p;
        }

        /// <summary>
        /// 投掷物（炸药）旧入口：从 origin 沿抛物线飞到 landing（目标点即落点）。
        /// 新逻辑请用 LaunchThrown(def, solution, ...)，由「经过准星的抛物线」解算而来。
        /// </summary>
        public static Projectile LaunchThrown(WeaponDef def, Vector2 origin, Vector2 landing, float damageMul = 1f,
            bool ice = false, bool chain = false, float explodeRadiusMul = 1f, bool doubleBomb = false)
        {
            float gravity = 9.81f * Mathf.Max(0.05f, def.gravityScale);
            return LaunchThrown(def, ThrowSolver.Direct(origin, landing, gravity), damageMul, ice, chain, explodeRadiusMul, doubleBomb);
        }

        /// <summary>
        /// 投掷物（炸药）：按 ThrowSolver.Solution 的抛物线飞行：
        /// 从出手点出发、经过准星、最后落在 landing（平台顶面）。
        /// 飞行途中可以穿过平台（从下往上飞、或上升段穿过薄平台都不会爆炸），
        /// 只有「正在下落且越过平台顶面」时才在平台上爆炸；碰到敌人 / 可攻击冰山也会就地爆炸。
        /// </summary>
        public static Projectile LaunchThrown(WeaponDef def, ThrowSolver.Solution sol, float damageMul = 1f,
            bool ice = false, bool chain = false, float explodeRadiusMul = 1f, bool doubleBomb = false)
        {
            Vector2 origin = sol.origin;
            GameObject go = new GameObject("Projectile_" + def.id);
            go.transform.position = new Vector3(origin.x, origin.y, 0f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = SpriteFactory.Square;
            sr.sortingOrder = 5;
            sr.color = ColorFor(def.kind, false);
            go.transform.localScale = SizeFor(def.kind);
            ParentToRuntime(go);

            Projectile p = go.AddComponent<Projectile>();
            p._kind = def.kind;
            p._fromEnemy = false;
            p._ballistic = true;
            p._origin = sol.origin;
            p._velocity = sol.velocity;
            p._gravityPerSec = sol.gravity;
            p._flightTime = sol.flightTime;
            p._landing = sol.landing;
            p._onGround = sol.onGround;
            p._elapsed = 0f;
            p._lifetime = sol.flightTime + 0.8f;
            p._damage = def.damage * damageMul;
            p._splashRadius = def.splashRadius;
            p._splashDamage = def.splashDamage * damageMul;
            p._hitRadius = def.projectileRadius;
            p._ice = ice;
            p._chain = chain;
            p._radiusMul = Mathf.Max(0.05f, explodeRadiusMul);
            p._doubleBomb = doubleBomb;
            return p;
        }

        private static void ParentToRuntime(GameObject go)
        {
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);
        }

        private static Color ColorFor(ProjectileKind kind, bool fromEnemy)
        {
            if (fromEnemy) return EnemyBulletColor;
            switch (kind)
            {
                case ProjectileKind.Arrow: return new Color(0.79f, 0.89f, 0.42f, 1f);
                case ProjectileKind.Shell: return new Color(1.00f, 0.60f, 0.30f, 1f);
                case ProjectileKind.Bomb: return new Color(0.91f, 0.76f, 0.35f, 1f);
                case ProjectileKind.Firework: return new Color(1.00f, 0.52f, 0.72f, 1f);
                default: return new Color(1.00f, 0.82f, 0.48f, 1f);
            }
        }

        private static Vector3 SizeFor(ProjectileKind kind)
        {
            switch (kind)
            {
                case ProjectileKind.Arrow: return new Vector3(0.42f, 0.07f, 1f);
                case ProjectileKind.Shell: return new Vector3(0.26f, 0.26f, 1f);
                case ProjectileKind.Bomb: return new Vector3(0.24f, 0.24f, 1f);
                case ProjectileKind.Firework: return new Vector3(0.34f, 0.22f, 1f);
                default: return new Vector3(0.20f, 0.10f, 1f);
            }
        }

        private void Update()
        {
            if (_dead) return;
            float dt = Time.deltaTime;
            if (_ballistic)
            {
                UpdateBallistic(dt);
                return;
            }
            if (_kind == ProjectileKind.Firework)
            {
                UpdateFirework(dt);
                return;
            }

            _lifetime -= dt;

            // 重力（只有炸药 > 0）
            _velocity.y -= _gravityPerSec * dt;

            // v5.7 弓箭满级被动：未命中过敌人的箭矢在屏幕内自动索敌拐弯（≤90°；飞出屏幕后停止）
            if (_bowHoming) UpdateBowHoming(dt);

            Vector2 pos = transform.position;
            Vector2 next = pos + _velocity * dt;

            // 弹体朝向运动方向（方形炸弹不转）
            if (_kind != ProjectileKind.Bomb)
            {
                float angle = Mathf.Atan2(_velocity.y, _velocity.x) * Mathf.Rad2Deg;
                transform.rotation = Quaternion.Euler(0f, 0f, angle);
            }

            if (CheckImpact(next)) return;

            transform.position = new Vector3(next.x, next.y, 0f);

            // 超时：爆炸物爆炸，普通子弹消失
            if (_lifetime <= 0f)
            {
                if (IsExplosive()) Explode(next);
                else Kill();
            }
        }

        private bool IsExplosive()
        {
            return _kind == ProjectileKind.Bomb || _kind == ProjectileKind.Shell;
        }

        /// <summary>
        /// 抛物线投掷物的每帧更新：位置直接由解析公式 P(t) = origin + v0·t + (0, -0.5·g·t²) 得到，
        /// 与瞄准预览虚线使用同一个 ThrowSolver.PositionAt，因此轨迹完全一致、不受帧率影响。
        /// 沿本帧走过的线段分步做命中检测（避免高速穿过薄平台）；到达落点时在落点爆炸。
        /// 平台处理：上升段 / 从平台下方穿过时忽略平台（不提前爆炸），
        /// 只有下降且越过平台顶面时才在平台顶面爆炸（由 CheckImpact 判定）。
        /// </summary>
        private void UpdateBallistic(float dt)
        {
            _lifetime -= dt;
            _elapsed += dt;

            float t = Mathf.Min(_elapsed, _flightTime);
            Vector2 prev = transform.position;
            Vector2 next = ThrowSolver.PositionAt(_origin, _velocity, _gravityPerSec, t);

            // 弹体朝速度方向旋转
            Vector2 vel = ThrowSolver.VelocityAt(_velocity, _gravityPerSec, t);
            if (vel.sqrMagnitude > 0.0001f)
            {
                transform.rotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(vel.y, vel.x) * Mathf.Rad2Deg);
            }

            // 分段检测：只检测敌人 / 可攻击冰山（平台由轨迹解算负责，上升段与从平台下方穿过都能通过）
            float dist = Vector2.Distance(prev, next);
            int steps = Mathf.Clamp(Mathf.CeilToInt(dist / 0.18f), 1, 8);
            for (int i = 1; i <= steps; i++)
            {
                Vector2 p = Vector2.Lerp(prev, next, (float)i / steps);
                if (CheckImpact(p)) return;
            }

            transform.position = new Vector3(next.x, next.y, 0f);

            // 到达落点（或超时）：落在平台上才爆炸；掉出平台（飞出关卡）则静默回收，不结算伤害
            if (_elapsed >= _flightTime || _lifetime <= 0f)
            {
                if (_onGround) Explode(_landing);
                else Kill();
            }
        }

        /// <summary>
        /// v5.3 烟花炮穿透削减倍率（只作用于穿透 / 路径伤害，爆炸伤害不变）：已经穿透 pierced 个敌人后的后续穿透伤害倍率。
        /// 每次穿透 ×（1 − 10%），最低保留初始伤害的 30%（v5.5）：1 / 0.9 / 0.81 / … → ≥ 0.3。
        /// </summary>
        public static float FireworkPenetrationMul(int pierced)
        {
            int n = Mathf.Max(0, pierced);
            return Mathf.Max(FireworkPierceMinMul, Mathf.Pow(1f - FireworkPierceDecay, n));
        }

        // ------------------------------------------------------------------
        // 弹道遍历：每次命中后的下一次遍历，若剩余弹道路径上已无（未命中）敌人，立刻原地爆炸；
        // 否则继续沿直线飞行，直到再次命中或飞完整个射程。
        // 伤害：路径命中的范围伤害与终点 / 提前爆炸伤害均为基础伤害的 50%；
        // v5.3 起只有「穿透 / 路径伤害」每穿透 1 个敌人 ×0.9（v5.5 最低 30% 初始伤害）；终点 / 提前爆炸与连环爆伤害保持不变。
        // ------------------------------------------------------------------
        private void UpdateFirework(float dt)
        {
            Vector2 dir = _fwDir;
            transform.rotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg);

            // 1) 命中后的下一次遍历：实时遍历剩余弹道，若前方已无敌人则立刻爆炸（对范围内敌人造成伤害）
            if (_fwHitCount > 0 && !HasEnemyOnFireworkPath(transform.position, dir, _fwRemaining, _fwHit))
            {
                FireworkBlast(transform.position, _splashRadius * FireworkFinalRadiusMul, true);   // 爆炸伤害不变（不吃穿透削减）
                return;
            }

            // 2) 飞完整个射程：终点爆炸
            if (_fwRemaining <= 0.0001f)
            {
                FireworkBlast(transform.position, _splashRadius * FireworkFinalRadiusMul, true);   // 爆炸伤害不变
                return;
            }

            float step = Mathf.Min(_fwRemaining, _velocity.magnitude * dt);
            Vector2 prev = transform.position;
            Vector2 next = prev + dir * step;
            _fwRemaining -= step;

            // 3) 本帧扫过路径上尚未命中的敌人，按飞行先后排序
            _fwFrameHits.Clear();
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive || _fwHit.Contains(e)) continue;
                float half = _hitRadius + Mathf.Max(e.Width, e.Height) * 0.5f;
                if (DistancePointSegment(e.Center, prev, next) <= half) _fwFrameHits.Add(e);
            }
            if (_fwFrameHits.Count > 1)
            {
                _fwFrameHits.Sort((a, b) => Vector2.Dot(a.Center - prev, dir).CompareTo(Vector2.Dot(b.Center - prev, dir)));
            }

            Vector2 stopPos = next;
            for (int i = 0; i < _fwFrameHits.Count; i++)
            {
                Enemy e = _fwFrameHits[i];
                if (e == null || !e.IsAlive || _fwHit.Contains(e)) continue;
                // v5.3：先按「此前已穿透的敌人数」取本次穿透伤害倍率（第 1 个敌人 100%，第 2 个 90%，…，v5.5 最低 30%），再计入本次穿透
                float penMul = FireworkPenetrationMul(_fwHitCount);
                _fwHitCount++;
                stopPos = e.Center;   // 命中后停在该敌人的位置；下一帧从弹体位置继续遍历剩余弹道
                FireworkBlast(e.Center, _splashRadius * _fireworkPathRadiusMul, false, penMul);
                if (_dead) return;
            }
            transform.position = new Vector3(stopPos.x, stopPos.y, 0f);

            if (_fwRemaining <= 0.0001f)
            {
                FireworkBlast(transform.position, _splashRadius * FireworkFinalRadiusMul, true);   // 爆炸伤害不变
            }
        }

        /// <summary>实时遍历：从 origin 沿 dir 到剩余射程 length 的弹道走廊内，是否存在未命中的存活敌人。</summary>
        private bool HasEnemyOnFireworkPath(Vector2 origin, Vector2 dir, float length, HashSet<Enemy> ignore)
        {
            if (length <= 0.0001f) return false;
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                if (ignore != null && ignore.Contains(e)) continue;
                float half = _hitRadius + Mathf.Max(e.Width, e.Height) * 0.5f;
                Vector2 rel = e.Center - origin;
                float along = Vector2.Dot(rel, dir);
                if (along < 0f || along > length + half) continue;
                float perp = Mathf.Abs(rel.x * dir.y - rel.y * dir.x);
                if (perp <= half) return true;
            }
            return false;
        }

        private static float DistancePointSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 0.0000001f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return Vector2.Distance(p, a + ab * t);
        }

        /// <summary>
        /// 烟花炮范围伤害（路径命中或终点 / 提前爆炸）：对半径内尚未被本发命中的存活敌人造成
        /// 初始伤害 50% × dmgMul 的伤害（finalBlast 为 true 时结算后销毁弹体）。
        /// v5.3：dmgMul 只用于路径穿透伤害（当前穿透削减倍率）；终点 / 提前爆炸传 1（爆炸伤害不变），二次爆炸按爆炸伤害的 50%。
        /// 满级被动开启时，对命中后仍存活的敌人附加「灼烧」（每秒 5% 最大生命，持续 3 秒）。
        /// </summary>
        private void FireworkBlast(Vector2 pos, float radius, bool finalBlast, float dmgMul = 1f)
        {
            if (_dead) return;
            _fwBlastCount++;
            float blastDmg = _damage * FireworkDamageMul * dmgMul;
            int hitCount = DealFireworkBlast(pos, radius, blastDmg, _fireworkBurn, _fwHit);

            FlashEffect.Spawn(pos, radius, new Color(1f, 0.55f, 0.78f, 0.85f), finalBlast ? 0.26f : 0.2f);
            if (hitCount > 0)
            {
                // 小范围火花：让「路径上命中 / 爆炸」在画面上可读
                for (int i = 0; i < 4; i++)
                {
                    float ang = i * Mathf.PI * 0.5f + 0.6f;
                    Vector2 fp = pos + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * (radius * 0.55f);
                    FlashEffect.Spawn(fp, 0.45f, new Color(1f, 0.82f, 0.48f, 0.8f), 0.16f);
                }
            }
            if (finalBlast)
            {
                FlashEffect.Spawn(pos, radius * 1.15f, new Color(1f, 0.42f, 0.65f, 0.55f), 0.24f);
                CameraFollow.Shake(0.24f, 0.12f);
                // 攻击 6 件（烟花炮）「连环爆」：终点 / 提前爆炸后再触发一次小型二次爆炸（50% 伤害、60% 范围，0.4 秒后；爆炸伤害不变）
                if (_fireworkSecondary)
                {
                    DelayedExplosion.Spawn(pos, radius * FireworkSecondaryRadiusMul,
                        blastDmg * FireworkSecondaryDamageMul);
                }
                _fwExploded = true;
                _dead = true;
                Destroy(gameObject);
            }
        }

        /// <summary>
        /// 烟花炮范围结算（静态供测试 / 二次效果复用）：对半径内不在 hitSet 中的敌人造成 dmg，
        /// 将其加入 hitSet（同一发烟花不重复结算），并在 burn 开启时施加最大生命百分比灼烧。
        /// </summary>
        public static int DealFireworkBlast(Vector2 pos, float radius, float dmg, bool burn, HashSet<Enemy> hitSet)
        {
            int n;
            Collider2D[] cols = OverlapCircleSafe(pos, radius, ExplodeBuffer, out n);
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                Collider2D col = cols[i];
                if (col == null) continue;
                Enemy e = col.GetComponent<Enemy>();
                if (e == null || !e.IsAlive) continue;
                if (hitSet != null && hitSet.Contains(e)) continue;

                e.TakeDamage(dmg, DamageSource.Gun, 0f);
                if (hitSet != null) hitSet.Add(e);
                if (burn && e.IsAlive)
                    e.ApplyMaxHpBurn(Enemy.FireworkBurnMaxHpPerSec, Enemy.FireworkBurnDuration);
                count++;
            }
            return count;
        }

        // ------------------------------------------------------------------
        // v5.7 弓箭满级被动「索敌」：
        // - 只有「尚未命中过任何敌人」且「仍在屏幕内」的箭才会索敌；飞出屏幕后停止追踪，保持当前方向飞出。
        // - 目标优先级：选与「初始弹道」夹角最小（即离初始弹道直线最近、需要转向最少）的场内可见敌人；
        //   与初始弹道夹角超过 90° 的敌人不可直接转向 —— 按 90° 边界方向直线飞行直到飞出屏幕。
        // - 转向按 BowHomingTurnRate 度/秒平滑拐弯（弧线），始终保持初始速度大小不变。
        // ------------------------------------------------------------------
        private static bool IsInCameraView(Vector2 pos)
        {
            Camera cam = Camera.main;
            if (cam == null) return true;
            float halfH = cam.orthographicSize;
            float halfW = halfH * Mathf.Max(0.1f, cam.aspect);
            Vector3 c = cam.transform.position;
            return pos.x >= c.x - halfW && pos.x <= c.x + halfW
                && pos.y >= c.y - halfH && pos.y <= c.y + halfH;
        }

        private static Vector2 RotateDir(Vector2 dir, float deg)
        {
            float r = deg * Mathf.Deg2Rad;
            float cos = Mathf.Cos(r), sin = Mathf.Sin(r);
            return new Vector2(dir.x * cos - dir.y * sin, dir.x * sin + dir.y * cos);
        }

        /// <summary>索敌目标：场内可见存活敌人中，与初始弹道夹角最小（离初始弹道最近）的一个；同角度取更近者。</summary>
        private Enemy FindBowHomingTarget(Vector2 pos)
        {
            Enemy best = null;
            float bestAng = float.MaxValue;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                Vector2 ep = e.Center;
                if (!IsInCameraView(ep)) continue;   // 只索敌仍在屏幕内的敌人
                Vector2 to = ep - pos;
                float sqr = to.sqrMagnitude;
                if (sqr < 0.0001f) continue;
                float ang = Mathf.Abs(Vector2.SignedAngle(_bowInitDir, to));   // 0..180°，越小越贴近初始弹道
                if (ang < bestAng - 0.001f || (Mathf.Abs(ang - bestAng) <= 0.001f && sqr < bestSqr))
                {
                    best = e;
                    bestAng = ang;
                    bestSqr = sqr;
                }
            }
            return best;
        }

        private void UpdateBowHoming(float dt)
        {
            if (_bowHomingStopped) return;

            Vector2 pos = transform.position;
            if (!IsInCameraView(pos))
            {
                _bowHomingStopped = true;   // 飞出屏幕外：不能再追踪敌人
                return;
            }
            if (_hitEnemies.Count > 0) return;   // 已命中过敌人：不再索敌（保持当前方向继续穿透飞行）

            Enemy target = FindBowHomingTarget(pos);
            if (target == null) return;

            Vector2 toTarget = target.Center - pos;
            if (toTarget.sqrMagnitude < 0.0001f) return;

            float speed = _velocity.magnitude;
            Vector2 curDir = speed > 0.0001f ? _velocity / speed : _bowInitDir;
            float curSigned = Mathf.Clamp(Vector2.SignedAngle(_bowInitDir, curDir), -BowHomingMaxTurnDeg, BowHomingMaxTurnDeg);

            // 期望方向（相对初始弹道的带符号角）；超出 ±90° 的部分按 90° 边界截断。
            // 边界方向取「目标位于初始弹道哪一侧」（目标相对初始发射线的垂直偏移），
            // 这样即使箭拐弯时越过目标高度，也不会在 +90° / -90° 之间来回翻转。
            float desiredSigned = Vector2.SignedAngle(_bowInitDir, toTarget.normalized);
            float clampedDesired;
            if (desiredSigned > BowHomingMaxTurnDeg || desiredSigned < -BowHomingMaxTurnDeg)
            {
                Vector2 rel = target.Center - _bowInitOrigin;
                float side = _bowInitDir.x * rel.y - _bowInitDir.y * rel.x;   // >0：初始弹道左侧（逆时针 / 上方）
                if (Mathf.Abs(side) < 0.001f) side = curSigned >= 0f ? 1f : -1f;
                clampedDesired = side >= 0f ? BowHomingMaxTurnDeg : -BowHomingMaxTurnDeg;
            }
            else
            {
                clampedDesired = desiredSigned;
            }

            float newSigned = Mathf.MoveTowards(curSigned, clampedDesired, BowHomingTurnRate * dt);
            _velocity = RotateDir(_bowInitDir, newSigned) * speed;
        }

        /// <summary>检测下一位置是否命中。命中返回 true（后果已处理，弹体已销毁）。</summary>
        private bool CheckImpact(Vector2 pos)
        {
            int n;
            Collider2D[] cols = OverlapCircleSafe(pos, _hitRadius, HitBuffer, out n);
            for (int i = 0; i < n; i++)
            {
                Collider2D col = cols[i];
                if (col == null) continue;

                if (_fromEnemy)
                {
                    if (col.GetComponent<PlayerController>() != null)
                    {
                        OnHitPlayer(pos);
                        return true;
                    }
                    RockWall rock = col.GetComponent<RockWall>();
                    if (rock != null)
                    {
                        rock.TakeDamage(_damage);
                        FlashEffect.Spawn(pos, 0.35f, new Color(0.82f, 0.42f, 1f, 0.8f), 0.15f);
                        Kill();
                        return true;
                    }
                    // v4.8：实心掩体（可破坏高台 / 矮墙）挡下敌方子弹；薄平台与地面仍然穿过
                    SolidCover cover = col.GetComponent<SolidCover>();
                    if (cover != null && cover.blockEnemyBullets)
                    {
                        // v5.3：玩家站在可破坏高台顶面时，该高台不再为本发敌方子弹提供掩体（子弹可穿过平台命中台上的玩家）；
                        // 玩家不在台上（躲在平台下方 / 后方）时仍照旧挡下
                        BreakablePlatform bpCover = col.GetComponent<BreakablePlatform>();
                        if (bpCover == null || !bpCover.PlayerOnTop())
                        {
                            FlashEffect.Spawn(pos, 0.30f, new Color(0.82f, 0.42f, 1f, 0.75f), 0.14f);
                            Kill();
                            return true;
                        }
                        continue;
                    }
                    // 敌方子弹穿过薄平台
                    continue;
                }

                // ---------------- 玩家子弹 ----------------
                Enemy enemy = col.GetComponent<Enemy>();
                if (enemy != null && enemy.IsAlive)
                {
                    // v5.6 弓箭满级被动：箭矢无限穿透（同一发对同一敌人只结算一次）；
                    // 主箭首次命中目标按 FirstHitDamageMul（150%）结算，其余目标 / 额外箭矢按 100%
                    if (_infinitePierce)
                    {
                        if (_hitEnemies.Contains(enemy)) continue;
                        _hitEnemies.Add(enemy);
                        float hitMul = _firstHitDone ? 1f : _firstHitDamageMul;
                        _firstHitDone = true;
                        OnHitEnemy(enemy, pos, true, hitMul);
                        if (_dead) return true;
                        continue;
                    }
                    // 贯通 6 件：火枪子弹穿透敌人，每多穿 1 个伤害 −25%（最多穿透 3 个）
                    if (_pierce && _hitEnemies.Contains(enemy)) continue;
                    if (_pierce && _pierceLeft > 0)
                    {
                        _hitEnemies.Add(enemy);
                        OnHitEnemy(enemy, pos, true);
                        if (_dead) return true;
                        _pierceLeft--;
                        _damage *= 0.75f;
                        continue;
                    }
                    OnHitEnemy(enemy, pos);
                    return true;
                }

                Iceberg iceberg = col.GetComponent<Iceberg>();
                if (iceberg != null && iceberg.Attackable)
                {
                    iceberg.TakeDamage(_damage);
                    if (_kind == ProjectileKind.Bomb || (_kind == ProjectileKind.Shell && _splashRadius > 0f))
                    {
                        Explode(pos);
                        return true;
                    }
                    FlashEffect.Spawn(pos, 0.3f, new Color(0.7f, 0.9f, 1f, 0.85f), 0.15f);
                    Kill();
                    return true;
                }

                // v4.8：可击落吊石——玩家子弹 / 弹体击中后触发坠落（抛物线投掷物按落点结算，不提前触发）
                DropRock dropRock = col.GetComponent<DropRock>();
                if (dropRock != null && !dropRock.Dropped && !_ballistic)
                {
                    dropRock.TriggerDrop();
                    FlashEffect.Spawn(pos, 0.35f, new Color(1f, 0.78f, 0.42f, 0.85f), 0.14f);
                    Kill();
                    return true;
                }

                // 玩家子弹掩体判定（v4.9：矮墙已改为只挡敌方子弹，blockPlayerBullets 目前没有地形开启，保留通用分支）
                SolidCover playerCover = col.GetComponent<SolidCover>();
                if (playerCover != null && playerCover.blockPlayerBullets)
                {
                    if (_ballistic) continue;
                    if (_kind == ProjectileKind.Bomb || (_kind == ProjectileKind.Shell && _splashRadius > 0f))
                    {
                        Explode(pos);
                        return true;
                    }
                    FlashEffect.Spawn(pos, _hitRadius + 0.14f, new Color(0.85f, 0.86f, 0.92f, 0.8f), 0.12f);
                    Kill();
                    return true;
                }

                bool onGround = col.GetComponent<GroundMarker>() != null;

                // 炸药落到平台 / 地面上的规则：
                // - 抛物线投掷（_ballistic）：落点由 LevelManager.ResolveThrow 沿轨迹算好，
                //   飞行过程中完全忽略平台碰撞 —— 上升段、平台侧面、从平台下方穿过都能通过；
                //   落到平台则在落点爆炸，掉出平台则在飞出画面后静默回收（见 UpdateBallistic 结尾）
                // - 非抛物线炸弹（旧调用）：仍按碰到平台立即爆炸处理
                if (onGround && _kind == ProjectileKind.Bomb)
                {
                    if (_ballistic) continue;
                    Explode(pos);
                    return true;
                }

                // 子弹穿过可破坏高台时累计破坏度，但不会停下来
                BreakablePlatform bp = col.GetComponent<BreakablePlatform>();
                if (bp != null && !bp.Broken && bp != _ignorePlat)
                {
                    if (_hitPlats.Add(bp))
                    {
                        bp.Damage(1f);
                        FloatingText.Spawn(new Vector2(bp.transform.position.x, bp.transform.position.y + 0.55f),
                            "裂缝", new Color(0.9f, 0.80f, 0.62f, 1f), 0.75f);
                        FlashEffect.Spawn(pos, 0.28f, new Color(0.85f, 0.75f, 0.58f, 0.8f), 0.14f);
                    }
                    continue;
                }

                if (onGround) continue;   // 其他平台：穿透
            }
            return false;
        }

        private void OnHitPlayer(Vector2 pos)
        {
            PlayerController player = PlayerController.Instance;
            if (player != null && player.Health != null && !player.Health.IsDead)
            {
                // 0.6 秒无敌帧：防止贴脸连续瞬间掉光血
                player.Health.TakeDamage(_damage, 0.6f);
            }
            FlashEffect.Spawn(pos, 0.35f, new Color(0.82f, 0.42f, 1f, 0.85f), 0.16f);
            Kill();
        }

        private void OnHitEnemy(Enemy enemy, Vector2 pos, bool piercing = false, float hitDamageMul = 1f)
        {
            if (_kind == ProjectileKind.Bomb)
            {
                // 炸药的爆炸对范围内所有敌人造成 _damage
                Explode(pos);
                return;
            }

            float dirX = Mathf.Abs(_velocity.x) > 0.01f ? Mathf.Sign(_velocity.x) : 0f;
            enemy.TakeDamage(_damage * Mathf.Max(0f, hitDamageMul), DamageSource.Gun, dirX);
            if (piercing)
            {
                FlashEffect.Spawn(pos, _hitRadius + 0.16f, ColorFor(_kind, _fromEnemy), 0.12f);
                return;   // 贯穿：不销毁弹体，继续飞行
            }

            // 符文共鸣：冰（命中减速） / 雷（连锁到附近另一名敌人）
            if (_ice && enemy.IsAlive) enemy.ApplySlow(1.5f, 0.65f);
            if (_chain)
            {
                Enemy other = FindChainTarget(enemy, 4.5f);
                if (other != null)
                {
                    other.TakeDamage(_damage * 0.4f, DamageSource.Spell, 0f);
                    FlashEffect.Spawn(other.Center, 0.45f, new Color(0.75f, 0.55f, 1f, 0.85f), 0.16f);
                }
            }

            if (_kind == ProjectileKind.Shell && _splashRadius > 0f)
            {
                // 火炮：主目标吃全额，周围其他敌人吃溅射
                Explode(pos, enemy);
                return;
            }

            FlashEffect.Spawn(pos, _hitRadius + 0.18f, ColorFor(_kind, _fromEnemy), 0.14f);
            Kill();
        }

        private static Enemy FindChainTarget(Enemy from, float radius)
        {
            Enemy best = null;
            float bestD = radius;
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null || e == from || !e.IsAlive) continue;
                float d = Vector2.Distance(e.Center, from.Center);
                if (d <= bestD)
                {
                    bestD = d;
                    best = e;
                }
            }
            return best;
        }

        /// <summary>
        /// 爆炸：对半径内所有敌人结算伤害（可附带震爆眩晕），炸药爆炸额外波及可破坏高台。
        /// exclude 不为空时跳过该敌人（火炮直接命中的主目标已经结算过全额伤害）。
        /// </summary>
        private void Explode(Vector2 pos, Enemy exclude = null)
        {
            if (_dead) return;
            _dead = true;

            float radius = (_splashRadius > 0f ? _splashRadius : 0.6f) * _radiusMul;
            // 炸药：范围内所有人吃全额 damage；火炮：其他敌人吃 splashDamage（误配为 0 时退回 damage）
            float dmg = (_kind == ProjectileKind.Bomb) ? _damage : (_splashDamage > 0f ? _splashDamage : _damage);

            DealExplosion(pos, radius, dmg, _kind, _fromEnemy, exclude, _stunSplash);

            FlashEffect.Spawn(pos, radius, ColorFor(_kind, _fromEnemy), 0.24f);
            CameraFollow.Shake(_kind == ProjectileKind.Bomb ? 0.3f : 0.18f, 0.14f);

            // 爆裂 6 件：二次爆破（0.4 秒后原地再爆炸一次：50% 伤害、70% 范围）
            if (_kind == ProjectileKind.Bomb && !_fromEnemy && _doubleBomb && !_secondExplosion)
                DelayedExplosion.Spawn(pos, radius * 0.7f, dmg * 0.5f);

            Destroy(gameObject);
        }

        /// <summary>
        /// 爆炸结算（一次爆炸 / 二次爆破共用）：范围伤害 + 震爆眩晕 + 炸药波及可破坏高台（玩家脚下那块除外）。
        /// </summary>
        public static void DealExplosion(Vector2 pos, float radius, float dmg, ProjectileKind kind, bool fromEnemy,
            Enemy exclude, bool stunSplash)
        {
            int n;
            Collider2D[] cols = OverlapCircleSafe(pos, radius, ExplodeBuffer, out n);
            for (int i = 0; i < n; i++)
            {
                Collider2D col = cols[i];
                if (col == null) continue;
                DropRock dropRock = col.GetComponent<DropRock>();
                if (dropRock != null && !dropRock.Dropped)
                {
                    dropRock.TriggerDrop();
                    continue;
                }
                Enemy e = col.GetComponent<Enemy>();
                if (e == null || !e.IsAlive || e == exclude) continue;
                e.TakeDamage(dmg, DamageSource.Gun, 0f);

                // 震爆 6 件：火炮溅射命中的敌人被击退并眩晕 0.5 秒（Boss 改为减速 30%，持续 2 秒）
                if (stunSplash && e.IsAlive)
                {
                    if (e.IsBoss)
                    {
                        e.ApplySlow(2f, 0.7f);
                    }
                    else
                    {
                        float dir = e.Center.x >= pos.x ? 1f : -1f;
                        e.ApplyKnockback(dir * 4.5f, 2.5f, 0.5f);
                        e.ApplyStun(0.5f);
                    }
                }
            }

            // 炸药爆炸：炸到范围内与爆炸范围相交的可破坏高台（玩家脚下正踩着的那块除外）
            if (kind == ProjectileKind.Bomb && !fromEnemy)
            {
                PlayerController pc = PlayerController.Instance;
                BreakablePlatform standing = pc != null && pc.OnBreakablePlatform ? pc.GroundBreakable : null;
                int hitPlats = BreakablePlatform.DamageAllInArea(pos, radius, BreakablePlatform.BombDamage, standing);
                if (hitPlats > 0)
                {
                    FloatingText.Spawn(pos + Vector2.up * 0.55f, "高台开裂", new Color(0.92f, 0.80f, 0.60f, 1f), 0.9f);
                    FlashEffect.Spawn(pos, radius * 0.85f, new Color(0.85f, 0.72f, 0.52f, 0.75f), 0.22f);
                }
            }
        }

        private void Kill()
        {
            if (_dead) return;
            _dead = true;
            Destroy(gameObject);
        }
    }

    /// <summary>爆裂 6 件「二次爆破」：延迟 0.4 秒后在原地再爆炸一次（50% 伤害、70% 范围）。</summary>
    public class DelayedExplosion : MonoBehaviour
    {
        private Vector2 _pos;
        private float _radius;
        private float _damage;
        private float _timer = 0.4f;

        public static void Spawn(Vector2 pos, float radius, float damage)
        {
            GameObject go = new GameObject("DelayedExplosion");
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);
            DelayedExplosion d = go.AddComponent<DelayedExplosion>();
            d._pos = pos;
            d._radius = radius;
            d._damage = damage;
        }

        private void Update()
        {
            _timer -= Time.deltaTime;
            if (_timer > 0f) return;
            Projectile.DealExplosion(_pos, _radius, _damage, ProjectileKind.Bomb, false, null, false);
            FlashEffect.Spawn(_pos, _radius, new Color(0.91f, 0.76f, 0.35f, 0.9f), 0.24f);
            CameraFollow.Shake(0.22f, 0.12f);
            Destroy(gameObject);
        }
    }
}
