using System;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 通用生命值组件：玩家和敌人共用。
    /// 负责扣血、无敌帧计时、死亡事件；不关心自己挂在谁身上。
    /// </summary>
    public class Health : MonoBehaviour
    {
        public float maxHp = 100f;
        public float currentHp = 100f;

        private float _invulnerableTimer;

        // ---- 玩家护盾（壁垒符石；敌人默认 0，不影响原有逻辑）----
        /// <summary>可再生护盾：先于生命值吸收伤害。</summary>
        public float shield;
        /// <summary>临时护盾（血怒 6 件：溢出的吸血转化，限时消失），同样先于生命值吸收。</summary>
        public float tempShield;
        /// <summary>护盾存在时的减伤比例（壁垒 4 件：0.15）。</summary>
        public float damageReduction;
        /// <summary>护盾被击破时触发（反震 6 件）。</summary>
        public event Action OnShieldBroken;

        public bool IsDead { get { return currentHp <= 0f; } }
        public float HpRatio { get { return maxHp > 0f ? Mathf.Clamp01(currentHp / maxHp) : 0f; } }
        public bool IsInvulnerable { get { return _invulnerableTimer > 0f; } }

        /// <summary>受伤时触发，参数是本次实际扣除的血量。</summary>
        public event Action<float> OnDamaged;

        /// <summary>死亡时触发（只会触发一次）。</summary>
        public event Action OnDied;

        /// <summary>初始化 / 重置血量。</summary>
        public void Init(float hp)
        {
            maxHp = hp;
            currentHp = hp;
            _invulnerableTimer = 0f;
            shield = 0f;
            tempShield = 0f;
            damageReduction = 0f;
        }

        /// <summary>复活：按最大生命的比例恢复（浴火 6 件），给一段无敌时间。</summary>
        public void Revive(float ratio, float invuln = 1.5f)
        {
            currentHp = Mathf.Clamp(maxHp * Mathf.Clamp01(ratio), 1f, maxHp);
            _invulnerableTimer = invuln;
        }

        private void Update()
        {
            if (_invulnerableTimer > 0f) _invulnerableTimer -= Time.deltaTime;
        }

        /// <summary>
        /// 尝试造成伤害。
        /// 返回 true 表示真的扣了血；处于无敌帧内或已死亡时返回 false。
        /// invulnDuration &gt; 0 时，受伤后会获得一段无敌时间（玩家受击 0.9 秒用这个实现）。
        /// </summary>
        public bool TakeDamage(float amount, float invulnDuration = 0f)
        {
            if (IsDead || amount <= 0f) return false;
            if (_invulnerableTimer > 0f) return false;

            float incoming = amount;

            // 护盾存在时的减伤（壁垒 4 件）
            if ((shield > 0f || tempShield > 0f) && damageReduction > 0f)
                incoming *= Mathf.Clamp01(1f - damageReduction);

            // 先扣临时护盾，再扣可再生护盾
            bool hadShield = shield > 0f;
            if (tempShield > 0f && incoming > 0f)
            {
                float a = Mathf.Min(tempShield, incoming);
                tempShield -= a;
                incoming -= a;
                if (tempShield < 0.0001f) tempShield = 0f;
            }
            if (shield > 0f && incoming > 0f)
            {
                float a = Mathf.Min(shield, incoming);
                shield -= a;
                incoming -= a;
                if (shield < 0.0001f) shield = 0f;
            }
            bool shieldBroken = hadShield && shield <= 0f;

            if (incoming > 0f)
            {
                currentHp = Mathf.Max(0f, currentHp - incoming);
                if (invulnDuration > 0f) _invulnerableTimer = invulnDuration;
                if (OnDamaged != null) OnDamaged.Invoke(incoming);
            }
            else
            {
                // 伤害被护盾完全吸收：仍给无敌帧，避免连续多段伤害瞬间打穿
                if (invulnDuration > 0f) _invulnerableTimer = invulnDuration;
            }

            if (shieldBroken && OnShieldBroken != null) OnShieldBroken.Invoke();

            if (currentHp <= 0f && OnDied != null) OnDied.Invoke();
            return true;
        }

        /// <summary>
        /// 直接判定死亡（无视无敌帧）：用于「角色掉出屏幕」这类场景处决，不经过伤害/受击流程。
        /// </summary>
        public void Kill()
        {
            if (IsDead) return;
            currentHp = 0f;
            _invulnerableTimer = 0f;
            if (OnDied != null) OnDied.Invoke();
        }

        /// <summary>不造成伤害，只给一段无敌时间（冲刺起手 / 复活保护用）。</summary>
        public void GrantInvulnerability(float duration)
        {
            if (duration > _invulnerableTimer) _invulnerableTimer = duration;
        }

        /// <summary>回血，不会超过上限。</summary>
        public void Heal(float amount)
        {
            if (IsDead || amount <= 0f) return;
            currentHp = Mathf.Min(maxHp, currentHp + amount);
        }
    }
}
