using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 命中 / 爆炸 / 冲击波的瞬时视觉反馈：一个会放大并淡出的半透明方块。
    /// 挂在运行时生成的物体上，寿命结束自动销毁。
    /// </summary>
    public class FlashEffect : MonoBehaviour
    {
        private float _life;
        private float _maxLife;
        private Color _color;
        private Vector3 _baseScale;
        private SpriteRenderer _sr;

        public static void Spawn(Vector2 pos, float radius, Color color, float duration = 0.22f)
        {
            GameObject go = new GameObject("Flash");
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);

            float size = Mathf.Max(0.3f, radius * 2f);
            SpriteRenderer sr = SpriteFactory.AddSquare(go, color, 8, size * 0.8f, size * 0.8f);

            FlashEffect fx = go.AddComponent<FlashEffect>();
            fx._sr = sr;
            fx._color = color;
            fx._life = duration;
            fx._maxLife = Mathf.Max(0.01f, duration);
            fx._baseScale = new Vector3(size, size, 1f);
            sr.color = new Color(color.r, color.g, color.b, color.a * 0.5f);
        }

        private void Update()
        {
            _life -= Time.deltaTime;
            float t = Mathf.Clamp01(_life / _maxLife);
            if (t <= 0f)
            {
                Destroy(gameObject);
                return;
            }

            // 从小放大并淡出
            float grow = Mathf.Lerp(1.0f, 0.62f, t);
            transform.localScale = _baseScale * grow;
            if (_sr != null)
            {
                Color c = _color;
                c.a = _color.a * 0.55f * t;
                _sr.color = c;
            }
        }
    }
}
