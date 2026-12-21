using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 弹道瞄准预览（只负责计算，绘制由 Hud 用 IMGUI 以虚线表现）：
    /// - 直线弹道（弓箭 / 火枪 / 火炮 / 火球）：从枪口（或玩家出手点）沿瞄准方向的直线
    /// - 抛物线弹道（炸药 / 寒霜 / 磐岩 / 毒药）：从出手点出发，精确穿过鼠标准星（准星在下降段），
    ///   再落到准星下方最近平台的顶面上 —— 准星与落点同时位于同一条抛物线上
    /// Points 采样时会在准星时刻插入精确的准星点（CursorIndex 指向它），
    /// 这样虚线预览一定经过准星；末点严格等于落点。
    /// 每帧 Update 用鼠标世界坐标调用 ComputePreview；测试里也可以直接用指定坐标调用。
    /// </summary>
    public class AimGuide : MonoBehaviour
    {
        public static AimGuide Instance { get; private set; }

        public bool Visible { get; private set; }
        public bool IsThrow { get; private set; }
        public Vector2[] Points { get; private set; }
        public bool ShowLanding { get; private set; }
        public Vector2 Landing { get; private set; }
        public float LandingRadius { get; private set; }

        /// <summary>当前预览的抛物线是否精确穿过准星（贴地瞄准等边缘情况为 false）。</summary>
        public bool CursorOnArc { get; private set; }
        /// <summary>本次预览的鼠标准星（世界坐标，已按法术目标规则整理）。</summary>
        public Vector2 Cursor { get; private set; }
        /// <summary>准星点在 Points 数组中的下标；-1 表示不在采样点上。</summary>
        public int CursorIndex { get; private set; }
        /// <summary>准星在抛物线上的飞行时刻 / 总飞行时间（仅抛物线有效）。</summary>
        public float CursorTime { get; private set; }
        public float FlightTime { get; private set; }

        private const float StraightRange = 16f;
        private const int StraightSamples = 24;
        private const int ParabolaSamples = 36;

        private void Awake()
        {
            Instance = this;
            Points = new Vector2[0];
            CursorIndex = -1;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Update()
        {
            GameManager gm = GameManager.Instance;
            PlayerController player = PlayerController.Instance;
            Camera cam = Camera.main;

            if (gm == null || gm.State != GameState.Playing || gm.Paused || player == null || cam == null ||
                (player.Health != null && player.Health.IsDead))
            {
                Hide();
                return;
            }

            Vector3 mp = Input.mousePosition;
            Vector3 world = cam.ScreenToWorldPoint(new Vector3(mp.x, mp.y, -cam.transform.position.z));
            ComputePreview(new Vector2(world.x, world.y));
        }

        private void Hide()
        {
            Visible = false;
            IsThrow = false;
            ShowLanding = false;
            CursorOnArc = false;
            LandingRadius = 0f;
            CursorIndex = -1;
            CursorTime = 0f;
            FlightTime = 0f;
            Points = new Vector2[0];
        }

        /// <summary>根据鼠标世界坐标计算当前武器的瞄准预览。</summary>
        public void ComputePreview(Vector2 mouseWorld)
        {
            PlayerShooter shooter = PlayerShooter.Instance;
            PlayerController player = PlayerController.Instance;
            if (shooter == null)
            {
                Hide();
                return;
            }

            Vector2 center = player != null ? (Vector2)player.transform.position : Vector2.zero;
            Vector2 aim = shooter.AimDir;
            if (aim.sqrMagnitude < 0.0001f) aim = Vector2.right;
            aim.Normalize();

            LevelManager level = LevelManager.Instance;
            ShowLanding = false;
            LandingRadius = 0f;
            IsThrow = false;
            CursorOnArc = false;
            CursorIndex = -1;

            if (shooter.Mode == PlayerShooter.WeaponMode.Gun)
            {
                WeaponDef def = shooter.CurrentGun.Def;
                if (def.kind == ProjectileKind.Bomb)
                {
                    // 炸药：抛物线经过准星 → 落在准星下方最近平台上
                    Vector2 start = player != null ? player.ThrowOrigin : center + Vector2.up * 0.25f;
                    float gravity = 9.81f * Mathf.Max(0.05f, def.gravityScale);
                    ThrowSolver.Solution sol = (level != null && level.Active)
                        ? level.ResolveThrow(start, mouseWorld, gravity)
                        : ThrowSolver.Direct(start, mouseWorld, gravity);
                    SetupParabola(sol, def.splashRadius);
                }
                else
                {
                    // 直线弹道：从枪口沿瞄准方向
                    Vector2 origin = center + aim * 0.48f;
                    float range = Mathf.Clamp(def.projectileSpeed * def.lifetime, 6f, StraightRange);
                    Points = ThrowSolver.SampleLine(origin, aim, range, StraightSamples);
                    Visible = true;
                }
                return;
            }

            // ---------------- 法术槽 ----------------
            SpellCaster caster = SpellCaster.Instance;
            if (caster == null)
            {
                Hide();
                return;
            }

            SpellDef spell = caster.Current;

            if (spell.id == SpellId.Fireball)
            {
                // 火球：直线到准星目标点 + 爆炸范围提示（受最大施法距离限制）
                Vector2 target = caster.ClampCastTarget(mouseWorld);
                Vector2 origin = center + Vector2.up * 0.1f;
                Vector2 delta = target - origin;
                float len = delta.magnitude;
                if (len < 0.05f)
                {
                    Hide();
                    return;
                }
                int count = Mathf.Clamp(Mathf.CeilToInt(len / 0.4f), 8, 32);
                Points = ThrowSolver.SampleLine(origin, delta / len, len, count);
                Visible = true;
                ShowLanding = true;
                Landing = target;
                LandingRadius = SpellDatabase.FireballRadius;
                return;
            }

            // 寒霜 / 磐岩 / 毒药：抛物线经过准星 → 落在准星下方最近平台上（投掷法术不限制最大距离）
            Vector2 cursor = caster.ClampToLevel(mouseWorld);
            Vector2 throwStart = player != null ? player.ThrowOrigin : center + Vector2.up * 0.25f;
            float radius = 0f;
            if (spell.id == SpellId.Frost) radius = SpellDatabase.FrostFreezeRadius;
            else if (spell.id == SpellId.Poison) radius = SpellDatabase.PoisonRadius;
            else if (spell.id == SpellId.Rock) radius = SpellDatabase.RockKnockRadius;

            ThrowSolver.Solution spellSol = (level != null && level.Active)
                ? level.ResolveThrow(throwStart, cursor, SpellDatabase.ThrowGravity)
                : ThrowSolver.Direct(throwStart, cursor, SpellDatabase.ThrowGravity);
            SetupParabola(spellSol, radius);
        }

        private void SetupParabola(ThrowSolver.Solution sol, float landingRadius)
        {
            int cursorIndex;
            Vector2[] pts = ThrowSolver.SampleSolution(sol, ParabolaSamples, out cursorIndex);

            Points = pts;
            Visible = true;
            IsThrow = true;
            // 掉出平台（onGround=false）时不画落点方框/范围圈：轨迹照常画到死亡位置，提示玩家这一发会掉出去
            ShowLanding = sol.onGround;
            Landing = sol.landing;
            LandingRadius = landingRadius;
            CursorOnArc = sol.cursorOnArc;
            Cursor = sol.cursor;
            CursorIndex = cursorIndex;
            CursorTime = sol.cursorTime;
            FlightTime = sol.flightTime;
        }
    }
}
