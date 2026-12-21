using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 相机背景板：生成一张按章节配色的渐变天空（带微弱星点与底部余烬雾），
    /// 挂在相机下并铺满视野，排序在最后面（sortingOrder = -100）。
    /// 不依赖任何美术资源，关掉/换章时只需重新调用 Backdrop.Show。
    /// </summary>
    public class Backdrop : MonoBehaviour
    {
        private static Backdrop _instance;

        private SpriteRenderer _sr;
        private Texture2D _tex;
        private Sprite _sprite;
        private Color _top = new Color(0.08f, 0.10f, 0.16f, 1f);
        private Color _bottom = new Color(0.03f, 0.04f, 0.06f, 1f);
        private float _glowHeight = 0.22f;
        private int _seed = 1;

        private const int TexW = 96;
        private const int TexH = 54;
        private const float PixelsPerUnit = 6f;   // Sprite 世界尺寸 = 96/6 × 54/6 = 16 × 9

        public static void Show(Color top, Color bottom, int seed, float glowHeight = 0.22f)
        {
            if (_instance == null)
            {
                Camera cam = Camera.main;
                if (cam == null) return;
                GameObject existing = GameObject.Find("Backdrop");
                if (existing != null) _instance = existing.GetComponent<Backdrop>();
                if (_instance == null)
                {
                    GameObject go = new GameObject("Backdrop");
                    go.transform.SetParent(cam.transform, false);
                    go.transform.localPosition = new Vector3(0f, 0f, 10f);   // 与场景物体同一 z 平面
                    _instance = go.AddComponent<Backdrop>();
                }
            }
            _instance.Apply(top, bottom, seed, glowHeight);
        }

        private void Awake()
        {
            if (_instance == null) _instance = this;
            _sr = GetComponent<SpriteRenderer>();
            if (_sr == null) _sr = gameObject.AddComponent<SpriteRenderer>();
            _sr.sortingOrder = -100;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            if (_sprite != null) Destroy(_sprite);
            if (_tex != null) Destroy(_tex);
        }

        private void Apply(Color top, Color bottom, int seed, float glowHeight)
        {
            _top = top;
            _bottom = bottom;
            _seed = seed;
            _glowHeight = Mathf.Clamp(glowHeight, 0.05f, 0.6f);
            RebuildTexture();
            Fit();
        }

        private void LateUpdate()
        {
            Fit();
        }

        private void Fit()
        {
            Camera cam = Camera.main;
            if (cam == null || _sr == null || _sprite == null) return;
            _sr.sprite = _sprite;
            float viewH = 2f * cam.orthographicSize * 1.10f;
            float viewW = viewH * cam.aspect * 1.10f;
            transform.localScale = new Vector3(viewW / 16f, viewH / 9f, 1f);
        }

        private void RebuildTexture()
        {
            if (_tex == null)
            {
                _tex = new Texture2D(TexW, TexH, TextureFormat.RGBA32, false);
                _tex.wrapMode = TextureWrapMode.Clamp;
                _tex.filterMode = FilterMode.Bilinear;
                _tex.hideFlags = HideFlags.HideAndDontSave;
            }

            System.Random rng = new System.Random(_seed * 977 + 13);

            // 预生成星点（少量偏亮的小光点）与余烬尘埃（靠近底部、偏暖色）
            const int starCount = 22;
            float[] starX = new float[starCount];
            float[] starY = new float[starCount];
            float[] starB = new float[starCount];
            for (int i = 0; i < starCount; i++)
            {
                starX[i] = (float)rng.NextDouble();
                starY[i] = 0.42f + (float)rng.NextDouble() * 0.55f;
                starB[i] = 0.25f + (float)rng.NextDouble() * 0.55f;
            }

            Color emberGlow = Color.Lerp(_bottom, new Color(0.95f, 0.48f, 0.20f, 1f), 0.55f);
            Color[] pixels = new Color[TexW * TexH];

            for (int y = 0; y < TexH; y++)
            {
                float v = (float)y / (TexH - 1);
                Color baseCol = Color.Lerp(_bottom, _top, Mathf.Pow(v, 0.85f));

                // 底部余烬雾：越靠近底部越亮，向两侧衰减
                for (int x = 0; x < TexW; x++)
                {
                    float u = (float)x / (TexW - 1);
                    float gauss = Mathf.Exp(-Mathf.Pow((v - _glowHeight) / 0.28f, 2f));
                    float edge = Mathf.Exp(-Mathf.Pow((u - 0.5f) / 0.42f, 2f));
                    float glow = gauss * edge * 0.30f;

                    // 极轻微的横向断续条纹，避免渐变过于塑料
                    float band = 0.012f * Mathf.Sin(v * 46f + _seed * 1.7f);

                    Color c = baseCol + emberGlow * glow + new Color(band, band, band, 0f);
                    c.a = 1f;
                    pixels[y * TexW + x] = c;
                }
            }

            // 叠星点（用 2x2 像素软光点）
            for (int i = 0; i < starCount; i++)
            {
                int cx = Mathf.Clamp(Mathf.RoundToInt(starX[i] * (TexW - 1)), 0, TexW - 1);
                int cy = Mathf.Clamp(Mathf.RoundToInt(starY[i] * (TexH - 1)), 0, TexH - 1);
                Color starCol = new Color(0.85f, 0.88f, 1f, 1f) * starB[i];
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int px = cx + dx, py = cy + dy;
                        if (px < 0 || px >= TexW || py < 0 || py >= TexH) continue;
                        float w = (dx == 0 && dy == 0) ? 1f : 0.35f;
                        Color p = pixels[py * TexW + px];
                        pixels[py * TexW + px] = new Color(
                            Mathf.Clamp01(p.r + starCol.r * w),
                            Mathf.Clamp01(p.g + starCol.g * w),
                            Mathf.Clamp01(p.b + starCol.b * w), 1f);
                    }
                }
            }

            _tex.SetPixels(pixels);
            _tex.Apply(false, false);

            if (_sprite != null) Destroy(_sprite);
            _sprite = Sprite.Create(_tex, new Rect(0f, 0f, TexW, TexH), new Vector2(0.5f, 0.5f), PixelsPerUnit);
            _sprite.hideFlags = HideFlags.HideAndDontSave;
        }
    }
}
