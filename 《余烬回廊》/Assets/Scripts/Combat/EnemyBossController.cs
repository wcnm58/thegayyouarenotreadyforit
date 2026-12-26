using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// Enemy 的首领行为（partial 拆分，v4.5）：
    /// 多重血条与破条硬直、招式循环（冲撞 → 追踪激光 → 蓄力冲击波 → 召唤爪牙 → 砸地 → 召唤分身）、
    /// 追踪激光与第三章三重分散射线、蓄力冲击波预警与结算、分身与本体隐匿、首领命中玩家结算。
    /// 普通敌人的移动 / 攻击 / 视觉仍在 Enemy.cs。
    /// </summary>
    public partial class Enemy
    {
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
        private bool _bossCloneCastLaser = true; // 分身阶段本体远程招式交替标记：true = 下一次放追踪激光，false = 蓄力冲击波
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
            EndBeamWarning();      // 分身阶段本体可能正在蓄力冲击波 / 近战前摇，现身前一并清掉
            CancelMeleeWindup();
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
            // 本体不再站桩：召唤完成后立刻回到 Idle，由 UpdateBossClonePhase 继续驱动远程 / 近战招式
            _bossState = BossState.Idle;
            _bossStateTimer = 0f;
            _bossAtkCd = 0.9f;
            _bossActionDone = false;
            _bossCloneCastLaser = true;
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
                {
                    // v5.5：飞行怪占比提高（约 50%）：飞行怪 / 射手 / 飞行怪 / 冲锋兵 循环（原 1/3 飞行怪）
                    int m = i % 4;
                    kind = (m == 0 || m == 2) ? EnemyKind.Flyer : (m == 1 ? EnemyKind.Shooter : EnemyKind.Rusher);
                }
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
        // Boss：巡逻 → 冲撞 / 追踪激光 / 蓄力冲击波 / 召唤爪牙 / 砸地 / 召唤分身
        // ------------------------------------------------------------------
        private void UpdateBoss(float dt, Vector2 v, Vector2 toPlayer, PlayerController player)
        {
            _bossStateTimer += dt;
            int dirToPlayer = toPlayer.x >= 0f ? 1 : -1;

            // 分身阶段：本体隐匿（不可选中、Kinematic 刚体原地不动），但不再站桩发呆——
            // 继续用追踪激光 / 蓄力冲击波远程施压，玩家贴近时也会进入近战前摇
            if (_untargetable)
            {
                // 兜底：场上已没有任何存活分身（例如分身被外部清理 / 击杀通知遗漏）时立刻现身，
                // 避免本体永久卡在不可选中状态
                if (ActiveCloneCount == 0) { RevealFromClones(); return; }
                UpdateBossClonePhase(dt, player, dirToPlayer);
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

        /// <summary>
        /// 分身阶段的本体行为：保持隐匿（不可选中、Kinematic 刚体原地不动），但继续攻击玩家——
        /// 远程轮换「追踪激光 / 蓄力冲击波」，玩家贴近时照常进入近战前摇（伤害由 UpdateMeleeAttack 结算）。
        /// 隐匿期间碰撞体关闭，冲撞 / 砸地这类位移招式会穿出竞技场，因此只做原地可用的招式。
        /// </summary>
        private void UpdateBossClonePhase(float dt, PlayerController player, int dirToPlayer)
        {
            _facing = dirToPlayer;
            if (_rb != null) _rb.SetVelocity(new Vector2(0f, _rb.GetVelocity().y));
            if (_barBreakTimer > 0f) return;

            if (_bossState == BossState.AimLaser)
            {
                UpdateAimLaserState(player);
                return;
            }
            if (_bossState == BossState.Beam)
            {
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
                return;
            }

            // 近战前摇中：站定蓄力，不发起新招式（伤害由 UpdateMeleeAttack 在前摇结束时结算）
            if (_meleeWindup > 0f) return;

            _bossAtkCd -= dt;
            if (_bossAtkCd > 0f || _bossState != BossState.Idle) return;

            // 远程招式交替：追踪激光 → 蓄力冲击波 → 追踪激光 ……
            if (_bossCloneCastLaser)
            {
                BeginBossAimLaser(dirToPlayer);
            }
            else
            {
                _bossState = BossState.Beam;
                _bossStateTimer = 0f;
                _bossActionDone = false;
                _beamDir = dirToPlayer;
                CreateBeamWarning(dirToPlayer);
            }
            _bossCloneCastLaser = !_bossCloneCastLaser;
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

    }
}
