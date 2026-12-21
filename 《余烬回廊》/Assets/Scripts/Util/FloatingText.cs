using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 世界坐标上飘字（伤害数字、状态提示）。
    /// 逻辑很简单，但非常影响手感：玩家需要立刻知道「我打中了 / 我被减伤 / 捡到了什么」。
    /// 由 Hud 用 IMGUI 绘制（世界坐标 → 屏幕坐标）。
    /// </summary>
    public class FloatingText
    {
        public Vector2 worldPos;
        public string text;
        public Color color;
        public float age;
        public float life = 0.75f;
        public float rise = 1.1f;
        public float scale = 1f;

        private static readonly List<FloatingText> Active = new List<FloatingText>();

        public static IReadOnlyList<FloatingText> All { get { return Active; } }

        public static void Spawn(Vector2 pos, string text, Color color, float scale = 1f)
        {
            if (string.IsNullOrEmpty(text)) return;
            // 防止极端情况下刷屏（同屏最多 80 条）
            if (Active.Count > 80) Active.RemoveAt(0);

            FloatingText t = new FloatingText();
            t.worldPos = pos;
            t.text = text;
            t.color = color;
            t.scale = scale;
            // 稍微随机横向偏移，避免多条数字完全重叠
            t.worldPos.x += Random.Range(-0.18f, 0.18f);
            Active.Add(t);
        }

        public static void Update(float dt)
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                Active[i].age += dt;
                if (Active[i].age >= Active[i].life) Active.RemoveAt(i);
            }
        }

        public static void Clear()
        {
            Active.Clear();
        }

        public float Alpha
        {
            get { return Mathf.Clamp01(1f - age / Mathf.Max(0.01f, life)); }
        }

        public Vector2 CurrentWorldPos
        {
            get
            {
                float t = Mathf.Clamp01(age / Mathf.Max(0.01f, life));
                return worldPos + Vector2.up * (rise * t);
            }
        }
    }
}
