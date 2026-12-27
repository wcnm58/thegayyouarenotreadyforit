using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 符石运行时（挂在玩家身上，每关重建）：
    /// - 维护由已镶嵌符石算出的 RuneLoadout（绑定武器符石随当前使用的武器切换，并计入攻击类件数）
    /// - 驱动持续回血、半血急救、护盾恢复、浴火复活、反震、回响施法计时
    /// - 提供伤害 / 受击 / 击杀 / 命中回调，处理额外一击、吸血、灼烧、减 CD 等符石效果
    /// 所有套装判定按大类（攻击 / 生存 / 功能）的紫 + 件数；具体数值与套装说明在 RuneDatabase / RuneLoadout 中。
    /// </summary>
    public class RuneRuntime : MonoBehaviour
    {
        public static RuneRuntime Instance { get; private set; }

        public RuneLoadout Loadout { get; private set; } = new RuneLoadout();

        private PlayerController _player;
        private Health _health;
        private int _loadoutGunIndex = -2;

        // 生存类状态
        private float _lastDamagedTime = -99f;
        private float _regenBoostTimer;
        private float _emergencyCd;
        private bool _reviveUsed;

        // 攻击 / 功能类状态
        private float _echoTimer;
        private float _hitCdrWindowStart = -99f;
        private int _hitCdrCount;
        private float _hitCdrIcd;
        private float _chainKillTimer;
        private int _chainKillCount;
        private float _killCdrWindowStart = -99f;
        private float _killCdrWindowUsed;
        private int _bowShotCount;

        /// <summary>护盾总上限 = 玩家最大生命 × 30%（v4.7：防止重复叠加壁垒 / 生存 2 件套让护盾失控）。</summary>
        public const float ShieldHpCapRatio = 0.30f;
        /// <summary>击杀类减冷却（收割 + 连锁收割）每 1 秒最多返还的冷却秒数（v4.7 上限）。</summary>
        public const float KillCdrPerSecondCap = 2.0f;
        /// <summary>连锁收割：1.5 秒内最多额外触发的次数（v4.7：3 → 2，避免连续击杀无限返还）。</summary>
        public const int ChainKillMaxExtra = 2;
        /// <summary>v5.9：急救符石触发后的冷却时间（秒；原 60 秒 → 20 秒）。</summary>
        public const float EmergencyCooldownSeconds = 20f;

        public float EmergencyCooldown { get { return _emergencyCd; } }
        public bool ReviveAvailable { get { return Loadout.Set6(RuneCategory.Survival) && !_reviveUsed; } }
        public float EchoTimer { get { return _echoTimer; } }
        public int BowShotCount { get { return _bowShotCount; } }
        /// <summary>当前 1 秒窗口内已通过击杀返还的冷却秒数（诊断 / 测试用）。</summary>
        public float KillCdrWindowUsed { get { return _killCdrWindowUsed; } }
        /// <summary>当前实际生效的护盾上限（已按最大生命 30% 封顶）。</summary>
        public float EffectiveShieldMax
        {
            get { return _health != null ? Mathf.Min(Loadout.ShieldMax, _health.maxHp * ShieldHpCapRatio) : Loadout.ShieldMax; }
        }

        private void Awake()
        {
            Instance = this;
            _player = GetComponent<PlayerController>();
            _health = GetComponent<Health>();
            RefreshLoadout();
        }

        private void OnEnable()
        {
            if (_health == null) _health = GetComponent<Health>();
            if (_health != null)
            {
                _health.OnDamaged += HandleDamaged;
                _health.OnShieldBroken += HandleShieldBroken;
            }
        }

        private void OnDisable()
        {
            if (_health != null)
            {
                _health.OnDamaged -= HandleDamaged;
                _health.OnShieldBroken -= HandleShieldBroken;
            }
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>按当前武器重新计算整套符石加成（换武器 / 测试修改背包后调用）。</summary>
        public void RefreshLoadout()
        {
            int gun = PlayerShooter.Instance != null ? PlayerShooter.Instance.CurrentGunIndex : 0;
            GameManager gm = GameManager.Instance;
            Loadout = gm != null ? gm.Meta.BuildLoadout(gun) : new RuneLoadout();
            _loadoutGunIndex = gun;
        }

        private void Update()
        {
            if (_health == null) return;

            // 绑定武器符石随当前武器切换：选枪后立刻重算（当前武器的符石才生效并计入攻击类件数）
            int gun = PlayerShooter.Instance != null ? PlayerShooter.Instance.CurrentGunIndex : 0;
            if (gun != _loadoutGunIndex) RefreshLoadout();

            float dt = Time.deltaTime;
            if (_regenBoostTimer > 0f) _regenBoostTimer -= dt;
            if (_emergencyCd > 0f) _emergencyCd -= dt;
            if (_hitCdrIcd > 0f) _hitCdrIcd -= dt;
            if (_chainKillTimer > 0f)
            {
                _chainKillTimer -= dt;
                if (_chainKillTimer <= 0f) _chainKillCount = 0;
            }
            if (Loadout.Set6(RuneCategory.Utility))
            {
                if (_echoTimer > 0f) _echoTimer -= dt;
            }
            else _echoTimer = 0f;

            if (_health.IsDead) return;
            bool playing = GameManager.Instance == null || GameManager.Instance.State == GameState.Playing;
            if (!playing) return;

            // ---------- 再生：脱战回血（受伤后 4 秒内不生效；生存 4 件改为 2 秒后生效并 ×2）----------
            float regen = Loadout.RegenPerSec;
            if (regen > 0f)
            {
                bool s4 = Loadout.Set4(RuneCategory.Survival);
                float sinceDamaged = Time.time - _lastDamagedTime;
                if (sinceDamaged >= (s4 ? 2f : 4f))
                {
                    if (s4) regen *= 2f;
                    _health.Heal(regen * dt);
                }
            }

            // ---------- 急救：生命首次降到 50% 以下立刻回血（v5.9：冷却 60 秒 → 20 秒）----------
            if (Loadout.EmergencyHeal > 0f && _emergencyCd <= 0f && _health.HpRatio < 0.5f)
            {
                _health.Heal(Loadout.EmergencyHeal);
                _emergencyCd = EmergencyCooldownSeconds;
                FlashEffect.Spawn(transform.position, 0.9f, new Color(0.55f, 0.95f, 0.65f, 0.85f), 0.22f);
                FloatingText.Spawn((Vector2)transform.position + Vector2.up * 1.15f,
                    "急救 +" + Mathf.RoundToInt(Loadout.EmergencyHeal), new Color(0.6f, 0.95f, 0.7f, 1f), 0.95f);
            }

            // ---------- 壁垒：护盾恢复（受伤 6 秒后开始，12 秒回满）与生存 4 件减伤 ----------
            // v4.7：护盾总上限 = 玩家最大生命 × 30%（重复叠加壁垒符石 / 生存 2 件套也不会突破）
            float maxShield = Mathf.Min(Loadout.ShieldMax, _health.maxHp * ShieldHpCapRatio);
            if (maxShield <= 0f && _health.shield > 0f) _health.shield = 0f;
            if (_health.shield > maxShield) _health.shield = maxShield;
            if (maxShield > 0f && _health.shield < maxShield && Time.time - _lastDamagedTime >= 6f)
            {
                _health.shield = Mathf.Min(maxShield, _health.shield + maxShield / 12f * dt);
            }
            _health.damageReduction = (Loadout.Set4(RuneCategory.Survival) && (_health.shield > 0f || _health.tempShield > 0f)) ? 0.10f : 0f;
        }

        // ------------------------------------------------------------------
        // 伤害计算
        // ------------------------------------------------------------------
        /// <summary>玩家造成伤害的总倍率（攻击类词条 + 攻击 2 件）。乘在武器 / 法术的伤害倍率上。</summary>
        public float OutgoingDamageMul()
        {
            return 1f + Loadout.DamageBonus;
        }

        /// <summary>当前武器的绑定符石伤害倍率（1 + 武器符石基础）。</summary>
        public float WeaponDamageMul()
        {
            return 1f + Loadout.WeaponDamageBonus;
        }

        /// <summary>法术冷却缩减（迅捷 + 功能 4 件法术额外）。</summary>
        public float SpellCooldownReduction()
        {
            return Mathf.Clamp(Loadout.Cdr + Loadout.SpellCdrExtra, 0f, 0.45f);
        }

        /// <summary>回响施法（功能 6 件）：每 12 秒下一次施法免冷却。返回 true 表示本次免冷却。</summary>
        public bool TryConsumeFreeCast()
        {
            if (!Loadout.Set6(RuneCategory.Utility)) return false;
            if (_echoTimer > 0f) return false;
            _echoTimer = 12f;
            return true;
        }

        /// <summary>弓箭开火计数（攻击 6 件的弓箭终极效果）：每第 5 发返回 true（触发箭雨）。</summary>
        public bool OnBowShot()
        {
            _bowShotCount++;
            if (!Loadout.Set6(RuneCategory.Attack)) return false;
            return _bowShotCount % 5 == 0;
        }

        /// <summary>敌人受到玩家伤害（枪 / 法术）后调用：吸血、命中减 CD、灼烧、额外一击。</summary>
        public void OnDamageDealt(Enemy target, float finalDamage, DamageSource source, bool isExtraHit)
        {
            if (target == null || _health == null) return;
            if (source != DamageSource.Gun && source != DamageSource.Spell) return;

            // 汲取：吸血（额外一击不回血，避免高攻速下回血失控）
            if (!isExtraHit && Loadout.Lifesteal > 0f && !_health.IsDead && finalDamage > 0f)
                _health.Heal(finalDamage * Loadout.Lifesteal);

            // 回流：命中减 CD
            if (Loadout.HitCdr > 0f) TriggerHitCdr(target);

            // 攻击 6 件：余烬灼烧（3 秒内额外造成该次伤害 30% 的灼烧）
            if (Loadout.Set6(RuneCategory.Attack) && target.IsAlive)
                target.ApplyBurn(finalDamage * 0.30f, 3f);

            // 连击 / 重击：额外一击（额外一击本身不再触发额外一击）
            if (!isExtraHit) RollExtraHit(target, finalDamage, source);
        }

        private void RollExtraHit(Enemy target, float damage, DamageSource source)
        {
            if (target == null || !target.IsAlive) return;

            float chance = Loadout.ExtraHitChance;
            if (chance <= 0f || Random.value >= chance) return;

            float ratio = Loadout.ExtraHitRatio;   // 重击词条 + 攻击 4 件 +20%
            float extraDmg = damage * ratio;

            FloatingText.Spawn(target.Center + Vector2.up * (target.Height * 0.5f + 0.55f), "额外一击",
                new Color(1f, 0.84f, 0.48f, 1f), 0.85f);
            target.TakeDamage(extraDmg, source, 0f, true);
        }

        /// <summary>敌人被击杀时调用：生存 4 件击杀回血、收割减 CD、功能 6 件连锁收割、功能 4 件重置冲刺冷却。</summary>
        public void OnEnemyKilled(Enemy enemy)
        {
            if (_health == null) return;

            if (Loadout.Set4(RuneCategory.Survival) && !_health.IsDead) _health.Heal(_health.maxHp * 0.03f);

            float amount = Mathf.Min(Loadout.KillCdr, 4f);   // 单次击杀最多减 4 秒
            if (amount > 0f)
            {
                bool chained = Loadout.Set6(RuneCategory.Utility) && _chainKillTimer > 0f && _chainKillCount < ChainKillMaxExtra;
                float wanted = chained ? amount * 2f : amount;

                // v4.7：击杀类减冷却（收割 + 连锁收割）每 1 秒最多返还 KillCdrPerSecondCap 秒，
                // 连续击杀 / 大量小怪时不会把冷却无限刷到 0
                if (Time.time - _killCdrWindowStart >= 1f)
                {
                    _killCdrWindowStart = Time.time;
                    _killCdrWindowUsed = 0f;
                }
                float allowed = Mathf.Min(wanted, Mathf.Max(0f, KillCdrPerSecondCap - _killCdrWindowUsed));
                if (allowed > 0f)
                {
                    TriggerCooldownReduce(allowed, false);
                    _killCdrWindowUsed += allowed;
                }
                if (chained && allowed > amount + 0.0001f) _chainKillCount++;
                _chainKillTimer = 1.5f;
            }

            if (Loadout.Set4(RuneCategory.Utility) && enemy != null && (enemy.Kind == EnemyKind.Shield || enemy.Kind == EnemyKind.Boss))
            {
                if (_player != null) _player.ResetDashCooldown();
            }
        }

        private void TriggerHitCdr(Enemy target)
        {
            // 每秒最多触发 4 次
            if (Time.time - _hitCdrWindowStart >= 1f)
            {
                _hitCdrWindowStart = Time.time;
                _hitCdrCount = 0;
            }
            if (_hitCdrCount >= 4) return;
            _hitCdrCount++;

            float amount = Loadout.HitCdr;
            // 功能 4 件：命中被冰冻 / 减速的敌人时翻倍
            if (Loadout.Set4(RuneCategory.Utility) && target != null && (target.IsFrozen || target.IsSlowed)) amount *= 2f;
            // 功能 6 件：涌动（30% 概率 ×3，内置 1 秒冷却）
            if (Loadout.Set6(RuneCategory.Utility) && _hitCdrIcd <= 0f && Random.value < 0.30f)
            {
                amount *= 3f;
                _hitCdrIcd = 1f;
            }
            TriggerCooldownReduce(amount);
        }

        private void TriggerCooldownReduce(float seconds, bool respectSpellBudget = true)
        {
            if (seconds <= 0f) return;
            if (SpellCaster.Instance != null) SpellCaster.Instance.ReduceCooldowns(seconds, respectSpellBudget);
            if (_player != null) _player.ReduceCooldowns(seconds);
        }

        // ------------------------------------------------------------------
        // 受击 / 护盾 / 复活
        // ------------------------------------------------------------------
        private void HandleDamaged(float dmg)
        {
            _lastDamagedTime = Time.time;
            _regenBoostTimer = 3f;   // 生存 4 件：受伤后 3 秒内回复 ×2
        }

        private void HandleShieldBroken()
        {
            // 生存 6 件：反震（对 3 格内敌人造成 30 点伤害并击退）
            if (!Loadout.Set6(RuneCategory.Survival)) return;
            Vector2 c = transform.position;
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                if (Vector2.Distance(e.Center, c) > 3f + e.Width * 0.5f) continue;
                float dir = e.Center.x >= c.x ? 1f : -1f;
                e.TakeDamage(30f, DamageSource.Other, 0f);
                if (e.IsAlive) e.ApplyKnockback(dir * 5f, 3.5f, 0.4f);
            }
            FlashEffect.Spawn(c, 3f, new Color(0.6f, 0.85f, 1f, 0.8f), 0.22f);
            CameraFollow.Shake(0.25f, 0.14f);
            FloatingText.Spawn(c + Vector2.up * 1.1f, "反震", new Color(0.62f, 0.86f, 1f, 1f), 0.95f);
        }

        /// <summary>
        /// 浴火（生存 6 件）：每关首次死亡时以 25% 生命复活。返回 true 表示已复活。
        /// 若是掉出地图 / 跌到死亡线以下导致的死亡，复活时会把角色拉回最近的安全位置并清零刚体速度，
        /// 否则角色仍停在死亡线下方，下一帧掉出屏幕判定会再次处决（而复活次数已用完）。
        /// </summary>
        public bool TryRevive()
        {
            if (_health == null || !Loadout.Set6(RuneCategory.Survival) || _reviveUsed) return false;
            _reviveUsed = true;
            _health.Revive(0.25f);
            // 复活时清空玩家临时战斗状态（减速 / 击退 / 冲刺），避免带着残留状态起身
            if (_player != null) _player.ClearCombatStatuses();
            if (_player != null && _player.transform.position.y < LevelManager.FallDeathY)
                _player.RecoverToSafePosition();
            FloatingText.Spawn((Vector2)transform.position + Vector2.up * 1.2f, "浴火重生", new Color(1f, 0.62f, 0.32f, 1f), 1.05f);
            FlashEffect.Spawn(transform.position, 1.6f, new Color(1f, 0.6f, 0.3f, 0.85f), 0.3f);
            CameraFollow.Shake(0.3f, 0.2f);
            return true;
        }
    }
}
