using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// Enemy 的状态效果（partial 拆分，v4.5）：
    /// 减速 / 攻速降低 / 冰冻 / 虚弱 / 眩晕与击退、余烬灼烧（持续伤害）的字段、施加与查询方法。
    /// 状态计时在 Enemy.cs 的 UpdateTimers 中推进，视觉与移动在核心流程里读取这些状态。
    /// </summary>
    public partial class Enemy
    {
        // 灼痕 6 件：余烬灼烧（持续伤害，不触发吸血 / 额外一击 / 灼烧自身）
        private float _burnTimer;
        private float _burnDps;
        private float _burnMaxHpPerSec;   // >0 时灼烧按目标最大生命百分比结算（烟花炮满级被动）
        private float _burnTickTimer;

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
            if (IsBoss) duration *= 0.5f;   // Boss 冰冻时间减半，否则定身过于致命
            _freezeTimer = Mathf.Max(_freezeTimer, duration);
            CancelMeleeWindup();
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
        }

        /// <summary>击退 / 击飞。Boss 免疫位移，但眩晕时间照常（不会让 Boss 长时间定住）。</summary>
        public void ApplyKnockback(float vx, float vy, float stun)
        {
            if (!IsAlive) return;
            if (IsBoss) return;   // Boss 免疫位移与击退附带的眩晕（否则磐岩 / 震爆可以把 Boss 锁住）
            _stunTimer = Mathf.Max(_stunTimer, stun);
            CancelMeleeWindup();
            if (_rb != null) _rb.SetVelocity(new Vector2(vx, vy));
        }

        /// <summary>打断近战前摇（不返还冷却，敌人需重新起手）。</summary>

        private float SpeedMul { get { return _slowTimer > 0f ? _slowFactor : 1f; } }
        private float AtkSpeedMul { get { return _attackSlowTimer > 0f ? Mathf.Clamp01(1f - _attackSlowFactor) : 1f; } }
        private float OutDamageMul { get { return _weakTimer > 0f ? SpellDatabase.PoisonWeakFactor : 1f; } }

        /// <summary>余烬灼烧：在 duration 秒内总共造成 totalDamage 点灼烧伤害（每次施加刷新持续时间与总伤害）。</summary>
        public void ApplyBurn(float totalDamage, float duration)
        {
            if (!IsAlive || totalDamage <= 0f || duration <= 0f) return;
            _burnDps = totalDamage / duration;
            _burnMaxHpPerSec = 0f;
            _burnTimer = duration;
            if (_burnTickTimer <= 0f) _burnTickTimer = 0.5f;
        }

        /// <summary>烟花炮满级被动：每秒造成目标最大生命 pctPerSec 的灼烧伤害，持续 duration 秒（每 0.5 秒结算一次）。</summary>
        public void ApplyMaxHpBurn(float pctPerSec, float duration)
        {
            if (!IsAlive || pctPerSec <= 0f || duration <= 0f || _health == null) return;
            _burnDps = 0f;
            _burnMaxHpPerSec = pctPerSec;
            _burnTimer = duration;
            if (_burnTickTimer <= 0f) _burnTickTimer = 0.5f;
        }

        public bool IsBurning { get { return _burnTimer > 0f; } }
        public float BurnMaxHpPerSec { get { return _burnTimer > 0f ? _burnMaxHpPerSec : 0f; } }

    }
}
