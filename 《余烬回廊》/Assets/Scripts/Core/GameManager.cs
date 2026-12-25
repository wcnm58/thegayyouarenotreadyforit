using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    public enum GameState
    {
        MainMenu,     // 主界面：闯关 / 三种挑战模式 / 符石仓库 / 设置
        RaceSelect,   // 竞速选关：3×7 关卡选择
        Codex,        // 图鉴：武器 / 法术 / 怪物 / 首领 / 符石
        RuneWarehouse,// 主界面 → 符石仓库：查看已有符石、筛选排序与分解
        Upgrade,      // 军械库：解锁 / 升级每一把武器与每一个法术（碎片 + 强化石）
        Talents,      // 天赋树：武器栏位 / 符石槽位 / 最大血量 / 掉落数量
        Hub,          // 营地：选关 + 二周目困难模式开关 + 局外整备入口
        Prepare,      // 战前准备：选择 2 个武器栏位 + 2 个法术栏位 + 镶嵌强化符石后再开始
        Playing,      // 关卡 / 挑战进行中
        Result        // 结算：胜利 / 失败 / 挑战结束
    }

    public enum GameMode
    {
        Campaign,  // 闯关模式（营地选关，3 章 × 7 关）
        Race,      // 竞速通关：固定敌人配置，最短用时
        HighScore, // 高分挑战：限时 5 分钟，尽可能多击杀 / 得分
        Survival   // 生存模式：波次无限递增，坚持尽可能久
    }

    /// <summary>
    /// 全局流程：营地 ↔ 关卡 ↔ 结算，以及存档、材料、符石、强化。
    /// 场景里只需要一个挂着 GameManager 的物体（LevelManager 与 SpellWorld 会自动补上）。
    /// </summary>
    public class GameManager : MonoBehaviour
    {
        public static GameManager Instance { get; private set; }

        public MetaProgress Meta { get; private set; }
        public GameState State { get; private set; }
        public int CurrentLevelIndex { get; private set; } = -1;
        public bool LastResultWon { get; private set; }
        public bool LevelNewlyCleared { get; private set; }
        public int RunMaterials { get; private set; }
        public int RunWeaponShards { get; private set; }
        public int RunSpellShards { get; private set; }
        public int RunTalentPoints { get; private set; }
        public int RunKills { get; private set; }
        public float RunTime { get; private set; }
        public float PlayingTime { get; private set; }

        public LevelManager Level { get; private set; }
        public SpellWorld Spells { get; private set; }

        // ---- 挑战模式 ----
        public GameMode Mode { get; private set; } = GameMode.Campaign;
        public int RunScore { get; private set; }
        public bool ChallengeNewRecord { get; private set; }
        public string ChallengeRecordText { get; private set; } = "";
        /// <summary>战斗进行中是否处于暂停（Esc 暂停菜单；Time.timeScale = 0）。</summary>
        public bool Paused { get; private set; }

        // ---- 战前准备 ----
        public GameMode PendingMode { get; private set; } = GameMode.Campaign;
        public int PendingLevelIndex { get; private set; } = -1;
        /// <summary>进入准备阶段前所在的界面（取消准备时返回；从结算页重试会回到结算页）。</summary>
        public GameState PrepReturnState { get; private set; } = GameState.MainMenu;
        public bool PrepReady { get { return Meta != null && Meta.LoadoutComplete; } }
        public MetaProgress MetaForPrep { get { return Meta; } }
        public const float HighScoreDuration = 300f;   // 高分挑战限时 5 分钟
        public const float SurvivalWaveSeconds = 15f;  // 生存模式每 15 秒一波

        private void Awake()
        {
            Instance = this;
            Meta = SaveSystem.Load();

            Level = GetComponent<LevelManager>();
            if (Level == null) Level = gameObject.AddComponent<LevelManager>();

            Spells = GetComponent<SpellWorld>();
            if (Spells == null) Spells = gameObject.AddComponent<SpellWorld>();

            State = GameState.Hub;
        }

        private void Start()
        {
            EnterMainMenu();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void OnApplicationQuit()
        {
            // 退出游戏前把尚未落盘的脏数据写掉，避免丢失最后几秒的拾取
            SaveSystem.FlushPending();
        }

        private void Update()
        {
            // 延迟批量保存：拾取资源等高频操作只标脏，超过 DeferredSaveDelay 秒后统一落盘
            SaveSystem.Tick(Time.unscaledTime);

            if (State == GameState.Playing)
            {
                // Esc：暂停 / 继续（暂停时 timeScale = 0，输入与计时全部停住）
                if (Input.GetKeyDown(KeyCode.Escape)) TogglePause();
                if (!Paused)
                {
                    float dt = Time.deltaTime;
                    RunTime += dt;
                    PlayingTime += dt;
                }
            }
        }

        // ------------------------------------------------------------------
        // 暂停（Esc）
        // ------------------------------------------------------------------
        /// <summary>Esc 键 / 暂停按钮共用：在战斗中切换暂停与继续。</summary>
        public void TogglePause()
        {
            if (State != GameState.Playing) return;
            SetPaused(!Paused);
        }

        public void SetPaused(bool paused)
        {
            if (State != GameState.Playing)
            {
                Paused = false;
                return;
            }
            if (Paused == paused) return;
            Paused = paused;
            Time.timeScale = paused ? 0f : 1f;
            Cursor.visible = true;
            if (!paused) FloatingText.Clear();   // 继续时清掉残留的飘字
        }

        /// <summary>暂停菜单「继续游戏」。</summary>
        public void ResumeGame()
        {
            SetPaused(false);
        }

        /// <summary>暂停菜单「退回主界面」：结束当前战斗并回到主菜单。</summary>
        public void QuitToMainMenu()
        {
            Paused = false;
            Time.timeScale = 1f;
            EnterMainMenu();
        }

        /// <summary>切换投掷物瞄准方式（主菜单与暂停界面共用，立即生效）。</summary>
        public void ToggleAimMode()
        {
            ThrowSolver.AimMode = ThrowSolver.AimMode == ThrowAimMode.ThroughCursor
                ? ThrowAimMode.LegacyNearestPlatform
                : ThrowAimMode.ThroughCursor;
        }

        // ------------------------------------------------------------------
        // 流程
        // ------------------------------------------------------------------
        private void EnterMenuLike(GameState state)
        {
            // 返回主界面 / 切换菜单前，把尚未落盘的脏数据立即写掉
            SaveSystem.FlushPending();
            Paused = false;
            Time.timeScale = 1f;
            if (Level != null) Level.Clear();
            FloatingText.Clear();
            State = state;
            Mode = GameMode.Campaign;
            CurrentLevelIndex = -1;
            RunScore = 0;
            ChallengeNewRecord = false;
            ChallengeRecordText = "";
            Cursor.visible = true;

            if (CameraFollow.Instance != null)
            {
                CameraFollow.Instance.ClearBounds();
                CameraFollow.Instance.SnapToHub();
            }
            Camera cam = Camera.main;
            if (cam != null) cam.backgroundColor = new Color(0.05f, 0.06f, 0.09f, 1f);
            Backdrop.Show(new Color(0.075f, 0.095f, 0.155f, 1f), new Color(0.03f, 0.035f, 0.06f, 1f), 999, 0.20f);
        }

        /// <summary>主界面。</summary>
        public void EnterMainMenu()
        {
            EnterMenuLike(GameState.MainMenu);
        }

        /// <summary>竞速选关界面（3×7）。</summary>
        public void OpenRaceSelect()
        {
            EnterMenuLike(GameState.RaceSelect);
        }

        /// <summary>打开图鉴（武器 / 法术 / 怪物 / 首领信息）。</summary>
        public void OpenCodex()
        {
            EnterMenuLike(GameState.Codex);
        }

        /// <summary>主界面 → 符石仓库（查看已有符石、筛选排序与分解；镶嵌在战前准备界面进行）。</summary>
        public void OpenRuneWarehouse()
        {
            EnterMenuLike(GameState.RuneWarehouse);
        }

        /// <summary>打开军械库（解锁 / 升级每种武器与法术）。</summary>
        public void OpenUpgradeScreen()
        {
            EnterMenuLike(GameState.Upgrade);
        }

        /// <summary>打开天赋树（武器栏位 / 符石槽位 / 最大血量 / 掉落数量）。</summary>
        public void OpenTalentScreen()
        {
            EnterMenuLike(GameState.Talents);
        }

        /// <summary>当前是否为二周目困难模式闯关（通关全部 21 关后解锁，怪物数量 / 血量 / 掉落数均提高）。</summary>
        public bool IsHardRun
        {
            get { return Mode == GameMode.Campaign && Meta != null && Meta.HardModeActive; }
        }

        /// <summary>切换二周目困难模式开关（未解锁时无效）。返回切换后的状态。</summary>
        public bool ToggleHardMode()
        {
            if (Meta == null) return false;
            bool on = Meta.ToggleHardMode();
            SaveSystem.Flush(Meta);
            return on;
        }

        /// <summary>当前掉落数量倍率：天赋「掉落数量」× 困难模式（×2）。</summary>
        public float DropMultiplier
        {
            get
            {
                float mul = Meta != null ? Meta.DropMultiplier : 1f;
                if (IsHardRun) mul *= MetaProgress.HardDropMul;
                return mul;
            }
        }

        /// <summary>回到营地（闯关选关 + 火器强化）。</summary>
        public void EnterHub()
        {
            EnterMenuLike(GameState.Hub);
        }

        // ------------------------------------------------------------------
        // 战前准备：任意模式开始前先进入准备阶段，选择 2 个武器 + 2 个法术
        // ------------------------------------------------------------------
        /// <summary>进入战前准备（从主界面 / 营地 / 竞速选关 / 结算页调用；保留来源界面用于返回）。</summary>
        public void EnterPreparation(GameMode mode, int levelIndex)
        {
            if (State == GameState.Playing || State == GameState.Prepare) return;
            PrepReturnState = State;
            PendingMode = mode;
            PendingLevelIndex = levelIndex;
            Paused = false;
            State = GameState.Prepare;
            // 从结算页进入时保持世界定格（timeScale 仍为 0）；其余界面 1 倍速
            Time.timeScale = PrepReturnState == GameState.Result ? 0f : 1f;
            Cursor.visible = true;
            FloatingText.Clear();
        }

        /// <summary>闯关选关 → 战前准备。</summary>
        public void RequestLevel(int index)
        {
            if (!CanStartLevel(index)) return;
            EnterPreparation(GameMode.Campaign, index);
        }

        /// <summary>竞速选关 → 战前准备。</summary>
        public void RequestRace(int levelIndex)
        {
            if (levelIndex < 0 || levelIndex >= LevelDatabase.Levels.Length) return;
            EnterPreparation(GameMode.Race, levelIndex);
        }

        /// <summary>主界面高分挑战 → 战前准备。</summary>
        public void RequestHighScore()
        {
            EnterPreparation(GameMode.HighScore, -1);
        }

        /// <summary>主界面生存模式 → 战前准备。</summary>
        public void RequestSurvival()
        {
            EnterPreparation(GameMode.Survival, -1);
        }

        /// <summary>结算页「再来一次」→ 战前准备（可重新搭配武器与法术）。</summary>
        public void RequestRetry()
        {
            if (Mode == GameMode.HighScore) { EnterPreparation(GameMode.HighScore, -1); return; }
            if (Mode == GameMode.Survival) { EnterPreparation(GameMode.Survival, -1); return; }
            if (CurrentLevelIndex < 0) return;
            if (Mode == GameMode.Race) EnterPreparation(GameMode.Race, CurrentLevelIndex);
            else EnterPreparation(GameMode.Campaign, CurrentLevelIndex);
        }

        /// <summary>准备界面：切换一个武器栏位（已选取消；未满 2 个时加入；满 2 个返回 false）。</summary>
        public bool TogglePrepWeapon(int weaponId)
        {
            if (State != GameState.Prepare) return false;
            bool changed = Meta.ToggleWeaponLoadout(weaponId);
            if (changed) SaveSystem.Flush(Meta);
            return changed;
        }

        /// <summary>准备界面：切换一个法术栏位（规则同武器栏位）。</summary>
        public bool TogglePrepSpell(int spellId)
        {
            if (State != GameState.Prepare) return false;
            bool changed = Meta.ToggleSpellLoadout(spellId);
            if (changed) SaveSystem.Flush(Meta);
            return changed;
        }

        /// <summary>准备界面：镶嵌 / 卸下第 index 颗符石（仅战前准备阶段可操作；结果立即写档，默认带入下一次准备）。</summary>
        public bool TogglePrepStone(int index)
        {
            if (State != GameState.Prepare) return false;
            bool changed = Meta.ToggleEquip(index);
            if (changed) SaveSystem.Flush(Meta);
            return changed;
        }

        /// <summary>准备界面「返回」：回到进入准备前的界面。</summary>
        public void CancelPrepare()
        {
            if (State != GameState.Prepare) return;
            State = PrepReturnState;
            Time.timeScale = State == GameState.Result ? 0f : 1f;
            Paused = false;
            Cursor.visible = true;
        }

        /// <summary>准备界面「开始战斗」：两列各选满 2 个后才生效，按待开始模式进入关卡。</summary>
        public void ConfirmPrepare()
        {
            if (State != GameState.Prepare || !PrepReady) return;
            GameMode mode = PendingMode;
            int idx = PendingLevelIndex;
            if (mode == GameMode.Campaign) { StartLevel(idx); return; }
            if (mode == GameMode.Race) { StartRace(idx); return; }
            if (mode == GameMode.HighScore) { StartHighScore(); return; }
            StartSurvival();
        }

        private void BeginRun(GameMode mode, int levelIndex)
        {
            Paused = false;
            Time.timeScale = 1f;
            FloatingText.Clear();

            Mode = mode;
            CurrentLevelIndex = levelIndex;
            LastResultWon = false;
            LevelNewlyCleared = false;
            RunMaterials = 0;
            RunWeaponShards = 0;
            RunSpellShards = 0;
            RunTalentPoints = 0;
            RunKills = 0;
            RunScore = 0;
            RunTime = 0f;
            PlayingTime = 0f;
            ChallengeNewRecord = false;
            ChallengeRecordText = "";

            State = GameState.Playing;
            Cursor.visible = false;
        }

        public bool CanStartLevel(int index)
        {
            return index >= 0 && index < LevelDatabase.Levels.Length && Meta.IsUnlocked(index);
        }

        public void StartLevel(int index)
        {
            if (!CanStartLevel(index)) return;
            BeginRun(GameMode.Campaign, index);
            Level.Build(LevelDatabase.Levels[index], index);
        }

        /// <summary>开始竞速通关：沿用该关固定敌人配置与地形，追求最短通关时间，局内不产生掉落物。</summary>
        public void StartRace(int levelIndex)
        {
            if (levelIndex < 0 || levelIndex >= LevelDatabase.Levels.Length) return;
            BeginRun(GameMode.Race, levelIndex);
            Level.Build(LevelDatabase.Levels[levelIndex], levelIndex);
        }

        /// <summary>开始高分挑战：限时 5 分钟，封闭竞技场持续刷怪，击杀得分。</summary>
        public void StartHighScore()
        {
            BeginRun(GameMode.HighScore, -1);
            LevelDef arena = LevelDatabase.CreateChallengeArena("高分挑战", HighScoreDuration, 24);
            Level.Build(arena, -1);
        }

        /// <summary>开始生存模式：封闭竞技场无限波次，越久敌人越多越强。</summary>
        public void StartSurvival()
        {
            BeginRun(GameMode.Survival, -1);
            LevelDef arena = LevelDatabase.CreateChallengeArena("生存模式", 99999f, 32);
            Level.Build(arena, -1);
        }

        public void RetryLevel()
        {
            if (Mode == GameMode.HighScore) { StartHighScore(); return; }
            if (Mode == GameMode.Survival) { StartSurvival(); return; }
            if (CurrentLevelIndex >= 0)
            {
                if (Mode == GameMode.Race) StartRace(CurrentLevelIndex);
                else StartLevel(CurrentLevelIndex);
            }
        }

        public void WinLevel()
        {
            if (State != GameState.Playing) return;

            if (Mode == GameMode.Race || Mode == GameMode.HighScore)
            {
                RecordChallengeResult(true);
                FinishLevel(true);
                return;
            }

            // 闯关模式通关掉落符石（普通关 4 颗、Boss 关 8 颗，受掉落倍率影响）与武器 / 法术碎片（解锁 / 升级用）
            SpawnRuneStoneDrops();
            SpawnShardRewards();

            // 天赋点获取规则：
            // - 普通模式首领关：每次通关 +2（可重复获取）
            // - 困难模式任意关卡：每次通关 +1（首领关 +2，可重复获取）
            // - 普通模式普通关：仅首次通关 +1；重复通关同一普通关不再获得天赋点
            // 一周目首次通关 21 关仍共 24 点（18 普通关 ×1 + 3 首领关 ×2，约可点满六成天赋树）
            LevelDef winDef = (CurrentLevelIndex >= 0 && CurrentLevelIndex < LevelDatabase.Levels.Length)
                ? LevelDatabase.Levels[CurrentLevelIndex] : null;
            bool isBossStage = winDef != null && winDef.IsBossStage;
            bool firstClear = !Meta.IsCleared(CurrentLevelIndex);
            int tp = 0;
            if (IsHardRun) tp = isBossStage ? MetaProgress.TalentPointsBossLevel : MetaProgress.TalentPointsNormalLevel;
            else if (isBossStage) tp = MetaProgress.TalentPointsBossLevel;
            else if (firstClear) tp = MetaProgress.TalentPointsNormalLevel;
            if (tp > 0)
            {
                Meta.talentPoints += tp;
                RunTalentPoints += tp;
            }

            // 闯关模式：结算前把场上剩余掉落（含符石 / 碎片）自动收走，避免定格后被吞
            Pickup.CollectAll();

            bool wasCleared = Meta.IsCleared(CurrentLevelIndex);
            Meta.MarkCleared(CurrentLevelIndex);
            LevelNewlyCleared = !wasCleared;
            FinishLevel(true);
        }

        public void NotifyPlayerDied()
        {
            if (State != GameState.Playing) return;

            // 再生符石 6 件「浴火」：每关首次死亡时以 35% 生命复活（竞速 / 挑战同样生效）
            if (RuneRuntime.Instance != null && RuneRuntime.Instance.TryRevive()) return;

            // 玩家死亡：清理不应继续存在的法术实体（岩土山 / 毒云 / 冰山 / 法术瓶 / 待结算火球）
            if (Spells != null) Spells.Clear();

            if (Mode == GameMode.HighScore || Mode == GameMode.Survival)
            {
                RecordChallengeResult(false);
            }
            else if (Mode == GameMode.Race)
            {
                ChallengeNewRecord = false;
                ChallengeRecordText = "未完成 · 竞速需要通关才计入成绩";
            }
            FinishLevel(false);
        }

        private void RecordChallengeResult(bool completed)
        {
            ChallengeNewRecord = false;
            bool newRecord;

            if (Mode == GameMode.Race)
            {
                if (!completed || CurrentLevelIndex < 0)
                {
                    ChallengeRecordText = "未完成 · 竞速需要通关才计入成绩";
                    return;
                }
                Meta.SubmitRaceTime(CurrentLevelIndex, RunTime, out newRecord);
                ChallengeNewRecord = newRecord;
                ChallengeRecordText = "通关用时 " + RunTime.ToString("0.00") + " 秒";
            }
            else if (Mode == GameMode.HighScore)
            {
                Meta.SubmitHighScore(RunScore, RunKills, out newRecord);
                ChallengeNewRecord = newRecord;
                ChallengeRecordText = "得分 " + RunScore + " · 击杀 " + RunKills + " · 挑战时长 " + RunTime.ToString("0.0") + " 秒";
            }
            else if (Mode == GameMode.Survival)
            {
                float survive = Level != null ? Level.ChallengeTimer : RunTime;
                int wave = Level != null ? Level.SurvivalWave : 1;
                Meta.SubmitSurvival(survive, wave, out newRecord);
                ChallengeNewRecord = newRecord;
                ChallengeRecordText = "坚持 " + survive.ToString("0.0") + " 秒 · 第 " + wave + " 波 · 击杀 " + RunKills + " · 得分 " + RunScore;
            }
        }

        private void FinishLevel(bool won)
        {
            Paused = false;
            State = GameState.Result;
            LastResultWon = won;
            Cursor.visible = true;
            Time.timeScale = 0f;   // 定格画面，HUD 用 OnGUI 仍可交互
            SaveSystem.Flush(Meta);
        }

        // ------------------------------------------------------------------
        // 战斗回调
        // ------------------------------------------------------------------
        public void NotifyEnemyKilled(Enemy enemy, Vector2 pos)
        {
            if (State != GameState.Playing) return;
            RunKills++;
            RunScore += EnemyScore(enemy);

            if (enemy != null && enemy.IsBoss)
            {
                if (Mode == GameMode.Race)
                {
                    // 竞速首领关：击杀即通关，不产生掉落
                    WinLevel();
                    return;
                }
                if (Mode == GameMode.Campaign)
                {
                    // Boss：大量强化石（受掉落倍率影响），并直接通关（符石 / 碎片在 WinLevel 里结算）
                    Pickup.SpawnMaterial(pos, Mathf.Max(1, Mathf.RoundToInt(12 * DropMultiplier)));
                    WinLevel();
                    return;
                }
                return;
            }

            // 竞速 / 高分 / 生存：击杀即入账（不产生地上的掉落物）
            if (Mode != GameMode.Campaign) return;

            int drops = enemy != null ? enemy.MaterialDrop : 1;
            if (drops > 0) Pickup.SpawnMaterial(pos, Mathf.Max(1, Mathf.RoundToInt(drops * DropMultiplier)));

            // 局内掉落武器碎片 / 法术碎片：每个击杀各有 12% × 掉落倍率 的概率掉落 1 个
            float shardChance = Mathf.Min(1f, 0.12f * DropMultiplier);
            if (Random.value < shardChance) Pickup.SpawnWeaponShard(pos, 1);
            if (Random.value < shardChance) Pickup.SpawnSpellShard(pos, 1);
        }

        /// <summary>通关奖励碎片：普通关 6 武器 + 6 法术，Boss 关 15 + 15，受掉落倍率影响。</summary>
        private void SpawnShardRewards()
        {
            LevelDef def = (CurrentLevelIndex >= 0 && CurrentLevelIndex < LevelDatabase.Levels.Length)
                ? LevelDatabase.Levels[CurrentLevelIndex] : null;
            bool boss = def != null && def.IsBossStage;
            int total = Mathf.Max(1, Mathf.RoundToInt((boss ? 15 : 6) * DropMultiplier));
            int each = Mathf.Max(1, total / 3);
            int last = Mathf.Max(1, total - each * 2);
            Vector2 basePos = PlayerPos() + Vector2.up * 0.9f;
            for (int i = 0; i < 3; i++)
            {
                int amount = i < 2 ? each : last;
                float offsetX = (i - 1) * 0.9f;
                Pickup.SpawnWeaponShard(basePos + new Vector2(offsetX - 0.3f, 0f), amount);
                Pickup.SpawnSpellShard(basePos + new Vector2(offsetX + 0.3f, 0.3f), amount);
            }
        }

        /// <summary>通关掉落符石：普通关 4 颗、Boss 关 8 颗；先按普通 / Boss 表判定稀有度，再在 14 种符石里等概率抽取。</summary>
        private void SpawnRuneStoneDrops()
        {
            LevelDef def = (CurrentLevelIndex >= 0 && CurrentLevelIndex < LevelDatabase.Levels.Length)
                ? LevelDatabase.Levels[CurrentLevelIndex] : null;
            bool boss = def != null && def.IsBossStage;
            int count = Mathf.Max(1, Mathf.RoundToInt((boss ? 8 : 4) * DropMultiplier));
            Vector2 basePos = PlayerPos() + Vector2.up * 0.6f;
            for (int i = 0; i < count; i++)
            {
                RuneStone stone = RuneDatabase.RollStone(boss, Random.value, Random.value, Random.value);   // 第三颗随机数决定 ±10% 数值波动
                // 以玩家为中心向两侧均匀铺开，避免多颗掉落叠在一起
                float offsetX = (i - (count - 1) * 0.5f) * 0.8f;
                Pickup.SpawnStone(basePos + new Vector2(offsetX, 0f), stone);
            }
        }

        /// <summary>挑战模式击杀得分：不同敌人价值不同。</summary>
        public static int EnemyScore(Enemy enemy)
        {
            if (enemy == null) return 0;
            if (enemy.IsClone) return 0;   // 首领分身不计分
            switch (enemy.Kind)
            {
                case EnemyKind.Shield: return 25;
                case EnemyKind.Shooter: return 15;
                case EnemyKind.Flyer: return 18;
                case EnemyKind.Bomber: return 12;
                case EnemyKind.Boss: return 100;
                default: return 10;
            }
        }

        // ------------------------------------------------------------------
        // 资源
        // ------------------------------------------------------------------
        public void AddMaterials(int amount)
        {
            if (amount <= 0) return;
            Meta.materials += amount;
            if (State == GameState.Playing) RunMaterials += amount;
            SaveSystem.MarkDirty(Meta);   // 高频拾取：只标脏，稍后批量写盘
        }

        public void AddWeaponShards(int amount)
        {
            if (amount <= 0) return;
            Meta.weaponShards += amount;
            if (State == GameState.Playing) RunWeaponShards += amount;
            Vector2 pos = PlayerPos() + Vector2.up * 1.15f;
            FloatingText.Spawn(pos, "武器碎片 +" + amount, new Color(0.98f, 0.62f, 0.42f, 1f), 0.9f);
            SaveSystem.MarkDirty(Meta);   // 高频拾取：只标脏，稍后批量写盘
        }

        public void AddSpellShards(int amount)
        {
            if (amount <= 0) return;
            Meta.spellShards += amount;
            if (State == GameState.Playing) RunSpellShards += amount;
            Vector2 pos = PlayerPos() + Vector2.up * 1.15f;
            FloatingText.Spawn(pos, "法术碎片 +" + amount, new Color(0.52f, 0.80f, 1f, 1f), 0.9f);
            SaveSystem.MarkDirty(Meta);   // 高频拾取：只标脏，稍后批量写盘
        }

        /// <summary>拾取一颗符石：进背包（背包无上限，需要回营地镶嵌）。</summary>
        public void AddRuneStone(RuneStone stone)
        {
            if (stone == null) return;
            Vector2 pos = PlayerPos() + Vector2.up * 1.15f;
            if (Meta.AddStone(stone))
            {
                RuneDef def = RuneDatabase.DefOf(stone.id);
                string label = def != null ? RuneUtil.StoneName(stone) : stone.id;
                FloatingText.Spawn(pos, "获得 " + label, RuneUtil.LightColor(stone.RarityIndex), 0.95f);
            }
            SaveSystem.MarkDirty(Meta);   // 高频拾取：只标脏，稍后批量写盘
        }

        private static Vector2 PlayerPos()
        {
            return PlayerController.Instance != null ? (Vector2)PlayerController.Instance.transform.position : Vector2.zero;
        }

        // ------------------------------------------------------------------
        // 营地操作（HUD 的按钮调用）
        // ------------------------------------------------------------------
        public bool UnlockWeapon(int weaponId)
        {
            if (!Meta.TryUnlockWeapon(weaponId)) return false;
            SaveSystem.Flush(Meta);
            return true;
        }

        public bool UpgradeWeapon(int weaponId)
        {
            if (!Meta.TryUpgradeWeapon(weaponId)) return false;
            SaveSystem.Flush(Meta);
            return true;
        }

        public bool UnlockSpell(int spellId)
        {
            if (!Meta.TryUnlockSpell(spellId)) return false;
            SaveSystem.Flush(Meta);
            return true;
        }

        public bool UpgradeSpell(int spellId)
        {
            if (!Meta.TryUpgradeSpell(spellId)) return false;
            SaveSystem.Flush(Meta);
            return true;
        }

        public bool UpgradeTalent(TalentId id)
        {
            if (!Meta.TryUpgradeTalent(id)) return false;
            SaveSystem.Flush(Meta);
            return true;
        }

        /// <summary>营地：镶嵌 / 卸下第 index 颗符石。</summary>
        public bool ToggleEquipStone(int index)
        {
            if (!Meta.ToggleEquip(index)) return false;
            SaveSystem.Flush(Meta);
            return true;
        }

        /// <summary>营地：分解未镶嵌的白 / 绿 / 蓝符石，返回获得的强化石数量。</summary>
        public int SalvageBasicStones()
        {
            int gained = Meta.SalvageBasicStones();
            if (gained > 0) SaveSystem.Flush(Meta);
            return gained;
        }

        /// <summary>营地：分解选中的未镶嵌紫 / 橙符石（强化符石），返回获得的强化石数量。</summary>
        public int SalvageRareStones(ICollection<RuneStone> selected)
        {
            int gained = Meta.SalvageRareStones(selected);
            if (gained > 0) SaveSystem.Flush(Meta);
            return gained;
        }

        public void ResetSave()
        {
            SaveSystem.Delete();
            Meta = new MetaProgress();
            SaveSystem.Flush(Meta);
            EnterHub();
        }
    }
}
