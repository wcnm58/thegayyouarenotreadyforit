using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// Enemy 的状态效果（partial 拆分，v4.5；v4.7 拆分灼烧状态并明确叠加规则）：
    /// 减速 / 攻速降低 / 冰冻 / 虚弱 / 眩晕与击退、余烬灼烧（固定总伤害）与烟花炮百分比灼烧（两套独立状态）。
    ///
    /// 叠加 / 覆盖规则（v4.7）：
    /// - 减速：多次施加取「更强减速 + 更长剩余时间」，不同来源不叠加倍率；
    /// - 攻速降低：同上，取更强的一档并刷新时长；
    /// - 冰冻：取最长剩余时间；Boss 冰冻固定为 SpellDatabase.FrostBossFreezeDuration（0.9 秒）；
    ///   冰冻期间敌人停止行动，但灼烧等持续伤害照常结算；解冻不会清掉减速 / 灼烧；
    /// - 虚弱（毒药满级被动）：取最长剩余时间；
    /// - 眩晕 / 击退：取最长剩余时间；Boss 免疫位移与击退附带眩晕；
    /// - 余烬灼烧（攻击 6 件，固定总伤害）与烟花炮灼烧（按目标最大生命百分比）是两套独立状态：
    ///   各自独立计时、独立结算、可同时存在，施加其中一种不会覆盖 / 清除另一种；同种灼烧重复施加时刷新覆盖。
    /// 状态计时在 Enemy.cs 的 UpdateTimers 中推进；死亡 / 离场时 ClearStatusEffects 统一清空。
    /// </summary>
    public partial class Enemy
    {
        // ---- 余烬灼烧（攻击 6 件：3 秒内额外造成该次伤害 30%，固定总伤害）----
        private float _burnTimer;
        private float _burnDps;
        private float _burnTickTimer;

        // ---- 烟花炮满级被动：按目标最大生命百分比的灼烧（独立状态，不被余烬灼烧覆盖）----
        private float _fwBurnTimer;
        private float _fwBurnMaxHpPerSec;
        private float _fwBurnTickTimer;

        // 状态效果
        private float _slowTimer;
        private float _slowFactor = 1f;
        private float _attackSlowTimer;
        private float _attackSlowFactor;   // 0.5 表示攻速减半
        private float _weakTimer;          // 毒药满级被动：造成伤害降低
        private float _freezeTimer;

        public void ApplySlow(float duration, float factor)
        {
            if (duration <= 0f) return;
            if (_slowTimer <= 0f || factor < _slowFactor) _slowFactor = factor;
            _slowTimer = Mathf.Max(_slowTimer, duration);
        }

        /// <summary>攻速降低：factor = 0.5 表示攻速减半（射击间隔 / 攻击间隔翻倍）。</summary>
        public void ApplyAttackSlow(float duration, float factor)
        {
            if (duration <= 0f) return;
            if (_attackSlowTimer <= 0f || factor > _attackSlowFactor) _attackSlowFactor = factor;
            _attackSlowTimer = Mathf.Max(_attackSlowTimer, duration);
        }

        public void ApplyFreeze(float duration)
        {
            if (duration <= 0f) return;
            if (IsBoss) duration = Mathf.Min(duration, SpellDatabase.FrostBossFreezeDuration);   // Boss 冰冻固定 0.9 秒
            _freezeTimer = Mathf.Max(_freezeTimer, duration);
            CancelMeleeWindup();
            CancelLeap();
            if (_rb != null)
            {
                Vector2 v = _rb.GetVelocity();
                v.x = 0f;
                _rb.SetVelocity(v);
            }
        }

        public void ClearFreeze()
        {
            _freezeTimer = 0f;
        }

        public void ApplyWeak(float duration)
        {
            if (duration <= 0f) return;
            _weakTimer = Mathf.Max(_weakTimer, duration);
        }

        public void ApplyStun(float duration)
        {
            _stunTimer = Mathf.Max(_stunTimer, duration);
            CancelMeleeWindup();
            CancelLeap();
        }

        /// <summary>击退 / 击飞。Boss 免疫位移，但眩晕时间照常（不会让 Boss 长时间定住）。</summary>
        public void ApplyKnockback(float vx, float vy, float stun)
        {
            if (!IsAlive) return;
            if (IsBoss) return;   // Boss 免疫位移与击退附带的眩晕（否则磐岩 / 震爆可以把 Boss 锁住）
            _stunTimer = Mathf.Max(_stunTimer, stun);
            CancelMeleeWindup();
            CancelLeap();
            if (_rb != null) _rb.SetVelocity(new Vector2(vx, vy));
        }

        /// <summary>打断近战前摇（不返还冷却，敌人需重新起手）。</summary>

        private float SpeedMul { get { return _slowTimer > 0f ? _slowFactor : 1f; } }
        private float AtkSpeedMul { get { return _attackSlowTimer > 0f ? Mathf.Clamp01(1f - _attackSlowFactor) : 1f; } }
        private float OutDamageMul { get { return _weakTimer > 0f ? SpellDatabase.PoisonWeakFactor : 1f; } }

        /// <summary>
        /// 余烬灼烧：在 duration 秒内总共造成 totalDamage 点灼烧伤害（同种灼烧重复施加时刷新持续时间与总伤害）。
        /// 不影响独立的烟花炮百分比灼烧。
        /// </summary>
        public void ApplyBurn(float totalDamage, float duration)
        {
            if (!IsAlive || totalDamage <= 0f || duration <= 0f) return;
            _burnDps = totalDamage / duration;
            _burnTimer = duration;
            if (_burnTickTimer <= 0f) _burnTickTimer = 0.5f;
        }

        /// <summary>
        /// 烟花炮满级被动：每秒造成目标最大生命 pctPerSec 的灼烧伤害，持续 duration 秒（每 0.5 秒结算一次）。
        /// 与余烬灼烧相互独立，重复施加只刷新自身。
        /// </summary>
        public void ApplyMaxHpBurn(float pctPerSec, float duration)
        {
            if (!IsAlive || pctPerSec <= 0f || duration <= 0f || _health == null) return;
            _fwBurnMaxHpPerSec = pctPerSec;
            _fwBurnTimer = duration;
            if (_fwBurnTickTimer <= 0f) _fwBurnTickTimer = 0.5f;
        }

        /// <summary>任意一种灼烧仍在持续。</summary>
        public bool IsBurning { get { return _burnTimer > 0f || _fwBurnTimer > 0f; } }
        /// <summary>余烬灼烧（固定总伤害）是否生效中。</summary>
        public bool IsEmberBurning { get { return _burnTimer > 0f; } }
        /// <summary>烟花炮百分比灼烧是否生效中。</summary>
        public bool IsFireworkBurning { get { return _fwBurnTimer > 0f; } }
        /// <summary>烟花炮百分比灼烧的每秒倍率（未生效时为 0）。</summary>
        public float BurnMaxHpPerSec { get { return _fwBurnTimer > 0f ? _fwBurnMaxHpPerSec : 0f; } }

        public float SlowRemaining { get { return _slowTimer; } }
        public float SlowFactor { get { return _slowTimer > 0f ? _slowFactor : 1f; } }

        /// <summary>清空全部临时状态（减速 / 攻速降低 / 虚弱 / 冰冻 / 眩晕 / 两种灼烧）。
        /// 敌人死亡、离场时由 HandleDied / OnDisable 调用，保证不会有残留状态影响下一场战斗或复活逻辑。
        /// </summary>
        public void ClearStatusEffects()
        {
            _slowTimer = 0f;
            _slowFactor = 1f;
            _attackSlowTimer = 0f;
            _attackSlowFactor = 0f;
            _weakTimer = 0f;
            _freezeTimer = 0f;
            _stunTimer = 0f;
            _burnTimer = 0f;
            _burnDps = 0f;
            _burnTickTimer = 0f;
            _fwBurnTimer = 0f;
            _fwBurnMaxHpPerSec = 0f;
            _fwBurnTickTimer = 0f;
        }
    }
}
