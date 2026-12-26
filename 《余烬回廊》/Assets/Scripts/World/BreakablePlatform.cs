using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 可破坏高台：被子弹穿过时累计破坏度，3 次命中后坍塌；玩家站在上面朝下射击有 +15% 伤害与零扩散。
    ///
    /// 重要规则（关卡设计约束）：可破坏高台只能放在「可以绕开」的位置。
    /// 必经路径（例如第三章的攀爬路线）上的平台一律不能挂这个组件，否则一旦碎了会导致无法通关。
    /// </summary>
    public class BreakablePlatform : MonoBehaviour
    {
        public static readonly List<BreakablePlatform> All = new List<BreakablePlatform>();
        public const float DefaultMaxHp = 3f;
        /// <summary>炸药爆炸一次对可破坏平台造成的破坏度（耐久 3：两发炸药炸塌，第一发后裂开一半）。</summary>
        public const float BombDamage = 1.5f;

        public float maxHp = DefaultMaxHp;
        public float hp = DefaultMaxHp;
        public bool Broken { get; private set; }
        public float HpRatio { get { return maxHp > 0f ? Mathf.Clamp01(hp / maxHp) : 0f; } }
        /// <summary>已显示的裂缝数量（0 ~ 裂缝总数），随破坏程度增加。</summary>
        public int VisibleCracks { get { return _visibleCracks; } }
        public int TotalCracks { get { return _cracks.Count; } }

        private SpriteRenderer _sr;
        private Collider2D _col;
        private Color _baseColor = Color.white;
        private readonly List<GameObject> _cracks = new List<GameObject>();   // 子物体 Crack0..N，按破坏程度逐级显示
        private int _visibleCracks;

        public void Init(float health, Color baseColor)
        {
            maxHp = health > 0f ? health : DefaultMaxHp;
            hp = maxHp;
            _baseColor = baseColor;
            _sr = GetComponent<SpriteRenderer>();
            _col = GetComponent<Collider2D>();
            Broken = false;

            // 收集子物体里的裂缝段（按名字排序），初始全部隐藏，受损后逐段显现
            _cracks.Clear();
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform t = transform.GetChild(i);
                if (t.name.StartsWith("Crack")) _cracks.Add(t.gameObject);
            }
            _cracks.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            RefreshVisual();
        }

        private void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
        }

        private void OnDisable()
        {
            All.Remove(this);
        }

        public void Damage(float amount)
        {
            if (Broken || amount <= 0f) return;
            hp -= amount;
            if (hp <= 0f)
            {
                hp = 0f;
                Break();
                return;
            }
            RefreshVisual();
        }

        public void Break()
        {
            if (Broken) return;
            Broken = true;
            All.Remove(this);
            Vector3 p = transform.position;
            FlashEffect.Spawn(p, Mathf.Max(transform.localScale.x, 1.4f) * 0.55f, new Color(0.78f, 0.68f, 0.52f, 0.9f), 0.25f);
            CameraFollow.Shake(0.18f, 0.12f);
            FloatingText.Spawn(p + Vector3.up * 0.3f, "高台坍塌", new Color(0.85f, 0.76f, 0.6f, 1f), 0.85f);
            Destroy(gameObject);
        }

        /// <summary>
        /// v5.3：玩家是否正站在这块可破坏高台的顶面（脚底贴着平台顶、水平落在平台范围内）。
        /// 用于敌方远程判定：玩家站在高台上时，这块高台不再挡敌方子弹 / 不再挡射手视线，避免高台变成对远程无敌的安全区。
        /// </summary>
        public bool PlayerOnTop()
        {
            if (Broken) return false;
            PlayerController pc = PlayerController.Instance;
            if (pc == null || pc.Health == null || pc.Health.IsDead) return false;
            Collider2D c = _col != null ? _col : GetComponent<Collider2D>();
            if (c == null) return false;
            Bounds b = c.bounds;
            Vector3 p = pc.transform.position;
            float feetY = p.y - PlayerController.Height * 0.5f;
            return p.x >= b.min.x - 0.25f && p.x <= b.max.x + 0.25f && Mathf.Abs(feetY - b.max.y) <= 0.35f;
        }

        private void RefreshVisual()
        {
            float ratio = HpRatio;

            // 裂缝：破坏度越高显示越多（每段裂缝大约占 1 段；满血 0 道，临碎前全部显现）
            float damage = 1f - ratio;
            int total = _cracks.Count;
            int show = damage <= 0f || total == 0 ? 0 : Mathf.Clamp(Mathf.CeilToInt(damage * total - 0.0001f), 1, total);
            _visibleCracks = show;
            for (int i = 0; i < total; i++)
            {
                bool on = i < show;
                if (_cracks[i].activeSelf != on) _cracks[i].SetActive(on);
            }

            // hp 越低本体颜色越暗：给玩家「这平台快碎了」的视觉提示
            if (_sr == null) return;
            Color cracked = new Color(0.26f, 0.17f, 0.13f, 1f);
            _sr.color = Color.Lerp(cracked, _baseColor, ratio);
        }

        /// <summary>Boss 砸地等范围伤害：对半径内所有可破坏高台造成伤害（按平台中心距离）。</summary>
        public static void DamageAllInRadius(Vector2 center, float radius, float amount)
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                BreakablePlatform bp = All[i];
                if (bp == null) continue;
                if (Vector2.Distance(bp.transform.position, center) <= radius) bp.Damage(amount);
            }
        }

        /// <summary>
        /// 爆炸范围伤害（炸药）：爆炸圆与平台矩形相交即命中；exclude 通常是玩家脚下正踩着的那块高台。
        /// 返回被波及（受损）的平台数量。
        /// </summary>
        public static int DamageAllInArea(Vector2 center, float radius, float amount, BreakablePlatform exclude = null)
        {
            if (radius <= 0f || amount <= 0f) return 0;
            int hit = 0;
            float r2 = radius * radius;
            for (int i = All.Count - 1; i >= 0; i--)
            {
                BreakablePlatform bp = All[i];
                if (bp == null || bp == exclude || bp.Broken) continue;
                Collider2D c = bp._col != null ? bp._col : (bp._col = bp.GetComponent<Collider2D>());
                if (c == null) continue;
                Bounds b = c.bounds;
                float nx = Mathf.Clamp(center.x, b.min.x, b.max.x);
                float ny = Mathf.Clamp(center.y, b.min.y, b.max.y);
                float dx = center.x - nx, dy = center.y - ny;
                if (dx * dx + dy * dy > r2) continue;
                bp.Damage(amount);
                hit++;
            }
            return hit;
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
