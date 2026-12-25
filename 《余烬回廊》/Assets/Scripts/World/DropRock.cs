using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 可击落物（吊石，v4.8 新地形）：
    /// 悬在交战区上方，被玩家子弹 / 爆炸击中后沿直线坠落；坠落途中与落地时对范围内的敌人造成伤害并眩晕（Boss 只受伤不眩晕）。
    /// 一次性：落地砸击后碎裂消失；每关重建。用地面射线确定落点高度，不依赖物理刚体，行为可预测、便于测试。
    /// </summary>
    public class DropRock : MonoBehaviour
    {
        public static readonly List<DropRock> All = new List<DropRock>();

        public const float RockDamage = 40f;          // 砸击伤害（吃关卡倍率？否：固定值，受符石增伤不结算，保持地形收益稳定）
        public const float RockRadius = 1.9f;         // 落地范围伤害半径
        public const float RockStun = 0.6f;           // 对普通敌人的眩晕时长（Boss 只受伤）
        public const float FallSpeed = 13f;           // 坠落速度（格/秒）
        public const float RockWidth = 1.1f;
        public const float RockHeight = 0.85f;

        public bool Dropped { get; private set; }
        public bool Resolved { get; private set; }
        public Vector2 Position { get { return (Vector2)transform.position; } }
        public float GroundY { get { return _groundY; } }

        private float _groundY;
        private readonly HashSet<Enemy> _hit = new HashSet<Enemy>();
        private SpriteRenderer _sr;
        private Color _baseColor = new Color(0.48f, 0.42f, 0.36f, 1f);

        /// <summary>生成吊石；tint 为章节环境主题色（不传则用通用石灰褐色）。</summary>
        public static DropRock Spawn(Vector2 hangCenter, Color? tint = null)
        {
            Color rockColor = tint ?? new Color(0.48f, 0.42f, 0.36f, 1f);
            rockColor.a = 1f;
            GameObject go = new GameObject("DropRock");
            go.transform.position = new Vector3(hangCenter.x, hangCenter.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            SpriteRenderer sr = SpriteFactory.AddSquare(go, rockColor, 3, RockWidth, RockHeight);
            BoxCollider2D col = go.AddComponent<BoxCollider2D>();
            col.size = new Vector2(RockWidth, RockHeight);

            // 悬挂铁链（纯视觉，无碰撞）
            Color chainCol = Color.Lerp(rockColor, new Color(0.32f, 0.34f, 0.38f, 1f), 0.55f);
            chainCol.a = 0.9f;
            GameObject chain = SpriteFactory.CreateVisual(go.transform, "Chain", new Vector3(0f, 2.0f, 0f), 0.10f, 3.4f, chainCol, 2);
            if (chain != null) chain.name = "Chain";

            // 危险条纹（提示可击落）
            SpriteFactory.CreateVisual(go.transform, "Stripe", new Vector3(0f, 0.18f, 0f), RockWidth * 0.72f, 0.14f,
                new Color(1f, 0.78f, 0.34f, 0.9f), 5);

            DropRock rock = go.AddComponent<DropRock>();
            rock._sr = sr;
            rock._baseColor = rockColor;
            float top;
            if (LevelManager.Instance != null && LevelManager.Instance.TryFindGroundTopBelow(hangCenter.x, hangCenter.y + 0.5f, out top))
                rock._groundY = top;
            else
                rock._groundY = hangCenter.y - 6f;
            return rock;
        }

        private void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
        }

        private void OnDisable()
        {
            All.Remove(this);
        }

        /// <summary>被子弹 / 爆炸击中：开始坠落（只触发一次）。</summary>
        public void TriggerDrop()
        {
            if (Dropped || Resolved) return;
            Dropped = true;
            FloatingText.Spawn(Position + Vector2.up * 0.9f, "落石！", new Color(1f, 0.72f, 0.34f, 1f), 0.85f);
            if (_sr != null) _sr.color = new Color(1f, 0.78f, 0.48f, 1f);
        }

        private void Update()
        {
            if (!Dropped || Resolved) return;
            float dt = Time.deltaTime;
            Vector2 p = transform.position;
            p.y -= FallSpeed * dt;
            transform.position = new Vector3(p.x, p.y, 0f);

            // 坠落途中撞到敌人：立刻造成伤害与眩晕（每个敌人只结算一次）
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive || _hit.Contains(e)) continue;
                float hw = RockWidth * 0.5f + e.Width * 0.5f + 0.15f;
                float hh = RockHeight * 0.5f + e.Height * 0.5f + 0.15f;
                if (Mathf.Abs(e.Center.x - p.x) <= hw && Mathf.Abs(e.Center.y - p.y) <= hh)
                {
                    _hit.Add(e);
                    HitEnemy(e);
                }
            }

            if (p.y <= _groundY + RockHeight * 0.5f + 0.02f)
            {
                Resolved = true;
                Impact(new Vector2(p.x, _groundY + 0.2f));
            }
        }

        private void HitEnemy(Enemy e)
        {
            e.TakeDamage(RockDamage, DamageSource.Other, 0f);
            if (e.IsAlive && !e.IsBoss) e.ApplyStun(RockStun);
            FlashEffect.Spawn(e.Center, 0.5f, new Color(1f, 0.78f, 0.42f, 0.85f), 0.16f);
        }

        private void Impact(Vector2 pos)
        {
            // 落地范围砸击：范围内的敌人（含已被坠落撞过的）再吃一次范围伤害（不重复眩晕）
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                float touch = Mathf.Min(e.Width, e.Height) * 0.35f;
                if (Vector2.Distance(e.Center, pos) > RockRadius + touch) continue;
                e.TakeDamage(RockDamage, DamageSource.Other, 0f);
                if (e.IsAlive && !e.IsBoss) e.ApplyStun(RockStun);
            }
            FlashEffect.Spawn(pos, RockRadius, new Color(1f, 0.74f, 0.42f, 0.85f), 0.26f);
            CameraFollow.Shake(0.22f, 0.13f);
            FloatingText.Spawn(pos + Vector2.up * 0.6f, "落石砸击", new Color(1f, 0.74f, 0.42f, 1f), 0.85f);
            Destroy(gameObject);
        }

        /// <summary>关卡切换 / 测试清理：静默销毁，不结算伤害。</summary>
        public static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                DropRock r = All[i];
                if (r != null)
                {
                    r.Resolved = true;
                    Destroy(r.gameObject);
                }
            }
            All.Clear();
        }
    }
}
