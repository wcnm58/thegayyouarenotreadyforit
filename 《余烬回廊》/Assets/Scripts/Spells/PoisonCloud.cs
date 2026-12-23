using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 毒药法术的毒云：持续 5 秒，每 0.45 秒对范围内敌人造成 9 点伤害并施加移速 −35%。
    /// 满级被动：毒伤随存在时间线性递增（结束时最高 1.6 倍）；云内敌人造成的伤害 −40%。
    /// v4.7：同一时间只保留 1 团毒云——再次施放会替换掉旧毒云，毒伤不会因多团毒云重叠而独立叠加。
    /// </summary>
    public class PoisonCloud : MonoBehaviour
    {
        public static readonly List<PoisonCloud> All = new List<PoisonCloud>();

        public Vector2 Center { get { return (Vector2)transform.position; } }
        public float Radius { get { return SpellDatabase.PoisonRadius; } }
        public float RemainingLife { get { return _life; } }
        public bool Maxed { get { return _maxed; } }
        public float Age { get { return _age; } }

        private float _dmgMul = 1f;
        private bool _maxed;
        private float _age;
        private float _life;
        private float _tickTimer;
        private bool _expired;
        private SpriteRenderer _sr;
        private Vector3 _baseScale;

        public static PoisonCloud Spawn(Vector2 center, float dmgMul, bool maxed)
        {
            // 毒云不独立叠加：新毒云落地时先移除场上已有的毒云（最多同时存在 PoisonMaxClouds 团）
            for (int i = All.Count - 1; i >= 0; i--)
            {
                PoisonCloud old = All[i];
                if (old != null) old.Expire();
            }
            All.Clear();

            GameObject go = new GameObject("PoisonCloud");
            go.transform.position = new Vector3(center.x, center.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            float d = SpellDatabase.PoisonRadius * 2f;
            SpriteRenderer sr = SpriteFactory.AddSquare(go, new Color(0.42f, 0.72f, 0.30f, 0.34f), 2, d, d);

            PoisonCloud c = go.AddComponent<PoisonCloud>();
            c._dmgMul = dmgMul;
            c._maxed = maxed;
            c._life = SpellDatabase.PoisonDuration;
            c._age = 0f;
            c._tickTimer = 0.05f;   // 落地后很快跳第一次伤害
            c._sr = sr;
            c._baseScale = go.transform.localScale;
            return c;
        }

        /// <summary>立即失效并销毁（被新毒云替换 / 关卡清理时调用），本帧起不再结算伤害。</summary>
        public void Expire()
        {
            _expired = true;
            _life = 0f;
            All.Remove(this);
            if (this != null && gameObject != null) Destroy(gameObject);
        }

        private void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
        }

        private void OnDisable()
        {
            All.Remove(this);
        }

        private void Update()
        {
            if (_expired) return;
            float dt = Time.deltaTime;
            _age += dt;
            _life -= dt;
            _tickTimer -= dt;

            bool doTick = _tickTimer <= 0f;
            if (doTick) _tickTimer = SpellDatabase.PoisonTickInterval;

            float ramp = _maxed
                ? Mathf.Lerp(1f, SpellDatabase.PoisonRampMaxMultiplier, Mathf.Clamp01(_age / SpellDatabase.PoisonDuration))
                : 1f;
            float tickDamage = SpellDatabase.PoisonTickDamage * _dmgMul * ramp;

            // 反向遍历：TakeDamage 可能击杀敌人并从 All 移除
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                float touch = Mathf.Min(e.Width, e.Height) * 0.35f;
                if (Vector2.Distance(e.Center, Center) > SpellDatabase.PoisonRadius + touch) continue;

                e.ApplySlow(SpellDatabase.PoisonSlowRefresh, SpellDatabase.PoisonSlowFactor);
                if (_maxed) e.ApplyWeak(SpellDatabase.PoisonSlowRefresh);
                if (doTick) e.TakeDamage(tickDamage, DamageSource.Spell, 0f);
            }

            // 视觉：轻微呼吸 + 结束前淡出
            if (_sr != null)
            {
                float pulse = 1f + 0.04f * Mathf.Sin(_age * 6f);
                transform.localScale = _baseScale * pulse;
                float fade = Mathf.Clamp01(_life / 0.8f);
                _sr.color = new Color(0.42f, 0.72f, 0.30f, 0.34f * fade);
            }

            if (_life <= 0f) Destroy(gameObject);
        }

        public static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                PoisonCloud c = All[i];
                if (c != null)
                {
                    c._expired = true;
                    c._life = 0f;
                    Destroy(c.gameObject);
                }
            }
            All.Clear();
        }
    }
}
