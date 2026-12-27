using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 关卡运行时管理：按 LevelDef 生成地形 / 玩家 / 敌人，并负责：
    /// - 推进 / 防守 / 攀爬 三种通关判定
    /// - 防守关的右侧波次刷怪（只从屏幕右侧进入）
    /// - 关卡切换时的彻底清理（地形 + 敌人 + 弹道 + 法术效果 + 掉落物）
    /// 所有场景物体都由这里在运行时创建，场景文件只需要 Camera + GameManager + Hud。
    /// </summary>
    public class LevelManager : MonoBehaviour
    {
        public static LevelManager Instance { get; private set; }

        public LevelDef Def { get; private set; }
        public int LevelIndex { get; private set; } = -1;
        public bool Active { get { return _root != null; } }
        public Transform RuntimeRoot { get { return _runtimeRoot; } }
        /// <summary>本次关卡是否为二周目困难模式（怪物数量 ×1.4、血量 ×1.5、掉落 ×2；仅闯关模式）。</summary>
        public bool HardMode { get; private set; }
        public const float HardEnemyCountMul = MetaProgress.HardEnemyCountMul;
        public const float HardEnemyHpMul = MetaProgress.HardEnemyHpMul;
        public float SurviveTimer { get { return _surviveTimer; } }
        public float LevelTime { get { return _levelTime; } }
        public float DefendRemaining { get { return Def != null ? Mathf.Max(0f, Def.defendDuration - _surviveTimer) : 0f; } }

        private GameObject _root;
        private Transform _runtimeRoot;
        private float _surviveTimer;
        private float _spawnTimer;
        private float _levelTime;
        private int _spawnedTotal;
        private float _runtimeHpMul = 1f;
        private float _runtimeDmgMul = 1f;
        private int _survivalWave;

        // v4.9：平台 / 墙体统一使用零摩擦物理材质。默认摩擦（0.4）会让玩家贴着矮墙按方向键起跳时被墙面的切向摩擦
        // 削掉上升速度，表现为「一直按 D 卡在矮墙边跳不上去」。玩家刚体同样使用零摩擦材质，双方摩擦合并为 0。
        private static PhysicsMaterial2D _noFriction;
        public static PhysicsMaterial2D NoFrictionMaterial
        {
            get
            {
                if (_noFriction == null)
                {
                    _noFriction = new PhysicsMaterial2D("NoFriction") { friction = 0f, bounciness = 0f };
                }
                return _noFriction;
            }
        }

        // ---- 出怪门槛：刚进关卡不出怪，玩家向右走出一段距离后才开始出怪 ----
        /// <summary>玩家相对出生点向右走多远（格）才触发敌潮。</summary>
        public const float SpawnUnlockDistance = 3f;
        private bool _spawnsUnlocked;

        // ---- 出怪节奏：高峰 / 低谷交替（不再按固定波次）----
        // 每次出怪「一整波同时刷出」：高峰波大且间隔短，低谷波小且间隔长
        public const float SpawnPeakDuration = 6.5f;         // 高峰持续时长
        public const float SpawnValleyDuration = 8.5f;       // 低谷持续时长
        public const float SpawnCycleDuration = SpawnPeakDuration + SpawnValleyDuration;
        public const int PeakBurstMin = 4;
        public const int PeakBurstMax = 6;                   // 高峰每波 4~6 只
        public const int ValleyBurstMin = 1;
        public const int ValleyBurstMax = 2;                 // 低谷每波 1~2 只
        public const float PeakBurstIntervalMin = 1.8f;      // 高峰波间隔：很短
        public const float PeakBurstIntervalMax = 2.8f;
        public const float ValleyBurstIntervalMin = 4.8f;    // 低谷波间隔：比较长
        public const float ValleyBurstIntervalMax = 7.0f;
        private float _spawnCycleTimer;         // 出怪节奏计时（解锁后累加）
        private int _lastBurstSize;             // 最近一次整波刷出的数量
        private int _spawnBurstCount;           // 累计整波刷出次数

        // ---- 推进关：遭遇战区（进入后锁镜头，按高峰 / 低谷节奏整波刷怪，名册刷完并清空后放行）----
        private int _zoneIndex;                 // 下一个待触发的战区下标
        private bool _zoneActive;               // 当前是否有进行中的战区
        private float _zoneLockX;               // 当前战区右边界（镜头右边界）
        private int _zoneSpawnedCount;          // 当前战区名册已刷出的敌人数
        private float _zoneSpawnTimer;          // 当前战区下一波倒计时
        private float _zoneWaveTimer;           // 全部清空后的放行延迟
        private readonly List<Enemy> _zoneEnemies = new List<Enemy>();
        private bool _zonesCancelled;           // 测试清场：取消后续战区

        // ---- 防守关精英波：进度 50% / 85% 各触发一次 ----
        private int _defendEliteStage;

        // ---- v5.0 出怪错开与多样化入场 ----
        // 一波敌人不再同一帧全部刷出：按队列逐只出场（相邻间隔 0.16~0.34 秒）；
        // 入场方式轮换：右侧地面走入（横向分散）/ 从平台顶跳下 / 从地面破土钻出 / 飞行（Air），
        // 避免所有远程怪挤在右侧同一处重叠。
        public const float SpawnStaggerMin = 0.16f;
        public const float SpawnStaggerMax = 0.34f;
        public const float BurrowMinPlayerDist = 5.5f;          // 钻地出土与玩家的最小水平距离
        public const float PlatformDropMinPlayerDist = 4.5f;    // 平台顶出现与玩家的最小水平距离
        public const float EdgeSpreadMin = 0.2f;                // 右侧外地面入场的横向分散
        public const float EdgeSpreadMax = 2.8f;
        public const float BurrowDuration = 0.55f;              // 破土钻出的硬直 / 出土动画时长

        private struct PendingSpawn
        {
            public EnemyKind kind;
            public SpawnEntry entry;
            public float x, y;
            public float targetX;     // 射手走入目标 x（NaN = 不走进）
            public float delay;       // 剩余出场延迟
        }

        private readonly List<PendingSpawn> _pendingSpawns = new List<PendingSpawn>();
        private readonly List<float> _shooterSpots = new List<float>();   // 已安排的射手站位（避免扎堆）
        private readonly List<Vector2> _spawnSpotBuf = new List<Vector2>();
        private int _spawnPlanSeq;
        /// <summary>队列里尚未出场的敌人数（v5.0 错开出场）。</summary>
        public int PendingSpawnQueueCount { get { return _pendingSpawns.Count; } }

        public int SpawnedTotal { get { return _spawnedTotal; } }
        /// <summary>出怪是否已解锁（玩家已向右走出一段距离）。</summary>
        public bool SpawnsUnlocked { get { return _spawnsUnlocked; } }
        /// <summary>推进关还没出场的敌人数量（未触发的战区 + 当前战区名册未刷的部分）。</summary>
        public int PendingSpawnCount
        {
            get
            {
                if (_zonesCancelled || Def == null || Def.zones == null || Def.zones.Count == 0) return 0;
                int n = 0;
                for (int z = _zoneIndex; z < Def.zones.Count; z++)
                {
                    ZoneSpec zone = Def.zones[z];
                    int from = (z == _zoneIndex && _zoneActive) ? _zoneSpawnedCount : 0;
                    n += Mathf.Max(0, ZoneTotal(zone) - from);
                }
                return n + _pendingSpawns.Count;
            }
        }
        /// <summary>当前是否处于出怪高峰（高峰出怪多且密，低谷出怪少且疏）。</summary>
        public bool IsSpawnPeak { get { return (_spawnCycleTimer % SpawnCycleDuration) < SpawnPeakDuration; } }
        public float SpawnCycleTimer { get { return _spawnCycleTimer; } }
        /// <summary>最近一次整波刷出的敌人数量（同一帧全部刷出）。</summary>
        public int LastBurstSize { get { return _lastBurstSize; } }
        public int SpawnBurstCount { get { return _spawnBurstCount; } }
        /// <summary>当前战区名册已刷出的敌人数。</summary>
        public int ZoneSpawnedCount { get { return _zoneSpawnedCount; } }
        /// <summary>战区实际敌人总数：困难模式 ×1.4（超出名册的部分按名册循环抽取）。</summary>
        public int ZoneTotal(ZoneSpec zone)
        {
            if (zone == null) return 0;
            return HardMode ? Mathf.CeilToInt(zone.TotalCount * HardEnemyCountMul) : zone.TotalCount;
        }
        /// <summary>当前是否处于战区遭遇战（镜头锁定、玩家不能越过战区右边界）。</summary>
        public bool EncounterActive { get { return _zoneActive; } }
        /// <summary>当前战区右边界 x（无遭遇战时为 0）。</summary>
        public float EncounterLockX { get { return _zoneActive ? _zoneLockX : 0f; } }
        /// <summary>当前遭遇战存活敌人数量。</summary>
        public int EncounterAliveCount { get { return CountZoneAlive(); } }
        /// <summary>运行时敌人血量倍率（生存 / 高分的波次成长）。</summary>
        public float RuntimeEnemyHpMul { get { return _runtimeHpMul; } }
        public float RuntimeEnemyDmgMul { get { return _runtimeDmgMul; } }
        /// <summary>生存模式当前波次（从 1 开始）。</summary>
        public int SurvivalWave { get { return Mathf.Max(1, _survivalWave); } }
        /// <summary>挑战 / 防守计时（秒）。</summary>
        public float ChallengeTimer { get { return _surviveTimer; } }

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ------------------------------------------------------------------
        // 构建 / 清理
        // ------------------------------------------------------------------
        public void Build(LevelDef def, int index)
        {
            if (def == null) return;
            Clear();

            Def = def;
            LevelIndex = index;
            GameManager gmBuild = GameManager.Instance;
            HardMode = gmBuild != null && gmBuild.IsHardRun;
            _surviveTimer = 0f;
            _spawnTimer = def.type == LevelType.Defend ? 1.2f : 0f;
            _levelTime = 0f;
            _spawnedTotal = 0;
            _runtimeHpMul = 1f;
            _runtimeDmgMul = 1f;
            _survivalWave = 0;
            _spawnsUnlocked = false;
            _spawnCycleTimer = 0f;
            _lastBurstSize = 0;
            _spawnBurstCount = 0;
            _zoneIndex = 0;
            _zoneActive = false;
            _zoneLockX = 0f;
            _zoneSpawnedCount = 0;
            _zoneSpawnTimer = 0f;
            _zoneWaveTimer = 0f;
            _zoneEnemies.Clear();
            _zonesCancelled = false;
            _defendEliteStage = 0;

            _root = new GameObject("LevelRoot");
            // 挂在 GameManager 物体下：场景 / 测试销毁 GameManager 时，关卡里的所有东西会一起被清掉
            _root.transform.SetParent(transform, false);
            GameObject runtimeGo = new GameObject("Runtime");
            runtimeGo.transform.SetParent(_root.transform, false);
            _runtimeRoot = runtimeGo.transform;

            // 相机背景板（按章节配色的渐变天空 + 星点余烬）与远景剪影
            Color bgTop = new Color(
                def.background.r * 1.35f + 0.025f,
                def.background.g * 1.35f + 0.035f,
                def.background.b * 1.45f + 0.055f, 1f);
            Color bgBottom = new Color(def.background.r * 0.72f, def.background.g * 0.72f, def.background.b * 0.72f, 1f);
            Backdrop.Show(bgTop, bgBottom, 100 + index * 17 + 3, 0.24f);

            BuildScenery(def, _root.transform);
            BuildPlatforms(def, _root.transform);
            // 章节环境主题色（v5.0）：吊石 / 危险区 / 上升气流按主题着色（同种地形在不同背景下表现不同）
            ChapterEnv env = LevelDatabase.EnvOf(def.envIndex);
            Color rockCol = env != null ? env.rockColor : new Color(0.48f, 0.42f, 0.36f, 1f);
            for (int i = 0; i < def.dropRocks.Count; i++)
            {
                DropRockSpec r = def.dropRocks[i];
                DropRock.Spawn(new Vector2(r.x, r.topY), rockCol);
            }
            // v5.0：地面危险区（荆棘丛 / 熔岩池 / 虚空裂隙）与上升气流（林间风涡 / 热风井 / 虚空升流）
            Color hazardCol = env != null ? env.hazardColor : new Color(0.95f, 0.42f, 0.12f, 1f);
            for (int i = 0; i < def.hazards.Count; i++)
            {
                HazardSpec h = def.hazards[i];
                HazardZone.Spawn(new Vector2(h.x, 0f), h.width, h.height, hazardCol);
            }
            Color updraftCol = env != null ? env.updraftColor : new Color(0.74f, 0.62f, 0.96f, 1f);
            for (int i = 0; i < def.updrafts.Count; i++)
            {
                UpdraftSpec u = def.updrafts[i];
                Updraft.Spawn(new Vector2(u.x, 0f), u.width, u.height, updraftCol);
            }
            // 所有关卡（推进 / 防守 / 首领 / 挑战）：左右边界加不可见挡板，角色走不到会掉下去的地面边缘
            BuildBoundaryWalls(def, _root.transform);
            SpawnPlayer(def.playerStart, _root.transform);

            // 先有玩家再生成敌人：敌人生成时会和玩家、其它敌人互相忽略物理碰撞
            // 推进关：开局场上不放敌人，由遭遇战区在玩家进入后分波从屏幕右侧刷出
            if (def.type != LevelType.Advance)
            {
                for (int i = 0; i < def.spawns.Count; i++)
                {
                    SpawnSpec s = def.spawns[i];
                    Enemy.Spawn(s.kind, new Vector2(s.x, s.feetY));
                }
            }
            if (def.type == LevelType.Climb)
            {
                Enemy.Spawn(EnemyKind.Boss, new Vector2(def.bossX, def.bossFeetY));
            }

            // 摄像机
            Camera cam = Camera.main;
            if (cam != null) cam.backgroundColor = def.background;
            if (CameraFollow.Instance != null)
            {
                CameraFollow.Instance.SetBounds(0f, def.width, -1.5f, def.height);
                CameraFollow.Instance.SnapToTarget();
            }

            FloatingText.Clear();
        }

        /// <summary>销毁当前关卡的一切（立即清空静态列表，防止同一帧重建时串数据）。</summary>
        public void Clear()
        {
            if (SpellWorld.Instance != null) SpellWorld.Instance.Clear();
            Enemy.DestroyAll();
            BreakablePlatform.ClearAll();
            LowWall.ClearAll();
            DropRock.ClearAll();
            HazardZone.ClearAll();
            Updraft.ClearAll();

            if (_root != null) Destroy(_root);
            _root = null;
            _runtimeRoot = null;
            Def = null;
            LevelIndex = -1;
            HardMode = false;
            _surviveTimer = 0f;
            _spawnTimer = 0f;
            _levelTime = 0f;
            _spawnedTotal = 0;
            _runtimeHpMul = 1f;
            _runtimeDmgMul = 1f;
            _survivalWave = 0;
            _spawnsUnlocked = false;
            _spawnCycleTimer = 0f;
            _lastBurstSize = 0;
            _spawnBurstCount = 0;
            _zoneIndex = 0;
            _zoneActive = false;
            _zoneLockX = 0f;
            _zoneSpawnedCount = 0;
            _zoneSpawnTimer = 0f;
            _zoneWaveTimer = 0f;
            _zoneEnemies.Clear();
            _zonesCancelled = false;
            _defendEliteStage = 0;
            _pendingSpawns.Clear();
            _shooterSpots.Clear();
            _spawnSpotBuf.Clear();
            _spawnPlanSeq = 0;

            FloatingText.Clear();
        }

        /// <summary>取消推进关还没出场的敌人并解除战区锁定（测试清场用）。</summary>
        public void CancelPendingSpawns()
        {
            _zonesCancelled = true;
            _zoneActive = false;
            _zoneIndex = Def != null ? Def.zones.Count : 0;
            _zoneSpawnedCount = 0;
            _zoneSpawnTimer = 0f;
            _zoneWaveTimer = 0f;
            _zoneEnemies.Clear();
            _pendingSpawns.Clear();
            _shooterSpots.Clear();
            if (Def != null && CameraFollow.Instance != null)
                CameraFollow.Instance.SetBounds(0f, Def.width, -1.5f, Def.height);
        }

        /// <summary>玩家相对出生点向右走出 SpawnUnlockDistance 后解锁出怪（本局只触发一次）。</summary>
        private bool CheckSpawnUnlock()
        {
            if (_spawnsUnlocked) return true;
            PlayerController p = PlayerController.Instance;
            if (p == null) return false;
            if (p.transform.position.x >= Def.playerStart.x + SpawnUnlockDistance)
                _spawnsUnlocked = true;
            return _spawnsUnlocked;
        }

        private void BuildPlatforms(LevelDef def, Transform parent)
        {
            ChapterEnv env = LevelDatabase.EnvOf(def.envIndex);
            for (int i = 0; i < def.platforms.Count; i++)
            {
                PlatformSpec s = def.platforms[i];
                GameObject go = new GameObject(s.breakable ? "BreakableHigh" : (s.lowWall ? "LowWall" : (s.oneWay ? "Platform" : "Ground")));
                go.transform.SetParent(parent, false);
                go.transform.position = new Vector3(s.x, s.y, 0f);

                // v5.0：按章节环境主题配色（同种地形在不同章节呈现不同材质色调）
                Color color;
                if (env != null)
                {
                    color = s.breakable ? env.highColor
                          : s.lowWall ? env.wallColor
                          : s.oneWay ? env.thinColor
                          : env.groundColor;
                }
                else
                {
                    color = s.breakable ? new Color(0.45f, 0.37f, 0.28f, 1f)
                          : s.lowWall ? new Color(0.36f, 0.35f, 0.38f, 1f)
                          : s.oneWay ? new Color(0.30f, 0.34f, 0.42f, 1f)
                          : new Color(0.21f, 0.24f, 0.30f, 1f);
                }

                SpriteFactory.AddSquare(go, color, 1, s.width, s.height);
                BuildPlatformDecor(go, s, i, color);

                BoxCollider2D col = go.AddComponent<BoxCollider2D>();
                col.size = Vector2.one;   // 根物体 scale = (width, height)
                col.sharedMaterial = NoFrictionMaterial;   // v4.9：零摩擦，贴墙起跳不会被墙面摩擦卡住

                if (s.oneWay)
                {
                    // 单向平台：从下方可以跳穿，落到上面能站稳
                    col.usedByEffector = true;
                    PlatformEffector2D eff = go.AddComponent<PlatformEffector2D>();
                    eff.useOneWay = true;
                    eff.surfaceArc = 170f;
                }

                go.AddComponent<GroundMarker>();

                if (s.breakable)
                {
                    BreakablePlatform bp = go.AddComponent<BreakablePlatform>();
                    bp.Init(BreakablePlatform.DefaultMaxHp, color);
                    // v4.8：可破坏高台是实心掩体——挡敌方子弹（玩家子弹仍可穿过并累计破坏度）
                    SolidCover cover = go.AddComponent<SolidCover>();
                    cover.blockEnemyBullets = true;
                    cover.blockPlayerBullets = false;
                }
                else if (s.lowWall)
                {
                    // v4.9：矮墙 / 掩体——只挡敌方子弹（玩家子弹穿过），可被近战怪拆掉（默认 2 次近战命中）
                    SolidCover cover = go.AddComponent<SolidCover>();
                    cover.blockEnemyBullets = true;
                    cover.blockPlayerBullets = false;
                    LowWall wall = go.AddComponent<LowWall>();
                    wall.Init(color);
                }
            }
        }

        /// <summary>
        /// 所有关卡（推进 / 防守 / 首领 / 挑战）共用的左右边界挡板：不可见、不挂 GroundMarker（不影响地面判定 / 弹道 / 投掷落点），
        /// 只把玩家、怪物和 Boss 挡在关卡范围内；配合向边界外延伸的地面，谁都不会从关卡两端掉出去。
        /// </summary>
        private static void BuildBoundaryWalls(LevelDef def, Transform parent)
        {
            float h = def.height + 6f;
            for (int side = 0; side < 2; side++)
            {
                GameObject go = new GameObject(side == 0 ? "LeftWall" : "RightWall");
                go.transform.SetParent(parent, false);
                // 挡板内侧面正好对齐关卡边界 x = 0 / x = width
                go.transform.position = new Vector3(side == 0 ? -0.3f : def.width + 0.3f, h * 0.5f - 2f, 0f);
                BoxCollider2D col = go.AddComponent<BoxCollider2D>();
                col.size = new Vector2(0.6f, h);
                col.sharedMaterial = NoFrictionMaterial;
            }
        }

        /// <summary>平台装饰：顶面高光、底面阴影、砖块纹理；可破坏高台画裂纹。</summary>
        private static void BuildPlatformDecor(GameObject go, PlatformSpec s, int seed, Color baseColor)
        {
            float rootH = Mathf.Max(0.1f, s.height);
            float w = s.width;

            // 顶面高光：由章节主题色提亮得到（不同主题不同色调）
            Color hi = Color.Lerp(baseColor, Color.white, s.breakable ? 0.42f : (s.oneWay ? 0.38f : 0.32f));
            hi.a = 0.95f;
            float stripeH = Mathf.Min(0.10f, rootH * 0.24f);
            float localY = (rootH * 0.5f - stripeH * 0.5f) / rootH;
            SpriteFactory.CreateVisual(go.transform, "TopEdge", new Vector3(0f, localY, 0f), w, stripeH, hi, 2);

            float shadeH = Mathf.Min(0.12f, rootH * 0.28f);
            localY = (-rootH * 0.5f + shadeH * 0.5f) / rootH;
            SpriteFactory.CreateVisual(go.transform, "BottomShade", new Vector3(0f, localY, 0f), w, shadeH,
                new Color(0f, 0f, 0f, 0.30f), 2);

            System.Random rng = new System.Random(seed * 283 + 91);

            if (s.breakable)
            {
                // 可破坏高台：初始完好无裂缝；10 段裂缝「Crack0..Crack9」初始隐藏，
                // 每次受击由 BreakablePlatform 按破坏程度逐段显示，越打裂纹越多
                Color crackDark = new Color(0.10f, 0.07f, 0.05f, 0.80f);
                Color crackLight = new Color(0.08f, 0.06f, 0.04f, 0.58f);
                // { 归一化 localX(-0.5..0.5 横跨平台), 世界 Y 偏移, 世界宽, 世界高, 深浅(0深/1浅) }
                float[,] pieces =
                {
                    { -0.18f,  0.02f, 0.060f, 0.24f, 0f },   // 0 左侧小竖裂
                    {  0.16f, -0.02f, 0.055f, 0.20f, 0f },   // 1 右侧小竖裂
                    {  0.00f,  0.05f, 0.070f, 0.30f, 0f },   // 2 中间主竖裂
                    { -0.04f, -0.08f, 0.95f, 0.055f, 0f },   // 3 中间横向延伸
                    {  0.30f,  0.02f, 0.055f, 0.24f, 1f },   // 4 右端竖裂
                    { -0.34f,  0.00f, 0.055f, 0.26f, 1f },   // 5 左端竖裂
                    {  0.10f,  0.13f, 1.15f, 0.050f, 1f },   // 6 右上横向长裂
                    { -0.24f, -0.14f, 0.85f, 0.050f, 1f },   // 7 左下横向长裂
                    {  0.20f, -0.15f, 0.70f, 0.045f, 0f },   // 8 右下横向裂
                    { -0.12f,  0.17f, 0.60f, 0.040f, 0f },   // 9 左上横向碎裂纹
                };
                for (int i = 0; i < pieces.GetLength(0); i++)
                {
                    float ly = pieces[i, 1] / rootH;
                    SpriteFactory.CreateVisual(go.transform, "Crack" + i,
                        new Vector3(pieces[i, 0], ly, 0f), pieces[i, 2], pieces[i, 3],
                        pieces[i, 4] < 0.5f ? crackDark : crackLight, 3);
                }
                return;
            }

            // 砖块纹理：沿长度方向排布的浅 / 深色小砖（每块略微错位，避免机械感）
            int bricks = Mathf.Clamp(Mathf.FloorToInt(w / 1.6f), 2, 14);
            int rows = s.oneWay ? 1 : 2;
            for (int row = 0; row < rows; row++)
            {
                for (int i = 0; i < bricks; i++)
                {
                    if (rng.Next(4) == 0) continue;   // 留空一些，看起来更自然
                    float fx = ((i + 0.5f) / bricks - 0.5f) * 0.92f + ((float)rng.NextDouble() - 0.5f) * 0.04f;
                    float bw = (w / bricks) * (0.42f + (float)rng.NextDouble() * 0.22f);
                    float bh = s.oneWay ? 0.12f : 0.16f;
                    float worldY = s.oneWay
                        ? 0.02f + ((float)rng.NextDouble() - 0.5f) * 0.08f
                        : rootH * 0.5f - 0.55f - row * 0.55f;
                    bool light = rng.Next(2) == 0;
                    Color bc = light ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.16f);
                    SpriteFactory.CreateVisual(go.transform, "Brick",
                        new Vector3(fx, worldY / rootH, 0f), bw, bh, bc, 2);
                }
            }
        }

        /// <summary>远景剪影：断柱、拱门、残塔（排序在所有玩法物体之后）。</summary>
        private static void BuildScenery(LevelDef def, Transform parent)
        {
            if (def == null) return;
            GameObject root = new GameObject("Scenery");
            root.transform.SetParent(parent, false);

            System.Random rng = new System.Random(def.chapter * 131 + def.stage * 53 + 9);
            Color sil = new Color(def.background.r * 1.9f + 0.025f, def.background.g * 1.9f + 0.03f, def.background.b * 2.0f + 0.04f, 0.92f);
            Color silDark = new Color(sil.r * 0.72f, sil.g * 0.72f, sil.b * 0.72f, 0.9f);
            Color ember = new Color(1f, 0.58f, 0.26f, 0.45f);

            float x = 3.5f;
            int guard = 0;
            while (x < def.width - 2.5f && guard++ < 40)
            {
                int kind = rng.Next(3);
                if (kind == 0)
                {
                    // 断柱
                    float h = 4.6f + (float)rng.NextDouble() * 4.2f;
                    AddSceneryBlock(root.transform, x, h * 0.5f, 1.0f, h, sil, -25);
                    AddSceneryBlock(root.transform, x, h + 0.14f, 1.36f, 0.28f, silDark, -25);
                    AddSceneryBlock(root.transform, x, 0.18f, 1.36f, 0.36f, silDark, -25);
                    if (rng.Next(2) == 0)
                        AddSceneryBlock(root.transform, x + 0.28f, h + 0.52f, 0.55f, 0.5f, silDark, -25);
                    if (rng.Next(2) == 0)
                        AddSceneryBlock(root.transform, x + 0.05f, 2.3f + (float)rng.NextDouble() * 1.8f, 0.18f, 0.24f, ember, -24);
                }
                else if (kind == 1)
                {
                    // 残破拱门
                    float h = 4.0f + (float)rng.NextDouble() * 2.8f;
                    AddSceneryBlock(root.transform, x, h * 0.5f, 0.86f, h, sil, -25);
                    AddSceneryBlock(root.transform, x + 3.1f, h * 0.5f, 0.86f, h * 0.9f, sil, -25);
                    AddSceneryBlock(root.transform, x + 1.55f, h + 0.2f, 4.5f, 0.46f, silDark, -25);
                    AddSceneryBlock(root.transform, x + 1.55f, h * 0.62f, 0.16f, 0.22f, ember, -24);
                    x += 1.6f;
                }
                else
                {
                    // 残塔：错位堆叠的块
                    int blocks = 3 + rng.Next(3);
                    float y = 0f;
                    for (int b = 0; b < blocks; b++)
                    {
                        float bw = 2.3f - b * 0.22f;
                        float bh = 1.3f + (float)rng.NextDouble() * 0.4f;
                        float ox = ((float)rng.NextDouble() - 0.5f) * 0.35f;
                        AddSceneryBlock(root.transform, x + 1.1f + ox, y + bh * 0.5f, bw, bh, (b % 2 == 0) ? sil : silDark, -25);
                        y += bh;
                    }
                    if (rng.Next(2) == 0)
                        AddSceneryBlock(root.transform, x + 1.1f, y * 0.55f, 0.18f, 0.24f, ember, -24);
                    x += 1.4f;
                }
                x += 6.2f + (float)rng.NextDouble() * 3.8f;
            }
        }

        private static void AddSceneryBlock(Transform parent, float x, float y, float w, float h, Color c, int order)
        {
            GameObject go = new GameObject("Sil");
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(x, y, 0f);
            SpriteFactory.AddSquare(go, c, order, w, h);
        }

        private void SpawnPlayer(Vector2 feetPos, Transform parent)
        {
            GameObject go = new GameObject("Player");
            go.transform.SetParent(parent, false);
            Vector2 center = new Vector2(feetPos.x, feetPos.y + PlayerController.Height * 0.5f + 0.03f);
            go.transform.position = new Vector3(center.x, center.y, 0f);

            // 角色分层视觉：披风 / 身体 / 腰带 / 围巾 / 头 / 兜帽 / 眼睛 / 武器
            SpriteFactory.CreateVisual(go.transform, "Cape", new Vector3(-0.07f, -0.12f, 0f),
                0.74f, 0.92f, new Color(0.38f, 0.17f, 0.15f, 1f), 8);
            SpriteFactory.CreateVisual(go.transform, "Body", new Vector3(0f, -0.08f, 0f),
                0.56f, 0.86f, new Color(0.86f, 0.80f, 0.68f, 1f), 10);
            SpriteFactory.CreateVisual(go.transform, "Belt", new Vector3(0f, -0.17f, 0f),
                0.58f, 0.13f, new Color(0.30f, 0.20f, 0.14f, 1f), 11);
            SpriteFactory.CreateVisual(go.transform, "Scarf", new Vector3(-0.02f, 0.22f, 0f),
                0.62f, 0.15f, new Color(0.95f, 0.48f, 0.20f, 1f), 12);
            SpriteFactory.CreateVisual(go.transform, "Head", new Vector3(0f, 0.40f, 0f),
                0.48f, 0.42f, new Color(0.94f, 0.82f, 0.68f, 1f), 13);
            SpriteFactory.CreateVisual(go.transform, "Hood", new Vector3(0f, 0.57f, 0f),
                0.56f, 0.14f, new Color(0.32f, 0.24f, 0.20f, 1f), 14);
            SpriteFactory.CreateVisual(go.transform, "Eye", new Vector3(0.12f, 0.42f, 0f),
                0.10f, 0.10f, new Color(0.12f, 0.10f, 0.10f, 1f), 15);
            GameObject weaponGo = SpriteFactory.CreateVisual(go.transform, "Weapon", new Vector3(0.42f, 0.1f, 0f),
                0.38f, 0.14f, new Color(0.96f, 0.80f, 0.56f, 1f), 16);

            BoxCollider2D col = go.AddComponent<BoxCollider2D>();
            col.size = new Vector2(PlayerController.Width, PlayerController.Height);

            Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
            rb.gravityScale = 3.2f;
            rb.freezeRotation = true;
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;

            Health health = go.AddComponent<Health>();
            MetaProgress metaHp = GameManager.Instance != null ? GameManager.Instance.Meta : null;
            health.Init(metaHp != null ? metaHp.MaxHp : MetaProgress.BaseMaxHp);

            // 顺序很重要：Health → PlayerController（Awake 里取 Health）→ SpellCaster → PlayerShooter（取前两者）
            go.AddComponent<PlayerController>();
            go.AddComponent<SpellCaster>();
            PlayerShooter shooter = go.AddComponent<PlayerShooter>();
            shooter.weaponVisual = weaponGo.transform;
            go.AddComponent<AimGuide>();   // 弹道瞄准预览（直线 / 抛物线虚线）
            go.AddComponent<RuneRuntime>(); // 符石运行时（再生 / 急救 / 护盾 / 额外一击 / 减 CD 等）
        }

        // ------------------------------------------------------------------
        // 每帧：通关判定 + 防守刷怪
        // ------------------------------------------------------------------
        private void Update()
        {
            if (Def == null) return;
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.State != GameState.Playing) return;

            float dt = Time.deltaTime;
            _levelTime += dt;

            // v5.0：错开队列逐只出场（所有模式共用；推进战区 / 防守 / 挑战 / 生存）
            UpdatePendingSpawns(dt);

            // 角色掉出屏幕下沿 → 判定死亡（走正常失败结算；无视无敌帧 / 冲刺无敌 / 受击无敌）
            PlayerController fallPlayer = PlayerController.Instance;
            if (fallPlayer != null && fallPlayer.Health != null && !fallPlayer.Health.IsDead &&
                fallPlayer.transform.position.y < FallDeathY)
            {
                fallPlayer.Health.Kill();
                return;
            }

            // 挑战模式：高分（限时刷分）与生存（波次递增、无终点）
            if (gm.Mode == GameMode.HighScore)
            {
                UpdateHighScore(dt, gm);
                return;
            }
            if (gm.Mode == GameMode.Survival)
            {
                UpdateSurvival(dt);
                return;
            }

            if (Def.type == LevelType.Advance)
            {
                UpdateAdvanceEncounter(dt);
                PlayerController player = PlayerController.Instance;
                if (player != null && player.transform.position.x >= Def.finishX)
                {
                    gm.WinLevel();
                }
            }
            else if (Def.type == LevelType.Defend)
            {
                // 刚进关卡不出怪、也不计时：玩家向右走出一段距离后才开始敌潮
                if (!CheckSpawnUnlock()) return;
                if (_surviveTimer < Def.defendDuration)
                {
                    _surviveTimer += dt;
                    UpdateDefendSpawns(dt);
                }
                if (_surviveTimer >= Def.defendDuration)
                {
                    gm.WinLevel();
                }
            }
            // Climb（首领战）：Boss 本体死亡时由 Enemy → GameManager.NotifyEnemyKilled 触发通关（分身不计）
        }

        // ------------------------------------------------------------------
        // 推进关：遭遇战区
        // 玩家走到战区 triggerX → 锁镜头到战区右边界 lockX；
        // 按高峰 / 低谷节奏「整波同时刷出」名册里的敌人（高峰波大间隔短、低谷波小间隔长），
        // 名册全部刷完且场上清空后放行（镜头恢复、可继续前进）。
        // ------------------------------------------------------------------
        private void UpdateAdvanceEncounter(float dt)
        {
            if (_zonesCancelled || Def.zones == null || Def.zones.Count == 0) return;
            PlayerController player = PlayerController.Instance;
            if (player == null) return;
            if (!CheckSpawnUnlock()) return;

            if (!_zoneActive)
            {
                if (_zoneIndex >= Def.zones.Count) return;
                ZoneSpec next = Def.zones[_zoneIndex];
                if (player.transform.position.x >= next.triggerX) StartZone(next);
                return;
            }

            _spawnCycleTimer += dt;
            ZoneSpec zone = Def.zones[_zoneIndex];

            // 名册还没刷完：按节奏整波同时刷出（不等待上一波清空）
            int total = ZoneTotal(zone);
            if (_zoneSpawnedCount < total)
            {
                _zoneSpawnTimer -= dt;
                if (_zoneSpawnTimer <= 0f) SpawnZoneBurst(zone);
            }

            // 名册全部刷完（含队列出场完毕）且场上清空 → 短暂缓冲后放行
            if (_zoneSpawnedCount >= total && _pendingSpawns.Count == 0 && CountZoneAlive() == 0)
            {
                _zoneWaveTimer -= dt;
                if (_zoneWaveTimer <= 0f) ReleaseZone();
            }
            else
            {
                _zoneWaveTimer = 0.7f;
            }
        }

        private void StartZone(ZoneSpec zone)
        {
            _zoneActive = true;
            _zoneLockX = zone.lockX;
            _zoneSpawnedCount = 0;
            _zoneSpawnTimer = 0f;
            _zoneWaveTimer = 0.7f;
            _zoneEnemies.Clear();
            _shooterSpots.Clear();
            _spawnCycleTimer = 0f;   // 每个战区都从高峰开始，进场立刻来一波大的
            if (CameraFollow.Instance != null)
                CameraFollow.Instance.SetBounds(0f, _zoneLockX, -1.5f, Def.height);
            SpawnZoneBurst(zone);
        }

        /// <summary>
        /// 按当前高峰 / 低谷节奏，从战区名册里排出一批敌人（v5.0：排队后逐只错开出场，不再同一帧全部刷出）。
        /// LastBurstSize 仍为本波总数；实际生成由 <see cref="UpdatePendingSpawns"/> 按各自延迟执行。
        /// </summary>
        private void SpawnZoneBurst(ZoneSpec zone)
        {
            int total = ZoneTotal(zone);
            if (_zoneSpawnedCount >= total) return;
            bool peak = IsSpawnPeak;
            int remaining = total - _zoneSpawnedCount;
            int size = Mathf.Min(RollBurstSize(peak) + (HardMode ? 1 : 0), remaining);
            if (size <= 0) return;

            float lockX = _zoneLockX;
            // 右侧外地面参考点（镜头右缘外约 2 格）；实际入场按 QueueEnemy 分散到右侧外 / 平台顶 / 钻地点
            float baseX = FindRightEdgeGroundX(lockX + 1.1f);
            if (float.IsNaN(baseX)) baseX = lockX + 2.0f;
            float leftX = Mathf.Max(0f, lockX - 12f);
            PlayerController pc = PlayerController.Instance;
            float playerX = pc != null ? pc.transform.position.x : lockX - 10f;
            float groundMin = zone.triggerX + 1.5f;
            float groundMax = lockX - 1.6f;
            float delay = 0f;
            for (int i = 0; i < size; i++)
            {
                int idx = _zoneSpawnedCount + i;
                // 困难模式多出来的敌人按名册循环抽取（保证类型仍来自本战区配置）
                EnemyKind kind = idx < zone.roster.Count ? zone.roster[idx] : zone.roster[(idx * 7 + 3) % zone.roster.Count];
                // 困难模式所有关卡都可能出现飞行自爆兵：第一 / 二章名册里没有时，按几率把非盾兵替换为自爆兵
                if (HardMode && kind != EnemyKind.Bomber && kind != EnemyKind.Shield && Random.value < HardBomberReplaceChance)
                    kind = EnemyKind.Bomber;
                if (i > 0) delay += Random.Range(SpawnStaggerMin, SpawnStaggerMax);
                QueueEnemy(kind, baseX, leftX, lockX, groundMin, groundMax, playerX, delay);
            }
            _zoneSpawnedCount += size;
            _lastBurstSize = size;
            _spawnBurstCount++;
            _zoneSpawnTimer = RollBurstInterval(peak, 0.85f);
        }

        /// <summary>
        /// 把一只敌人排入错开出场队列（v5.0）：当场决定入场方式与位置（右侧外地面 / 平台顶 / 钻地点 / 空中），
        /// 到期由 UpdatePendingSpawns 真正生成。每 4 只轮换：2 只右侧地面走入、1 只平台顶、1 只破土钻出（射手不钻地）。
        /// </summary>
        private void QueueEnemy(EnemyKind kind, float edgeX, float leftX, float rightX,
            float groundMinX, float groundMaxX, float playerX, float delay, float leftEdgeX = float.NaN)
        {
            PendingSpawn ps = new PendingSpawn { kind = kind, targetX = float.NaN, delay = Mathf.Max(0f, delay) };
            bool bothSides = !float.IsNaN(leftEdgeX);   // v5.5：章节防守关从玩家左右两侧出怪
            if (kind == EnemyKind.Flyer || kind == EnemyKind.Bomber)
            {
                Vector2 air = RollAirPos(kind == EnemyKind.Flyer, leftX, rightX, edgeX, leftEdgeX);
                if (bothSides && Def != null)
                    air.x = Mathf.Clamp(air.x, 1.0f, Def.width - 1.0f);   // 留在边界挡板内侧，不会卡在墙外
                ps.entry = SpawnEntry.Air;
                ps.x = air.x; ps.y = air.y;
                _pendingSpawns.Add(ps);
                return;
            }

            int slot = _spawnPlanSeq++ % 4;
            if (slot == 1 && TryFindPlatformDrop(playerX, groundMinX, groundMaxX, out Vector2 plat))
            {
                ps.entry = SpawnEntry.PlatformDrop;
                ps.x = plat.x; ps.y = plat.y;
                _pendingSpawns.Add(ps);
                return;
            }
            if (slot == 2)
            {
                if (kind != EnemyKind.Shooter && TryFindBurrowSpot(playerX, groundMinX, groundMaxX, out float bx))
                {
                    ps.entry = SpawnEntry.Burrow;
                    ps.x = bx; ps.y = 0f;
                    _pendingSpawns.Add(ps);
                    return;
                }
                if (kind == EnemyKind.Shooter && TryFindPlatformDrop(playerX, groundMinX, groundMaxX, out Vector2 plat2))
                {
                    ps.entry = SpawnEntry.PlatformDrop;
                    ps.x = plat2.x; ps.y = plat2.y;
                    _pendingSpawns.Add(ps);
                    return;
                }
            }

            // 地面走入：v5.5 章节防守关在玩家左 / 右两侧之间随机（各 50%），其余模式仍只从右侧外进入；
            // 横向分散（不再 0.42 格挤成一排；射手站位尽量拉开）
            bool fromLeft = bothSides && Random.value < 0.5f;
            ps.entry = SpawnEntry.Edge;
            ps.x = fromLeft
                ? leftEdgeX - Random.Range(EdgeSpreadMin, EdgeSpreadMax)
                : edgeX + Random.Range(EdgeSpreadMin, EdgeSpreadMax);
            ps.y = 0f;
            if (kind == EnemyKind.Shooter)
                ps.targetX = fromLeft ? PickShooterTarget(leftEdgeX, true) : PickShooterTarget(rightX);
            _pendingSpawns.Add(ps);
        }

        /// <summary>到期生成队列里的敌人（带延迟，逐只出场）。</summary>
        private void UpdatePendingSpawns(float dt)
        {
            if (_pendingSpawns.Count == 0) return;
            for (int i = 0; i < _pendingSpawns.Count; i++)
            {
                PendingSpawn ps = _pendingSpawns[i];
                ps.delay -= dt;
                if (ps.delay > 0f)
                {
                    _pendingSpawns[i] = ps;
                    continue;
                }
                _pendingSpawns.RemoveAt(i);
                i--;
                Enemy e = Enemy.Spawn(ps.kind, new Vector2(ps.x, ps.y), false, null, ps.targetX);
                if (e == null) continue;
                e.Entry = ps.entry;
                if (ps.entry == SpawnEntry.Burrow) e.BeginBurrow(BurrowDuration);
                if (_zoneActive) _zoneEnemies.Add(e);
                _spawnedTotal++;
            }
        }

        /// <summary>
        /// 为射手挑一个分散的站位（避免同批射手挤在同一列）；同一战区记录已安排的点，互相至少 1.8 格。
        /// fromLeft = true 时镜像到场地左侧（v5.5 防守关左侧入场的射手）。
        /// </summary>
        private float PickShooterTarget(float edgeX, bool fromLeft = false)
        {
            float lo, hi;
            if (fromLeft)
            {
                lo = Mathf.Max(2.5f, edgeX + 3.4f);
                hi = Mathf.Max(lo + 1f, edgeX + 12f);
            }
            else
            {
                lo = Mathf.Max(2.5f, edgeX - 12f);
                hi = Mathf.Max(lo + 1f, edgeX - 3.4f);
            }
            float best = Random.Range(lo, hi);
            for (int attempt = 0; attempt < 10; attempt++)
            {
                float cand = Random.Range(lo, hi);
                bool clash = false;
                for (int i = 0; i < _shooterSpots.Count; i++)
                {
                    if (Mathf.Abs(_shooterSpots[i] - cand) < 1.8f) { clash = true; break; }
                }
                if (!clash) { best = cand; break; }
            }
            _shooterSpots.Add(best);
            return best;
        }

        /// <summary>找一个可站立的平台顶（薄平台 / 可破坏高台 / 矮墙顶），离玩家 ≥ 4.5 格且不在危险区上。</summary>
        private bool TryFindPlatformDrop(float playerX, float minX, float maxX, out Vector2 feetPos)
        {
            feetPos = default;
            _spawnSpotBuf.Clear();
            List<GroundMarker> all = GroundMarker.All;
            for (int i = 0; i < all.Count; i++)
            {
                GroundMarker g = all[i];
                if (g == null) continue;
                Collider2D c = g.SurfaceCollider;
                if (c == null) continue;
                BreakablePlatform bp = c.GetComponent<BreakablePlatform>();
                if (bp != null && bp.Broken) continue;
                Bounds b = c.bounds;
                if (b.max.y < 1.1f || b.max.y > 5.2f) continue;   // 只选平台顶面（地面 y=0 不算）
                if (b.size.x < 2.2f) continue;
                float cx = b.center.x;
                if (cx < minX || cx > maxX) continue;
                if (Mathf.Abs(cx - playerX) < PlatformDropMinPlayerDist) continue;
                float x = Random.Range(b.min.x + 0.75f, b.max.x - 0.75f);
                if (HazardZone.CoversX(x, 0.4f)) continue;
                Vector2 p = new Vector2(x, b.max.y);
                if (IsSpotTaken(p)) continue;
                _spawnSpotBuf.Add(p);
            }
            if (_spawnSpotBuf.Count == 0) return false;
            feetPos = _spawnSpotBuf[Random.Range(0, _spawnSpotBuf.Count)];
            return true;
        }

        /// <summary>找一个地面破土点：在地面（非平台 / 缺口 / 墙体）、离玩家 ≥ 5.5 格、避开危险区与已安排点。</summary>
        private bool TryFindBurrowSpot(float playerX, float minX, float maxX, out float x)
        {
            x = 0f;
            if (maxX <= minX + 1f) return false;
            for (int attempt = 0; attempt < 16; attempt++)
            {
                float cx = Random.Range(minX, maxX);
                if (Mathf.Abs(cx - playerX) < BurrowMinPlayerDist) continue;
                if (HazardZone.CoversX(cx, 1.0f)) continue;
                if (IsSpotTaken(new Vector2(cx, 0f))) continue;
                bool ok = true;
                for (int side = -1; side <= 1 && ok; side++)
                {
                    float sx = cx + side * 0.6f;
                    bool ground = false;
                    Collider2D[] cols = Physics2D.OverlapBoxAll(new Vector2(sx, 0.15f), new Vector2(0.12f, 0.30f), 0f);
                    for (int k = 0; k < cols.Length; k++)
                    {
                        Collider2D c = cols[k];
                        if (c == null) continue;
                        if (c.GetComponent<GroundMarker>() == null) continue;
                        if (Mathf.Abs(c.bounds.max.y) > 0.35f) continue;
                        if (c.GetComponent<LowWall>() != null || c.GetComponent<BreakablePlatform>() != null) continue;
                        ground = true;
                        break;
                    }
                    if (!ground) ok = false;
                }
                if (!ok) continue;
                x = cx;
                return true;
            }
            return false;
        }

        /// <summary>该点附近是否已有敌人或已排队的出场点（避免钻出 / 平台出现时互相重叠）。</summary>
        private bool IsSpotTaken(Vector2 feetPos)
        {
            for (int i = 0; i < _pendingSpawns.Count; i++)
            {
                PendingSpawn q = _pendingSpawns[i];
                if (Mathf.Abs(q.x - feetPos.x) < 1.2f && Mathf.Abs(q.y - feetPos.y) < 1.6f) return true;
            }
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null) continue;
                Vector2 ep = e.transform.position;
                float eye = ep.y - e.Height * 0.5f;
                if (Mathf.Abs(ep.x - feetPos.x) < 1.2f && Mathf.Abs(eye - feetPos.y) < 1.8f) return true;
            }
            return false;
        }

        /// <summary>高峰波大且间隔短；低谷波小且间隔长。</summary>
        private static int RollBurstSize(bool peak)
        {
            return peak ? Random.Range(PeakBurstMin, PeakBurstMax + 1) : Random.Range(ValleyBurstMin, ValleyBurstMax + 1);
        }

        private static float RollBurstInterval(bool peak, float scale)
        {
            float v = peak
                ? Random.Range(PeakBurstIntervalMin, PeakBurstIntervalMax)
                : Random.Range(ValleyBurstIntervalMin, ValleyBurstIntervalMax);
            return Mathf.Max(0.35f, v * Mathf.Max(0.3f, scale));
        }

        /// <summary>
        /// 飞行怪 / 飞行自爆兵的入场位置（v5.0 统一计算）：一半从屏幕上方（横向随机），一半从屏幕右侧外高处；
        /// v5.5：传入 leftEdgeX（章节防守关）时，侧向高处出场改为左 / 右两侧随机（各 50%），从左侧外侧高处入场。
        /// </summary>
        private Vector2 RollAirPos(bool flyer, float leftX, float rightX, float rightEdgeX, float leftEdgeX = float.NaN)
        {
            Camera cam = Camera.main;
            float topY = (cam != null ? cam.transform.position.y + cam.orthographicSize : 10f) + 1.0f;
            if (Random.value < 0.5f)
            {
                float lo = leftX + 1.2f;
                float hi = Mathf.Max(lo + 0.4f, rightX - 1.2f);
                float x = Random.Range(lo, hi);
                return new Vector2(x, topY + Random.Range(0.2f, 1.6f));
            }
            bool fromLeft = !float.IsNaN(leftEdgeX) && Random.value < 0.5f;
            float rx = fromLeft
                ? leftEdgeX - Random.Range(1.2f, 2.8f)
                : rightEdgeX + Random.Range(1.2f, 2.8f);
            float ry = flyer ? Random.Range(5.4f, 8.6f) : Random.Range(5.2f, 8.2f);
            return new Vector2(rx, ry);
        }

        private Enemy SpawnFlyer(float leftX, float rightX, float rightEdgeX)
        {
            return Enemy.Spawn(EnemyKind.Flyer, RollAirPos(true, leftX, rightX, rightEdgeX));
        }

        /// <summary>飞行自爆兵出生点：与飞行怪相同的空中入场（一半从屏幕上方，一半从右侧高处）。</summary>
        private Enemy SpawnBomberAtEdge(float leftX, float rightX, float rightEdgeX)
        {
            return Enemy.Spawn(EnemyKind.Bomber, RollAirPos(false, leftX, rightX, rightEdgeX));
        }

        /// <summary>
        /// 通用持续出怪（防守 / 高分 / 生存共用）：高峰低谷交替，每波排队后逐只错开出场（v5.0），
        /// 入场在右侧外地面 / 平台顶 / 破土钻出 / 空中之间分散；间隔短 / 长交替。
        /// </summary>
        private void UpdateContinuousSpawns(float dt, System.Func<EnemyKind> pick, int cap, float intervalScale,
            float rightEdgeX, float leftX, float rightX, float leftEdgeX = float.NaN)
        {
            _spawnCycleTimer += dt;
            _spawnTimer -= dt;
            if (_pendingSpawns.Count > 0) return;   // v5.0：上一波还在错开出场，不继续排下一波
            if (_spawnTimer > 0f) return;
            if (HardMode)
            {
                cap += 3;
                intervalScale *= 0.85f;
            }
            int alive = Enemy.All.Count + _pendingSpawns.Count;
            if (alive >= cap)
            {
                _spawnTimer = 0.2f;   // 同屏上限，稍后再试
                return;
            }
            bool peak = IsSpawnPeak;
            int size = Mathf.Min(RollBurstSize(peak) + (HardMode ? 1 : 0), cap - alive);
            if (size <= 0) { _spawnTimer = 0.2f; return; }

            PlayerController pc = PlayerController.Instance;
            float playerX = pc != null ? pc.transform.position.x : (leftX + rightX) * 0.5f;
            float groundMin = Mathf.Max(leftX + 0.9f, 2.2f);
            float groundMax = Mathf.Max(groundMin + 1f, rightEdgeX - 1.6f);
            float delay = 0f;
            for (int i = 0; i < size; i++)
            {
                if (i > 0) delay += Random.Range(SpawnStaggerMin, SpawnStaggerMax);
                QueueEnemy(pick(), rightEdgeX, leftX, rightX, groundMin, groundMax, playerX, delay, leftEdgeX);
            }
            _lastBurstSize = size;
            _spawnBurstCount++;
            _spawnTimer = RollBurstInterval(peak, intervalScale);
        }

        private int CountZoneAlive()
        {
            int n = 0;
            for (int i = _zoneEnemies.Count - 1; i >= 0; i--)
            {
                Enemy e = _zoneEnemies[i];
                if (e == null || !e.IsAlive)
                {
                    _zoneEnemies.RemoveAt(i);
                    continue;
                }
                n++;
            }
            return n;
        }

        private void ReleaseZone()
        {
            _zoneActive = false;
            _zoneEnemies.Clear();
            _zoneIndex++;
            _zoneSpawnedCount = 0;
            _zoneSpawnTimer = 0f;
            _zoneWaveTimer = 0f;
            _shooterSpots.Clear();
            if (CameraFollow.Instance != null)
                CameraFollow.Instance.SetBounds(0f, Def.width, -1.5f, Def.height);
        }

        /// <summary>
        /// 遭遇战进行中：镜头已锁在战区右边界，这里只把玩家夹在镜头可见范围内（屏幕最右缘），
        /// 不再在屏幕中间设不可见的「空气墙」——玩家可以一直走到屏幕边缘。
        /// </summary>
        private void LateUpdate()
        {
            if (!_zoneActive || Def == null) return;
            PlayerController p = PlayerController.Instance;
            if (p == null) return;
            float limit = _zoneLockX - (PlayerController.Width * 0.5f + 0.1f);
            if (p.transform.position.x <= limit) return;
            Rigidbody2D rb = p.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                Vector2 pos = rb.position;
                pos.x = limit;
                rb.position = pos;
                Vector2 vel = rb.GetVelocity();
                if (vel.x > 0f) vel.x = 0f;
                rb.SetVelocity(vel);
            }
            Vector3 t = p.transform.position;
            t.x = limit;
            p.transform.position = t;
        }

        /// <summary>镜头可见区域的右边界（世界坐标）。</summary>
        private float GetCameraRightX()
        {
            Camera cam = Camera.main;
            if (cam == null) return Def.width;
            float half = cam.orthographicSize * Mathf.Max(0.1f, cam.aspect);
            return cam.transform.position.x + half;
        }

        /// <summary>
        /// 找屏幕右边缘外（x 略大于镜头右边界）最近的一块地面，返回可站立的地面 x。
        /// 右边缘正好对着深渊时自动落到深渊另一侧的地面上，仍在屏幕外右侧。
        /// </summary>
        private float FindRightEdgeGroundX(float camRight)
        {
            float want = camRight + 0.9f;
            float bestX = float.NaN;
            float bestD = float.MaxValue;
            float fallbackX = float.NaN;
            float fallbackD = float.MaxValue;

            List<GroundMarker> all = GroundMarker.All;
            for (int i = 0; i < all.Count; i++)
            {
                GroundMarker g = all[i];
                if (g == null) continue;
                Collider2D c = g.SurfaceCollider;
                if (c == null) continue;
                Bounds b = c.bounds;
                if (b.max.y > 0.5f) continue;          // 只落在地面上（顶面高度 0）
                float lo = b.min.x + 0.55f, hi = b.max.x - 0.55f;
                if (lo > hi) continue;

                float x = Mathf.Max(want, lo);
                if (x <= hi)
                {
                    float d = x - want;
                    if (d < bestD) { bestD = d; bestX = x; }
                }
                // 兜底：记录离 want 最近的地面端点（关卡最右侧镜头被边界卡住时用）
                float fx = Mathf.Clamp(want, lo, hi);
                float fd = Mathf.Abs(fx - want);
                if (fd < fallbackD) { fallbackD = fd; fallbackX = fx; }
            }
            return float.IsNaN(bestX) ? fallbackX : bestX;
        }

        // ------------------------------------------------------------------
        // 高分挑战：限时（默认 300 秒），刷怪越来越快，击杀得分
        // ------------------------------------------------------------------
        private void UpdateHighScore(float dt, GameManager gm)
        {
            if (!CheckSpawnUnlock()) return;   // 向右走出一段距离后才开始计时与出怪
            _surviveTimer += dt;

            float progress = Mathf.Clamp01(_surviveTimer / Mathf.Max(1f, Def.defendDuration));
            // 难度随时间缓慢爬升：血量最多 ×1.9，伤害最多 ×1.5
            _runtimeHpMul = 1f + 0.9f * progress;
            _runtimeDmgMul = 1f + 0.5f * progress;

            UpdateHighScoreSpawns(dt, progress);

            if (_surviveTimer >= Def.defendDuration)
            {
                gm.WinLevel();
            }
        }

        private void UpdateHighScoreSpawns(float dt, float progress)
        {
            // 高峰 / 低谷节奏整波刷出，越到后期间隔越短
            float scale = Mathf.Lerp(1.15f, 0.65f, progress);
            UpdateContinuousSpawns(dt, RandomDefendKind, Def.defendMaxAlive, scale,
                Def.width - 1.2f, 1.2f, Def.width - 1.2f);
        }

        /// <summary>波次出怪点：只从场地右侧（屏幕右侧）进入，左侧不出怪。inset 用来错开同波多只的落点。</summary>
        private float RightSpawnX(float inset)
        {
            return Def.width - 1.2f - inset;
        }

        // ------------------------------------------------------------------
        // 生存模式：无限波次，每 15 秒一波。
        // v4.4（压力测试后）：数值与同屏数量都有上限——同屏敌人封顶 36；血量 / 伤害倍率改为渐近软上限；
        // 高波次的难度主要来自敌人组合（每波开场保底混入飞行远程兵 + 飞行自爆兵，出怪池中两者占比随波次提高），
        // 而不是无限堆叠血量与数量。
        // ------------------------------------------------------------------
        /// <summary>生存模式同屏敌人上限（每波出怪都不超过该值）：35~40 区间取 36，兼顾战斗强度与性能。</summary>
        public const int SurvivalMaxAliveCap = 36;
        public const int SurvivalBaseAliveCap = 14;          // 第 1 波同屏上限
        public const int SurvivalAliveCapPerWave = 2;        // 每波 +2，达到 SurvivalMaxAliveCap 后不再增加
        public const float SurvivalHpCap = 3.2f;             // 敌人血量倍率软上限（渐近线，永不达到 / 超过）
        public const float SurvivalDmgCap = 2.2f;            // 敌人伤害倍率软上限（渐近线）
        public const float SurvivalHpGrowthPerWave = 0.12f;  // 第 1 波附近的初始增速（每波 +12%）
        public const float SurvivalDmgGrowthPerWave = 0.08f; // 第 1 波附近的初始增速（每波 +8%）
        public const float SurvivalMinIntervalScale = 0.55f; // 出怪间隔缩放下限
        public const int SurvivalEscortFlyerMax = 4;         // 每波开场保底飞行怪上限
        public const int SurvivalEscortBomberMax = 3;        // 每波开场保底飞行自爆兵上限

        /// <summary>生存模式同屏敌人上限：14 + 2×(wave-1)，封顶 SurvivalMaxAliveCap（36）。</summary>
        public static int SurvivalAliveCap(int wave)
        {
            wave = Mathf.Max(1, wave);
            return Mathf.Min(SurvivalMaxAliveCap, SurvivalBaseAliveCap + SurvivalAliveCapPerWave * (wave - 1));
        }

        /// <summary>生存模式敌人血量倍率：从 1 起按初始增速增长，向 SurvivalHpCap 渐近（软上限，单调递增且永不越界）。</summary>
        public static float SurvivalHpMultiplier(int wave)
        {
            float w = Mathf.Max(0, wave - 1);
            float span = SurvivalHpCap - 1f;
            return 1f + span * (1f - Mathf.Exp(-SurvivalHpGrowthPerWave * w / span));
        }

        /// <summary>生存模式敌人伤害倍率：从 1 起按初始增速增长，向 SurvivalDmgCap 渐近（软上限）。</summary>
        public static float SurvivalDmgMultiplier(int wave)
        {
            float w = Mathf.Max(0, wave - 1);
            float span = SurvivalDmgCap - 1f;
            return 1f + span * (1f - Mathf.Exp(-SurvivalDmgGrowthPerWave * w / span));
        }

        /// <summary>生存模式出怪间隔缩放：波次越高越短，下限 SurvivalMinIntervalScale。</summary>
        public static float SurvivalIntervalScale(int wave)
        {
            float w = Mathf.Max(0, wave - 1);
            return Mathf.Max(SurvivalMinIntervalScale, 1.15f - w * 0.07f);
        }

        /// <summary>每波开场保底混入的飞行远程兵（飞行怪）与飞行自爆兵数量：每波至少各 1 只，随波次增加并有封顶。</summary>
        public static void SurvivalWaveEscort(int wave, out int flyers, out int bombers)
        {
            wave = Mathf.Max(1, wave);
            flyers = Mathf.Min(SurvivalEscortFlyerMax, 1 + (wave - 1) / 3);
            bombers = Mathf.Min(SurvivalEscortBomberMax, 1 + (wave - 1) / 4);
        }

        private void UpdateSurvival(float dt)
        {
            if (!CheckSpawnUnlock()) return;   // 向右走出一段距离后才开始计时与出怪
            _surviveTimer += dt;

            int prevWave = _survivalWave;
            _survivalWave = Mathf.FloorToInt(_surviveTimer / 15f) + 1;
            _runtimeHpMul = SurvivalHpMultiplier(_survivalWave);
            _runtimeDmgMul = SurvivalDmgMultiplier(_survivalWave);

            // 进入新一波：开场保底混入飞行远程兵 + 飞行自爆兵（受同屏上限约束）
            if (_survivalWave > prevWave && _survivalWave > 1) SpawnSurvivalWaveEscort(_survivalWave);

            // 高峰 / 低谷节奏整波刷出，波次越高间隔越短（有下限）、同屏上限有封顶
            int cap = SurvivalAliveCap(_survivalWave);
            float scale = SurvivalIntervalScale(_survivalWave);
            UpdateContinuousSpawns(dt, PickSurvivalKind, cap, scale,
                Def.width - 1.2f, 1.2f, Def.width - 1.2f);
        }

        /// <summary>生存模式每波开场：从场地右侧刷入保底数量的飞行怪（飞行远程兵）与飞行自爆兵，不超过当前波次同屏上限。</summary>
        private void SpawnSurvivalWaveEscort(int wave)
        {
            int flyers, bombers;
            SurvivalWaveEscort(wave, out flyers, out bombers);
            int cap = SurvivalAliveCap(wave);
            float edgeX = Def.width - 1.2f;
            PlayerController pc = PlayerController.Instance;
            float playerX = pc != null ? pc.transform.position.x : edgeX * 0.5f;
            float delay = 0f;
            for (int i = 0; i < flyers; i++)
            {
                if (Enemy.All.Count + _pendingSpawns.Count >= cap) break;
                QueueEnemy(EnemyKind.Flyer, edgeX, 1.2f, edgeX, 1.2f, edgeX - 1.4f, playerX, delay);
                delay += Random.Range(SpawnStaggerMin, SpawnStaggerMax);
            }
            for (int i = 0; i < bombers; i++)
            {
                if (Enemy.All.Count + _pendingSpawns.Count >= cap) break;
                QueueEnemy(EnemyKind.Bomber, edgeX, 1.2f, edgeX, 1.2f, edgeX - 1.4f, playerX, delay);
                delay += Random.Range(SpawnStaggerMin, SpawnStaggerMax);
            }
        }

        private EnemyKind PickSurvivalKind() { return RandomSurvivalKind(_survivalWave); }

        /// <summary>当前关卡是否允许出现飞行怪：第一章（阶段 0）先不加，第二章起才有。</summary>
        private bool AllowFlyer { get { return Def != null && Def.chapter >= 1; } }

        /// <summary>当前关卡是否允许出现飞行自爆兵（推进 / 防守 / 首领召唤）：简单模式仅第三章（chapter ≥ 2），困难模式所有关卡。</summary>
        private bool AllowBomber { get { return HardMode || (Def != null && Def.chapter >= 2); } }

        /// <summary>困难模式战区里，把非盾兵替换成飞行自爆兵的概率（第三章名册本身已含自爆兵）。</summary>
        private const float HardBomberReplaceChance = 0.12f;

        /// <summary>
        /// 生存模式单只出怪类型：随波次调整组合——飞行远程兵（飞行怪）与飞行自爆兵占比逐波提高，但始终保留近战 / 射手 / 盾兵基本盘。
        /// </summary>
        private EnemyKind RandomSurvivalKind(int wave)
        {
            float r = Random.value;
            float shieldChance = Mathf.Min(0.26f, 0.10f + wave * 0.015f);     // 第 1 波 11.5% → 上限 26%
            float shooterChance = 0.30f;
            float flyerChance = Mathf.Min(0.28f, 0.12f + wave * 0.012f);      // v5.5：第 1 波 13.2% → 上限 28%（原 9.2% → 22%）
            float bomberChance = Mathf.Min(0.14f, 0.02f + wave * 0.012f);     // 第 1 波 3.2% → 上限 14%
            if (r < shieldChance) return EnemyKind.Shield;
            if (r < shieldChance + shooterChance) return EnemyKind.Shooter;
            if (r < shieldChance + shooterChance + flyerChance) return EnemyKind.Flyer;
            if (r < shieldChance + shooterChance + flyerChance + bomberChance) return EnemyKind.Bomber;
            return EnemyKind.Rusher;
        }

        /// <summary>
        /// v5.5：章节防守关（1-4 / 2-4 / 3-4）怪物从玩家左右两侧屏幕外进入（Edge 地面走入与空中侧向入场各 50% 左 / 右）；
        /// 高分 / 生存挑战竞技场仍保持只从右侧刷新。
        /// </summary>
        private bool DefendSpawnsBothSides
        {
            get
            {
                if (Def == null || Def.type != LevelType.Defend) return false;
                GameManager gm = GameManager.Instance;
                return gm == null || (gm.Mode != GameMode.HighScore && gm.Mode != GameMode.Survival);
            }
        }

        /// <summary>防守关左侧出生线（v5.5）：对称于右侧出生线 1.2 / width-1.2；非双侧模式返回 NaN。</summary>
        private float DefendLeftEdgeX { get { return DefendSpawnsBothSides ? 1.2f : float.NaN; } }

        private void UpdateDefendSpawns(float dt)
        {
            // 高峰 / 低谷节奏整波同时刷出：高峰出怪多且密，低谷出怪少且疏（章节越高间隔略短）
            float scale = Mathf.Max(0.7f, 1f - Def.chapter * 0.07f);
            UpdateContinuousSpawns(dt, RandomDefendKind, Def.defendMaxAlive, scale,
                Def.width - 1.2f, 1.2f, Def.width - 1.2f, DefendLeftEdgeX);

            // 进度 50% / 85% 各加一波精英：3 盾兵 + 2 冲锋兵（整波同时刷出，受同屏上限约束）
            float progress = _surviveTimer / Mathf.Max(1f, Def.defendDuration);
            if (_defendEliteStage == 0 && progress >= 0.5f)
            {
                _defendEliteStage = 1;
                SpawnDefendElite();
            }
            else if (_defendEliteStage == 1 && progress >= 0.85f)
            {
                _defendEliteStage = 2;
                SpawnDefendElite();
            }
        }

        private void SpawnDefendElite()
        {
            // v5.0：精英波同样排队错开出场（不再同一帧挤成一排）
            float edgeX = Def.width - 1.2f;
            PlayerController pc = PlayerController.Instance;
            float playerX = pc != null ? pc.transform.position.x : Def.width * 0.5f;
            float delay = 0f;
            for (int i = 0; i < 5; i++)
            {
                if (Enemy.All.Count + _pendingSpawns.Count >= Def.defendMaxAlive) break;
                EnemyKind kind = i < 3 ? EnemyKind.Shield : EnemyKind.Rusher;
                QueueEnemy(kind, edgeX, 1.2f, edgeX, 2.2f, edgeX - 1.4f, playerX, delay, DefendLeftEdgeX);
                delay += Random.Range(SpawnStaggerMin, SpawnStaggerMax);
            }
        }

        private EnemyKind RandomDefendKind()
        {
            // v5.5：飞行怪占比 14% → 24%（冲锋兵 34% → 30%，射手 28% → 26%）
            float r = Random.value;
            if (r < 0.30f) return EnemyKind.Rusher;
            if (r < 0.56f) return EnemyKind.Shooter;
            if (AllowFlyer && r < 0.80f) return EnemyKind.Flyer;
            if (AllowBomber && r < 0.90f) return EnemyKind.Bomber;
            return EnemyKind.Shield;
        }

        public string GetObjectiveText()
        {
            if (Def == null) return "";
            GameManager gm = GameManager.Instance;
            GameMode mode = gm != null ? gm.Mode : GameMode.Campaign;

            if ((mode == GameMode.HighScore || mode == GameMode.Survival) && !_spawnsUnlocked)
                return "向右走一段距离 · 触发敌潮";

            if (mode == GameMode.HighScore)
            {
                return "高分挑战 · 剩余 " + Mathf.CeilToInt(Mathf.Max(0f, Def.defendDuration - _surviveTimer)) + " 秒";
            }
            if (mode == GameMode.Survival)
            {
                return "生存模式 · 第 " + SurvivalWave + " 波 · 坚持 " + _surviveTimer.ToString("0.0") + " 秒";
            }

            switch (Def.type)
            {
                case LevelType.Advance:
                    if (_zoneActive)
                    {
                        int remain = CountZoneAlive() + Mathf.Max(0, ZoneTotal(Def.zones[_zoneIndex]) - _zoneSpawnedCount);
                        return "遭遇战 · 清空敌人后继续前进（剩余 " + remain + "）";
                    }
                    return mode == GameMode.Race ? "竞速通关 →" : "向右推进 →";
                case LevelType.Defend:
                    if (!_spawnsUnlocked) return "向右走一段距离 · 触发敌潮";
                    return (mode == GameMode.Race ? "竞速守关 · 守住 " : "守住 ")
                        + Mathf.CeilToInt(Mathf.Max(0f, Def.defendDuration - _surviveTimer)) + " 秒";
                default:
                    if (Enemy.Boss != null)
                    {
                        string bossName = (Def.chapter >= 0 && Def.chapter < LevelDatabase.BossNames.Length)
                            ? LevelDatabase.BossNames[Def.chapter] : "守门巨像";
                        return (mode == GameMode.Race ? "竞速首领战 · 击败" : "击败") + bossName;
                    }
                    return "击败首领";
            }
        }

        /// <summary>投掷物/法术瓶掉出平台后，低于这个高度按「离开关卡」回收（不爆炸、不结算）。</summary>
        public const float OffPlatformDeathY = -1.5f;

        /// <summary>
        /// 角色掉出屏幕的死亡线：相机最低可见下沿为 -1.5（见 Build 里的 SetBounds），
        /// 身体完全掉出屏幕下沿（中心低于 -1.5 - 半身高 - 0.2 余量）即判定死亡。
        /// </summary>
        public const float ScreenBottomY = -1.5f;
        public const float FallDeathY = ScreenBottomY - PlayerController.Height * 0.5f - 0.2f;

        /// <summary>
        /// 初版投掷瞄准方案：先找准星正下方最近平台上离准星最近的点作为落点（x 夹在平台内缩 0.3 的范围），
        /// 再从出手点连一条抛物线到该落点。此方案下准星不一定在抛物线上，但落点一定黏在平台范围内 ——
        /// 作为「落点平滑跟随」之外的保守选项保留，默认不启用。
        /// </summary>
        private bool TryResolveLegacyThrow(Vector2 origin, Vector2 cursorWorld, float gravity, out ThrowSolver.Solution sol)
        {
            sol = default(ThrowSolver.Solution);
            float topY, minX, maxX;
            if (!FindPlatformBelow(cursorWorld, out topY, out minX, out maxX)) return false;

            Vector2 landing = new Vector2(Mathf.Clamp(cursorWorld.x, minX, maxX), topY);
            float flight;
            Vector2 v = ThrowSolver.Solve(origin, landing, gravity, out flight);
            sol = new ThrowSolver.Solution
            {
                origin = origin,
                cursor = cursorWorld,
                landing = landing,
                velocity = v,
                gravity = gravity,
                cursorTime = flight,
                flightTime = flight,
                cursorOnArc = Mathf.Abs(cursorWorld.x - landing.x) < 0.03f && Mathf.Abs(cursorWorld.y - landing.y) < 0.08f,
                onGround = true
            };
            return true;
        }

        /// <summary>找「准星下方（含准星正落在其板面范围内）最近的可站立平台」，输出顶面高度与落点水平范围。</summary>
        private bool FindPlatformBelow(Vector2 cursorWorld, out float topY, out float minX, out float maxX)
        {
            const float inset = 0.3f;
            const float belowTolerance = 0.08f;

            bool found = false;
            float bestScore = float.MaxValue;
            topY = cursorWorld.y;
            minX = maxX = cursorWorld.x;

            for (int i = 0; i < GroundMarker.All.Count; i++)
            {
                GroundMarker g = GroundMarker.All[i];
                if (g == null) continue;
                Collider2D col = g.SurfaceCollider;
                if (col == null || !col.enabled || col.isTrigger) continue;

                Bounds b = col.bounds;
                float top = b.max.y;

                bool below = top <= cursorWorld.y + belowTolerance;
                bool insideSlab = cursorWorld.y < top && cursorWorld.y >= b.min.y - 0.05f &&
                                  cursorWorld.x >= b.min.x && cursorWorld.x <= b.max.x;
                if (!below && !insideSlab) continue;

                float lo = b.min.x + inset;
                float hi = b.max.x - inset;
                if (hi < lo) { lo = hi = b.center.x; }

                float x = Mathf.Clamp(cursorWorld.x, lo, hi);
                Vector2 candidate = new Vector2(x, top);
                float score = Vector2.Distance(cursorWorld, candidate);
                if (score < bestScore)
                {
                    bestScore = score;
                    topY = top;
                    minX = lo;
                    maxX = hi;
                    found = true;
                }
            }

            if (found && Def != null)
            {
                minX = Mathf.Clamp(minX, 0.2f, Def.width - 0.2f);
                maxX = Mathf.Clamp(maxX, 0.2f, Def.width - 0.2f);
                if (maxX < minX) { float mid = (minX + maxX) * 0.5f; minX = maxX = mid; }
                topY = Mathf.Clamp(topY, -1f, Def.height);
            }
            return found;
        }

        /// <summary>
        /// 投掷解算：抛物线从出手点出发，精确穿过鼠标准星（准星在下降段），然后继续下落，
        /// 沿轨迹找「第一个从上方碰到的平台顶面」作为落点 —— 落点完全由轨迹与地形决定：
        /// - 不再把落点夹回平台边缘：准星移动时落点平滑跟随；
        /// - 准星在缺口 / 平台边缘外侧时，轨迹越过平台掉进缺口，飞出关卡后 onGround=false（投掷物/法术瓶回收，不结算）。
        /// 预览（AimGuide）、炸药（PlayerShooter）、投掷法术（SpellCaster）共用此方法，保证所见即所得。
        /// </summary>
        public ThrowSolver.Solution ResolveThrow(Vector2 origin, Vector2 cursorWorld, float gravity)
        {
            // v5.6：轨迹解算保持原样，返回前统一按 ThrowSolver.FlightSpeedMul 加速（轨迹 / 落点不变，飞行时间缩短）
            return ThrowSolver.ApplyFlightSpeed(ResolveThrowRaw(origin, cursorWorld, gravity));
        }

        private ThrowSolver.Solution ResolveThrowRaw(Vector2 origin, Vector2 cursorWorld, float gravity)
        {
            gravity = Mathf.Max(0.1f, gravity);

            // 可选：初版「落点 = 准星正下方最近平台上离准星最近的点」方案（不替换现有方案，仅作为选项）
            if (ThrowSolver.AimMode == ThrowAimMode.LegacyNearestPlatform)
            {
                ThrowSolver.Solution legacy;
                if (TryResolveLegacyThrow(origin, cursorWorld, gravity, out legacy)) return legacy;
                return ThrowSolver.DirectRaw(origin, cursorWorld, gravity);
            }

            float tC;
            Vector2 v = ThrowSolver.SolveThroughCursor(origin, cursorWorld, gravity, out tC);

            ThrowSolver.Solution sol = new ThrowSolver.Solution
            {
                origin = origin,
                cursor = cursorWorld,
                landing = cursorWorld,
                velocity = v,
                gravity = gravity,
                cursorTime = tC,
                flightTime = tC,
                cursorOnArc = true,
                onGround = false
            };

            const float step = 0.012f;     // 轨迹采样步长（秒）：足够细，落点精度约 0.01 格
            const float maxTime = 4.5f;    // 超过这个时间仍未落地视为掉出

            float deathY = OffPlatformDeathY;
            Vector2 prev = origin;
            float prevT = 0f;
            Vector2 lastP = origin;
            float lastT = 0f;

            for (float t = step; t <= maxTime; t += step)
            {
                Vector2 p = ThrowSolver.PositionAt(origin, v, gravity, t);
                Vector2 vel = ThrowSolver.VelocityAt(v, gravity, t);

                // 只在下降段检测「从上方越过平台顶面」：上升段穿过平台不算落地
                if (vel.y < 0f)
                {
                    for (int i = 0; i < GroundMarker.All.Count; i++)
                    {
                        GroundMarker g = GroundMarker.All[i];
                        if (g == null) continue;
                        Collider2D col = g.SurfaceCollider;
                        if (col == null || !col.enabled || col.isTrigger) continue;

                        Bounds b = col.bounds;
                        float top = b.max.y;
                        if (prev.y >= top - 0.06f && p.y <= top + 0.01f)
                        {
                            // 解析求「轨迹越过平台顶面高度」的精确时刻（线性插值会有厘米级误差）
                            float tHit = ThrowSolver.TimeToHeight(origin, v, gravity, top, prevT);
                            Vector2 hit = ThrowSolver.PositionAt(origin, v, gravity, tHit);
                            if (hit.x >= b.min.x - 0.02f && hit.x <= b.max.x + 0.02f)
                            {
                                sol.landing = new Vector2(Mathf.Clamp(hit.x, b.min.x, b.max.x), top);
                                sol.flightTime = tHit;
                                sol.cursorOnArc = sol.cursorTime <= tHit + 0.001f;   // 准星在落点之前才在可视弧线上
                                sol.onGround = true;
                                return sol;
                            }
                        }
                    }
                }

                lastP = p;
                lastT = t;

                // 掉出平台（低于死亡高度）：判定为死亡，落点记在轨迹终点，onGround = false
                if (p.y < deathY)
                {
                    sol.landing = p;
                    sol.flightTime = t;
                    sol.cursorOnArc = sol.cursorTime <= t + 0.001f;
                    sol.onGround = false;
                    return sol;
                }

                prev = p;
                prevT = t;
            }

            sol.landing = lastP;
            sol.flightTime = lastT;
            sol.cursorOnArc = sol.cursorTime <= lastT + 0.001f;
            sol.onGround = false;
            return sol;
        }

        /// <summary>
        /// 找 (x, fromY) 正下方最近的可站立表面，返回它的顶面高度。
        /// 磐岩法术用它把岩土山吸附到地面 / 平台上（只认当前还存在的平台，被打碎的高台不会被吸上去）。
        /// </summary>
        public bool TryFindGroundTopBelow(float x, float fromY, out float topY)
        {
            topY = 0f;
            RaycastHit2D[] hits = Physics2D.RaycastAll(new Vector2(x, fromY), Vector2.down, 80f);
            float best = float.NegativeInfinity;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider2D c = hits[i].collider;
                if (c == null || c.isTrigger) continue;
                if (c.GetComponent<GroundMarker>() == null) continue;
                float top = c.bounds.max.y;
                if (top > best)
                {
                    best = top;
                }
            }
            if (best > float.NegativeInfinity)
            {
                topY = best;
                return true;
            }
            return false;
        }
    }
}
