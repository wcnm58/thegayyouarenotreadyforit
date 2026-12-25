using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 玩家移动控制：左右移动、跳跃、冲刺。
    /// - 跳跃：单段跳 + 土狼时间（走出平台边缘后仍可跳）+ 输入缓冲 + 可变跳高（提前松手跳得低）
    /// - 冲刺：地面一次 / 空中一次，落地重置；起手 0.16 秒无敌帧
    /// - 射击时移速 ×0.75；朝面朝反方向移动时再 ×0.82（v4.7：原 −30% / ×0.78）
    /// - v4.9：刚体使用零摩擦物理材质，贴着矮墙 / 墙体按方向键起跳不会被墙面摩擦削掉上升速度（修复卡墙）
    /// - v5.0：上升气流（Updraft）内持续托起玩家（目标上升速度 9.2），可借高度差上平台
    /// 瞄准与开火在 PlayerShooter，法术在 SpellCaster，血量在 Health。
    ///
    /// 已修掉的常见坑：
    /// - 单向平台：从下方跳穿时不会被平台「卡住」，也不会在上升过程中被误判为落地（CheckGrounded 要求 v.y ≤ 0.05
    ///   且平台顶面不能高于脚底太多）
    /// - 跳跃缓冲只在按下瞬间写入，不会按住空格连跳
    /// </summary>
    public class PlayerController : MonoBehaviour
    {
        public static PlayerController Instance { get; private set; }

        public const float Width = 0.7f;
        public const float Height = 1.2f;

        [Header("移动")]
        public float moveSpeed = 7.5f;
        public float backpedalMultiplier = 0.82f;
        public float shootingMoveMultiplier = 0.75f;
        public float gravityScale = 3.2f;

        [Header("跳跃")]
        public float jumpSpeed = 13.8f;          // 约 3.03 格的跳高（比初版 12.5 高约 20%，可轻松跳上 2.4 格薄平台与 2.1 格层差）
        public float coyoteTime = 0.10f;
        public float jumpBufferTime = 0.12f;
        public float lowJumpFallSpeed = 4.0f;

        [Header("冲刺")]
        public float dashSpeed = 22f;
        public float dashDuration = 0.16f;
        public float dashCooldown = 0.45f;
        public float dashInvulnerability = 0.16f;

        // ---- 对外状态 ----
        public int Facing { get; set; }
        public bool ShootingSlow { get; set; }
        public Health Health { get; private set; }
        public BoxCollider2D BoxCollider { get; private set; }
        public bool IsGrounded { get; private set; }
        public bool IsDashing { get { return _dashTimer > 0f; } }
        /// <summary>站在可破坏高台上（高台：俯射 +25%、装填 −15%，挡敌方子弹）。</summary>
        public bool OnBreakablePlatform { get { return IsGrounded && _groundBreakable != null; } }
        /// <summary>站在单向薄平台上（高地：俯射 +15%）。</summary>
        public bool OnThinPlatform { get { return IsGrounded && _groundOneWay && _groundBreakable == null; } }
        /// <summary>站在矮墙 / 掩体顶面（高地：俯射 +15%；矮墙只挡敌方子弹，可被近战怪拆掉）。</summary>
        public bool OnLowWall { get { return IsGrounded && _groundLowWall; } }
        /// <summary>站在任意高处平台（薄平台 / 可破坏高台 / 矮墙顶）：朝下射击触发高地优势。</summary>
        public bool OnElevatedPlatform { get { return OnBreakablePlatform || OnThinPlatform || OnLowWall; } }
        /// <summary>高地档位：0 地面 / 1 薄平台或矮墙（+15%）/ 2 可破坏高台（+25% · 装填 −15%）。</summary>
        public int HighGroundTier
        {
            get
            {
                if (!IsGrounded) return 0;
                if (_groundBreakable != null) return 2;
                if (_groundOneWay || _groundLowWall) return 1;
                return 0;
            }
        }
        public BreakablePlatform GroundBreakable { get { return IsGrounded ? _groundBreakable : null; } }
        public float DashCooldownRemaining { get { return _dashCdTimer; } }
        public bool IsSlowed { get { return _slowTimer > 0f; } }
        public float SlowRemaining { get { return _slowTimer; } }
        public float SlowFactor { get { return _slowTimer > 0f ? _slowFactor : 1f; } }
        public bool IsKnockedBack { get { return _knockTimer > 0f; } }

        /// <summary>投掷物（炸药、法术瓶）的出手点：身体中心偏上一点。瞄准预览与真实投掷共用这个点。</summary>
        public Vector2 ThrowOrigin { get { return (Vector2)transform.position + new Vector2(0f, 0.25f); } }

        private Rigidbody2D _rb;
        private SpriteRenderer _bodySr;
        private Color _bodyBaseColor = Color.white;
        private BreakablePlatform _groundBreakable;
        private bool _groundOneWay;      // 脚下是单向薄平台 / 可破坏高台（PlatformEffector2D）
        private bool _groundLowWall;     // 脚下是矮墙 / 掩体顶面

        private float _coyoteTimer;
        private float _jumpBufferTimer;
        private float _dashTimer;
        private float _dashCdTimer;
        private int _dashDir;
        private bool _groundDashReady = true;
        private bool _airDashReady = true;
        private float _damageFlash;

        // 减速（首领蓄力冲击波等）：移动速度倍率与剩余时间
        private float _slowTimer;
        private float _slowFactor = 1f;
        // 击退：短暂失去水平输入控制，被速度推着走（可被冲刺取消）
        private float _knockTimer;
        private float _knockDuration;
        private Vector2 _knockVel;

        // 出生点与「最近一次站稳的实心地面位置」：浴火复活 / 掉出地图拉回时使用
        private Vector3 _spawnPosition;
        private Vector3 _lastSafePosition;
        public Vector3 LastSafePosition { get { return _lastSafePosition; } }

        private static PhysicsMaterial2D _noFriction;
        /// <summary>零摩擦材质：与平台 / 墙体的零摩擦材质合并后摩擦为 0，贴墙起跳不会被墙面摩擦卡住（v4.9）。</summary>
        private static PhysicsMaterial2D NoFrictionMaterial
        {
            get
            {
                if (_noFriction == null) _noFriction = new PhysicsMaterial2D("PlayerNoFriction") { friction = 0f, bounciness = 0f };
                return _noFriction;
            }
        }

        private readonly Collider2D[] _groundHits = new Collider2D[8];
        // 当前被玩家忽略碰撞的单向平台（薄平台 / 可破坏高台），用于从下方穿过、不挂边
        private readonly HashSet<Collider2D> _ignoredOneWay = new HashSet<Collider2D>();
        private readonly List<Collider2D> _staleOneWay = new List<Collider2D>();

        private void Awake()
        {
            Instance = this;
            Facing = 1;
            _spawnPosition = transform.position;
            _lastSafePosition = transform.position;
            _rb = GetComponent<Rigidbody2D>();
            BoxCollider = GetComponent<BoxCollider2D>();
            Health = GetComponent<Health>();

            Transform body = transform.Find("Body");
            if (body != null)
            {
                _bodySr = body.GetComponent<SpriteRenderer>();
                if (_bodySr != null) _bodyBaseColor = _bodySr.color;
            }

            if (_rb == null) Debug.LogError("[PlayerController] 缺少 Rigidbody2D 组件");
            if (BoxCollider == null) Debug.LogError("[PlayerController] 缺少 BoxCollider2D 组件");
            if (Health == null) Debug.LogError("[PlayerController] 缺少 Health 组件");
        }

        private void Start()
        {
            if (_rb != null)
            {
                _rb.gravityScale = gravityScale;
                _rb.freezeRotation = true;
                _rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
                _rb.interpolation = RigidbodyInterpolation2D.Interpolate;
                _rb.sharedMaterial = NoFrictionMaterial;   // v4.9：零摩擦，避免贴墙起跳被摩擦卡住
            }
        }

        private void OnEnable()
        {
            if (Health == null) Health = GetComponent<Health>();
            if (Health != null)
            {
                Health.OnDamaged += HandleDamaged;
                Health.OnDied += HandleDied;
            }
        }

        private void OnDisable()
        {
            if (Health != null)
            {
                Health.OnDamaged -= HandleDamaged;
                Health.OnDied -= HandleDied;
            }
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void HandleDamaged(float amount)
        {
            // 受击不产生击退 / 硬直等控制效果：只掉血 + 红闪 + 飘字 + 轻震（按策划书「受击无控制效果」）
            FloatingText.Spawn((Vector2)transform.position + Vector2.up * 0.95f,
                "-" + Mathf.RoundToInt(amount), new Color(1f, 0.45f, 0.42f, 1f), 1f);
            FlashEffect.Spawn((Vector2)transform.position, 0.7f, new Color(0.95f, 0.35f, 0.32f, 0.8f), 0.16f);
            _damageFlash = 0.15f;
            CameraFollow.Shake(0.2f, 0.12f);
        }

        private void HandleDied()
        {
            if (GameManager.Instance != null) GameManager.Instance.NotifyPlayerDied();
        }

        private void Update()
        {
            if (_rb == null) return;

            float dt = Time.deltaTime;

            // 暂停期间不接收操作、不推进冷却（Time.timeScale = 0）
            GameManager gmPause = GameManager.Instance;
            if (gmPause != null && gmPause.Paused)
            {
                Vector2 still = _rb.GetVelocity();
                still.x = 0f;
                _rb.SetVelocity(still);
                return;
            }

            if (_dashCdTimer > 0f) _dashCdTimer -= dt;
            if (_slowTimer > 0f)
            {
                _slowTimer -= dt;
                if (_slowTimer <= 0f) _slowFactor = 1f;
            }

            bool dead = Health != null && Health.IsDead;
            bool playing = GameManager.Instance == null || GameManager.Instance.State == GameState.Playing;
            UpdateVisual(dt);

            if (dead || !playing)
            {
                Vector2 stop = _rb.GetVelocity();
                stop.x = 0f;
                _rb.SetVelocity(stop);
                _rb.gravityScale = gravityScale;
                return;
            }

            // ---------- 输入 ----------
            float x = 0f;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) x -= 1f;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) x += 1f;

            Vector2 v = _rb.GetVelocity();

            // ---------- 地面检测 ----------
            BreakablePlatform bp;
            bool grounded = CheckGrounded(v, out bp);
            IsGrounded = grounded;
            _groundBreakable = bp;

            if (grounded)
            {
                _coyoteTimer = coyoteTime;
                _groundDashReady = true;
                _airDashReady = true;
                // 记录最近一次站稳的实心地面（可破坏高台会塌，不算安全点），且必须在死亡线以上
                if (bp == null && transform.position.y > LevelManager.FallDeathY + 0.5f)
                    _lastSafePosition = transform.position;
            }
            else
            {
                _coyoteTimer = Mathf.Max(0f, _coyoteTimer - dt);
            }

            // ---------- 跳跃缓冲：只在按下瞬间记录 ----------
            if (Input.GetKeyDown(KeyCode.Space)) _jumpBufferTimer = jumpBufferTime;
            else _jumpBufferTimer = Mathf.Max(0f, _jumpBufferTimer - dt);

            // ---------- 冲刺（鼠标右键）----------
            if (_dashTimer > 0f) _dashTimer -= dt;
            if (Input.GetMouseButtonDown(1) && _dashTimer <= 0f && _dashCdTimer <= 0f)
            {
                bool canDash = (grounded && _groundDashReady) || (!grounded && _airDashReady);
                if (canDash)
                {
                    _dashTimer = dashDuration;
                    _dashCdTimer = dashCooldown * CdrMul;
                    _knockTimer = 0f;
                    _dashDir = x != 0f ? (x > 0f ? 1 : -1) : (Facing >= 0 ? 1 : -1);
                    if (grounded) _groundDashReady = false;
                    else _airDashReady = false;
                    if (Health != null) Health.GrantInvulnerability(dashInvulnerability);
                }
            }

            if (_dashTimer > 0f)
            {
                // 冲刺期间关闭重力，速度固定，方向锁定
                _rb.gravityScale = 0f;
                _rb.SetVelocity(new Vector2(_dashDir * dashSpeed, 0f));
                return;
            }

            _rb.gravityScale = gravityScale;

            // ---------- 击退：短暂失去水平控制，被冲击波推着走（冲刺可取消） ----------
            if (_knockTimer > 0f)
            {
                _knockTimer -= dt;
                float k = _knockDuration > 0f ? Mathf.Clamp01(_knockTimer / _knockDuration) : 0f;
                v.x = _knockVel.x * Mathf.Lerp(0.35f, 1f, k);
                UpdateOneWayCollisions(v);
                _rb.SetVelocity(v);
                return;
            }

            // ---------- 水平移动 ----------
            float speed = moveSpeed;
            if (ShootingSlow) speed *= shootingMoveMultiplier;
            if (_slowTimer > 0f) speed *= _slowFactor;

            int moveDir = x > 0f ? 1 : (x < 0f ? -1 : 0);
            if (moveDir != 0 && Facing != 0 && moveDir != (Facing >= 0 ? 1 : -1)) speed *= backpedalMultiplier;

            v.x = x * speed;

            // ---------- 跳跃 ----------
            if (_jumpBufferTimer > 0f && _coyoteTimer > 0f)
            {
                v.y = jumpSpeed;
                _jumpBufferTimer = 0f;
                _coyoteTimer = 0f;
                IsGrounded = false;
                _groundBreakable = null;
                _groundOneWay = false;
                _groundLowWall = false;
            }

            // 上升气流（v5.0 新地形）：脚底还在气流柱顶以下时持续托起（优先于可变跳高的低跳削减）；
            // 离开气流 / 到达柱顶后恢复正常的可变跳高
            float liftY;
            if (Updraft.LiftAt(transform.position, out liftY))
            {
                if (v.y < liftY) v.y = liftY;
            }
            else if (!Input.GetKey(KeyCode.Space) && v.y > lowJumpFallSpeed)
            {
                // 可变跳高：没按住空格且还在快速上升时削掉上升速度
                v.y = lowJumpFallSpeed;
            }

            UpdateOneWayCollisions(v);
            _rb.SetVelocity(v);
        }

        /// <summary>迅捷符石：冲刺冷却缩减倍率（1 = 无缩减）。</summary>
        private float CdrMul
        {
            get
            {
                RuneRuntime rr = RuneRuntime.Instance;
                return 1f - (rr != null ? Mathf.Clamp01(rr.Loadout.Cdr) : 0f);
            }
        }

        /// <summary>回流 / 收割符石：减少冲刺的剩余冷却。</summary>
        public void ReduceCooldowns(float seconds)
        {
            if (seconds <= 0f) return;
            if (_dashCdTimer > 0f) _dashCdTimer = Mathf.Max(0f, _dashCdTimer - seconds);
        }

        /// <summary>收割 4 件：击杀精英 / Boss 时立刻重置冲刺冷却。</summary>
        public void ResetDashCooldown()
        {
            _dashCdTimer = 0f;
        }

        /// <summary>
        /// 施加减速（首领蓄力冲击波命中）：duration 秒内移动速度 × factor。
        /// 重复命中时取更强的倍率并刷新为更长的持续时间。
        /// </summary>
        public void ApplySlow(float duration, float factor)
        {
            if (duration <= 0f) return;
            factor = Mathf.Clamp(factor, 0.1f, 1f);
            if (_slowTimer <= 0f || factor < _slowFactor) _slowFactor = factor;
            _slowTimer = Mathf.Max(_slowTimer, duration);
        }

        /// <summary>
        /// 施加击退：duration 秒内失去水平输入控制，按给定速度被推走（水平分量会逐渐衰减）。
        /// 冲刺可以立刻取消击退。
        /// </summary>
        public void ApplyKnockback(Vector2 velocity, float duration = 0.22f)
        {
            if (duration <= 0f) return;
            _knockVel = velocity;
            _knockDuration = duration;
            _knockTimer = duration;
            Rigidbody2D rb = _rb != null ? _rb : GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                Vector2 cur = rb.GetVelocity();
                cur.x = velocity.x;
                cur.y = Mathf.Max(cur.y, velocity.y);
                rb.SetVelocity(cur);
            }
        }

        /// <summary>
        /// 清掉玩家的临时战斗状态（冲刺 / 击退 / 减速 / 土狼时间 / 跳跃缓冲 / 单向平台忽略），
        /// 复活、场景切换时调用，避免带着残留状态进入下一段战斗。
        /// </summary>
        public void ClearCombatStatuses()
        {
            _dashTimer = 0f;
            _knockTimer = 0f;
            _knockVel = Vector2.zero;
            _slowTimer = 0f;
            _slowFactor = 1f;
            _coyoteTimer = 0f;
            _jumpBufferTimer = 0f;
            _groundDashReady = true;
            _airDashReady = true;
            if (BoxCollider != null)
            {
                foreach (Collider2D c in _ignoredOneWay)
                {
                    if (c != null) Physics2D.IgnoreCollision(BoxCollider, c, false);
                }
            }
            _ignoredOneWay.Clear();
            if (_rb != null) _rb.gravityScale = gravityScale;
        }

        /// <summary>
        /// 浴火复活（掉出地图 / 跌到死亡线以下时）：把角色拉回最近一次站稳的实心地面位置（没有则回出生点），
        /// 并清零刚体速度与临时移动状态（冲刺 / 击退 / 减速），避免复活后仍停在死亡线下方被下一帧再次处决。
        /// 返回 true 表示已成功拉回安全位置。
        /// </summary>
        public bool RecoverToSafePosition()
        {
            if (_rb == null) return false;

            Vector3 target = _lastSafePosition;
            if (target.y <= LevelManager.FallDeathY + 0.5f) target = _spawnPosition;   // 兜底：出生点
            if (target.y <= LevelManager.FallDeathY + 0.5f) return false;

            ClearCombatStatuses();

            _rb.SetVelocity(Vector2.zero);
            _rb.position = new Vector2(target.x, target.y);
            transform.position = new Vector3(target.x, target.y, transform.position.z);
            Physics2D.SyncTransforms();
            return true;
        }

        /// <summary>
        /// 单向平台（薄平台 / 可破坏高台）的手动穿越判定，替代 PlatformEffector2D 的接触法线过滤：
        /// - 上升中（v.y &gt; 0.05）：忽略所有单向平台 → 从下方起跳不会撞到平台底面或边缘；
        /// - 脚底仍低于平台顶面超过 0.14 格（还在平台下方 / 从侧面蹭到平台边）：忽略该平台 → 不会被平台边缘挂住；
        /// - 只有脚底到达平台顶面高度（下落或站立）才与该平台碰撞，正常落到上面。
        /// 修复「按住方向键 + 空格起跳时卡在半空」：旧逻辑依赖 PlatformEffector2D 的接触法线，
        /// 贴着薄平台边缘上升时会被判成实心接触而悬在平台边上，既落不下去也跳不起来。
        /// 实心地面 / 墙体始终不忽略。
        /// </summary>
        private void UpdateOneWayCollisions(Vector2 v)
        {
            if (BoxCollider == null) return;
            float feetY = transform.position.y - Height * 0.5f;
            bool rising = v.y > 0.05f;

            List<GroundMarker> all = GroundMarker.All;
            for (int i = 0; i < all.Count; i++)
            {
                GroundMarker g = all[i];
                if (g == null) continue;
                Collider2D c = g.SurfaceCollider;
                if (c == null || c == BoxCollider) continue;

                if (c.GetComponent<PlatformEffector2D>() == null)
                {
                    // 实心地面 / 墙体：确保没有被误忽略
                    if (_ignoredOneWay.Remove(c)) Physics2D.IgnoreCollision(BoxCollider, c, false);
                    continue;
                }

                bool ignore = rising || feetY < c.bounds.max.y - 0.14f;
                if (ignore)
                {
                    if (_ignoredOneWay.Add(c)) Physics2D.IgnoreCollision(BoxCollider, c, true);
                }
                else if (_ignoredOneWay.Remove(c))
                {
                    Physics2D.IgnoreCollision(BoxCollider, c, false);
                }
            }

            // 清理已经销毁的平台（换关 / 可破坏高台坍塌）
            if (_ignoredOneWay.Count > 0)
            {
                _staleOneWay.Clear();
                foreach (Collider2D c in _ignoredOneWay)
                {
                    if (c == null) _staleOneWay.Add(c);
                }
                for (int i = 0; i < _staleOneWay.Count; i++) _ignoredOneWay.Remove(_staleOneWay[i]);
            }
        }

        /// <summary>
        /// 脚下矩形重叠检测：只看挂了 GroundMarker 的碰撞体，忽略自己与触发器。
        /// 额外两条防误判规则：
        /// 1) 正在上升（v.y &gt; 0.05）不算落地 → 从下方跳穿单向平台时不会被当成站在平台上
        /// 2) 平台顶面不能比脚底高出 0.14 以上 → 身体还卡在平台内部时不算落地
        /// </summary>
        private bool CheckGrounded(Vector2 v, out BreakablePlatform bp)
        {
            bp = null;
            _groundOneWay = false;
            _groundLowWall = false;
            if (BoxCollider == null) return false;
            if (v.y > 0.05f) return false;

            float feetY = transform.position.y - Height * 0.5f;
            Vector2 feet = new Vector2(transform.position.x, feetY - 0.03f);
            Vector2 feetSize = new Vector2(Width * 0.8f, 0.12f);
            int n = Physics2D.OverlapBoxNonAlloc(feet, feetSize, 0f, _groundHits);
            if (n < _groundHits.Length)
            {
                for (int i = 0; i < n; i++)
                {
                    if (IsStandableGround(_groundHits[i], feetY, out bp)) return true;
                }
                return false;
            }
            // 缓冲区被填满（密集怪群 / 大量弹体时可能挤占名额）：回退到全量查询，避免漏掉脚下的地面
            Collider2D[] all = Physics2D.OverlapBoxAll(feet, feetSize, 0f);
            for (int i = 0; i < all.Length; i++)
            {
                if (IsStandableGround(all[i], feetY, out bp)) return true;
            }
            return false;
        }

        private bool IsStandableGround(Collider2D c, float feetY, out BreakablePlatform bp)
        {
            bp = null;
            if (c == null || c == BoxCollider || c.isTrigger) return false;
            if (c.GetComponent<GroundMarker>() == null) return false;
            if (c.bounds.max.y > feetY + 0.14f) return false;
            bp = c.GetComponent<BreakablePlatform>();
            _groundOneWay = bp != null || c.GetComponent<PlatformEffector2D>() != null;
            _groundLowWall = c.GetComponent<LowWall>() != null;
            return true;
        }

        private void UpdateVisual(float dt)
        {
            if (_damageFlash > 0f) _damageFlash -= dt;
            if (_bodySr == null) return;

            Color c = _bodyBaseColor;
            if (_damageFlash > 0f)
            {
                c = Color.Lerp(_bodyBaseColor, new Color(1f, 0.35f, 0.3f, 1f), 0.75f);
            }
            else if (_slowTimer > 0f)
            {
                // 减速状态：身体泛蓝提示
                c = Color.Lerp(_bodyBaseColor, new Color(0.55f, 0.78f, 1f, 1f), 0.45f);
                if (Health != null && Health.IsInvulnerable && !IsDashing)
                    c.a = (Mathf.FloorToInt(Time.time * 20f) % 2 == 0) ? 1f : 0.45f;
            }
            else if (Health != null && Health.IsInvulnerable && !IsDashing)
            {
                // 受击无敌帧闪烁
                c.a = (Mathf.FloorToInt(Time.time * 20f) % 2 == 0) ? 1f : 0.45f;
            }
            _bodySr.color = c;
        }
    }
}
