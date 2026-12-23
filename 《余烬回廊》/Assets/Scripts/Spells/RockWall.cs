using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 磐岩法术生成的岩土山：
    /// - 实体碰撞体只挡敌人和敌人子弹，玩家可以穿过（避免把玩家自己关在墙里）
    /// - 嘲讽半径内的敌人改为走向它并攻击它（每 0.8 秒 7 点伤害）
    /// - 8 秒后自动消失；被打碎时提前消失
    /// - 同时最多存在 2 个（v4.7）：生成第 3 个时静默移除最早生成的那个，敌人随即恢复追击玩家
    /// - 满级被动：被毁时对周围敌人造成 34 点范围伤害（生成时的击飞在 SpellWorld 里结算）
    /// </summary>
    public class RockWall : MonoBehaviour
    {
        public static readonly List<RockWall> All = new List<RockWall>();

        public float Hp { get; private set; }
        public float Life { get; private set; }
        public bool Maxed { get; private set; }
        public bool TauntActive { get { return !_destroyed && Life > 0f; } }
        public float HalfWidth { get { return SpellDatabase.RockWidth * 0.5f; } }
        public Vector2 Center { get { return (Vector2)transform.position; } }

        private float _dmgMul = 1f;
        private bool _destroyed;
        private SpriteRenderer _sr;
        private Color _baseColor = new Color(0.50f, 0.43f, 0.36f, 1f);

        public static RockWall Spawn(Vector2 center, bool maxed, float dmgMul)
        {
            // v4.7：同时最多存在 SpellDatabase.RockMaxCount（2）个岩土山；超出时移除最早生成的那一个
            // （静默移除，不触发满级破碎伤害；敌人下一帧 FindTaunt 找不到被移除的岩土山就会恢复追击玩家）
            while (All.Count >= SpellDatabase.RockMaxCount)
            {
                RockWall oldest = null;
                for (int i = 0; i < All.Count; i++)
                {
                    if (All[i] != null) { oldest = All[i]; break; }
                }
                if (oldest == null) { All.RemoveAt(0); continue; }
                oldest.RemoveSilently();
            }

            GameObject go = new GameObject("RockWall");
            go.transform.position = new Vector3(center.x, center.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            float w = SpellDatabase.RockWidth;
            float h = SpellDatabase.RockHeight;
            SpriteRenderer sr = SpriteFactory.AddSquare(go, new Color(0.50f, 0.43f, 0.36f, 1f), 2, w, h);

            BoxCollider2D col = go.AddComponent<BoxCollider2D>();
            col.size = Vector2.one;   // 根物体 scale = (w, h)，size 1 正好是 w × h 的碰撞盒

            RockWall r = go.AddComponent<RockWall>();
            r.Hp = SpellDatabase.RockHp;
            r.Life = SpellDatabase.RockDuration;
            r.Maxed = maxed;
            r._dmgMul = dmgMul;
            r._sr = sr;
            r._baseColor = new Color(0.50f, 0.43f, 0.36f, 1f);

            // 玩家可以穿过岩土山
            PlayerController p = PlayerController.Instance;
            if (p != null && p.BoxCollider != null) Physics2D.IgnoreCollision(col, p.BoxCollider, true);

            return r;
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
            if (_destroyed) return;
            Life -= Time.deltaTime;
            if (Life <= 0f) Shatter(false);
        }

        public void TakeDamage(float amount)
        {
            if (_destroyed || amount <= 0f) return;
            Hp -= amount;
            if (Hp <= 0f)
            {
                Hp = 0f;
                Shatter(true);
                return;
            }
            RefreshVisual();
        }

        private void RefreshVisual()
        {
            if (_sr == null) return;
            float ratio = Mathf.Clamp01(Hp / SpellDatabase.RockHp);
            _sr.color = Color.Lerp(new Color(0.30f, 0.25f, 0.20f, 1f), _baseColor, ratio);
        }

        /// <summary>静默移除（被新岩土山挤掉 / 关卡清理）：不触发破碎伤害与特效，嘲讽立即失效。</summary>
        public void RemoveSilently()
        {
            if (_destroyed)
            {
                All.Remove(this);
                return;
            }
            _destroyed = true;
            All.Remove(this);
            if (gameObject != null) Destroy(gameObject);
        }

        private void Shatter(bool brokenByEnemy)
        {
            if (_destroyed) return;
            _destroyed = true;
            All.Remove(this);

            Vector2 c = Center;
            FlashEffect.Spawn(c, 1.6f, new Color(0.78f, 0.68f, 0.54f, 0.85f), 0.24f);

            if (Maxed)
            {
                // 满级被动：岩土山被毁时对周围敌人造成范围伤害
                float radius = SpellDatabase.RockKnockRadius;
                for (int i = Enemy.All.Count - 1; i >= 0; i--)
                {
                    Enemy e = Enemy.All[i];
                    if (e == null || !e.IsAlive) continue;
                    if (Mathf.Abs(e.Center.x - c.x) <= radius + e.Width * 0.5f &&
                        Mathf.Abs(e.Center.y - c.y) <= SpellDatabase.RockHeight * 0.5f + e.Height * 0.5f)
                    {
                        e.TakeDamage(SpellDatabase.RockBreakDamage * _dmgMul, DamageSource.Spell, 0f);
                    }
                }
                FlashEffect.Spawn(c, radius, new Color(1f, 0.70f, 0.35f, 0.8f), 0.28f);
                CameraFollow.Shake(0.2f, 0.12f);
            }

            Destroy(gameObject);
        }

        /// <summary>找离 from 最近、且在 radius 内的岩土山（敌人用它决定是否被嘲讽）。</summary>
        public static RockWall FindTaunt(Vector2 from, float radius)
        {
            RockWall best = null;
            float bestD = radius;
            for (int i = 0; i < All.Count; i++)
            {
                RockWall r = All[i];
                if (r == null || !r.TauntActive) continue;
                float d = Vector2.Distance(from, r.Center);
                if (d <= bestD)
                {
                    bestD = d;
                    best = r;
                }
            }
            return best;
        }

        /// <summary>关卡切换时直接清理，不触发破碎伤害与特效。</summary>
        public static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                RockWall r = All[i];
                if (r != null)
                {
                    r._destroyed = true;
                    Destroy(r.gameObject);
                }
            }
            All.Clear();
        }
    }
}
