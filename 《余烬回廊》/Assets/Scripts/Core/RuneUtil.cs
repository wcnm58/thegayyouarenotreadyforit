using UnityEngine;

namespace EmberCorridor
{
    /// <summary>符石稀有度 / 分类的显示名称与配色（白 / 绿 / 蓝 / 紫 / 橙）。</summary>
    public static class RuneUtil
    {
        private static readonly Color[] RarityColor =
        {
            new Color(0.72f, 0.74f, 0.78f, 1f),   // 白
            new Color(0.36f, 0.74f, 0.42f, 1f),   // 绿
            new Color(0.30f, 0.56f, 0.92f, 1f),   // 蓝
            new Color(0.66f, 0.40f, 0.92f, 1f),   // 紫
            new Color(0.96f, 0.62f, 0.20f, 1f)    // 橙
        };

        private static readonly Color[] RarityLight =
        {
            new Color(0.90f, 0.92f, 0.96f, 1f),
            new Color(0.62f, 0.94f, 0.68f, 1f),
            new Color(0.62f, 0.82f, 1f, 1f),
            new Color(0.84f, 0.68f, 1f, 1f),
            new Color(1f, 0.82f, 0.52f, 1f)
        };

        private static readonly Color[] CategoryColor =
        {
            new Color(0.86f, 0.36f, 0.30f, 1f),   // 攻击
            new Color(0.34f, 0.66f, 0.50f, 1f),   // 生存
            new Color(0.34f, 0.56f, 0.86f, 1f)    // 功能
        };

        public static Color RarityColorOf(int rarity)
        {
            return RarityColor[Mathf.Clamp(rarity, 0, 4)];
        }

        public static Color LightColor(int rarity)
        {
            return RarityLight[Mathf.Clamp(rarity, 0, 4)];
        }

        public static Color CategoryColorOf(RuneCategory c)
        {
            return CategoryColor[Mathf.Clamp((int)c, 0, 2)];
        }

        /// <summary>例：「紫·灼痕」。</summary>
        public static string StoneName(RuneStone st)
        {
            if (st == null) return "";
            RuneDef def = RuneDatabase.DefOf(st.id);
            if (def == null) return st.id;
            return RuneDatabase.RarityNames[st.RarityIndex] + "·" + def.name;
        }

        /// <summary>例：「紫·灼痕  全部伤害提高 +9.87%」（按该颗符石的实际波动数值，保留两位小数）。</summary>
        public static string StoneLine(RuneStone st)
        {
            if (st == null) return "";
            RuneDef def = RuneDatabase.DefOf(st.id);
            if (def == null) return st.id;
            return StoneName(st) + "  " + def.statText + " " + RuneDatabase.StoneValueText(st);
        }
    }
}
