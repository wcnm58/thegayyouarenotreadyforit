# 《余烬回廊》工程架构与重构路线

> 面向 3 人团队 + 后续接手者。记录当前代码组织方式、已完成的拆分，以及「继续加内容之前」建议按顺序做的工程改造。
> 最近更新：2026-12-22（对应策划书 v4.4 / 测试 94 项）。

## 1. 目录与职责

```
Assets/Scripts/                  (EmberCorridor.Runtime.asmdef)
  Core/
    GameManager.cs               流程状态机（主菜单/营地/准备/战斗/结算…）、挑战模式、存档入口、营地操作
    LevelManager.cs              建关、通关判定、遭遇战区、防守/生存/高分刷怪、生存上限与软上限公式
    LevelData.cs                 3 章 × 7 关静态数据（地形、战区名册、章节倍率）
    MetaProgress.cs              局外成长纯逻辑（资源、解锁升级、天赋、符石、记录、Normalize 非法字段修复）
    SaveSystem.cs                文件型存档（Save/save.json + 备份 + 临时文件、版本迁移、损坏回退）
    RuneDatabase.cs / RuneUtil.cs / Pickup.cs / CodexData.cs
  Combat/
    Health.cs                    通用生命值（无敌帧、护盾、复活）
    Projectile.cs                玩家/敌方弹道、爆炸、烟花炮遍历；OverlapCircleSafe 溢出兜底
    Enemy.cs                     敌人核心（partial）：常量、Spawn 工厂、受伤/死亡、每帧调度、近战前摇、
                                 行走寻路、飞行怪 / 飞行自爆兵 / 射手 AI、视觉、地形探测
    EnemyStatusEffects.cs        敌人状态效果（partial）：减速 / 攻速降低 / 冰冻 / 虚弱 / 眩晕击退 / 灼烧
    EnemyBossController.cs       首领行为（partial）：多重血条、招式循环、追踪激光与三重射线、蓄力冲击波、分身、召唤
    RuneRuntime.cs               符石运行时（回血、护盾、浴火复活、额外一击、吸血、灼烧等回调）
  Player/    PlayerController PlayerShooter AimGuide
  Weapons/   WeaponDef WeaponDatabase（数值表 + StableIds 稳定 ID） WeaponRuntime
  Spells/    SpellDatabase SpellCaster SpellWorld SpellBottle Iceberg RockWall PoisonCloud
  World/     GroundMarker BreakablePlatform CameraFollow Backdrop
  UI/        Hud.cs（IMGUI，全界面）
  Util/      SpriteFactory FloatingText FlashEffect Rb2DCompat ThrowSolver
Assets/Tests/PlayMode/GameTests.cs   94 项 PlayMode 自动化测试
```

## 2. 本轮已完成（v4.5）

### 2.1 Enemy.cs 拆分（partial class，行为零改动）

原 `Enemy.cs` 约 2700 行，承担了普通 AI、状态、首领、视觉等全部职责。先按「低耦合、高收益」原则拆出两个文件：

| 文件 | 行数（约） | 内容 |
| --- | --- | --- |
| `Combat/Enemy.cs` | 1818 | 核心：数据 / 常量、`Spawn` 工厂、生命周期、受伤与死亡、每帧调度 `Update` / `UpdateTimers`、近战前摇、行走寻路、飞行怪 / 自爆兵 / 射手 AI、`UpdateVisual`、地形探测 |
| `Combat/EnemyStatusEffects.cs` | 113 | 状态字段与施加 / 查询：`ApplySlow` / `ApplyAttackSlow` / `ApplyFreeze` / `ClearFreeze` / `ApplyWeak` / `ApplyStun` / `ApplyKnockback` / `ApplyBurn` / `ApplyMaxHpBurn`、`SpeedMul` / `AtkSpeedMul` / `OutDamageMul`、`IsBurning` 等 |
| `Combat/EnemyBossController.cs` | 784 | 首领全部行为：`BossState` 与全部 Boss 字段、`UpdateBoss`、招式循环、`SpawnBossMinions` / `SpawnBossClones` / `BreakBossBar` / 分身隐匿与现身、追踪激光与三重射线、蓄力冲击波预警与 `ReleaseBossBeam`、`DealBossHitToPlayer` |

约定：
- 三个文件是同一个 `partial class Enemy`，字段 / 方法可跨文件互相访问；**新增状态效果只改 `EnemyStatusEffects.cs`，新增首领招式只改 `EnemyBossController.cs`**。
- 状态计时仍由 `Enemy.cs` 的 `UpdateTimers` 推进（灼烧跳伤也在这里结算），状态文件只负责「施加 / 查询 / 倍率」。
- 新增普通敌人：在 `EnemyKind` 加枚举 → `Spawn` 的 switch 加属性 → 在 `Enemy.cs` 的 `Update` 调度里加自己的 AI 分支 → `CreateLayeredVisuals` 加外观。

### 2.2 稳定武器 / 法术 ID（存档兼容）

- `WeaponDatabase.StableIds = { "bow", "musket", "cannon", "bomb", "firework" }`，与 `Guns` 下标一一对应；新增 `IndexOfId(id)` / `IdAt(index)`。
- 旧存档的 `weaponUnlocked / weaponLevels / weaponLoadout` 与 `spellUnlocked / spellLevels / spellLoadout` 都按数组下标存储：
  - **新增武器只能追加到 `Guns` 末尾**，不能调整顺序或改已有 `id`；
  - 法术以 `SpellId` 枚举值作为下标，枚举值顺序同样不能改；
  - 测试 94 `WeaponAndSpellStableIds_AreLocked_ForSaveCompatibility` 锁定映射，一旦误改会直接红灯。
- 如果将来必须重排：在 `SaveSystem` 的 `Migrate` 里先把旧下标按稳定 ID 重映射成新下标，再升级存档版本号。

## 3. 后续重构路线（建议顺序）

### 3.1 继续拆分 Enemy（下一步，低风险）

按同样方式拆出剩余职责，目标让 `Enemy.cs` 回到 500~600 行：

- `EnemyVisual.cs`：`CreateLayeredVisuals` / `CreateShieldVisual` / `UpdateShieldVisual` / `UpdateVisual`；
- `EnemyMovement.cs`：`UpdateWalker` + 寻路辅助（`CollectWalkSurfaces` … `UpdateWalkIn`）、`UpdateFlyer`、`UpdateBomber`、`IsGroundCollider` / `OverlapGround` 等地形探测；
- `EnemyAttack.cs`：`UpdateMeleeAttack` / `InMeleeRange`、`UpdateShooter`、`DetonateBomber`；
- `EnemyFactory.cs`（可选）：`Spawn` 的 switch 与各敌人基础数值表（可进一步数据化）。

### 3.2 HUD 迁移（美术阶段整体升级，原型期不重写）

现状：`UI/Hud.cs`（约 2500 行）用 IMGUI 画全部界面，优点是零资源、无 Canvas、迭代快，原型期保留。

正式版迁移方案：
- 技术选型：**UGUI + TextMeshPro**（社区资料多、3 人团队上手快）或 UI Toolkit（更现代、样式与逻辑分离更好）；
- 按界面拆成独立 View/Prefab：主菜单、战前准备、符石仓库、军械库、天赋树、图鉴、暂停菜单、结算界面、HUD；
- 抽出通用组件：按钮、物品卡片、货币条、分页列表、二次确认弹窗（重置存档等）；
- 交互逻辑保留在 `GameManager` 的公开方法上，HUD 只做展示与转发调用，迁移时不用改玩法代码。

### 3.3 数据 ScriptableObject 化（正式版逐步迁移）

现状：`WeaponDatabase` / `SpellDatabase` / `RuneDatabase` / `LevelData` 集中管理数值（纯 C#，可脱离 Unity 单测），这一点继续保持。

迁移建议（按收益排序）：
1. **武器**：`WeaponData` ScriptableObject（`Assets/Data/Weapons/Bow.asset`、`Musket.asset`、`Cannon.asset`、`Bomb.asset`、`Firework.asset`），Inspector 直接调伤害 / 射速 / 弹匣 / 装填 / 弹道 / 爆炸半径 / 被动；`WeaponDatabase.Guns` 改为从资产加载（或生成缓存），**保持下标顺序与 `StableIds` 不变**；
2. **法术**：`SpellData` 资产（冷却、延迟、半径、持续时间等），`SpellId` 枚举值不变；
3. **符石**：`RuneData` 资产（大类、稀有度数值阶梯、词条类型、套装效果文案）；
4. **关卡**：`LevelData` 资产或 ScriptableObject + 生成器（关卡种子仍可代码生成，静态数据走资产）；
5. 数值表保留一份「无资产时的默认值」用于 EditMode 单测，避免测试依赖资产导入。

### 3.4 其他文件拆分（按维护痛点逐步做）

- `GameTests.cs`（约 5700 行）：用 `partial class GameTests` 按系统拆文件（`MetaTests` / `CombatTests` / `BossTests` / `SurvivalTests` / `SaveTests` / `UiFlowTests` …），测试名与断言不变；
- `LevelManager.cs`（约 1300 行）：把「生存 / 高分 / 防守」的刷怪与上限公式抽成 `SurvivalMode.cs` / `SpawnDirector.cs`；
- `GameManager.cs`（约 740 行）：把营地 / 军械库 / 天赋 / 符石仓库等局外操作抽成 `MetaActions.cs`（partial 或独立服务类）；
- `Hud.cs`：迁移前若还要加界面，先按界面拆成 `HudMainMenu.cs` / `HudHub.cs` / `HudPrepare.cs` / `HudWarehouse.cs` 等 partial 文件，避免单文件继续膨胀；
- `MetaProgress.cs`：数据字段与纯逻辑保持无 Unity 依赖；存档校验 / 修复逻辑继续集中在 `Normalize()`（返回修复数量）。

## 4. 工程约定

- **玩法数值改动必须同步**：`README.md`（测试数 / 版本）、策划书（`stage2` html + `stage3` docx，review + convert 校验）、`docs/` 最新版本、PlayMode 测试。
- **测试隔离**：存档测试通过 `SaveSystem.DirectoryOverride` 指向临时目录；所有 PlayMode 测试在 `TearDown` 还原。
- **物理查询缓冲区**：固定长度 NonAlloc 缓冲区只是快路径，填满时必须回退 `OverlapCircleAll` / `OverlapBoxAll`（见 `Projectile.OverlapCircleSafe`、`Enemy.OverlapGround`、`PlayerController.CheckGrounded`）。
- **提交前**：Unity 批处理跑完 `PlayMode` 全量测试（94/94），再提交并推送。
