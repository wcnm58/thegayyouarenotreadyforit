using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 上升气流（v5.0 新地形）：站在气流柱内的玩家会被持续托起（目标上升速度 <see cref="LiftSpeed"/>），
    /// 可以借此跳上高台 / 薄平台或跨越障碍。不同章节环境主题下表现不同（林间风涡 / 地热热风井 / 虚空升流）。
    /// 只作用于玩家；敌人与弹道不受影响。玩家水平输入照常生效，可按方向键飘向平台。
    /// </summary>
    public class Updraft : MonoBehaviour
    {
        public static readonly List<Updraft> All = new List<Updraft>();

        public const float LiftSpeed = 9.2f;        // 气流内目标上升速度（略小于跳跃 13.8，持续托起）
        public const float Width = 2.0f;

        public float ZoneWidth { get; private set; }
        public float ZoneHeight { get; private set; }
        public Color Tint { get; private set; }
        /// <summary>气流柱顶面高度（世界 y：从地面 0 到 height）。</summary>
        public float TopY { get { return transform.position.y + ZoneHeight * 0.5f; } }
        /// <summary>气流柱底面高度（世界 y）。</summary>
        public float BottomY { get { return transform.position.y - ZoneHeight * 0.5f; } }

        private readonly List<Vector3> _bitBase = new List<Vector3>();
        private readonly List<Transform> _bits = new List<Transform>();
        private float _phase;

        public static Updraft Spawn(Vector2 baseCenter, float width, float height, Color tint)
        {
            width = Mathf.Max(1.0f, width);
            height = Mathf.Max(1.6f, height);
            GameObject go = new GameObject("Updraft");
            go.transform.position = new Vector3(baseCenter.x, baseCenter.y + height * 0.5f, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            Color body = tint;
            body.a = 0.14f;
            Color strip = tint;
            strip.a = 0.42f;

            // 半透明气流柱（根物体 scale = 尺寸）
            SpriteFactory.AddSquare(go, body, 1, width, height);
            // 两侧与中间的上升流线
            for (int i = 0; i < 3; i++)
            {
                float lx = (i - 1) * 0.30f;
                SpriteFactory.CreateVisual(go.transform, "Stream" + i, new Vector3(lx, 0f, 0f), 0.08f, height * 0.86f, strip, 2);
            }
            // 底部/顶部提示条
            SpriteFactory.CreateVisual(go.transform, "BaseGlow", new Vector3(0f, -height * 0.5f + 0.06f, 0f), width, 0.12f, strip, 3);
            SpriteFactory.CreateVisual(go.transform, "TopArrow", new Vector3(0f, height * 0.5f - 0.16f, 0f), width * 0.55f, 0.10f, strip, 3);

            Updraft u = go.AddComponent<Updraft>();
            u.ZoneWidth = width;
            u.ZoneHeight = height;
            u.Tint = tint;

            // 上浮的小光块（纯视觉，循环上升）
            for (int i = 0; i < 4; i++)
            {
                float lx = ((i % 2 == 0) ? -0.22f : 0.22f);
                float ly = -height * 0.5f + (i + 0.5f) / 4f * height;
                GameObject bit = SpriteFactory.CreateVisual(go.transform, "Bit" + i,
                    new Vector3(lx, ly, 0f), 0.18f, 0.18f, strip, 4);
                if (bit != null)
                {
                    u._bits.Add(bit.transform);
                    u._bitBase.Add(new Vector3(lx, ly, 0f));
                }
            }
            return u;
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
            if (_bits.Count == 0) return;
            _phase += Time.deltaTime;
            float half = ZoneHeight * 0.5f;
            for (int i = 0; i < _bits.Count; i++)
            {
                Transform t = _bits[i];
                if (t == null) continue;
                Vector3 p = t.localPosition;
                p.y += Time.deltaTime * 2.6f;
                if (p.y > half - 0.08f) p.y = -half + 0.08f;
                t.localPosition = p;
            }
        }

        /// <summary>
        /// 玩家是否处于某个气流柱内（脚底位于气流高度范围下方 / 内部，且水平在宽度内）。
        /// 在 <see cref="PlayerController.Update"/> 中调用：在气流内把上升速度托到至少 LiftSpeed。
        /// </summary>
        public static bool LiftAt(Vector3 playerPos, out float liftSpeed)
        {
            liftSpeed = 0f;
            float px = playerPos.x;
            float feetY = playerPos.y - PlayerController.Height * 0.5f;
            for (int i = 0; i < All.Count; i++)
            {
                Updraft u = All[i];
                if (u == null) continue;
                float cx = u.transform.position.x;
                if (Mathf.Abs(px - cx) > u.ZoneWidth * 0.5f + 0.18f) continue;
                float top = u.TopY;
                if (feetY > top) continue;                 // 脚底已高过气流柱顶：不再托起
                if (feetY < u.BottomY - 1.2f) continue;    // 远低于气流柱（掉出地图中）：不托
                liftSpeed = LiftSpeed;
                return true;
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
