using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 地面危险区（v5.0 新地形）：覆在地面上的一段危险区域（第一章荆棘丛 / 第二章熔岩池 / 第三章虚空裂隙）。
    /// - 玩家站在里面：每 0.5 秒受 12 点伤害（带 0.45 秒无敌窗口，不会一帧秒杀）；跳过去或绕开即可。
    /// - 敌人（被击退 / 走入 / 被气流卷进）站在里面：每 0.5 秒受 16 点伤害，可以被地形杀。
    /// 纯区域判定（矩形），不参与物理碰撞，不挡子弹。
    /// </summary>
    public class HazardZone : MonoBehaviour
    {
        public static readonly List<HazardZone> All = new List<HazardZone>();

        public const float TickInterval = 0.5f;
        public const float PlayerDamage = 12f;
        public const float EnemyDamage = 16f;

        public float ZoneWidth { get; private set; }
        public float ZoneHeight { get; private set; }
        public Color Tint { get; private set; }

        private float _tick;
        private float _wave;

        public static HazardZone Spawn(Vector2 baseCenter, float width, float height, Color tint)
        {
            width = Mathf.Max(0.8f, width);
            height = Mathf.Max(0.2f, height);
            GameObject go = new GameObject("HazardZone");
            go.transform.position = new Vector3(baseCenter.x, baseCenter.y + height * 0.5f, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            Color body = tint;
            body.a = 0.92f;
            Color bright = Color.Lerp(tint, Color.white, 0.38f);
            bright.a = 0.95f;
            Color dark = Color.Lerp(tint, Color.black, 0.45f);
            dark.a = 0.9f;

            // 主体色块（根物体 scale = 尺寸）+ 顶面亮边 + 底部暗边
            SpriteFactory.AddSquare(go, body, 1, width, height);
            SpriteFactory.CreateVisual(go.transform, "Crest", new Vector3(0f, height * 0.5f - 0.05f, 0f), width, 0.10f, bright, 2);
            SpriteFactory.CreateVisual(go.transform, "Under", new Vector3(0f, -height * 0.5f + 0.04f, 0f), width, 0.08f, dark, 2);
            // 表面缺口/波纹提示（几根短横条）
            int bars = Mathf.Max(2, Mathf.RoundToInt(width / 0.55f));
            for (int i = 0; i < bars; i++)
            {
                float lx = -width * 0.5f + (i + 0.5f) * (width / bars);
                SpriteFactory.CreateVisual(go.transform, "Ripple" + i, new Vector3(lx, 0.06f, 0f), 0.14f, height * 0.34f, dark, 3);
            }

            HazardZone h = go.AddComponent<HazardZone>();
            h.ZoneWidth = width;
            h.ZoneHeight = height;
            h.Tint = tint;
            h._tick = 0.12f;
            return h;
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
            float dt = Time.deltaTime;
            _wave += dt;
            _tick -= dt;
            if (_tick > 0f) return;
            _tick = TickInterval;
            ApplyTick();
        }

        private void ApplyTick()
        {
            float cx = transform.position.x;
            float halfW = ZoneWidth * 0.5f;

            // 玩家：脚底在危险区高度范围内（或身体下端陷入）即命中
            PlayerController p = PlayerController.Instance;
            if (p != null && p.Health != null && !p.Health.IsDead)
            {
                float feetY = p.transform.position.y - PlayerController.Height * 0.5f;
                float px = p.transform.position.x;
                if (Mathf.Abs(px - cx) <= halfW + PlayerController.Width * 0.35f
                    && feetY <= ZoneHeight + 0.18f && feetY > -1.2f)
                {
                    p.Health.TakeDamage(PlayerDamage, 0.45f);
                    if (FloatingText.All.Count < 40)
                        FloatingText.Spawn((Vector2)p.transform.position + Vector2.up * 0.9f, "-" + Mathf.RoundToInt(PlayerDamage),
                            new Color(1f, 0.52f, 0.34f, 1f), 0.8f);
                }
            }

            // 敌人（含分身 / 自爆兵等，不含已被摧毁的）：脚底在危险区内就掉血，可被击退进危险区地形杀
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive || e.IsBoss) continue;
                float feetY = e.Center.y - e.Height * 0.5f;
                if (Mathf.Abs(e.Center.x - cx) > halfW + e.Width * 0.4f) continue;
                if (feetY > ZoneHeight + 0.22f || feetY < -1.2f) continue;
                if (FloatingText.All.Count < 30)
                    FloatingText.Spawn(e.Center + Vector2.up * (e.Height * 0.5f + 0.4f), "灼伤",
                        new Color(1f, 0.56f, 0.30f, 0.9f), 0.65f);
                e.TakeDamage(EnemyDamage, DamageSource.Other, 0f);
            }
        }

        /// <summary>某个横坐标（带额外余量）是否落在本危险区水平范围内（用于出怪避让 / 警示）。</summary>
        public static bool CoversX(float x, float margin = 0f)
        {
            for (int i = 0; i < All.Count; i++)
            {
                HazardZone h = All[i];
                if (h == null) continue;
                if (Mathf.Abs(x - h.transform.position.x) <= h.ZoneWidth * 0.5f + margin) return true;
            }
            return false;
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
