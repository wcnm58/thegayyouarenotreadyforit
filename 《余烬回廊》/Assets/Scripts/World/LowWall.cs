using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 矮墙 / 掩体（v4.9）：
    /// - 只挡敌方子弹（玩家子弹直接穿过），是玩家对抗远程火力的掩体，也可以跳上顶面获得高地优势；
    /// - 可被近战怪（冲锋兵 / 盾兵）拆掉：近战怪走到墙前蓄力攻击，命中 <see cref="DefaultHits"/> 次后整块拆除；
    ///   玩家子弹 / 爆炸不会损坏矮墙。
    /// 近战攻击前摇与结算在 Enemy.UpdateMeleeAttack 中处理。
    /// </summary>
    public class LowWall : MonoBehaviour
    {
        public static readonly List<LowWall> All = new List<LowWall>();
        public const int DefaultHits = 2;

        public int maxHits = DefaultHits;
        public int hitsLeft = DefaultHits;
        public bool Broken { get; private set; }
        public float HpRatio { get { return maxHits > 0 ? Mathf.Clamp01((float)hitsLeft / maxHits) : 0f; } }

        private SpriteRenderer _sr;
        private Color _baseColor = Color.white;

        public void Init(Color baseColor)
        {
            maxHits = DefaultHits;
            hitsLeft = DefaultHits;
            Broken = false;
            _baseColor = baseColor;
            _sr = GetComponent<SpriteRenderer>();
            if (_sr != null) _sr.color = baseColor;
        }

        private void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
        }

        private void OnDisable()
        {
            All.Remove(this);
        }

        /// <summary>近战攻击命中矮墙：默认每次扣 1 点耐久，归零后拆除。返回 true 表示本次命中把墙拆掉了。</summary>
        public bool TakeMeleeHit(int amount = 1)
        {
            if (Broken || amount <= 0) return false;
            hitsLeft -= amount;
            Vector3 p = transform.position;
            if (hitsLeft <= 0)
            {
                hitsLeft = 0;
                Broken = true;
                All.Remove(this);
                FlashEffect.Spawn(p, Mathf.Max(transform.localScale.x, 1.4f) * 0.6f, new Color(0.80f, 0.78f, 0.74f, 0.9f), 0.24f);
                CameraFollow.Shake(0.16f, 0.10f);
                FloatingText.Spawn(p + Vector3.up * 0.45f, "矮墙被拆毁", new Color(0.86f, 0.84f, 0.78f, 1f), 0.85f);
                Destroy(gameObject);
                return true;
            }

            // 第一次受击：墙体变暗，提示再挨一下就会被拆掉
            if (_sr != null) _sr.color = Color.Lerp(Color.Lerp(_baseColor, Color.black, 0.55f), _baseColor, HpRatio);
            FlashEffect.Spawn(p, 0.42f, new Color(0.88f, 0.86f, 0.80f, 0.85f), 0.14f);
            FloatingText.Spawn(p + Vector3.up * 0.45f, "矮墙受损", new Color(0.86f, 0.84f, 0.78f, 1f), 0.75f);
            return false;
        }

        public static LowWall FromCollider(Collider2D c)
        {
            return c != null ? c.GetComponent<LowWall>() : null;
        }

        public static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                if (All[i] != null) Destroy(All[i].gameObject);
            }
            All.Clear();
        }
    }
}
