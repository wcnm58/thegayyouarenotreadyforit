using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 寒霜的冰山：延迟成形 → 冰冻范围内敌人 → 冰冻结束时造成伤害后消失。
    /// 满级被动：
    /// - 冰山有 60 点血，能被玩家子弹 / 炮弹 / 炸药攻击
    /// - 提前打碎时造成双倍伤害（52），并解除冰冻、使范围内敌人移速与攻速 −50% 持续 3 秒
    /// 未满级时没有碰撞体，也不能被攻击，只是纯控场。
    /// </summary>
    public class Iceberg : MonoBehaviour
    {
        public static readonly List<Iceberg> All = new List<Iceberg>();

        public bool Formed { get; private set; }
        public bool Broken { get; private set; }
        public bool Maxed { get; private set; }
        public float Hp { get; private set; }
        public float MaxHp { get { return SpellDatabase.IcebergMaxHp; } }
        public float Life { get; private set; }
        public bool Attackable { get { return Maxed && Formed && !Broken; } }
        public Vector2 RangeCenter { get { return _rangeCenter; } }
        public float Radius { get { return SpellDatabase.FrostFreezeRadius; } }

        private float _dmgMul = 1f;
        private float _formTimer;
        private Vector2 _rangeCenter;
        private GameObject _visual;
        private SpriteRenderer _visualSr;
        private Color _visualColor;
        private float _hitFlash;
        private BoxCollider2D _col;

        /// <summary>groundPos 是法术落点（地面高度），冰山从那里向上长出来。</summary>
        public static Iceberg Spawn(Vector2 groundPos, float dmgMul, bool maxed)
        {
            GameObject go = new GameObject("Iceberg");
            go.transform.position = new Vector3(groundPos.x, groundPos.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            Iceberg ice = go.AddComponent<Iceberg>();
            ice.Maxed = maxed;
            ice._dmgMul = dmgMul;
            ice.Formed = false;
            ice.Broken = false;
            ice.Life = SpellDatabase.FrostFreezeDuration;
            ice._rangeCenter = groundPos + new Vector2(0f, 0.8f);
            ice._formTimer = SpellDatabase.FrostFormDelay;
            ice._visualColor = new Color(0.62f, 0.86f, 1f, 0.92f);

            // 冰山视觉：从地面向上 2.2 高的方块
            ice._visual = SpriteFactory.CreateVisual(go.transform, "Visual", new Vector3(0f, 1.1f, 0f),
                2.0f, 2.2f, ice._visualColor, 4);
            ice._visualSr = ice._visual.GetComponent<SpriteRenderer>();
            ice._visual.transform.localScale = new Vector3(0.2f, 0.2f, 1f);   // 成形前从小变大

            // 落点处先给一圈减速提示
            FlashEffect.Spawn(groundPos, SpellDatabase.FrostSlowRadius, new Color(0.62f, 0.86f, 1f, 0.75f), 0.25f);
            return ice;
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
            if (Broken) return;
            float dt = Time.deltaTime;

            if (_hitFlash > 0f)
            {
                _hitFlash -= dt;
                if (_visualSr != null)
                {
                    _visualSr.color = _hitFlash > 0f ? Color.white : _visualColor;
                }
            }

            if (!Formed)
            {
                _formTimer -= dt;
                float t = 1f - Mathf.Clamp01(_formTimer / Mathf.Max(0.01f, SpellDatabase.FrostFormDelay));
                if (_visual != null) _visual.transform.localScale = new Vector3(0.2f + 0.8f * t, 0.2f + 0.8f * t, 1f);
                if (_formTimer <= 0f) Form();
                return;
            }

            Life -= dt;
            if (Life <= 0f) Shatter(false);
        }

        private void Form()
        {
            Formed = true;
            Hp = SpellDatabase.IcebergMaxHp;
            if (_visual != null) _visual.transform.localScale = new Vector3(1f, 1f, 1f);

            // 冰冻范围内所有敌人（Boss 的时长在 Enemy.ApplyFreeze 里减半）
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                if (InRange(e)) e.ApplyFreeze(SpellDatabase.FrostFreezeDuration);
            }
            FlashEffect.Spawn(RangeCenter, Radius, new Color(0.70f, 0.90f, 1f, 0.85f), 0.22f);

            if (Maxed)
            {
                // 满级被动：冰山可被攻击 → 需要有碰撞体（触发器，只用于弹道的 OverlapCircle 检测）
                _col = gameObject.AddComponent<BoxCollider2D>();
                _col.isTrigger = true;
                _col.size = new Vector2(2.0f, 2.2f);
                _col.offset = new Vector2(0f, 1.1f);
            }
        }

        private bool InRange(Enemy e)
        {
            float touch = Mathf.Min(e.Width, e.Height) * 0.35f;
            return Vector2.Distance(e.Center, RangeCenter) <= Radius + touch;
        }

        /// <summary>玩家攻击冰山。返回 true 表示这次攻击把它打碎了。</summary>
        public bool TakeDamage(float amount)
        {
            if (!Attackable || amount <= 0f) return false;
            Hp -= amount;
            _hitFlash = 0.08f;
            if (_visualSr != null) _visualSr.color = Color.white;
            if (Hp <= 0f)
            {
                Shatter(true);
                return true;
            }
            return false;
        }

        private void Shatter(bool earlyBroken)
        {
            if (Broken) return;
            Broken = true;
            All.Remove(this);

            Vector2 c = RangeCenter;
            bool doubleHit = earlyBroken && Maxed;
            float damage = (doubleHit ? SpellDatabase.IcebergBreakDamage : SpellDatabase.FrostEndDamage) * _dmgMul;

            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                if (!InRange(e)) continue;

                if (doubleHit)
                {
                    // 提前碎冰：解除冰冻 → 双倍伤害 → 移速 / 攻速 −50% 持续 3 秒
                    e.ClearFreeze();
                    e.TakeDamage(damage, DamageSource.Spell, 0f);
                    if (e != null && e.IsAlive)
                    {
                        e.ApplySlow(SpellDatabase.IcebergBreakSlowDuration, SpellDatabase.IcebergBreakSlowFactor);
                        e.ApplyAttackSlow(SpellDatabase.IcebergBreakSlowDuration, SpellDatabase.IcebergBreakSlowFactor);
                    }
                }
                else
                {
                    e.TakeDamage(damage, DamageSource.Spell, 0f);
                }
            }

            FlashEffect.Spawn(c, Radius, new Color(0.72f, 0.90f, 1f, 0.9f), 0.26f);
            if (doubleHit)
            {
                FloatingText.Spawn(c + Vector2.up * 0.8f, "碎冰！", new Color(0.72f, 0.92f, 1f, 1f), 1.1f);
                CameraFollow.Shake(0.3f, 0.16f);
            }
            Destroy(gameObject);
        }

        public static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Iceberg ice = All[i];
                if (ice != null)
                {
                    ice.Broken = true;
                    Destroy(ice.gameObject);
                }
            }
            All.Clear();
        }
    }
}
