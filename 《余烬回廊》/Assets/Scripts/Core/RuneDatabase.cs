using System;
using System.Globalization;

namespace EmberCorridor
{
    /// <summary>符石稀有度：白 → 绿 → 蓝 → 紫 → 橙。</summary>
    public enum RuneRarity
    {
        White = 0,
        Green = 1,
        Blue = 2,
        Purple = 3,
        Orange = 4
    }

    /// <summary>符石大类（仅此三类）：攻击 / 生存 / 功能。套装效果按大类已镶嵌的紫 + 件数触发。</summary>
    public enum RuneCategory
    {
        Attack = 0,
        Survival = 1,
        Utility = 2
    }

    /// <summary>背包里的一颗符石（存档用，纯数据）。</summary>
    [Serializable]
    public class RuneStone
    {
        public string id;
        public int rarity;
        public bool equipped;
        /// <summary>数值波动倍率（1 = 稀有度中间值；有效范围 0.90 ~ 1.10，正态分布抽样，最大值封顶概率 20%）。旧存档缺省为 0，会归一化回 1。</summary>
        public float valueMul = 1f;

        public RuneStone() { }

        public RuneStone(string id, int rarity, bool equipped = false, float valueMul = 1f)
        {
            this.id = id;
            this.rarity = rarity;
            this.equipped = equipped;
            this.valueMul = valueMul;
        }

        public int RarityIndex
        {
            get { return rarity < 0 ? 0 : (rarity > 4 ? 4 : rarity); }
        }
    }

    /// <summary>一种符石的定义（静态数值表）。</summary>
    public class RuneDef
    {
        public string id;
        public string name;
        public RuneCategory category;
        public string statText;    // 基础词条说明
        public float baseValue;    // 白色（1 件）基础数值：百分比类存 6 表示 6%
        public string valueKind;   // pctSigned / pct / pctMinus / flat / flatPerSec / secMinus
        public int weaponIndex = -1;      // 武器专属符石绑定的武器下标（0 弓 / 1 火枪 / 2 火炮 / 3 炸药），-1 = 通用；绑定武器符石同样归入攻击类
    }

    /// <summary>
    /// 符石静态数据库 + 稀有度掉落表 + 由已镶嵌符石计算出的属性集合（RuneLoadout）。
    /// 纯 C#，不引用 UnityEngine，方便单测；随机数由调用方传入 roll（0~1）。
    /// </summary>
    public static class RuneDatabase
    {
        // ---- 符石下标（与 Defs 顺序一致）----
        public const int Zhuohen = 0;   // 攻击：增伤
        public const int Lianji = 1;    // 攻击：额外一击概率
        public const int Zhongji = 2;   // 攻击：额外一击伤害
        public const int Zaisheng = 3;  // 生存：持续回血
        public const int Jiji = 4;      // 生存：半血急救奶
        public const int Bilei = 5;     // 生存：减伤护盾
        public const int Jiqu = 6;      // 生存：吸血
        public const int Xunjie = 7;    // 功能：直接减 CD
        public const int Huiliu = 8;    // 功能：命中减 CD
        public const int Shouge = 9;    // 功能：击杀减 CD
        public const int Fengyu = 10;   // 武器：弓箭
        public const int Guantong = 11; // 武器：火枪
        public const int Zhenbao = 12;  // 武器：火炮
        public const int Baolie = 13;   // 武器：炸药
        public const int Yanbao = 14;   // 武器：烟花炮（v4.7 新增）

        public const int Count = 15;
        public const int BaseSlots = 3;
        public const int MaxSlots = 6;
        /// <summary>每颗符石可分解的强化石（按稀有度）。</summary>
        public static readonly int[] SalvageValue = { 2, 4, 8, 16, 32 };

        /// <summary>稀有度数值倍率：每档比低一档高约 17%（15%–20% 区间）。</summary>
        public static readonly float[] RarityMul = { 1.00f, 1.17f, 1.37f, 1.60f, 1.87f };

        // ---- 数值波动（同种类、同稀有度内）----
        /// <summary>最大波动幅度：中间值 ±10%。</summary>
        public const float ValueVariance = 0.10f;
        /// <summary>刷到最大值的概率（正态分布上尾被截断到 +10% 的概率）：20%。</summary>
        public const float ValueMaxProbability = 0.20f;
        /// <summary>正态分布标准分数 z(0.80) ≈ 0.841621：σ = 10% / z ≈ 11.88%，使 P(≥ +10%) = 20%，P(≤ −10%) = 20%。</summary>
        private const double ValueNormalSigma = 0.10 / 0.8416212335729143;
        public static readonly string[] RarityNames = { "白", "绿", "蓝", "紫", "橙" };
        public static readonly string[] RarityFullNames = { "普通", "精良", "稀有", "史诗", "传说" };
        public static readonly string[] CategoryNames = { "攻击", "生存", "功能" };
        public static readonly string[] WeaponNames = { "弓箭", "火枪", "火炮", "炸药", "烟花炮" };

        // ---- 大类套装（紫+ 同类符石 2 / 4 / 6 件累进，任意同类符石混搭均计件）----
        public const int CategoryCount = 3;
        public static readonly string[] SetNames = { "攻击套装", "生存套装", "功能套装" };

        /// <summary>攻击套装：2 / 4 / 6 件（绑定武器的专属符石按当前武器强化 / 终极效果体现）。</summary>
        public static readonly string[] AttackSet =
        {
            "全部伤害 +8%",
            "额外一击概率 +10%、额外一击伤害比例 +20%；当前武器强化：弓箭射速 +15% / 火枪弹匣 +2、装填 −15% / 火炮溅射 +25% / 炸药范围 +25% / 烟花炮路径爆炸范围 +15%",
            "余烬灼烧（3 秒内额外造成该次伤害 30%）；当前武器终极效果：弓箭「箭雨」/ 火枪「贯穿」/ 火炮「震荡」/ 炸药「二次爆破」/ 烟花炮「连环爆」（终点爆炸后触发一次小型二次爆炸）"
        };

        /// <summary>生存套装：2 / 4 / 6 件。</summary>
        public static readonly string[] SurvivalSet =
        {
            "每秒回复 +0.3、护盾上限 +8、吸血 +1%",
            "脱战 2 秒后回复速度 ×2、护盾存在时受伤 −10%、击杀回复 3% 最大生命",
            "浴火：每关首次死亡以 25% 生命复活一次；反震：护盾被击破时对 3 格内敌人造成 30 点伤害并击退"
        };

        /// <summary>功能套装：2 / 4 / 6 件。</summary>
        public static readonly string[] UtilitySet =
        {
            "冷却缩减 +5%；命中额外减 CD 0.06 秒；击杀额外减 CD 0.3 秒",
            "法术冷却额外 −15%；命中冰冻 / 减速敌人时回流翻倍；击杀精英 / Boss 立刻重置冲刺冷却",
            "回响施法（每 12 秒下一次施法免冷却）；涌动（回流触发 30% 概率本次减 CD ×3，内置 1 秒冷却）；连锁收割（击杀后 1.5 秒内再击杀额外触发一次等量击杀减 CD，最多 3 次）"
        };

        public static readonly string[][] SetTexts = { AttackSet, SurvivalSet, UtilitySet };

        /// <summary>取某大类某档位（2 / 4 / 6）的套装效果说明；传入其他件数按最近的低档处理。</summary>
        public static string SetText(RuneCategory category, int tier)
        {
            int ci = (int)category;
            if (ci < 0 || ci >= SetTexts.Length) return "";
            int ti = tier >= 6 ? 2 : (tier >= 4 ? 1 : 0);
            return SetTexts[ci][ti];
        }

        public static string SetNameOf(RuneCategory category)
        {
            int ci = (int)category;
            if (ci < 0 || ci >= SetNames.Length) return "套装";
            return SetNames[ci];
        }

        // 普通关：白 30 / 绿 25 / 蓝 20 / 紫 15 / 橙 10（合计 100%）
        private static readonly float[] NormalThresholds = { 0.30f, 0.55f, 0.75f, 0.90f, 1.00f };
        // Boss 关：白 20 / 绿 20 / 蓝 25 / 紫 15 / 橙 15（原始权重合计 95%，按比例归一化到 100%）：
        // 约 21.05 / 21.05 / 26.32 / 15.79 / 15.79
        private static readonly float[] BossThresholds =
        {
            20f / 95f, 40f / 95f, 65f / 95f, 80f / 95f, 1.00f
        };

        public static readonly RuneDef[] Defs = BuildDefs();

        private static RuneDef[] BuildDefs()
        {
            // 14 种通用 / 武器专属符石 + v4.7 新增烟花炮专属「焰爆」；绑定武器的 5 种（风语 / 贯通 / 震爆 / 爆裂 / 焰爆）归入攻击类，
            // 只在使用对应武器时生效并计入攻击类件数。套装效果定义在上方 AttackSet / SurvivalSet / UtilitySet。
            return new[]
            {
                new RuneDef
                {
                    id = "zhuohen", name = "灼痕", category = RuneCategory.Attack,
                    statText = "全部伤害提高", baseValue = 6.0f, valueKind = "pctSigned"
                },
                new RuneDef
                {
                    id = "lianji", name = "连击", category = RuneCategory.Attack,
                    statText = "攻击有概率追加一次额外一击", baseValue = 12.0f, valueKind = "pct"
                },
                new RuneDef
                {
                    id = "zhongji", name = "重击", category = RuneCategory.Attack,
                    statText = "额外一击伤害比例提高（基础 50%）", baseValue = 15.0f, valueKind = "pctSigned"
                },
                new RuneDef
                {
                    id = "zaisheng", name = "再生", category = RuneCategory.Survival,
                    statText = "脱战 4 秒后每秒回复生命（受伤后暂停）", baseValue = 0.25f, valueKind = "flatPerSec"
                },
                new RuneDef
                {
                    id = "jiji", name = "急救", category = RuneCategory.Survival,
                    statText = "生命首次降到 50% 以下时立刻回复（冷却 60 秒）", baseValue = 14.0f, valueKind = "flat"
                },
                new RuneDef
                {
                    id = "bilei", name = "壁垒", category = RuneCategory.Survival,
                    statText = "获得可再生的护盾（受伤 6 秒后恢复，12 秒回满）", baseValue = 10.0f, valueKind = "flat"
                },
                new RuneDef
                {
                    id = "jiqu", name = "汲取", category = RuneCategory.Survival,
                    statText = "造成伤害的百分比转化为生命（额外一击不回血）", baseValue = 2.0f, valueKind = "pct"
                },
                new RuneDef
                {
                    id = "xunjie", name = "迅捷", category = RuneCategory.Utility,
                    statText = "法术 / 冲刺冷却缩短", baseValue = 6.0f, valueKind = "pctMinus"
                },
                new RuneDef
                {
                    id = "huiliu", name = "回流", category = RuneCategory.Utility,
                    statText = "命中敌人时使冷却中的技能 −X 秒（每秒最多 4 次）", baseValue = 0.12f, valueKind = "secMinus"
                },
                new RuneDef
                {
                    id = "shouge", name = "收割", category = RuneCategory.Utility,
                    statText = "击杀敌人时所有冷却中的技能 −X 秒", baseValue = 0.50f, valueKind = "secMinus"
                },
                new RuneDef
                {
                    id = "fengyu", name = "风语", category = RuneCategory.Attack, weaponIndex = 0,
                    statText = "弓箭伤害提高", baseValue = 8.0f, valueKind = "pctSigned"
                },
                new RuneDef
                {
                    id = "guantong", name = "贯通", category = RuneCategory.Attack, weaponIndex = 1,
                    statText = "火枪伤害提高", baseValue = 8.0f, valueKind = "pctSigned"
                },
                new RuneDef
                {
                    id = "zhenbao", name = "震爆", category = RuneCategory.Attack, weaponIndex = 2,
                    statText = "火炮伤害提高", baseValue = 8.0f, valueKind = "pctSigned"
                },
                new RuneDef
                {
                    id = "baolie", name = "爆裂", category = RuneCategory.Attack, weaponIndex = 3,
                    statText = "炸药伤害提高", baseValue = 8.0f, valueKind = "pctSigned"
                },
                new RuneDef
                {
                    id = "yanbao", name = "焰爆", category = RuneCategory.Attack, weaponIndex = 4,
                    statText = "烟花炮伤害提高", baseValue = 8.0f, valueKind = "pctSigned"
                }
            };
        }

        public static int IndexOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < Defs.Length; i++)
            {
                if (Defs[i].id == id) return i;
            }
            return -1;
        }

        public static RuneDef DefOf(string id)
        {
            int i = IndexOf(id);
            return i >= 0 ? Defs[i] : null;
        }

        /// <summary>中间值（稀有度基础值 × 稀有度倍率，未做波动；保留原始精度，供区间与旧测试使用）。</summary>
        public static float ValueOf(RuneDef def, int rarity)
        {
            int r = rarity < 0 ? 0 : (rarity > 4 ? 4 : rarity);
            return def.baseValue * RarityMul[r];
        }

        /// <summary>保留小数点后两位（四舍五入）。</summary>
        public static float Round2(float v)
        {
            return (float)(Math.Round(v * 100.0, MidpointRounding.AwayFromZero) / 100.0);
        }

        /// <summary>把数值倍率归一化到合法范围：非法 / 旧存档（0）回到中间值 1，其余夹在 0.90 ~ 1.10。</summary>
        public static float NormalizeValueMul(float mul)
        {
            if (float.IsNaN(mul) || mul <= 0f) return 1f;
            if (mul < 1f - ValueVariance) return 1f - ValueVariance;
            if (mul > 1f + ValueVariance) return 1f + ValueVariance;
            return mul;
        }

        /// <summary>中间值（保留两位小数，用于显示与区间）。</summary>
        public static float MidValueOf(RuneDef def, int rarity)
        {
            return Round2(ValueOf(def, rarity));
        }

        /// <summary>同种类、同稀有度的最小波动值（中间值 −10%，保留两位小数）。</summary>
        public static float MinValueOf(RuneDef def, int rarity)
        {
            return Round2(ValueOf(def, rarity) * (1f - ValueVariance));
        }

        /// <summary>同种类、同稀有度的最大波动值（中间值 +10%，保留两位小数）。</summary>
        public static float MaxValueOf(RuneDef def, int rarity)
        {
            return Round2(ValueOf(def, rarity) * (1f + ValueVariance));
        }

        /// <summary>
        /// 正态分布分位数抽样（roll 为 0~1 的均匀随机数）→ 波动倍率。
        /// 以中间值为均值、σ = 10% / z(0.80) ≈ 11.88% 的正态分布抽样，并截断在 [−10%, +10%]：
        /// - 高于 / 低于中间值各 50% 概率（分布关于 0.5 对称）；
        /// - roll ≥ 0.80（20%）直接取最大值 +10%，roll ≤ 0.20（20%）直接取最小值 −10%。
        /// </summary>
        public static float RollValueMul(float roll)
        {
            float u = roll;
            if (float.IsNaN(u)) u = 0.5f;
            if (u >= 1f - ValueMaxProbability) return 1f + ValueVariance;
            if (u <= ValueMaxProbability) return 1f - ValueVariance;
            double z = NormalInvCdf(u);
            double d = z * ValueNormalSigma;
            if (d > ValueVariance) d = ValueVariance;
            else if (d < -ValueVariance) d = -ValueVariance;
            return (float)(1.0 + d);
        }

        /// <summary>标准正态分布反函数（Acklam 近似，误差 &lt; 1.2e-9）。</summary>
        private static double NormalInvCdf(double p)
        {
            const double pLow = 0.02425;
            const double pHigh = 1.0 - pLow;
            double q, r, x;

            if (p < pLow)
            {
                q = Math.Sqrt(-2.0 * Math.Log(p));
                x = ((((((-7.784894002430293e-03 * q - 3.223964580411365e-01) * q - 2.400758277161838e+00) * q
                      - 2.549732539343734e+00) * q + 4.374664141464968e+00) * q + 2.938163982698783e+00)
                    / ((((7.784695709041462e-03 * q + 3.224671290700398e-01) * q + 2.445134137142996e+00) * q
                      + 3.754408661907416e+00) * q + 1.0));
            }
            else if (p <= pHigh)
            {
                q = p - 0.5;
                r = q * q;
                x = (((((((-3.969683028665376e+01 * r + 2.209460984245205e+02) * r - 2.759285104469687e+02) * r
                      + 1.383577518672690e+02) * r - 3.066479806614716e+01) * r + 2.506628277459239e+00) * q)
                    / (((((-5.447609879822406e+01 * r + 1.615858368580409e+02) * r - 1.556989798598866e+02) * r
                      + 6.680131188771972e+01) * r - 1.328068155288572e+01) * r + 1.0));
            }
            else
            {
                q = Math.Sqrt(-2.0 * Math.Log(1.0 - p));
                x = -((((((-7.784894002430293e-03 * q - 3.223964580411365e-01) * q - 2.400758277161838e+00) * q
                      - 2.549732539343734e+00) * q + 4.374664141464968e+00) * q + 2.938163982698783e+00)
                    / ((((7.784695709041462e-03 * q + 3.224671290700398e-01) * q + 2.445134137142996e+00) * q
                      + 3.754408661907416e+00) * q + 1.0));
            }
            return x;
        }

        /// <summary>一颗符石按自身稀有度与波动倍率结算的实际词条数值（保留两位小数）。</summary>
        public static float StoneValue(RuneStone stone)
        {
            if (stone == null) return 0f;
            RuneDef def = DefOf(stone.id);
            if (def == null) return 0f;
            return Round2(ValueOf(def, stone.RarityIndex) * NormalizeValueMul(stone.valueMul));
        }

        /// <summary>按词条类型格式化一个数值（统一保留两位小数）。</summary>
        public static string ValueTextFor(RuneDef def, float v)
        {
            string num = v.ToString("0.00", CultureInfo.InvariantCulture);
            switch (def.valueKind)
            {
                case "pctSigned": return "+" + num + "%";
                case "pct": return num + "%";
                case "pctMinus": return "−" + num + "%";
                case "secMinus": return "−" + num + " 秒";
                case "flatPerSec": return num + " 点/秒";
                default: return num + " 点";
            }
        }

        /// <summary>某稀有度的中间值文本（保留两位小数）。</summary>
        public static string ValueText(RuneDef def, int rarity)
        {
            return ValueTextFor(def, MidValueOf(def, rarity));
        }

        /// <summary>一颗符石的实际数值文本（含波动，保留两位小数）。</summary>
        public static string StoneValueText(RuneStone stone)
        {
            RuneDef def = stone != null ? DefOf(stone.id) : null;
            if (def == null) return "";
            return ValueTextFor(def, StoneValue(stone));
        }

        /// <summary>同种类、同稀有度的数值波动范围文本，例如「+8.64% ~ +10.56%」。</summary>
        public static string ValueRangeText(RuneDef def, int rarity)
        {
            return ValueTextFor(def, MinValueOf(def, rarity)) + " ~ " + ValueTextFor(def, MaxValueOf(def, rarity));
        }

        /// <summary>筛选标签切换：clicked = -1 为「全部」；再次点击当前已选项返回 -1（取消选中）；点其它项则切换过去。</summary>
        public static int ToggleFilter(int current, int clicked)
        {
            if (clicked < 0) return -1;
            return current == clicked ? -1 : clicked;
        }

        /// <summary>按 roll（0~1）判定稀有度。普通关：30/25/20/15/10；Boss 关：20/20/25/15/15。</summary>
        public static RuneRarity RollRarity(bool bossLevel, float roll)
        {
            float[] th = bossLevel ? BossThresholds : NormalThresholds;
            if (roll < 0f) roll = 0f;
            for (int i = 0; i < th.Length; i++)
            {
                if (roll < th[i]) return (RuneRarity)i;
            }
            return RuneRarity.Orange;
        }

        /// <summary>统计已镶嵌的紫 + 符石按大类（攻击 / 生存 / 功能）的件数（营地总览展示用，不考虑当前武器绑定）。</summary>
        public static int[] CountEquippedPurplePlusByCategory(MetaProgress meta)
        {
            int[] counts = new int[CategoryCount];
            if (meta == null || meta.stones == null) return counts;
            for (int i = 0; i < meta.stones.Count; i++)
            {
                RuneStone st = meta.stones[i];
                if (st == null || !st.equipped) continue;
                if (st.RarityIndex < (int)RuneRarity.Purple) continue;
                int idx = IndexOf(st.id);
                if (idx < 0) continue;
                RuneCategory c = Defs[idx].category;
                counts[(int)c]++;
            }
            return counts;
        }

        /// <summary>
        /// 掉落一颗符石：先按普通 / Boss 关表判定稀有度，再在 14 种符石池里等概率抽取，
        /// 最后按 valueRoll（0~1）用正态分布滚出 ±10% 的数值波动（≥0.80 取最大值，概率 20%）。
        /// </summary>
        public static RuneStone RollStone(bool bossLevel, float rarityRoll, float kindRoll, float valueRoll = 0.5f)
        {
            RuneRarity r = RollRarity(bossLevel, rarityRoll);
            if (kindRoll < 0f) kindRoll = 0f;
            if (kindRoll >= 1f) kindRoll = 0.999999f;
            int idx = (int)(kindRoll * Defs.Length);
            if (idx < 0) idx = 0;
            if (idx >= Defs.Length) idx = Defs.Length - 1;
            return new RuneStone(Defs[idx].id, (int)r, false, RollValueMul(valueRoll));
        }
    }

    /// <summary>
    /// 由「已镶嵌符石 + 当前使用的武器」算出来的一整套加成。
    /// 规则：紫+ 才计入套装件数；套装按大类（攻击 / 生存 / 功能）统计，同类任意符石混搭均可计件；
    /// 绑定武器的符石只在当前使用对应武器时生效并计入攻击类；2 / 4 / 6 件累进生效。
    /// </summary>
    public class RuneLoadout
    {
        /// <summary>三大类紫 + 已计件数量：[0] 攻击 / [1] 生存 / [2] 功能。</summary>
        public readonly int[] categoryCounts = new int[RuneDatabase.CategoryCount];

        public float DamageBonus;          // 攻击类词条（灼痕）：全部伤害提高（小数）
        public float ExtraHitChance;       // 攻击类词条（连击）：额外一击概率 0..0.75
        public float ExtraHitRatio = 0.5f; // 攻击类词条（重击）：额外一击伤害比例，基础 0.5，上限 2.0
        public float RegenPerSec;          // 生存类词条（再生）：每秒回血
        public float EmergencyHeal;        // 生存类词条（急救）：触发奶量
        public float ShieldMax;            // 生存类词条（壁垒）：护盾上限
        public float Lifesteal;            // 生存类词条（汲取）：吸血比例 0..0.15
        public float Cdr;                  // 功能类词条（迅捷）：冷却缩减 0..0.45
        public float SpellCdrExtra;        // 功能 4 件：仅法术额外缩减
        public float HitCdr;               // 功能类词条（回流）：每次命中减 CD 秒数
        public float KillCdr;              // 功能类词条（收割）：每次击杀减 CD 秒数
        public float WeaponDamageBonus;    // 绑定武器符石：对应武器伤害提高
        public float WeaponFireRateBonus;  // 攻击 4 件：当前为弓箭时射速提高
        public int WeaponMagBonus;         // 攻击 4 件：当前为火枪时弹匣增加
        public float WeaponReloadMul = 1f; // 攻击 4 件：当前为火枪时装填时间倍率
        public float WeaponSplashBonus;    // 攻击 4 件：当前为火炮时溅射范围提高
        public float WeaponRadiusBonus;    // 攻击 4 件：当前为炸药时爆炸范围提高
        public float WeaponFireworkBlastBonus; // 攻击 4 件：当前为烟花炮时路径爆炸范围提高（v4.7）

        /// <summary>额外一击伤害比例上限（v4.7：200% → 175%）。</summary>
        public const float MaxExtraHitRatio = 1.75f;
        /// <summary>重复装备同种增伤符石时，第 2 颗起每颗收益 ×0.7（递减叠加：100% / 70% / 49% / …）。</summary>
        public const float DuplicateDamageDecay = 0.7f;

        /// <summary>第 prior 颗同种增伤符石（从 0 开始）的收益倍率：1 / 0.7 / 0.49 / …</summary>
        public static float DuplicateStackMultiplier(int prior)
        {
            if (prior <= 0) return 1f;
            float mul = 1f;
            for (int i = 0; i < prior; i++) mul *= DuplicateDamageDecay;
            return mul;
        }

        private static bool IsDamageBonusRune(int idx)
        {
            return idx == RuneDatabase.Zhuohen || idx == RuneDatabase.Fengyu || idx == RuneDatabase.Guantong
                || idx == RuneDatabase.Zhenbao || idx == RuneDatabase.Baolie || idx == RuneDatabase.Yanbao;
        }

        /// <summary>某大类已计入套装的紫 + 件数。</summary>
        public int Count(RuneCategory category)
        {
            int i = (int)category;
            if (i < 0 || i >= categoryCounts.Length) return 0;
            return categoryCounts[i];
        }

        public bool Set2(RuneCategory category) { return Count(category) >= 2; }
        public bool Set4(RuneCategory category) { return Count(category) >= 4; }
        public bool Set6(RuneCategory category) { return Count(category) >= 6; }

        public static RuneLoadout Build(MetaProgress meta, int activeGunIndex)
        {
            RuneLoadout lo = new RuneLoadout();
            if (meta == null || meta.stones == null) return lo;
            int[] sameSeen = new int[RuneDatabase.Count];

            for (int i = 0; i < meta.stones.Count; i++)
            {
                RuneStone st = meta.stones[i];
                if (st == null || !st.equipped) continue;
                int idx = RuneDatabase.IndexOf(st.id);
                if (idx < 0) continue;
                RuneDef def = RuneDatabase.Defs[idx];
                if (def.weaponIndex >= 0 && def.weaponIndex != activeGunIndex) continue;   // 绑定武器符石只对对应武器生效并计件

                float v = RuneDatabase.StoneValue(st);   // 按该颗符石的实际波动数值（两位小数）结算
                // v4.7：重复装备同种增伤符石采用递减收益（第 2 颗 70%、第 3 颗 49% …），避免叠满同类增伤符石收益失控
                float dupMul = IsDamageBonusRune(idx) ? DuplicateStackMultiplier(sameSeen[idx]) : 1f;
                if (IsDamageBonusRune(idx)) sameSeen[idx]++;
                switch (idx)
                {
                    case RuneDatabase.Zhuohen: lo.DamageBonus += v / 100f * dupMul; break;
                    case RuneDatabase.Lianji: lo.ExtraHitChance += v / 100f; break;
                    case RuneDatabase.Zhongji: lo.ExtraHitRatio += v / 100f; break;
                    case RuneDatabase.Zaisheng: lo.RegenPerSec += v; break;
                    case RuneDatabase.Jiji: lo.EmergencyHeal += v; break;
                    case RuneDatabase.Bilei: lo.ShieldMax += v; break;
                    case RuneDatabase.Jiqu: lo.Lifesteal += v / 100f; break;
                    case RuneDatabase.Xunjie: lo.Cdr += v / 100f; break;
                    case RuneDatabase.Huiliu: lo.HitCdr += v; break;
                    case RuneDatabase.Shouge: lo.KillCdr += v; break;
                    default: lo.WeaponDamageBonus += v / 100f * dupMul; break;   // 风语 / 贯通 / 震爆 / 爆裂 / 焰爆
                }

                // 紫 + 按大类计件（同类任意符石混搭都算；绑定武器符石只有匹配当前武器时才走到这里）
                if (st.RarityIndex >= (int)RuneRarity.Purple) lo.categoryCounts[(int)def.category]++;
            }

            // ---- 攻击套装（2 / 4 / 6 件累进）----
            if (lo.Set2(RuneCategory.Attack))
            {
                lo.DamageBonus += 0.08f;
            }
            if (lo.Set4(RuneCategory.Attack))
            {
                lo.ExtraHitChance += 0.10f;
                lo.ExtraHitRatio += 0.20f;
                // 当前武器强化：按正在使用的武器分别结算（PlayerShooter 会为每把枪单独 BuildLoadout）
                if (activeGunIndex == 0) lo.WeaponFireRateBonus = 0.15f;
                else if (activeGunIndex == 1) { lo.WeaponMagBonus = 2; lo.WeaponReloadMul = 0.85f; }
                else if (activeGunIndex == 2) lo.WeaponSplashBonus = 0.25f;
                else if (activeGunIndex == 3) lo.WeaponRadiusBonus = 0.25f;
                else if (activeGunIndex == 4) lo.WeaponFireworkBlastBonus = 0.15f;   // v4.7：烟花炮路径爆炸范围 +15%
            }
            // 攻击 6 件：余烬灼烧 + 当前武器终极效果（机制在 RuneRuntime / PlayerShooter 里按 Set6(Attack) 判断）

            // ---- 生存套装（2 / 4 / 6 件累进）----
            if (lo.Set2(RuneCategory.Survival))
            {
                lo.RegenPerSec += 0.3f;
                lo.ShieldMax += 8f;
                lo.Lifesteal += 0.01f;
            }
            // 生存 4 件：脱战 2 秒后回复 ×2、护盾存在时受伤 −10%、击杀回复 3% 最大生命（RuneRuntime）
            // 生存 6 件：浴火复活、反震（RuneRuntime）

            // ---- 功能套装（2 / 4 / 6 件累进）----
            if (lo.Set2(RuneCategory.Utility))
            {
                lo.Cdr += 0.05f;
                lo.HitCdr += 0.06f;
                lo.KillCdr += 0.30f;
            }
            if (lo.Set4(RuneCategory.Utility))
            {
                lo.SpellCdrExtra = 0.15f;
                // 回流对冰冻 / 减速翻倍、击杀精英 / Boss 重置冲刺（RuneRuntime）
            }
            // 功能 6 件：回响施法、涌动、连锁收割（RuneRuntime）

            // ---- 上限 ----
            lo.ExtraHitChance = Min(0.75f, lo.ExtraHitChance);
            lo.ExtraHitRatio = Min(MaxExtraHitRatio, lo.ExtraHitRatio);
            lo.Lifesteal = Min(0.08f, lo.Lifesteal);
            lo.Cdr = Min(0.45f, lo.Cdr);
            lo.SpellCdrExtra = Min(lo.SpellCdrExtra, Max(0f, 0.45f - lo.Cdr));
            return lo;
        }

        private static float Min(float a, float b) { return a < b ? a : b; }
        private static float Max(float a, float b) { return a > b ? a : b; }
    }
}
