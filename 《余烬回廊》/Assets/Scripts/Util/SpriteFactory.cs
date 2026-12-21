using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 运行时生成方块 Sprite 的工厂。
    /// 原型阶段不依赖任何美术资源：一张 1x1 白色贴图 + SpriteRenderer.color 上色 + localScale 拉伸。
    /// 正式版换成像素图集时，只要把这里改成加载 Sprite，其它代码不用动。
    /// </summary>
    public static class SpriteFactory
    {
        private static Sprite _square;

        public static Sprite Square
        {
            get
            {
                if (_square == null)
                {
                    Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    tex.SetPixel(0, 0, Color.white);
                    tex.Apply();
                    tex.filterMode = FilterMode.Point;
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    _square = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
                    _square.hideFlags = HideFlags.HideAndDontSave;
                }
                return _square;
            }
        }

        /// <summary>给物体加一个纯色方块 SpriteRenderer，并把物体的 scale 设成 (width, height)。</summary>
        public static SpriteRenderer AddSquare(GameObject go, Color color, int sortingOrder, float width, float height)
        {
            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = Square;
            sr.color = color;
            sr.sortingOrder = sortingOrder;
            go.transform.localScale = new Vector3(width, height, 1f);
            return sr;
        }

        /// <summary>
        /// 创建一个只用于视觉表现的子物体（无碰撞体）。尺寸是世界单位，
        /// 若父物体 scale 不是 1，会做一次换算，保证子物体在世界里正好是 width × height。
        /// </summary>
        public static GameObject CreateVisual(Transform parent, string name, Vector3 localPos, float width, float height, Color color, int sortingOrder)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;

            Vector3 ps = parent != null ? parent.localScale : Vector3.one;
            float sx = Mathf.Abs(ps.x) > 0.0001f ? width / ps.x : width;
            float sy = Mathf.Abs(ps.y) > 0.0001f ? height / ps.y : height;

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = Square;
            sr.color = color;
            sr.sortingOrder = sortingOrder;
            go.transform.localScale = new Vector3(sx, sy, 1f);
            return go;
        }
    }
}
