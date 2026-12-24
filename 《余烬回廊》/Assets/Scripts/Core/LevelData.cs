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
        /// <summary>关卡开场提示（v4.8 教学用；空字符串 = 不显示）。</summary>
        public string introHint = "";
        /// <summary>推进关的遭遇战区（防守 / 首领关为空）；spawns 为全部战区敌人的总数记录。</summary>
        public readonly List<ZoneSpec> zones = new List<ZoneSpec>();

        // 难度缩放（按章节 / 关卡递增；1 = 初始值）
        public float enemyHpMul = 1f;
        public float enemyDmgMul = 1f;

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

        private static readonly Color[] ChapterBackgrounds =
        {
            new Color(0.06f, 0.08f, 0.12f, 1f),
            new Color(0.12f, 0.07f, 0.05f, 1f),
            new Color(0.09f, 0.06f, 0.13f, 1f)
        };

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
                enemyHpMul = 1f,
                enemyDmgMul = 1f,
                introHint = "站上平台朝下射击可获得高地优势（+15% 伤害）；可破坏高台更强（+25% 且装填更快）并能挡下敌方子弹。"
            };

            // 地面分成三段，中间两道 3.5 宽的缺口（跳一下就过）；
            // 最左 / 最右两段向关卡边界外延伸（v4.6），配合边界挡板（LevelManager.BuildBoundaryWalls），
            // 玩家不会因为太靠左或太靠右走出地面掉下去
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, 22f));
            d.platforms.Add(PlatformSpec.Ground(25.5f, 46f));
            d.platforms.Add(PlatformSpec.Ground(49.5f, 74f + edgePad));

            // 薄平台与可破坏高台
            d.platforms.Add(PlatformSpec.Thin(12f, 2.4f, 5f));
            d.platforms.Add(PlatformSpec.High(18.5f, 4.4f, 4f));

            d.platforms.Add(PlatformSpec.Thin(30f, 2.2f, 5f));
            d.platforms.Add(PlatformSpec.High(35f, 4.4f, 4f));
            d.platforms.Add(PlatformSpec.Thin(40.5f, 2.2f, 5f));

            d.platforms.Add(PlatformSpec.Thin(54f, 2.4f, 5.5f));
            d.platforms.Add(PlatformSpec.High(61.5f, 4.4f, 4f));
            d.platforms.Add(PlatformSpec.Thin(67.5f, 2.3f, 5f));

            // 3 个遭遇战区（每个战区 2 波，从屏幕右侧进场；清空后放行），共 46 只
            BuildAdvanceZones(d, 0, 0, new System.Random(101));

            return d;
        }

        /// <summary>
        /// 推进关的遭遇战区：3 个战区，每个战区一份固定名册（13 / 15 / 18 只，章节越高越多）。
        /// 不再按固定波次刷怪：由 LevelManager 按高峰 / 低谷节奏「整波同时刷出」，刷完并全部击杀后放行。
        /// 最后一区名册末尾 6 只是压力波（3 盾兵 + 3 冲锋兵）。全部敌人同时写入 def.spawns 作为总数记录。
        /// </summary>
        private static void BuildAdvanceZones(LevelDef d, int ch, int st, System.Random rng)
        {
            const int zoneCount = 3;
            float firstTrigger = d.playerStart.x + 3f;
            float lastLock = d.finishX - 4f;
            float zoneW = (lastLock - firstTrigger) / zoneCount;
            int[] zoneTotals = { 13, 15, 18 };   // 与旧 2 波合计一致

            for (int z = 0; z < zoneCount; z++)
            {
                ZoneSpec zone = new ZoneSpec();
                zone.triggerX = z == 0 ? firstTrigger : d.zones[z - 1].lockX + 1.5f;
                zone.lockX = z == zoneCount - 1 ? lastLock : firstTrigger + zoneW * (z + 1);

                int count = zoneTotals[z] + ch * 2;
                for (int i = 0; i < count; i++)
                {
                    double r = rng.NextDouble();
                    EnemyKind kind;
                    if (ch >= 2)
                    {
                        // 第三章：冲锋兵 / 射手 / 飞行怪 / 飞行自爆兵 / 盾兵混编（飞行怪约 16%、自爆兵约 10%）
                        kind = r < 0.36 ? EnemyKind.Rusher
                             : (r < 0.62 ? EnemyKind.Shooter
                             : (r < 0.78 ? EnemyKind.Flyer
                             : (r < 0.88 ? EnemyKind.Bomber : EnemyKind.Shield)));
                    }
                    else if (ch == 1)
                    {
                        // 第二章：冲锋兵 / 射手 / 飞行怪 / 盾兵混编（飞行怪约 18%；不出现飞行自爆兵）
                        kind = r < 0.40 ? EnemyKind.Rusher
                             : (r < 0.68 ? EnemyKind.Shooter
                             : (r < 0.86 ? EnemyKind.Flyer : EnemyKind.Shield));
                    }
                    else
                    {
                        // 第一章暂不出现飞行怪 / 自爆兵：只有冲锋兵 / 射手 / 盾兵
                        kind = r < 0.44 ? EnemyKind.Rusher
                             : (r < 0.78 ? EnemyKind.Shooter : EnemyKind.Shield);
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

        // ------------------------------------------------------------------
        // 推进型：按章节 / 关卡种子生成（地面分段 + 薄平台 + 高台 + 遭遇战区）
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
                enemyHpMul = 1f + 0.15f * ch + 0.04f * st,
                enemyDmgMul = 1f + 0.08f * ch + 0.02f * st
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

            // 3 个遭遇战区：每个战区 2 波、从屏幕右侧进场，清空后放行；章节越高每波多 1 只
            // v4.8：先算战区，再按战区布置地形——每个战区固定包含：
            //   1 个矮墙掩体（只挡敌方子弹，可被近战怪拆掉）+ 1 块薄平台 + 1 块可破坏高台 + 1 个可击落吊石 + 1 道地面缺口（危险区）
            BuildAdvanceZones(d, ch, st, rng);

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

                // 战区战术地形（全部在缺口左侧的连续地面上，位置固定、不再随机偏移）
                float coverX = zone.triggerX + zoneW * 0.16f;
                float thinX = zone.triggerX + zoneW * 0.33f;
                float highX = zone.triggerX + zoneW * 0.47f;
                float rockX = zone.triggerX + zoneW * 0.60f;
                d.platforms.Add(PlatformSpec.LowWall(coverX, 1.4f, 2.2f));
                d.platforms.Add(PlatformSpec.Thin(thinX, 2.3f, 5.0f));
                d.platforms.Add(PlatformSpec.High(highX, 4.3f, 3.8f));
                d.dropRocks.Add(new DropRockSpec { x = rockX, topY = 4.7f });

                cursor = gapEnd;
            }
            // 最后一段地面：从最后一个战区缺口之后一直延伸到关卡右边界外
            d.platforms.Add(PlatformSpec.Ground(cursor, width + EdgePad));

            return d;
        }

        // ------------------------------------------------------------------
        // 防守型（每章第 4 关）：封闭竞技场守满时间，敌人只从右侧涌入
        // ------------------------------------------------------------------
        private static LevelDef BuildDefend(int ch)
        {
            LevelDef d = new LevelDef
            {
                name = ChapterTitles[ch].Substring(ChapterTitles[ch].IndexOf('·') + 1).Trim() + " · " + (ch + 1) + "-4",
                typeLabel = "防守型",
                description = "在封闭竞技场里守住 " + Mathf.RoundToInt(150f + ch * 15f) + " 秒，敌人只从右侧涌入",
                lootDesc = LootOf(ch),
                type = LevelType.Defend,
                background = ChapterBackgrounds[ch],
                width = 26f,
                height = 16f,
                playerStart = new Vector2(13f, 0f),
                defendDuration = 150f + ch * 15f,
                defendMaxAlive = 12 + ch,
                enemyHpMul = 1f + 0.15f * ch,
                enemyDmgMul = 1f + 0.08f * ch
            };

            // 地面向关卡左右边界外延伸（与首领关一致），配合边界挡板（LevelManager.BuildBoundaryWalls），
            // 任何角色都不会从地面边缘掉出平台
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, 26f + edgePad));
            d.platforms.Add(PlatformSpec.Thin(5f, 2.2f, 4.8f));
            d.platforms.Add(PlatformSpec.Thin(21f, 2.2f, 4.8f));
            d.platforms.Add(PlatformSpec.High(13f, 4.0f, 4.2f));
            // v4.8：右侧矮墙掩体（玩家出生点右前方，只挡右侧射手的子弹，可被近战怪拆掉）+ 右上方可击落吊石
            d.platforms.Add(PlatformSpec.LowWall(18f, 1.4f, 2.2f));
            d.dropRocks.Add(new DropRockSpec { x = 24f, topY = 4.8f });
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
                enemyDmgMul = 1f
            };

            // 挑战竞技场与防守关同样：地面向边界外延伸 + 边界挡板，不会有能掉出去的地面边缘
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, 26f + edgePad));
            d.platforms.Add(PlatformSpec.Thin(5f, 2.2f, 4.8f));
            d.platforms.Add(PlatformSpec.Thin(21f, 2.2f, 4.8f));
            d.platforms.Add(PlatformSpec.High(13f, 4.0f, 4.2f));
            // v4.8：与防守关一致——矮墙掩体 + 可击落吊石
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
                enemyHpMul = 1f + 0.14f * ch,
                enemyDmgMul = 1f + 0.10f * ch
            };

            // 首领关：最下层地面向关卡左右边界外延伸（全覆盖），关卡边界处另有不可见挡板
            // （见 LevelManager.BuildBoundaryWalls），任何角色都走不到会掉下去的边缘
            const float edgePad = EdgePad;
            d.platforms.Add(PlatformSpec.Ground(-edgePad, levelWidth + edgePad));

            // 横向展开的平台：与推进关一致的三层错落薄平台（全部不可破坏，不挡住走位）
            d.platforms.Add(PlatformSpec.Thin(9f, 2.4f, 6f));
            d.platforms.Add(PlatformSpec.Thin(19f, 2.4f, 6f));
            d.platforms.Add(PlatformSpec.Thin(29f, 2.4f, 6f));
            d.platforms.Add(PlatformSpec.Thin(14f, 4.2f, 5f));
            d.platforms.Add(PlatformSpec.Thin(24f, 4.2f, 5f));
            d.platforms.Add(PlatformSpec.Thin(34f, 4.2f, 5f));
            // v4.8：场地中段上方悬挂一个可击落吊石（不挡首领走位，击落后砸击范围敌人）
            d.dropRocks.Add(new DropRockSpec { x = 19f, topY = 5.4f });

            // 首领关不预置小怪：d.spawns 保持为空，小怪全部由首领在战斗中召唤
            return d;
        }
    }
}
