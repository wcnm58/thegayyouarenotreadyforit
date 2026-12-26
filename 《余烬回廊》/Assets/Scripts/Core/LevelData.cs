using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    public enum LevelType
    {
        Advance, // 推进型：清版后走到终点
        Defend,  // 防守型：守满时间
        Climb    // 首领战：横向竞技场，击败 Boss（枚举名沿用旧名）
    }

    /// <summary>平台 / 地面的静态描述。x,y 是中心点，width,height 是尺寸。</summary>
    public class PlatformSpec
    {
        public float x, y, width, height;
        public bool oneWay;     // 薄平台：单向（可从下方跳穿）
        public bool breakable;  // 可破坏高台（被击中 3 次坍塌，站上去俯射有高台增益）
        public bool lowWall;    // 矮墙 / 掩体（v4.8，v4.9 调整）：实心、半高、可站立；只挡敌方子弹（玩家子弹穿过），可被近战怪拆掉

        /// <summary>普通单向薄平台：topY 是顶面高度。</summary>
        public static PlatformSpec Thin(float centerX, float topY, float width)
        {
            return new PlatformSpec { x = centerX, y = topY - 0.25f, width = width, height = 0.5f, oneWay = true };
        }

        /// <summary>可破坏高台（单向）：3 次命中后坍塌，玩家站上去向下射击有加成。</summary>
        public static PlatformSpec High(float centerX, float topY, float width)
        {
            return new PlatformSpec { x = centerX, y = topY - 0.25f, width = width, height = 0.5f, oneWay = true, breakable = true };
        }

        /// <summary>实心地面：从 topY 向下延伸 thickness。</summary>
        public static PlatformSpec Ground(float left, float right, float topY = 0f, float thickness = 20f)
        {
            return new PlatformSpec
            {
                x = (left + right) * 0.5f,
                y = topY - thickness * 0.5f,
                width = right - left,
                height = thickness
            };
        }

        /// <summary>矮墙 / 掩体（v4.8，v4.9 调整）：坐在地面上的半高实心块，顶面 topY、宽 width；只挡敌方子弹，可被近战怪拆掉。</summary>
        public static PlatformSpec LowWall(float centerX, float topY, float width)
        {
            return new PlatformSpec
            {
                x = centerX,
                y = topY * 0.5f,
                width = width,
                height = topY,
                lowWall = true
            };
        }
    }

    /// <summary>可击落吊石（v4.8）：x 为横坐标，topY 为悬挂高度（中心点 y）。</summary>
    public class DropRockSpec
    {
        public float x;
        public float topY;
    }

    /// <summary>主题地形种类（v5.0）：每个推进关每种地形最多出现 1 次，三个战区各分到不同的组合。</summary>
    public enum TerrainKind
    {
        Thin,      // 单向薄平台（高 2.3）
        High,      // 可破坏高台（高 4.3）
        Wall,      // 矮墙 / 掩体（高 1.4，只挡敌方子弹，可被近战拆掉）
        Rock,      // 可击落吊石
        Hazard,    // 地面危险区（荆棘 / 熔岩 / 虚空裂隙）
        Updraft    // 上升气流（林间风涡 / 热风井 / 虚空升流）
    }

    /// <summary>上升气流区域（v5.0 新地形）：站在区域内被持续托起，可借高度差上平台 / 跨越障碍。</summary>
    public class UpdraftSpec
    {
        public float x;          // 中心 x
        public float width = 2.0f;
        public float height = 5.2f;   // 气流柱高度（从地面 0 到顶）
    }

    /// <summary>地面危险区（v5.0 新地形）：玩家进入持续受伤；敌人进入同样持续掉血（可被击退进去地形杀）。</summary>
    public class HazardSpec
    {
        public float x;          // 中心 x
        public float width = 2.4f;
        public float height = 0.42f;
    }

    /// <summary>
    /// 章节环境主题（v5.0）：背景环境名 + 6 种地形在本章的专属叫法与配色。
    /// 「对应主题只能出现对应地形」：每章地形池由该主题定义（外观、名称不同，机制相同），推进关每关 6 种各 1 个。
    /// </summary>
    public class ChapterEnv
    {
        public string name;          // 背景环境名
        public string subtitle;      // 一句环境说明
        /// <summary>地形在本章的称呼：顺序为 薄平台 / 可破坏高台 / 矮墙 / 吊石 / 危险区 / 上升气流。</summary>
        public string[] terrainNames;
        public Color groundColor, thinColor, highColor, wallColor, rockColor, hazardColor, updraftColor;

        public string TerrainName(TerrainKind kind)
        {
            int i = (int)kind;
            return terrainNames != null && i >= 0 && i < terrainNames.Length ? terrainNames[i] : kind.ToString();
        }
    }

    /// <summary>敌人出生点：x 是横坐标，feetY 是脚底所在高度。</summary>
    public class SpawnSpec
    {
        public EnemyKind kind;
        public float x;
        public float feetY;

        public SpawnSpec(EnemyKind kind, float x, float feetY = 0f)
        {
            this.kind = kind;
            this.x = x;
            this.feetY = feetY;
        }
    }

    /// <summary>推进关的遭遇战区：玩家走到 triggerX 后锁住镜头与前进路线（lockX 为右边界），
    /// 从屏幕右侧分波刷怪；全部清空后才放行。</summary>
    public class ZoneSpec
    {
        public float triggerX;
        public float lockX;
        /// <summary>本战区全部敌人名册：按高峰 / 低谷节奏整波（同时）刷出，刷完并清空后放行。</summary>
        public readonly List<EnemyKind> roster = new List<EnemyKind>();
        public int TotalCount { get { return roster.Count; } }
    }

    public class LevelDef
    {
        public string name;          // 关卡全名（UI / 结算显示）
        public string chapterTitle;  // 章节名，例如「第一章 · 灰烬外庭」
        public int chapter;          // 0..2
        public int stage;            // 0..6（每章 7 关）
        public string typeLabel;     // 推进型 / 防守型 / 首领战
        public string description;   // 关卡说明
        public string lootDesc;      // 主产出说明
        public LevelType type;
        public Color background;

        public float width = 30f;
        public float height = 16f;
        public Vector2 playerStart;  // 玩家脚底位置

        public readonly List<PlatformSpec> platforms = new List<PlatformSpec>();
        public readonly List<SpawnSpec> spawns = new List<SpawnSpec>();
        /// <summary>可击落吊石（v4.8 新地形）：玩家击落后砸击下方敌人。</summary>
        public readonly List<DropRockSpec> dropRocks = new List<DropRockSpec>();
        /// <summary>上升气流区域（v5.0 新地形）。</summary>
        public readonly List<UpdraftSpec> updrafts = new List<UpdraftSpec>();
        /// <summary>地面危险区（v5.0 新地形）。</summary>
        public readonly List<HazardSpec> hazards = new List<HazardSpec>();
        /// <summary>环境主题下标（0..2；-1 = 通用 / 挑战模式）。</summary>
        public int envIndex = 0;
        /// <summary>关卡开场提示（v4.8 教学用；空字符串 = 不显示）。</summary>
        public string introHint = "";
        /// <summary>推进关的遭遇战区（防守 / 首领关为空）；spawns 为全部战区敌人的总数记录。</summary>
        public readonly List<ZoneSpec> zones = new List<ZoneSpec>();

        // 难度缩放（v5.2：逐关曲线，见 LevelDatabase.LevelEnemyHpMul / LevelEnemyDmgMul；1 = 初始值）
        public float enemyHpMul = 1f;
        public float enemyDmgMul = 1f;
        /// <summary>首领本体血量倍率（v5.2 与杂兵分离：首领关的 enemyHpMul 只作用于召唤物 / 分身以外的杂兵，首领本体用本字段）。</summary>
        public float bossHpMul = 1f;
        /// <summary>首领本体伤害倍率（与 enemyDmgMul 分离，首领本体用本字段）。</summary>
        public float bossDmgMul = 1f;

        // 推进型：到达 finishX 即通关
        public float finishX;

        // 防守型
        public float defendDuration = 150f;
        public int defendMaxAlive = 12;

        // 首领战：Boss 出生点（脚底位置）
        public float bossX;
        public float bossFeetY;

        /// <summary>关卡代号，例如 "1-1" / "3-7"。</summary>
        public string Code { get { return (chapter + 1) + "-" + (stage + 1); } }
        public bool IsBossStage { get { return stage == 6; } }
    }

    /// <summary>
    /// 三章 × 每章七关 = 21 关。
    /// 每章结构：第 1-3 关推进型 → 第 4 关防守型 → 第 5-6 关推进型 → 第 7 关首领战（横向竞技场）。
    /// 关卡设计约束：
    /// - 相邻落脚的垂直落差 ≤ 2.3（玩家单段跳约 2.49）
    /// - 水平空隙 ≤ 3.6（跳 + 空中冲刺轻松通过）
    /// - 攀爬关的必经平台全部不可破坏，避免被打碎后卡死
    /// </summary>
    public static class LevelDatabase
    {
        public const int ChapterCount = 3;
        public const int StagesPerChapter = 7;
        public const int LevelCount = ChapterCount * StagesPerChapter;

        /// <summary>最左 / 最右地面向关卡边界外延伸的宽度（配合边界挡板，杜绝从关卡两端掉出地图）。</summary>
        public const float EdgePad = 6f;

        public static readonly string[] ChapterTitles =
        {
            "第一章 · 灰烬外庭",
            "第二章 · 锻炉深处",
            "第三章 · 余烬之核"
        };

        public static readonly string[] ChapterThemes =
        {
            "破败城堡与郊野",
            "地下工坊与熔岩",
            "虚空与碎裂王座"
        };

        public static readonly string[] BossNames =
        {
            "守门巨像",
            "锻炉之主",
            "裂隙化身"
        };

        /// <summary>
        /// 章节背景环境主题（v5.0）：三名环境名 + 地形称呼 + 配色。
        /// 第一章「暮霭枯林」/ 第二章「熔炉地窟」/ 第三章「裂界王庭」——中世纪法术题材，无现代元素。
        /// 地形机制三章共用，名称与配色按主题变化（同种地形在不同背景下有不同表现形式）。
        /// </summary>
        public static readonly ChapterEnv[] ChapterEnvs =
        {
            new ChapterEnv
            {
                name = "暮霭枯林",
                subtitle = "破败城堡外的枯林、残垣与吊木",
                terrainNames = new[] { "枯枝栈道", "朽木哨台", "残垣断壁", "枯木吊石", "荆棘丛", "林间风涡" },
                groundColor = new Color(0.20f, 0.23f, 0.21f, 1f),
                thinColor = new Color(0.34f, 0.39f, 0.30f, 1f),
                highColor = new Color(0.44f, 0.35f, 0.24f, 1f),
                wallColor = new Color(0.37f, 0.36f, 0.33f, 1f),
                rockColor = new Color(0.43f, 0.37f, 0.27f, 1f),
                hazardColor = new Color(0.36f, 0.47f, 0.20f, 1f),
                updraftColor = new Color(0.66f, 0.80f, 0.62f, 1f)
            },
            new ChapterEnv
            {
                name = "熔炉地窟",
                subtitle = "地底熔炉、铁渣栈桥与熔岩暗河",
                terrainNames = new[] { "铁栅栈桥", "炉台", "铁砧掩体", "熔铁吊桶", "熔岩池", "地热热风井" },
                groundColor = new Color(0.25f, 0.21f, 0.20f, 1f),
                thinColor = new Color(0.42f, 0.29f, 0.22f, 1f),
                highColor = new Color(0.52f, 0.28f, 0.17f, 1f),
                wallColor = new Color(0.33f, 0.29f, 0.29f, 1f),
                rockColor = new Color(0.52f, 0.26f, 0.16f, 1f),
                hazardColor = new Color(0.95f, 0.42f, 0.12f, 1f),
                updraftColor = new Color(0.94f, 0.66f, 0.38f, 1f)
            },
            new ChapterEnv
            {
                name = "裂界王庭",
                subtitle = "虚空裂隙中的碎裂王座与浮空残庭",
                terrainNames = new[] { "浮空石板", "裂纹祭台", "碎碑残柱", "悬空晶石", "虚空裂隙", "虚空升流" },
                groundColor = new Color(0.21f, 0.20f, 0.28f, 1f),
                thinColor = new Color(0.37f, 0.32f, 0.52f, 1f),
                highColor = new Color(0.43f, 0.33f, 0.56f, 1f),
                wallColor = new Color(0.33f, 0.31f, 0.41f, 1f),
                rockColor = new Color(0.56f, 0.44f, 0.75f, 1f),
                hazardColor = new Color(0.50f, 0.24f, 0.78f, 1f),
                updraftColor = new Color(0.74f, 0.62f, 0.96f, 1f)
            }
        };

        public static ChapterEnv EnvOf(int chapter)
        {
            if (chapter < 0 || chapter >= ChapterEnvs.Length) return null;
            return ChapterEnvs[chapter];
        }

        private static readonly Color[] ChapterBackgrounds =
        {
            new Color(0.06f, 0.08f, 0.12f, 1f),
            new Color(0.12f, 0.07f, 0.05f, 1f),
            new Color(0.09f, 0.06f, 0.13f, 1f)
        };

        // ------------------------------------------------------------------
        // v5.2 难度曲线（21 关，下标 = chapter * 7 + stage）
        // ------------------------------------------------------------------
        // 参考玩家首周目流程：初始弓箭 + 火枪均摊升级（武器伤害倍率 1.06 → 1.54，约 3-2 前后满级），
        // 符石 / 天赋增伤不计入（它们是这条曲线之上的缓冲）。逐关血量倍率 ≈ 0.75 ×（该关武器倍率 / 1-1 武器倍率）× 难度溢价，
        // 让怪物成长（单只血量 ×2.05、关卡总耐久 ×3.56）略快于武器成长（×1.45）；每章内都有高峰与低谷（非线性）：
        //   第一章 1-1 最轻 → 1-3 / 1-5 高峰 → 1-6 低谷 → 1-7 首领；
        //   第二章 2-1 回落后爬升 → 2-3 高峰 → 2-4 / 2-5 回落 → 2-6 高峰 → 2-7 首领；
        //   第三章 3-1 回落 → 3-3 高峰 → 3-4 / 3-5 回落 → 3-6 高峰 → 3-7 首领。
        // 测算过程见 BalanceModel 与策划书 11.2（v5.2 难度曲线）。
        public static readonly float[] LevelEnemyHpMul =
        {
            0.75f, 0.85f, 0.97f, 0.93f, 1.05f, 0.98f, 1.05f,   // 第一章（1-7 为首领关杂兵倍率；首领本体用 bossHpMul）
            1.01f, 1.13f, 1.26f, 1.16f, 1.13f, 1.38f, 1.38f,   // 第二章
            1.26f, 1.40f, 1.56f, 1.37f, 1.28f, 1.54f, 1.54f    // 第三章
        };
        public static readonly float[] LevelEnemyDmgMul =
        {
            0.85f, 0.93f, 1.03f, 1.00f, 1.09f, 1.04f, 1.09f,
            1.06f, 1.16f, 1.25f, 1.18f, 1.16f, 1.34f, 1.34f,
            1.25f, 1.36f, 1.47f, 1.34f, 1.27f, 1.46f, 1.46f
        };
        /// <summary>
        /// 推进关三个战区的名册数量（v5.2 逐关指定；非推进关为 null）。
        /// 第一章从 1-1 的 34 只（11 / 11 / 12）起步，逐关起伏：1-5 为本章高峰 44 只，1-6 回落至 39 只；
        /// 第二章 41 → 45 → 49 → 45 → 52；第三章 49 → 53 → 57 → 52 → 59。
        /// </summary>
        private static readonly int[][] AdvanceZoneCounts =
        {
            new[] { 11, 11, 12 }, new[] { 12, 13, 13 }, new[] { 13, 14, 15 }, null, new[] { 14, 15, 15 }, new[] { 12, 13, 14 }, null,
            new[] { 12, 14, 15 }, new[] { 13, 15, 17 }, new[] { 14, 16, 19 }, null, new[] { 13, 15, 17 }, new[] { 15, 17, 20 }, null,
            new[] { 14, 16, 19 }, new[] { 15, 17, 21 }, new[] { 16, 19, 22 }, null, new[] { 15, 17, 20 }, new[] { 17, 20, 22 }, null
        };

        /// <summary>第 chapter 章第 stage 关的杂兵血量倍率（v5.2 逐关曲线）。</summary>
        public static float EnemyHpMulOf(int chapter, int stage) { return LevelEnemyHpMul[IndexOf(chapter, stage)]; }
        /// <summary>第 chapter 章第 stage 关的杂兵伤害倍率（v5.2 逐关曲线）。</summary>
        public static float EnemyDmgMulOf(int chapter, int stage) { return LevelEnemyDmgMul[IndexOf(chapter, stage)]; }
        /// <summary>推进关三个战区的名册数量（非推进关返回 null）。</summary>
        public static int[] AdvanceZoneCountsOf(int chapter, int stage) { return AdvanceZoneCounts[IndexOf(chapter, stage)]; }

        public static readonly LevelDef[] Levels = BuildLevels();

        /// <summary>章节（0..2）第 stage（0..6）关在 Levels 里的下标。</summary>
        public static int IndexOf(int chapter, int stage)
        {
            return chapter * StagesPerChapter + stage;
        }

        private static LevelDef[] BuildLevels()
        {
            List<LevelDef> list = new List<LevelDef>(LevelCount);
            for (int ch = 0; ch < ChapterCount; ch++)
            {
                for (int st = 0; st < StagesPerChapter; st++)
                {
                    LevelDef d;
                    if (ch == 0 && st == 0) d = BuildLevel0();          // 保留第一关原始布局
                    else if (st == 3) d = BuildDefend(ch);
                    else if (st == 6) d = BuildClimb(ch);
                    else d = BuildAdvance(ch, st);

                    d.chapter = ch;
                    d.stage = st;
                    d.envIndex = ch;
                    d.chapterTitle = ChapterTitles[ch];
                    list.Add(d);
                }
            }
            return list.ToArray();
        }

        private static float Rand(System.Random rng, float min, float max)
        {
            return min + (float)rng.NextDouble() * (max - min);
        }

        private static string TypeLabelOf(int stage)
        {
            if (stage == 3) return "防守型";
            if (stage == 6) return "首领战";
            return "推进型";
        }

        private static string LootOf(int chapter)
        {
            if (chapter == 0) return "强化石（主产出）";
            if (chapter == 1) return "符文 / 强化石";
            return "稀有强化石 + 符文";
        }

        // ------------------------------------------------------------------
        // 第一章 第 1 关 灰烬外庭 —— 推进型（原始布局，测试与手感基线）
        // ------------------------------------------------------------------
        private static LevelDef BuildLevel0()
        {
            LevelDef d = new LevelDef
            {
                name = "灰烬外庭 · 1-1",
                typeLabel = "推进型",
                description = "向右推进到终点，熟悉射击、跳跃与高台",
                lootDesc = "强化石（主产出）",
                type = LevelType.Advance,
                background = ChapterBackgrounds[0],
                width = 74f,
                height = 18f,
                playerStart = new Vector2(2f, 0f),
                finishX = 72.5f,
                enemyHpMul = EnemyHpMulOf(0, 0),
                enemyDmgMul = EnemyDmgMulOf(0, 0),
                introHint = "站上平台朝下射击有高地优势（+15% 伤害）；可破坏高台更强（+25% 且装填更快）并能挡下敌方子弹；上升气流会托起你，荆棘丛会持续伤人。"
            };

            // 地面分段 + 缺口（最左 / 最右两段向关卡边界外延伸，配合边界挡板不会掉出地图）；
            // v5.0：保留前两道教学缺口 22–25.5 / 46–49.5，第三战区再补一道缺口 62.4–65.8
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, 22f));
            d.platforms.Add(PlatformSpec.Ground(25.5f, 46f));
            d.platforms.Add(PlatformSpec.Ground(49.5f, 62.4f));
            d.platforms.Add(PlatformSpec.Ground(65.8f, 74f + edgePad));

            // v5.0：暮霭枯林主题 6 种地形各 1 个（整关不重复），三个战区各分到一组不同地形
            // 战区 1：枯枝栈道（薄平台 12，顶 2.4）+ 朽木哨台（可破坏高台 18.5，顶 4.4）
            d.platforms.Add(PlatformSpec.Thin(12f, 2.4f, 5f));
            d.platforms.Add(PlatformSpec.High(18.5f, 4.4f, 4f));
            // 战区 2：枯木吊石（33）+ 残垣断壁（矮墙 38）
            d.dropRocks.Add(new DropRockSpec { x = 33f, topY = 4.7f });
            d.platforms.Add(PlatformSpec.LowWall(38f, 1.4f, 2.2f));
            // 战区 3：荆棘丛（危险区 54）+ 林间风涡（上升气流 59）
            d.hazards.Add(new HazardSpec { x = 54f, width = 2.4f });
            d.updrafts.Add(new UpdraftSpec { x = 59f, width = 2.0f, height = 5.2f });

            // 3 个遭遇战区（每个战区 2 波，从屏幕右侧进场；清空后放行），共 46 只
            BuildAdvanceZones(d, 0, 0, new System.Random(101));

            return d;
        }

        /// <summary>
        /// 推进关的遭遇战区：3 个战区，每个战区一份固定名册（v5.2：每关数量由 LevelDatabase.AdvanceZoneCounts 逐关指定，
        /// 1-1 为 11 / 11 / 12 共 34 只，后续关卡在 38–59 只之间起伏）。
        /// 不再按固定波次刷怪：由 LevelManager 按高峰 / 低谷节奏「整波同时刷出」，刷完并全部击杀后放行。
        /// 最后一区名册末尾 6 只是压力波（3 盾兵 + 3 冲锋兵）。全部敌人同时写入 def.spawns 作为总数记录。
        /// </summary>
        private static void BuildAdvanceZones(LevelDef d, int ch, int st, System.Random rng)
        {
            const int zoneCount = 3;
            float firstTrigger = d.playerStart.x + 3f;
            float lastLock = d.finishX - 4f;
            float zoneW = (lastLock - firstTrigger) / zoneCount;
            int[] zoneTotals = AdvanceZoneCountsOf(ch, st);

            // 第一章盾兵占比随关卡递进（v5.2：1-1 只有约 8% 盾兵，避免新手用初始枪械被正减伤卡住；1-2 约 14%，1-3 起 22%）
            float earlyShield = ch == 0 ? (st == 0 ? 0.08f : (st == 1 ? 0.14f : 0.22f)) : 0.22f;

            for (int z = 0; z < zoneCount; z++)
            {
                ZoneSpec zone = new ZoneSpec();
                zone.triggerX = z == 0 ? firstTrigger : d.zones[z - 1].lockX + 1.5f;
                zone.lockX = z == zoneCount - 1 ? lastLock : firstTrigger + zoneW * (z + 1);

                int count = zoneTotals[z];
                for (int i = 0; i < count; i++)
                {
                    double r = rng.NextDouble();
                    EnemyKind kind;
                    if (ch >= 2)
                    {
                        // 第三章：冲锋兵 / 射手 / 飞行怪 / 飞行自爆兵 / 盾兵混编（v5.5：飞行怪约 24%（原 16%）、自爆兵约 10%）
                        kind = r < 0.32 ? EnemyKind.Rusher
                             : (r < 0.54 ? EnemyKind.Shooter
                             : (r < 0.78 ? EnemyKind.Flyer
                             : (r < 0.88 ? EnemyKind.Bomber : EnemyKind.Shield)));
                    }
                    else if (ch == 1)
                    {
                        // 第二章：冲锋兵 / 射手 / 飞行怪 / 盾兵混编（v5.5：飞行怪约 24%（原 18%）；不出现飞行自爆兵）
                        kind = r < 0.36 ? EnemyKind.Rusher
                             : (r < 0.62 ? EnemyKind.Shooter
                             : (r < 0.86 ? EnemyKind.Flyer : EnemyKind.Shield));
                    }
                    else
                    {
                        // 第一章暂不出现飞行怪 / 自爆兵：只有冲锋兵 / 射手 / 盾兵；盾兵占比按关卡递进
                        kind = r < 0.44 ? EnemyKind.Rusher
                             : (r < 1.0 - earlyShield ? EnemyKind.Shooter : EnemyKind.Shield);
                    }
                    if (z == zoneCount - 1 && i >= count - 6)
                    {
                        // 末尾压力波：3 盾兵 + 3 冲锋兵
                        int k = i - (count - 6);
                        kind = k < 3 ? EnemyKind.Shield : EnemyKind.Rusher;
                    }
                    zone.roster.Add(kind);
                    d.spawns.Add(new SpawnSpec(kind, 0f, 0f));
                }
                d.zones.Add(zone);
            }
        }

        /// <summary>把一种主题地形摆到指定横坐标（v5.0：每种地形每关最多出现一次）。</summary>
        private static void PlaceThemeTerrain(LevelDef d, TerrainKind kind, float x)
        {
            switch (kind)
            {
                case TerrainKind.Thin:
                    d.platforms.Add(PlatformSpec.Thin(x, 2.3f, 5.0f));
                    break;
                case TerrainKind.High:
                    d.platforms.Add(PlatformSpec.High(x, 4.3f, 3.8f));
                    break;
                case TerrainKind.Wall:
                    d.platforms.Add(PlatformSpec.LowWall(x, 1.4f, 2.2f));
                    break;
                case TerrainKind.Rock:
                    d.dropRocks.Add(new DropRockSpec { x = x, topY = 4.7f });
                    break;
                case TerrainKind.Hazard:
                    d.hazards.Add(new HazardSpec { x = x, width = 2.4f });
                    break;
                case TerrainKind.Updraft:
                    d.updrafts.Add(new UpdraftSpec { x = x, width = 2.0f, height = 5.2f });
                    break;
            }
        }

        // ------------------------------------------------------------------
        // 推进型：按章节 / 关卡种子生成（地面分段 + 章节主题 6 种地形 + 遭遇战区）
        // ------------------------------------------------------------------
        private static LevelDef BuildAdvance(int ch, int st)
        {
            int seed = ch * 977 + st * 131 + 17;
            System.Random rng = new System.Random(seed);

            float width = 84f + st * 4f + ch * 5f;
            LevelDef d = new LevelDef
            {
                name = ChapterTitles[ch].Substring(ChapterTitles[ch].IndexOf('·') + 1).Trim() + " · " + (ch + 1) + "-" + (st + 1),
                typeLabel = "推进型",
                type = LevelType.Advance,
                lootDesc = LootOf(ch),
                background = ChapterBackgrounds[ch],
                width = width,
                height = 18f,
                playerStart = new Vector2(2f, 0f),
                finishX = width - 1.5f,
                enemyHpMul = EnemyHpMulOf(ch, st),
                enemyDmgMul = EnemyDmgMulOf(ch, st)
            };

            string[] descPool =
            {
                "穿过断裂回廊，注意平台高处的远程敌人",
                "敌人更密集，试着用高台俯射打开局面",
                "缺口更宽，用跳跃与空中冲刺连续通过",
                "盾兵出没：冲刺绕后，或直接用法术破防",
                "保持移动，别被射手封住前进路线"
            };
            d.description = descPool[(ch + st) % descPool.Length];

            // 3 个遭遇战区：名册数量按 v5.2 难度曲线逐关指定（AdvanceZoneCounts），从屏幕右侧进场，清空后放行
            // v5.0：按章节主题地形池布置地形——每关 6 种地形各 1 个（整关不重复），按关卡种子打乱后
            // 3 个战区各分 2 种不同地形（每个战区组合都不同），外加每个战区 1 道地面缺口
            BuildAdvanceZones(d, ch, st, rng);

            TerrainKind[] pool = { TerrainKind.Thin, TerrainKind.High, TerrainKind.Wall, TerrainKind.Rock, TerrainKind.Hazard, TerrainKind.Updraft };
            for (int i = pool.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                TerrainKind tmp = pool[i]; pool[i] = pool[j]; pool[j] = tmp;
            }

            const float gapWidth = 3.4f;
            float cursor = -EdgePad;   // 当前地面段左端（第一段向关卡左边界外延伸）
            for (int z = 0; z < d.zones.Count; z++)
            {
                ZoneSpec zone = d.zones[z];
                float zoneW = zone.lockX - zone.triggerX;
                // 缺口放在战区右侧（敌人从右进场后要跨过它）：地面段到 gapStart 结束，gapEnd 之后开始下一段
                float gapStart = zone.triggerX + zoneW * 0.68f;
                float gapEnd = gapStart + gapWidth;
                d.platforms.Add(PlatformSpec.Ground(cursor, gapStart));

                // 战区地形：缺口左侧两个槽位（每个战区 2 种不同地形）
                float slotA = zone.triggerX + zoneW * 0.24f;
                float slotB = zone.triggerX + zoneW * 0.49f;
                PlaceThemeTerrain(d, pool[z * 2], slotA);
                PlaceThemeTerrain(d, pool[z * 2 + 1], slotB);

                cursor = gapEnd;
            }
            // 最后一段地面：从最后一个战区缺口之后一直延伸到关卡右边界外
            d.platforms.Add(PlatformSpec.Ground(cursor, width + EdgePad));

            return d;
        }

        // ------------------------------------------------------------------
        // 防守型（每章第 4 关）：封闭竞技场守满时间，v5.5 起敌人从玩家左右两侧涌入
        // ------------------------------------------------------------------
        private static LevelDef BuildDefend(int ch)
        {
            LevelDef d = new LevelDef
            {
                name = ChapterTitles[ch].Substring(ChapterTitles[ch].IndexOf('·') + 1).Trim() + " · " + (ch + 1) + "-4",
                typeLabel = "防守型",
                description = "在封闭竞技场里守住 " + Mathf.RoundToInt(150f + ch * 15f) + " 秒，敌人从左右两侧涌入",
                lootDesc = LootOf(ch),
                type = LevelType.Defend,
                background = ChapterBackgrounds[ch],
                width = 26f,
                height = 16f,
                playerStart = new Vector2(13f, 0f),
                defendDuration = 150f + ch * 15f,
                defendMaxAlive = 12 + ch,
                enemyHpMul = EnemyHpMulOf(ch, 3),
                enemyDmgMul = EnemyDmgMulOf(ch, 3)
            };

            // 地面向关卡左右边界外延伸（与首领关一致），配合边界挡板（LevelManager.BuildBoundaryWalls），
            // 任何角色都不会从地面边缘掉出平台
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, 26f + edgePad));
            // v5.0：本章主题 6 种地形各 1 个（去掉重复的薄平台）
            d.platforms.Add(PlatformSpec.Thin(6f, 2.2f, 4.8f));
            d.platforms.Add(PlatformSpec.High(13f, 4.0f, 4.2f));
            d.platforms.Add(PlatformSpec.LowWall(19f, 1.4f, 2.2f));
            d.dropRocks.Add(new DropRockSpec { x = 24f, topY = 4.8f });
            d.hazards.Add(new HazardSpec { x = 10f, width = 2.2f });
            d.updrafts.Add(new UpdraftSpec { x = 16f, width = 2.0f, height = 4.8f });
            return d;
        }

        // ------------------------------------------------------------------
        // ------------------------------------------------------------------
        // ------------------------------------------------------------------
        // 挑战模式竞技场：封闭房间，敌人只从右侧刷新（高分 / 生存共用）
        // ------------------------------------------------------------------
        public static LevelDef CreateChallengeArena(string title, float duration, int maxAlive)
        {
            LevelDef d = new LevelDef
            {
                name = title,
                chapterTitle = "挑战模式",
                chapter = 1,
                stage = 0,
                typeLabel = "挑战",
                description = "封闭竞技场：敌人只从右侧持续涌入",
                lootDesc = "挑战记录",
                type = LevelType.Defend,
                background = new Color(0.12f, 0.07f, 0.05f, 1f),
                width = 26f,
                height = 16f,
                playerStart = new Vector2(13f, 0f),
                defendDuration = duration,
                defendMaxAlive = maxAlive,
                enemyHpMul = 1f,
                enemyDmgMul = 1f,
                envIndex = -1   // 挑战模式无章节环境主题，使用通用配色
            };

            // 挑战竞技场与防守关同样：地面向边界外延伸 + 边界挡板，不会有能掉出去的地面边缘
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, 26f + edgePad));
            // v5.0：每种地形最多 1 个（去掉重复的薄平台，不再放置章节专属的危险区 / 气流）
            d.platforms.Add(PlatformSpec.Thin(5f, 2.2f, 4.8f));
            d.platforms.Add(PlatformSpec.High(13f, 4.0f, 4.2f));
            d.platforms.Add(PlatformSpec.LowWall(18f, 1.4f, 2.2f));
            d.dropRocks.Add(new DropRockSpec { x = 24f, topY = 4.8f });
            return d;
        }

        // ------------------------------------------------------------------
        // 首领战（每章第 7 关）：横向展开的竞技场（与推进关一致，不再垂直攀爬），
        // 只放首领本体，不预置任何小怪——小怪全部由首领召唤；首领带多重血条 / 召唤 / 分身 / 蓄力冲击波
        // ------------------------------------------------------------------
        private static LevelDef BuildClimb(int ch)
        {
            const float levelWidth = 46f;
            LevelDef d = new LevelDef
            {
                name = ChapterTitles[ch].Substring(ChapterTitles[ch].IndexOf('·') + 1).Trim() + " · " + (ch + 1) + "-7",
                typeLabel = "首领战",
                description = "横向前进，击败首领「" + BossNames[ch] + "」：多重血条、召唤爪牙、召唤分身（本体不可选中）、蓄力冲击波",
                lootDesc = LootOf(ch),
                type = LevelType.Climb,
                background = ChapterBackgrounds[ch],
                width = levelWidth,
                height = 16f,
                playerStart = new Vector2(3f, 0f),
                bossX = 38f,
                bossFeetY = 0f,
                // v5.2：首领本体倍率保持不变（单条 1060 × 1.00 / 1.14 / 1.28，与图鉴一致）；
                // enemyHpMul / enemyDmgMul 只作用于首领召唤的杂兵（逐关曲线，接近相邻关卡）。
                bossHpMul = 1f + 0.14f * ch,
                bossDmgMul = 1f + 0.10f * ch,
                enemyHpMul = EnemyHpMulOf(ch, 6),
                enemyDmgMul = EnemyDmgMulOf(ch, 6)
            };

            // 首领关：最下层地面向关卡左右边界外延伸（全覆盖），关卡边界处另有不可见挡板
            // （见 LevelManager.BuildBoundaryWalls），任何角色都走不到会掉下去的边缘
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, levelWidth + edgePad));

            // v5.0：本章主题地形各 1 个（不再重复 6 块薄平台）；不放可破坏高台 / 矮墙 / 危险区，避免挡首领走位、被打碎或额外掉血
            d.platforms.Add(PlatformSpec.Thin(16f, 2.4f, 6f));
            d.dropRocks.Add(new DropRockSpec { x = 24f, topY = 5.4f });
            d.updrafts.Add(new UpdraftSpec { x = 9f, width = 2.2f, height = 5.4f });

            // 首领关不预置小怪：d.spawns 保持为空，小怪全部由首领在战斗中召唤
            return d;
        }
    }
}
