using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 零配置 UI：用 IMGUI（OnGUI）绘制营地、战斗 HUD、结算界面与准星。
    /// 优点是不需要 Canvas / TextMeshPro / 美术资源，拖进场景就能用；
    /// 正式版建议换成 UGUI 或 UI Toolkit。
    ///
    /// 布局按 720 高的虚拟画布设计；绘制时把坐标与字号都乘以实际缩放系数，
    /// 直接在屏幕物理像素上渲染（不再用 GUI.matrix 整体缩放），这样动态字体按真实像素尺寸栅格化，中文不发虚。
    /// 中文字体从系统字体动态创建（微软雅黑 / 黑体 等），保证中文不会变方块。
    /// </summary>
    public class Hud : MonoBehaviour
    {
        private Font _font;
        // 每种实际像素字号单独创建一个动态字体：动态字体的字形是按创建时的字号栅格化的，
        // 共用一个字体再用不同 fontSize 渲染会被缩放，导致大字发糊、小字发虚
        private readonly Dictionary<int, Font> _fontsByPx = new Dictionary<int, Font>();
        private readonly Dictionary<int, GUIStyle> _styles = new Dictionary<int, GUIStyle>();
        private readonly Dictionary<int, GUIStyle> _wrapStyles = new Dictionary<int, GUIStyle>();
        private GUIStyle _buttonStyle;
        private static readonly string[] FontCandidates =
        {
            "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑", "SimHei", "PingFang SC", "Noto Sans CJK SC", "Arial"
        };

        // 实际分辨率相对 720 虚拟画布的缩放系数；以及换算到虚拟画布坐标的鼠标位置
        private float _scale = 1f;
        private Vector2 _mouse;

        private bool _confirmReset;
        private GameState _confirmResetState;                  // 记录「重置存档」一次确认所在的界面：切界面即取消确认，避免误触
        private string _prepHint = "";                         // 准备界面提示（栏位已满 / 槽位已满 / 镶嵌结果等）
        private bool _prepWarehouseOpen;                       // 战前准备界面内打开的符石仓库（全屏覆盖，返回时回到准备界面）
        private int _prepStonePage;                            // 准备界面「可镶嵌符石」快速列表分页（每页 3 条）
        private int _whCategory = -1;                          // 仓库筛选：-1 全部 / 0 攻击 / 1 生存 / 2 功能
        private int _whRarity = -1;                            // 仓库筛选：-1 全部 / 0..4 白绿蓝紫橙
        private int _whSort;                                   // 仓库排序：0 默认 / 1 种类 / 2 稀有度
        private int _whPage;
        private RuneStone _whSelected;
        private bool _rareSelectMode;                          // 紫 / 橙符石分解选择模式
        private readonly HashSet<RuneStone> _rareSelected = new HashSet<RuneStone>();

        private static readonly Color ColText = new Color(0.92f, 0.94f, 0.97f, 1f);
        private static readonly Color ColDim = new Color(0.60f, 0.68f, 0.78f, 1f);
        private static readonly Color ColGold = new Color(0.94f, 0.77f, 0.54f, 1f);
        private static readonly Color ColGoldLight = new Color(1f, 0.88f, 0.68f, 1f);
        private static readonly Color ColBlue = new Color(0.62f, 0.82f, 1f, 1f);
        private static readonly Color ColGreen = new Color(0.56f, 0.86f, 0.58f, 1f);
        private static readonly Color ColRed = new Color(0.92f, 0.38f, 0.36f, 1f);
        private static readonly Color ColPanel = new Color(0.08f, 0.10f, 0.14f, 0.92f);
        private static readonly Color ColPanelLight = new Color(0.11f, 0.14f, 0.19f, 0.95f);

        private void Update()
        {
            // 暂停时飘字也停住；结算（非暂停，timeScale = 0）仍用 unscaledDeltaTime 淡出
            if (GameManager.Instance != null && GameManager.Instance.Paused) return;
            FloatingText.Update(Time.unscaledDeltaTime);
        }

        // ------------------------------------------------------------------
        // 字体与样式
        // ------------------------------------------------------------------
        /// <summary>取某个实际像素字号对应的动态字体（按字号缓存，保证字形按该字号原生栅格化，不发虚）。</summary>
        private Font FontAt(int px)
        {
            Font f;
            if (_fontsByPx.TryGetValue(px, out f) && f != null) return f;
            f = Font.CreateDynamicFontFromOSFont(FontCandidates, px);
            if (f == null) f = GUI.skin.font;
            _fontsByPx[px] = f;
            return f;
        }

        private void EnsureFont()
        {
            if (_buttonStyle != null) return;
            _font = FontAt(18);

            _buttonStyle = new GUIStyle(GUI.skin.button);
            _buttonStyle.font = _font;
            _buttonStyle.alignment = TextAnchor.MiddleCenter;
            _buttonStyle.wordWrap = false;
            _buttonStyle.clipping = TextClipping.Clip;
            _buttonStyle.normal.background = null;
            _buttonStyle.hover.background = null;
            _buttonStyle.active.background = null;
            _buttonStyle.focused.background = null;
            _buttonStyle.border = new RectOffset(0, 0, 0, 0);
            _buttonStyle.margin = new RectOffset(0, 0, 0, 0);
            _buttonStyle.padding = new RectOffset(0, 0, 0, 0);
        }

        /// <summary>虚拟画布矩形 → 实际像素矩形。</summary>
        private Rect Scaled(Rect r)
        {
            return new Rect(r.x * _scale, r.y * _scale, r.width * _scale, r.height * _scale);
        }

        /// <summary>虚拟画布字号 → 实际像素字号（取整，保证动态字体按整数像素栅格化，字形清晰）。</summary>
        private int Px(int size)
        {
            return Mathf.Max(1, Mathf.RoundToInt(size * _scale));
        }

        private GUIStyle GetStyle(int size, TextAnchor anchor)
        {
            EnsureFont();
            int px = Px(size);
            int key = px * 100 + (int)anchor;
            GUIStyle st;
            if (_styles.TryGetValue(key, out st)) return st;

            st = new GUIStyle();
            st.font = FontAt(px);
            st.fontSize = px;
            st.alignment = anchor;
            st.wordWrap = false;
            st.clipping = TextClipping.Clip;
            st.normal.textColor = Color.white;
            _styles[key] = st;
            return st;
        }

        private GUIStyle GetWrapStyle(int size, TextAnchor anchor)
        {
            EnsureFont();
            int px = Px(size);
            int key = px * 100 + (int)anchor;
            GUIStyle st;
            if (_wrapStyles.TryGetValue(key, out st)) return st;

            st = new GUIStyle();
            st.font = FontAt(px);
            st.fontSize = px;
            st.alignment = anchor;
            st.wordWrap = true;
            st.clipping = TextClipping.Clip;
            st.normal.textColor = Color.white;
            _wrapStyles[key] = st;
            return st;
        }

        /// <summary>自动换行的文本：返回实际占用高度（虚拟画布单位），方便连续排版。</summary>
        private float LabelWrapped(float x, float y, float width, string text, int size, Color color, float gap = 4f)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            GUIStyle st = GetWrapStyle(size, TextAnchor.UpperLeft);
            float h = st.CalcHeight(new GUIContent(text), width * _scale) / _scale;
            Color prev = GUI.color;
            GUI.color = color;
            GUI.Label(Scaled(new Rect(x, y, width, h + 2f)), text, st);
            GUI.color = prev;
            return h + gap;
        }

        // ------------------------------------------------------------------
        // 绘制小工具（虚拟画布坐标）
        // ------------------------------------------------------------------
        private void Box(Rect r, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(Scaled(r), Texture2D.whiteTexture);
            GUI.color = prev;
        }

        private void Frame(Rect r, Color color)
        {
            Box(new Rect(r.x, r.y, r.width, 2f), color);
            Box(new Rect(r.x, r.yMax - 2f, r.width, 2f), color);
            Box(new Rect(r.x, r.y, 2f, r.height), color);
            Box(new Rect(r.xMax - 2f, r.y, 2f, r.height), color);
        }

        private void Label(Rect r, string text, int size, Color color, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.Label(Scaled(r), text, GetStyle(size, anchor));
            GUI.color = prev;
        }

        private bool Button(Rect r, string text, bool enabled, int fontSize = 18, Color? fill = null)
        {
            EnsureFont();
            Color bg = fill ?? ColGold;
            if (!enabled) bg = new Color(0.25f, 0.28f, 0.34f, 1f);

            // 鼠标悬停时略微提亮
            if (enabled && r.Contains(_mouse))
            {
                bg = new Color(Mathf.Min(1f, bg.r + 0.07f), Mathf.Min(1f, bg.g + 0.07f), Mathf.Min(1f, bg.b + 0.07f), bg.a);
            }

            Box(r, bg);
            Box(new Rect(r.x, r.yMax - 2f, r.width, 2f), new Color(0f, 0f, 0f, 0.35f));

            int btnPx = Px(fontSize);
            _buttonStyle.font = FontAt(btnPx);
            _buttonStyle.fontSize = btnPx;
            Color tc = enabled ? new Color(0.10f, 0.08f, 0.06f, 1f) : new Color(0.62f, 0.66f, 0.72f, 1f);
            _buttonStyle.normal.textColor = tc;
            _buttonStyle.hover.textColor = tc;
            _buttonStyle.active.textColor = tc;

            bool prev = GUI.enabled;
            GUI.enabled = enabled;
            bool clicked = GUI.Button(Scaled(r), text, _buttonStyle);
            GUI.enabled = prev;
            return clicked;
        }

        /// <summary>透明点击区域（虚拟画布矩形）。</summary>
        private bool InvisibleButton(Rect r)
        {
            return GUI.Button(Scaled(r), GUIContent.none, GUIStyle.none);
        }

        // ------------------------------------------------------------------
        // 入口
        // ------------------------------------------------------------------
        private void OnGUI()
        {
            GameManager gm = GameManager.Instance;
            if (gm == null) return;

            float s = Mathf.Max(0.3f, Screen.height / 720f);
            _scale = s;
            float vw = Screen.width / s;
            float vh = 720f;

            // 鼠标换算到虚拟画布坐标（悬停判定用；绘制本身已按 _scale 放大到真实像素）
            Vector2 rawMouse = Input.mousePosition;
            _mouse = new Vector2(rawMouse.x / s, (Screen.height - rawMouse.y) / s);

            if (gm.State != GameState.RuneWarehouse && gm.State != GameState.Prepare)
            {
                _rareSelectMode = false;
                _rareSelected.Clear();
            }
            if (gm.State != GameState.Prepare)
            {
                _prepWarehouseOpen = false;
                _prepStonePage = 0;
                _prepHint = "";
            }
            // 重置存档必须两次确认都发生在同一界面：切换界面即取消第一次确认
            if (gm.State != _confirmResetState)
            {
                _confirmReset = false;
                _confirmResetState = gm.State;
            }

            // 只在对局内隐藏系统光标（用绘制的准星代替）；暂停菜单 / 准备界面需要系统光标点按钮
            bool wantCursorHidden = gm.State == GameState.Playing && !gm.Paused;
            if (Cursor.visible == wantCursorHidden) Cursor.visible = !wantCursorHidden;

            switch (gm.State)
            {
                case GameState.MainMenu: DrawMainMenu(gm, vw, vh); break;
                case GameState.RaceSelect: DrawRaceSelect(gm, vw, vh); break;
                case GameState.Codex: DrawCodex(gm, vw, vh); break;
                case GameState.RuneWarehouse: DrawRuneWarehouse(gm, vw, vh, false); break;
                case GameState.Upgrade: DrawUpgradeScreen(gm, vw, vh); break;
                case GameState.Talents: DrawTalentScreen(gm, vw, vh); break;
                case GameState.Hub: DrawHub(gm, vw, vh); break;
                case GameState.Prepare:
                    if (_prepWarehouseOpen) DrawRuneWarehouse(gm, vw, vh, true);
                    else DrawPrepare(gm, vw, vh);
                    break;
                case GameState.Playing:
                    DrawPlaying(gm, vw, vh);
                    if (gm.Paused) DrawPause(gm, vw, vh);
                    break;
                case GameState.Result: DrawResult(gm, vw, vh); break;
            }
        }

        // ==================================================================
        // 战前准备：选择 2 个武器栏位 + 2 个法术栏位（任意搭配后再开始战斗）
        // ==================================================================
        private static string PrepWeaponDesc(string id)
        {
            switch (id)
            {
                case "bow": return "无限弹药无需装填 · 满级后可穿透索敌";
                case "musket": return "攻速与伤害均衡 · 稳定的默认选择";
                case "cannon": return "高伤单体 + 小范围溅射";
                case "bomb": return "抛物线投掷 · 落地大范围爆炸";
                case "firework": return "直线穿透 + 弹道遍历爆炸 · 对群清场";
                default: return "";
            }
        }

        private static string PrepLoadoutNames(List<int> list, int total, string[] names)
        {
            if (list == null) return "（未选择）";
            string txt = "";
            for (int i = 0; i < list.Count; i++)
            {
                int id = list[i];
                if (id < 0 || id >= total) continue;
                if (txt.Length > 0) txt += " / ";
                txt += names[id];
            }
            return txt.Length > 0 ? txt : "（未选择）";
        }

        private string PrepStageTitle(GameManager gm)
        {
            if (gm.PendingMode == GameMode.Campaign || gm.PendingMode == GameMode.Race)
            {
                int idx = Mathf.Clamp(gm.PendingLevelIndex, 0, LevelDatabase.Levels.Length - 1);
                LevelDef def = LevelDatabase.Levels[idx];
                return (gm.PendingMode == GameMode.Race ? "竞速通关" : "闯关模式") + "  ·  " + def.Code + "  " + def.name + "  ·  " + def.typeLabel;
            }
            if (gm.PendingMode == GameMode.HighScore)
                return "高分挑战  ·  限时 " + Mathf.RoundToInt(GameManager.HighScoreDuration) + " 秒  ·  封闭竞技场";
            return "生存模式  ·  无限波次  ·  同屏上限 " + LevelManager.SurvivalMaxAliveCap + "  ·  封闭竞技场";
        }

        private void DrawPrepare(GameManager gm, float vw, float vh)
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                _prepHint = "";
                gm.CancelPrepare();
                return;
            }
            MetaProgress meta = gm.Meta;
            int cap = meta.LoadoutCapacity;
            int wReq = meta.WeaponRequiredCount;
            int sReq = meta.SpellRequiredCount;
            DrawEmbers(vw, vh, 32, 0.85f);

            // ---------- 顶栏 ----------
            Box(new Rect(0f, 0f, vw, 86f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 84f, vw, 2f), ColGold);
            if (Button(new Rect(24f, 25f, 132f, 34f), "← 返回", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                _prepHint = "";
                gm.CancelPrepare();
                return;
            }
            Label(new Rect(0f, 6f, vw, 42f), "战 前 准 备", 32, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 50f, vw, 24f), PrepStageTitle(gm) + "  ·  选择 " + wReq + " 个武器栏位与 " + sReq + " 个法术栏位，并确认镶嵌的强化符石", 13, ColDim, TextAnchor.MiddleCenter);

            float layoutW = Mathf.Min(1120f, vw - 48f);
            float leftX = (vw - layoutW) * 0.5f;
            const float top = 96f;
            const float panelH = 380f;
            const float colGap = 18f;
            float colW = (layoutW - colGap) * 0.5f;
            float rightX = leftX + colW + colGap;

            // ---------- 左：武器栏位（2~3 个，随天赋「武器栏位」） ----------
            DrawPrepPanel(leftX, top, colW, panelH, "武器栏位", meta.SelectedWeaponCount, wReq,
                "任意选择 " + wReq + " 种已解锁武器搭配 · 对局中按 1 / 2 / 3 选择栏位，Q 切换武器 / 法术");
            for (int i = 0; i < WeaponDatabase.Guns.Length; i++)
            {
                WeaponDef def = WeaponDatabase.Guns[i];
                bool unlocked = meta.IsWeaponUnlocked(i);
                bool chosen = unlocked && meta.weaponLoadout != null && meta.weaponLoadout.Contains(i);
                int pos = chosen ? meta.weaponLoadout.IndexOf(i) + 1 : 0;
                Rect r = new Rect(leftX + 16f, top + 58f + i * 60f, colW - 32f, 56f);
                bool hover = unlocked && r.Contains(_mouse);
                Color bg = !unlocked ? new Color(0.06f, 0.07f, 0.10f, 0.94f)
                         : chosen ? new Color(0.22f, 0.18f, 0.11f, 0.98f)
                         : (hover ? new Color(0.12f, 0.15f, 0.21f, 0.98f) : new Color(0.08f, 0.10f, 0.14f, 0.96f));
                Box(r, bg);
                Frame(r, chosen ? ColGold : new Color(0.20f, 0.24f, 0.31f, 1f));
                Box(new Rect(r.x, r.y, 5f, r.height), chosen ? ColGold : new Color(0.24f, 0.29f, 0.37f, 1f));

                Label(new Rect(r.x + 16f, r.y + 2f, 180f, 22f), def.displayName, 17,
                    !unlocked ? new Color(0.52f, 0.56f, 0.62f, 1f) : (chosen ? ColGoldLight : ColText));
                string badge = !unlocked ? "未解锁 · 军械升级" : (chosen ? "已选 · 栏位 " + pos : "点击选择");
                Label(new Rect(r.x + r.width - 150f, r.y + 3f, 136f, 18f), badge, 12,
                    !unlocked ? new Color(0.72f, 0.52f, 0.40f, 1f) : (chosen ? ColGold : ColDim), TextAnchor.MiddleRight);
                string stat = "伤害 " + def.damage.ToString("0.##") + "  ·  间隔 " + def.fireInterval.ToString("0.00") + "s"
                            + (def.noReload ? "  ·  无限弹药（无装填）"
                                : "  ·  弹匣 " + def.magSize + "  ·  装填 " + def.reloadTime.ToString("0.00") + "s/整匣");
                if (unlocked) stat += "  ·  Lv" + meta.WeaponLevel(i) + "（×" + meta.WeaponDamageMultiplier(i).ToString("0.00") + "）";
                Label(new Rect(r.x + 16f, r.y + 21f, r.width - 32f, 16f), stat, 11, ColGoldLight);
                Label(new Rect(r.x + 16f, r.y + 37f, r.width - 32f, 16f),
                    unlocked ? PrepWeaponDesc(def.id) : "在主界面「军械升级」用武器碎片 + 强化石解锁", 11, ColDim);

                if (InvisibleButton(r))
                {
                    if (!unlocked) _prepHint = "未解锁：" + def.displayName + " 需要在主界面「军械升级」中解锁";
                    else if (gm.TogglePrepWeapon(i)) _prepHint = "";
                    else _prepHint = "武器栏位已满 " + cap + " 个：先取消一个已选武器，再选择新的";
                    return;
                }
            }

            // ---------- 右：法术栏位（2~3 个，随天赋「武器栏位」） ----------
            DrawPrepPanel(rightX, top, colW, panelH, "法术栏位", meta.SelectedSpellCount, sReq,
                "任意选择 " + sReq + " 种已解锁法术搭配 · 对局中按 Q 切换武器 / 法术");
            for (int i = 0; i < SpellDatabase.Spells.Length; i++)
            {
                SpellDef def = SpellDatabase.Spells[i];
                bool unlocked = meta.IsSpellUnlocked(i);
                bool chosen = unlocked && meta.spellLoadout != null && meta.spellLoadout.Contains(i);
                int pos = chosen ? meta.spellLoadout.IndexOf(i) + 1 : 0;
                Rect r = new Rect(rightX + 16f, top + 58f + i * 60f, colW - 32f, 56f);
                bool hover = unlocked && r.Contains(_mouse);
                Color bg = !unlocked ? new Color(0.06f, 0.07f, 0.10f, 0.94f)
                         : chosen ? new Color(0.12f, 0.19f, 0.27f, 0.98f)
                         : (hover ? new Color(0.12f, 0.15f, 0.21f, 0.98f) : new Color(0.08f, 0.10f, 0.14f, 0.96f));
                Box(r, bg);
                Frame(r, chosen ? ColBlue : new Color(0.20f, 0.24f, 0.31f, 1f));
                Box(new Rect(r.x, r.y, 5f, r.height), chosen ? ColBlue : new Color(0.24f, 0.29f, 0.37f, 1f));

                Label(new Rect(r.x + 16f, r.y + 2f, 180f, 22f), def.displayName, 17,
                    !unlocked ? new Color(0.52f, 0.56f, 0.62f, 1f) : (chosen ? new Color(0.62f, 0.84f, 1f, 1f) : ColText));
                string badge = !unlocked ? "未解锁 · 军械升级" : (chosen ? "已选 · 栏位 " + pos : "点击选择");
                Label(new Rect(r.x + r.width - 150f, r.y + 3f, 136f, 18f), badge, 12,
                    !unlocked ? new Color(0.72f, 0.52f, 0.40f, 1f) : (chosen ? ColBlue : ColDim), TextAnchor.MiddleRight);
                Label(new Rect(r.x + 16f, r.y + 21f, r.width - 32f, 16f),
                    "冷却 " + def.cooldown.ToString("0.00") + "s  ·  " + def.description
                    + (unlocked ? "  ·  Lv" + meta.SpellLevel(i) + "（×" + meta.SpellDamageMultiplier(i).ToString("0.00") + "）" : ""),
                    11, ColGoldLight);
                Label(new Rect(r.x + 16f, r.y + 37f, r.width - 32f, 16f),
                    !unlocked ? "在主界面「军械升级」用法术碎片 + 强化石解锁"
                    : def.id == SpellId.Fireball ? "直线弹道 · 准星位置范围爆发"
                    : def.id == SpellId.Frost ? "抛物线法术瓶 · 减速 → 冰山冰冻 → 解冻伤害"
                    : def.id == SpellId.Rock ? "抛物线法术瓶 · 岩土山阻挡并嘲讽"
                    : "抛物线法术瓶 · 毒云持续伤害与减速", 11, ColDim);

                if (InvisibleButton(r))
                {
                    if (!unlocked) _prepHint = "未解锁：" + def.displayName + " 需要在主界面「军械升级」中解锁";
                    else if (gm.TogglePrepSpell(i)) _prepHint = "";
                    else _prepHint = "法术栏位已满 " + cap + " 个：先取消一个已选法术，再选择新的";
                    return;
                }
            }
            Label(new Rect(rightX + 16f, top + 306f, colW - 32f, 18f),
                "每个法术有独立强化等级（Lv1~10）；局内冷却仍受功能类符石影响", 11, ColDim);

            // ---------- 下方：强化符石镶嵌版块（默认显示当前已镶嵌 = 上一次修改后的结果） ----------
            float runeY = top + panelH + 10f;
            const float runeH = 152f;
            DrawPrepareRunePanel(gm, meta, leftX, runeY, layoutW, runeH);

            // ---------- 底部：当前搭配 + 开始 / 返回 ----------
            float bottomY = runeY + runeH + 10f;
            const float bottomH = 62f;
            Box(new Rect(leftX, bottomY, layoutW, bottomH), new Color(0.07f, 0.09f, 0.13f, 0.96f));
            Frame(new Rect(leftX, bottomY, layoutW, bottomH), new Color(0.22f, 0.26f, 0.34f, 1f));

            if (Button(new Rect(leftX + 16f, bottomY + 11f, 92f, 40f), "返回", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                _prepHint = "";
                gm.CancelPrepare();
                return;
            }

            string[] wNames = new string[WeaponDatabase.Guns.Length];
            for (int i = 0; i < WeaponDatabase.Guns.Length; i++) wNames[i] = WeaponDatabase.Guns[i].displayName;
            string wTxt = PrepLoadoutNames(meta.weaponLoadout, WeaponDatabase.Guns.Length, wNames);
            string sTxt = PrepLoadoutNames(meta.spellLoadout, SpellDatabase.Spells.Length,
                new[] { "火球", "寒霜", "磐岩", "毒药" });
            float infoX = leftX + 120f;
            float infoW = layoutW - 120f - 316f;
            Label(new Rect(infoX, bottomY + 5f, infoW, 22f),
                "已选武器 " + meta.SelectedWeaponCount + " / " + wReq + "：" + wTxt
                + "    已选法术 " + meta.SelectedSpellCount + " / " + sReq + "：" + sTxt,
                13, ColText);

            if (!string.IsNullOrEmpty(_prepHint))
            {
                bool okHint = _prepHint.StartsWith("已镶嵌") || _prepHint.StartsWith("已卸下");
                Label(new Rect(infoX, bottomY + 30f, infoW, 18f), _prepHint, 11,
                    okHint ? ColGoldLight : new Color(1f, 0.48f, 0.42f, 1f));
            }
            else if (!gm.PrepReady)
                Label(new Rect(infoX, bottomY + 30f, infoW, 18f),
                    "请为武器栏位（" + wReq + "）与法术栏位（" + sReq + "）各选满后才能开始战斗", 11, new Color(1f, 0.72f, 0.42f, 1f));
            else
                Label(new Rect(infoX, bottomY + 30f, infoW, 18f),
                    "就绪：对局中 1/2/3 选当前栏位、Q 切换武器/法术；符石可在上方版块随时调整", 11, ColDim);

            if (Button(new Rect(leftX + layoutW - 296f, bottomY + 7f, 280f, 48f),
                gm.PrepReady ? "开 始 战 斗" : "选满栏位后开始", gm.PrepReady, 20,
                gm.PrepReady ? ColGold : new Color(0.28f, 0.32f, 0.38f, 1f)))
            {
                _prepHint = "";
                gm.ConfirmPrepare();
                return;
            }
        }

        /// <summary>战前准备界面的强化符石版块：左侧已镶嵌槽位（默认显示上次修改后的镶嵌结果），右侧可镶嵌符石快速列表 + 打开仓库。</summary>
        private void DrawPrepareRunePanel(GameManager gm, MetaProgress meta, float x, float y, float w, float h)
        {
            int slots = meta.UnlockedSlotCount;
            int eq = meta.EquippedCount;
            int[] catCounts = RuneDatabase.CountEquippedPurplePlusByCategory(meta);

            Box(new Rect(x, y, w, h), new Color(0.07f, 0.09f, 0.13f, 0.94f));
            Frame(new Rect(x, y, w, h), new Color(0.18f, 0.22f, 0.29f, 1f));
            Box(new Rect(x, y, w, 4f), eq > 0 ? ColGold : new Color(0.36f, 0.42f, 0.52f, 1f));

            Label(new Rect(x + 16f, y + 8f, 140f, 24f), "强化符石镶嵌", 18, ColGoldLight);
            Label(new Rect(x + 152f, y + 10f, w - 152f - 164f, 20f),
                "已镶嵌 " + eq + " / " + slots + " 槽 · 紫+ 攻击 " + catCounts[0] + " / 生存 " + catCounts[1] + " / 功能 " + catCounts[2] + "（同类 2/4/6 件触发套装）",
                12, ColDim);
            if (Button(new Rect(x + w - 152f, y + 6f, 136f, 28f), "打开符石仓库", true, 13, new Color(0.32f, 0.27f, 0.42f, 1f)))
            {
                _prepWarehouseOpen = true;
                _whCategory = -1;
                _whRarity = -1;
                _whSort = 0;
                _whPage = 0;
                _whSelected = null;
                _rareSelectMode = false;
                _rareSelected.Clear();
                return;
            }

            // ---- 左：已镶嵌槽位（默认显示存档中已镶嵌的符石；点击已镶嵌符石可卸下）----
            const float slotW = 62f, slotH = 52f, slotGap = 6f;
            float sx = x + 16f, sy = y + 40f;
            int shown = 0;
            for (int i = 0; i < RuneDatabase.MaxSlots; i++)
            {
                Rect slot = new Rect(sx + i * (slotW + slotGap), sy, slotW, slotH);
                if (i >= slots)
                {
                    Box(slot, new Color(0.05f, 0.06f, 0.09f, 1f));
                    Frame(slot, new Color(0.16f, 0.18f, 0.23f, 1f));
                    Label(slot, "锁", 13, new Color(0.36f, 0.40f, 0.46f, 1f), TextAnchor.MiddleCenter);
                    continue;
                }

                int stoneIndex = -1;
                int seenEq = 0;
                for (int k = 0; k < meta.stones.Count; k++)
                {
                    RuneStone st = meta.stones[k];
                    if (st == null || !st.equipped) continue;
                    if (seenEq == shown) { stoneIndex = k; break; }
                    seenEq++;
                }

                if (stoneIndex >= 0)
                {
                    RuneStone st = meta.stones[stoneIndex];
                    RuneDef def = RuneDatabase.DefOf(st.id);
                    Color rc = RuneUtil.RarityColorOf(st.RarityIndex);
                    bool hover = slot.Contains(_mouse);
                    Box(slot, new Color(rc.r * 0.42f, rc.g * 0.42f, rc.b * 0.42f, 0.98f));
                    Frame(slot, hover ? ColGoldLight : RuneUtil.LightColor(st.RarityIndex));
                    Label(new Rect(slot.x + 4f, slot.y + 2f, 18f, 14f), RuneDatabase.RarityNames[st.RarityIndex], 10, RuneUtil.LightColor(st.RarityIndex));
                    Label(new Rect(slot.x, slot.y + 10f, slot.width, 20f), def != null ? def.name : "?", 15, Color.white, TextAnchor.MiddleCenter);
                    Label(new Rect(slot.x, slot.y + 31f, slot.width, 16f), RuneDatabase.StoneValueText(st), 10, ColGoldLight, TextAnchor.MiddleCenter);
                    if (InvisibleButton(slot))
                    {
                        string nm = RuneUtil.StoneName(st);
                        if (gm.TogglePrepStone(stoneIndex)) _prepHint = "已卸下：" + nm;
                        return;
                    }
                    shown++;
                }
                else
                {
                    Box(slot, new Color(0.06f, 0.08f, 0.11f, 1f));
                    Frame(slot, new Color(0.20f, 0.24f, 0.30f, 1f));
                    Label(slot, "空", 13, new Color(0.35f, 0.40f, 0.48f, 1f), TextAnchor.MiddleCenter);
                }
            }
            Label(new Rect(x + 16f, y + 98f, 430f, 18f),
                "点击已镶嵌符石可卸下 · 紫+ 同类 2/4/6 件触发套装", 11, ColDim);

            // ---- 右：可镶嵌符石快速列表（未镶嵌，按种类 + 稀有度排序，每页 3 条）----
            float ax = x + 456f;
            float aw = x + w - 16f - ax;
            if (aw < 200f) return;

            List<int> order = meta.SortedStoneIndices(1);
            List<int> avail = new List<int>();
            for (int i = 0; i < order.Count; i++)
            {
                RuneStone st = meta.stones[order[i]];
                if (st != null && !st.equipped) avail.Add(order[i]);
            }
            const int availPerPage = 3;
            int pages = Mathf.Max(1, Mathf.CeilToInt(avail.Count / (float)availPerPage));
            if (_prepStonePage >= pages) _prepStonePage = pages - 1;
            if (_prepStonePage < 0) _prepStonePage = 0;

            Label(new Rect(ax, y + 38f, aw - 68f, 18f),
                "可镶嵌符石  " + avail.Count + " 颗" + (avail.Count > 0 ? "  ·  第 " + (_prepStonePage + 1) + " / " + pages + " 页" : ""),
                11, ColText);
            if (pages > 1)
            {
                if (Button(new Rect(ax + aw - 56f, y + 36f, 26f, 18f), "◀", _prepStonePage > 0, 11, new Color(0.22f, 0.26f, 0.34f, 1f)))
                    _prepStonePage--;
                if (Button(new Rect(ax + aw - 26f, y + 36f, 26f, 18f), "▶", _prepStonePage < pages - 1, 11, new Color(0.22f, 0.26f, 0.34f, 1f)))
                    _prepStonePage++;
            }

            if (avail.Count == 0)
            {
                Label(new Rect(ax, y + 70f, aw, 22f),
                    "暂无可镶嵌符石 · 通关会掉落符石，可在「符石仓库」查看已有符石", 12, ColDim);
            }
            else
            {
                bool canEquip = eq < slots;
                int start = _prepStonePage * availPerPage;
                for (int r = 0; r < availPerPage && start + r < avail.Count; r++)
                {
                    int idx = avail[start + r];
                    RuneStone st = meta.stones[idx];
                    if (st == null) continue;
                    Rect row = new Rect(ax, y + 58f + r * 30f, aw, 26f);
                    Box(row, new Color(0.08f, 0.10f, 0.14f, 0.95f));
                    Frame(row, new Color(0.17f, 0.20f, 0.26f, 1f));
                    Box(new Rect(row.x + 5f, row.y + 5f, 8f, 16f), RuneUtil.RarityColorOf(st.RarityIndex));
                    Label(new Rect(row.x + 20f, row.y, row.width - 84f, row.height), RuneUtil.StoneLine(st), 11,
                        canEquip ? ColText : new Color(0.50f, 0.53f, 0.58f, 1f));
                    string act = canEquip ? "镶嵌" : "已满";
                    if (Button(new Rect(row.x + row.width - 60f, row.y + 2f, 54f, 22f), act, canEquip, 11, new Color(0.24f, 0.34f, 0.25f, 1f)))
                    {
                        string nm = RuneUtil.StoneName(st);
                        if (gm.TogglePrepStone(idx)) _prepHint = "已镶嵌：" + nm;
                        else _prepHint = "槽位已满：先卸下一颗已镶嵌符石，再镶嵌新的";
                        return;
                    }
                }
            }
        }

        private void DrawPrepPanel(float x, float y, float w, float h, string title, int chosen, int required, string hint)
        {
            Box(new Rect(x, y, w, h), new Color(0.07f, 0.09f, 0.13f, 0.94f));
            Frame(new Rect(x, y, w, h), new Color(0.18f, 0.22f, 0.29f, 1f));
            Box(new Rect(x, y, w, 4f), chosen >= required ? ColGold : new Color(0.36f, 0.42f, 0.52f, 1f));
            Label(new Rect(x + 16f, y + 8f, 260f, 26f), title + "  " + chosen + " / " + required, 19,
                chosen >= required ? ColGold : ColText);
            Label(new Rect(x + 16f, y + 36f, w - 32f, 20f), hint, 12, ColDim);
        }

        // ==================================================================
        // 主界面：闯关入口 + 三种挑战模式 + 设置（投掷瞄准方案等）
        // ==================================================================
        private void DrawMainMenu(GameManager gm, float vw, float vh)
        {
            MetaProgress meta = gm.Meta;
            DrawEmbers(vw, vh, 34, 0.85f);

            float cx = vw * 0.5f;
            if (Button(new Rect(vw - 576f, 22f, 134f, 34f), "军械升级", true, 14, new Color(0.36f, 0.28f, 0.20f, 1f)))
            {
                gm.OpenUpgradeScreen();
                return;
            }
            if (Button(new Rect(vw - 434f, 22f, 134f, 34f), "天 赋", true, 14, new Color(0.24f, 0.34f, 0.28f, 1f)))
            {
                gm.OpenTalentScreen();
                return;
            }
            if (Button(new Rect(vw - 292f, 22f, 134f, 34f), "符石仓库", true, 14, new Color(0.32f, 0.27f, 0.42f, 1f)))
            {
                _whCategory = -1;
                _whRarity = -1;
                _whSort = 0;
                _whPage = 0;
                _whSelected = null;
                _rareSelectMode = false;
                _rareSelected.Clear();
                gm.OpenRuneWarehouse();
                return;
            }
            if (Button(new Rect(vw - 150f, 22f, 126f, 34f), "图 鉴", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                gm.OpenCodex();
                return;
            }
            Box(new Rect(cx - 300f, 88f, 600f, 2f), new Color(0.94f, 0.77f, 0.54f, 0.35f));
            Label(new Rect(0f, 94f, vw, 80f), "余 烬 回 廊", 58, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 174f, vw, 24f), "EMBER CORRIDOR  ·  2D 像素横版平台射击", 14, ColDim, TextAnchor.MiddleCenter);
            Box(new Rect(cx - 220f, 206f, 440f, 2f), ColGold);

            // 主入口：闯关营地
            if (Button(new Rect(cx - 270f, 238f, 540f, 62f), "进入回廊营地 · 闯关模式（3 章 × 7 关）", true, 21))
            {
                gm.EnterHub();
                return;
            }
            Label(new Rect(cx - 270f, 304f, 540f, 20f), "选关、军械升级、天赋与符石整备，推进 21 关主线（通关后解锁二周目困难模式）", 12, ColDim, TextAnchor.MiddleCenter);

            // 三种挑战模式卡片
            float cardW = 176f, cardH = 152f, gap = 12f;
            float x0 = cx - (cardW * 3f + gap * 2f) * 0.5f;
            float cy = 342f;

            int recorded = 0;
            for (int i = 0; i < MetaProgress.LevelCount; i++) if (meta.GetBestRaceTime(i) > 0f) recorded++;
            string raceRec = recorded > 0 ? ("已留纪录 " + recorded + " / 21 关") : "21 关可选 · 暂无纪录";
            if (ChallengeCard(new Rect(x0, cy, cardW, cardH), "竞 速 通 关", "固定怪物配置", "追求最短通关时间", raceRec, ChapterAccent[0]))
            {
                gm.OpenRaceSelect();
                return;
            }

            string hsRec = meta.bestHighScore > 0 ? ("最高分 " + meta.bestHighScore) : "暂无纪录";
            if (ChallengeCard(new Rect(x0 + cardW + gap, cy, cardW, cardH), "高 分 挑 战", "限时 5 分钟", "尽可能多击杀得分", hsRec, ChapterAccent[1]))
            {
                gm.RequestHighScore();
                return;
            }

            string svRec = meta.bestSurvivalTime > 0f
                ? ("最久 " + meta.bestSurvivalTime.ToString("0.0") + " 秒")
                : "暂无纪录";
            if (ChallengeCard(new Rect(x0 + (cardW + gap) * 2f, cy, cardW, cardH), "生 存 模 式", "波次无限递增", "坚持尽可能久", svRec, ChapterAccent[2]))
            {
                gm.RequestSurvival();
                return;
            }

            // 设置条
            Box(new Rect(cx - 300f, 520f, 600f, 112f), new Color(0.07f, 0.09f, 0.13f, 0.92f));
            Frame(new Rect(cx - 300f, 520f, 600f, 112f), new Color(0.18f, 0.22f, 0.29f, 1f));
            Label(new Rect(cx - 286f, 528f, 200f, 20f), "设置", 13, ColDim);

            bool through = ThrowSolver.AimMode == ThrowAimMode.ThroughCursor;
            string aimText = through ? "投掷瞄准：抛物线穿过准星（当前默认）" : "投掷瞄准：经典落点（准星正下方平台）";
            if (Button(new Rect(cx - 286f, 552f, 368f, 42f), aimText, true, 14, new Color(0.27f, 0.34f, 0.44f, 1f)))
            {
                gm.ToggleAimMode();
            }
            Label(new Rect(cx - 286f, 598f, 368f, 22f),
                through ? "准星与落点同在抛物线上，落点随准星平滑移动（推荐）" : "初版方案：落点吸附在准星下方最近平台上",
                11, ColDim);

            if (!_confirmReset)
            {
                if (Button(new Rect(cx + 94f, 552f, 88f, 42f), "重置存档", true, 13, new Color(0.42f, 0.21f, 0.21f, 1f)))
                    _confirmReset = true;
            }
            else
            {
                if (Button(new Rect(cx + 94f, 552f, 88f, 42f), "确认重置", true, 13, new Color(0.72f, 0.25f, 0.24f, 1f)))
                {
                    _confirmReset = false;
                    gm.ResetSave();
                    gm.EnterMainMenu();
                    return;
                }
            }
            if (Button(new Rect(cx + 192f, 552f, 88f, 42f), "退出游戏", true, 13, new Color(0.28f, 0.31f, 0.38f, 1f)))
            {
                Application.Quit();
            }
            Label(new Rect(cx + 94f, 598f, 190f, 22f), "自动保存 · 含备份", 11, ColDim);

            // 读档恢复提示（存档损坏已从备份恢复 / 旧版存档已迁移 / 存档与备份均损坏）
            if (!string.IsNullOrEmpty(SaveSystem.LastLoadNotice))
            {
                Label(new Rect(cx - 286f, 622f, 660f, 22f), SaveSystem.LastLoadNotice, 12,
                    new Color(1f, 0.72f, 0.42f, 1f), TextAnchor.MiddleLeft);
            }

            Label(new Rect(0f, 668f, vw, 26f),
                "A / D 移动 · 空格 跳跃 · 右键 冲刺 · 左键 攻击 · 1-3 选当前栏位 · Q 切换武器 / 法术 · R 装填",
                13, new Color(0.50f, 0.56f, 0.66f, 1f), TextAnchor.MiddleCenter);
        }

        private bool ChallengeCard(Rect r, string title, string d1, string d2, string record, Color accent)
        {
            bool hover = r.Contains(_mouse);
            Box(r, hover ? new Color(0.12f, 0.15f, 0.21f, 0.98f) : new Color(0.08f, 0.10f, 0.14f, 0.95f));
            Frame(r, hover ? ColGoldLight : new Color(0.22f, 0.26f, 0.33f, 1f));
            Box(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, 4f), accent);

            Label(new Rect(r.x, r.y + 16f, r.width, 28f), title, 21, hover ? ColGoldLight : ColText, TextAnchor.MiddleCenter);
            Label(new Rect(r.x + 8f, r.y + 54f, r.width - 16f, 18f), d1, 12, ColDim, TextAnchor.MiddleCenter);
            Label(new Rect(r.x + 8f, r.y + 72f, r.width - 16f, 18f), d2, 12, ColDim, TextAnchor.MiddleCenter);
            Box(new Rect(r.x + 24f, r.y + 98f, r.width - 48f, 1f), new Color(0.24f, 0.28f, 0.35f, 1f));
            Label(new Rect(r.x + 8f, r.y + 106f, r.width - 16f, 20f), record, 13, ColGoldLight, TextAnchor.MiddleCenter);
            Label(new Rect(r.x + 8f, r.y + 128f, r.width - 16f, 18f), "点击进入 →", 11, hover ? ColGoldLight : ColDim, TextAnchor.MiddleCenter);
            return InvisibleButton(r);
        }

        // ==================================================================
        // 图鉴：枪械 / 法术 / 怪物 / 首领 / 符石
        // ==================================================================
        private int _codexTab;
        private int _codexSel;
        private int _codexPage;

        private void DrawCodex(GameManager gm, float vw, float vh)
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                gm.EnterMainMenu();
                return;
            }
            DrawEmbers(vw, vh, 26, 0.65f);

            // 顶部栏
            Box(new Rect(0f, 0f, vw, 84f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 82f, vw, 2f), ColGold);
            if (Button(new Rect(24f, 24f, 120f, 34f), "← 主菜单", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                gm.EnterMainMenu();
                return;
            }
            Label(new Rect(0f, 8f, vw, 44f), "余 烬 图 鉴", 32, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 50f, vw, 22f), "枪械 · 法术 · 怪物 · 首领 · 符石 全资料", 12, ColDim, TextAnchor.MiddleCenter);

            // 分类标签（符石 14 种，列表分页显示）
            string[] tabNames = { "枪 械", "法 术", "怪 物", "首 领", "符 石" };
            CodexEntry[][] tabs = { CodexDatabase.Weapons, CodexDatabase.Spells, CodexDatabase.Monsters, CodexDatabase.Bosses, CodexDatabase.Runes };
            float tabW = 124f, tabH = 38f, tabGap = 8f;
            float tabsW = tabNames.Length * tabW + (tabNames.Length - 1) * tabGap;
            float tabX = vw * 0.5f - tabsW * 0.5f;
            const float tabY = 96f;
            for (int i = 0; i < tabNames.Length; i++)
            {
                bool active = _codexTab == i;
                Color fill = active ? ColGold : new Color(0.16f, 0.20f, 0.27f, 1f);
                if (Button(new Rect(tabX + i * (tabW + tabGap), tabY, tabW, tabH), tabNames[i] + "  " + tabs[i].Length, true, 15, fill))
                {
                    if (_codexTab != i) { _codexTab = i; _codexSel = 0; _codexPage = 0; }
                }
            }
            if (_codexTab < 0 || _codexTab >= tabs.Length) { _codexTab = 0; _codexSel = 0; _codexPage = 0; }
            CodexEntry[] entries = tabs[_codexTab];
            if (_codexSel < 0) _codexSel = 0;
            if (_codexSel >= entries.Length) _codexSel = entries.Length - 1;

            float layoutW = Mathf.Min(1020f, vw - 56f);
            float leftX = (vw - layoutW) * 0.5f;
            const float top = 148f;
            const float bottom = 676f;
            float listW = layoutW < 700f ? 186f : 236f;
            float listH = bottom - top;

            // 左列：条目列表（每页 7 条；符石 14 种分 2 页）
            Box(new Rect(leftX, top, listW, listH), new Color(0.07f, 0.09f, 0.13f, 0.92f));
            Frame(new Rect(leftX, top, listW, listH), new Color(0.18f, 0.22f, 0.29f, 1f));
            const int codexPageSize = 7;
            const float rowH = 56f;
            int codexPageCount = Mathf.Max(1, Mathf.CeilToInt(entries.Length / (float)codexPageSize));
            if (_codexPage >= codexPageCount) _codexPage = codexPageCount - 1;
            if (_codexPage < 0) _codexPage = 0;
            int codexStart = _codexPage * codexPageSize;
            for (int k = 0; k < codexPageSize; k++)
            {
                int i = codexStart + k;
                if (i >= entries.Length) break;
                Rect r = new Rect(leftX + 10f, top + 12f + k * (rowH + 8f), listW - 20f, rowH);
                bool sel = i == _codexSel;
                bool hover = r.Contains(_mouse);
                Box(r, sel ? new Color(0.20f, 0.17f, 0.11f, 0.98f)
                           : (hover ? new Color(0.13f, 0.16f, 0.22f, 0.98f) : new Color(0.09f, 0.11f, 0.16f, 0.96f)));
                Frame(r, sel ? ColGold : new Color(0.20f, 0.24f, 0.31f, 1f));
                if (sel) Box(new Rect(r.x, r.y, 4f, r.height), ColGold);
                Label(new Rect(r.x + 14f, r.y + 5f, r.width - 22f, 26f), entries[i].name, 18, sel ? ColGoldLight : ColText);
                Label(new Rect(r.x + 14f, r.y + 31f, r.width - 22f, 18f), entries[i].tag, 11, sel ? ColGold : ColDim);
                if (InvisibleButton(r)) _codexSel = i;
            }
            if (codexPageCount > 1)
            {
                float py = top + listH - 36f;
                if (Button(new Rect(leftX + 10f, py, 30f, 26f), "◀", _codexPage > 0, 12, new Color(0.22f, 0.26f, 0.34f, 1f)))
                {
                    _codexPage--;
                    _codexSel = _codexPage * codexPageSize;
                }
                Label(new Rect(leftX + 44f, py, listW - 88f, 26f), "第 " + (_codexPage + 1) + " / " + codexPageCount + " 页", 11, ColDim, TextAnchor.MiddleCenter);
                if (Button(new Rect(leftX + listW - 40f, py, 30f, 26f), "▶", _codexPage < codexPageCount - 1, 12, new Color(0.22f, 0.26f, 0.34f, 1f)))
                {
                    _codexPage++;
                    _codexSel = _codexPage * codexPageSize;
                }
            }

            // 右列：详情
            float dx = leftX + listW + 12f;
            float dw = layoutW - listW - 12f;
            Box(new Rect(dx, top, dw, listH), new Color(0.08f, 0.10f, 0.14f, 0.95f));
            Frame(new Rect(dx, top, dw, listH), new Color(0.18f, 0.22f, 0.29f, 1f));
            CodexEntry e = entries[_codexSel];
            Color codexAccent = _codexTab == 3 ? new Color(0.92f, 0.42f, 0.36f, 1f)
                              : _codexTab == 4 ? new Color(0.94f, 0.77f, 0.54f, 1f)
                              : ChapterAccent[_codexTab % ChapterAccent.Length];
            Box(new Rect(dx, top, dw, 4f), codexAccent);
            Label(new Rect(dx + 24f, top + 16f, dw - 48f, 36f), e.name, 28, ColGoldLight);
            Label(new Rect(dx + 24f, top + 52f, dw - 48f, 20f), e.tag, 13, ColBlue);

            float ix = dx + 24f;
            float iw = dw - 48f;
            float y = top + 82f;
            y += LabelWrapped(ix, y, iw, e.summary, 13, ColText, 6f);

            Box(new Rect(ix, y, iw, 1f), new Color(0.22f, 0.26f, 0.33f, 1f));
            y += 10f;
            Label(new Rect(ix, y, 360f, 20f),
                _codexTab == 4 ? "各稀有度数值（中间值 · ±10% 波动范围）" : "基础数值", 13, ColGold);
            y += 24f;
            if (e.stats != null)
            {
                for (int i = 0; i < e.stats.Length && y < bottom - 30f; i++)
                    y += LabelWrapped(ix, y, iw, e.stats[i], 13, ColText, 5f);
            }

            if (e.moves != null && e.moves.Length > 0 && y < bottom - 70f)
            {
                y += 4f;
                Box(new Rect(ix, y, iw, 1f), new Color(0.22f, 0.26f, 0.33f, 1f));
                y += 10f;
                Label(new Rect(ix, y, 360f, 20f),
                    _codexTab == 4 ? "套装效果（紫及以上同类 2 / 4 / 6 件）" : "招式与机制", 13, ColGold);
                y += 24f;
                for (int i = 0; i < e.moves.Length && y < bottom - 24f; i++)
                    y += LabelWrapped(ix, y, iw, e.moves[i], 12, ColText, 5f);
            }

            Label(new Rect(0f, 688f, vw, 22f), "点击左侧条目查看详情 · 按 Esc 或「← 主菜单」返回", 12,
                new Color(0.50f, 0.56f, 0.66f, 1f), TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 竞速选关：3×7 关卡网格（每关显示最佳用时）
        // ==================================================================
        private void DrawRaceSelect(GameManager gm, float vw, float vh)
        {
            MetaProgress meta = gm.Meta;
            DrawEmbers(vw, vh, 26, 0.65f);

            Box(new Rect(0f, 0f, vw, 88f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 86f, vw, 2f), ColGold);
            if (Button(new Rect(24f, 26f, 112f, 34f), "← 主菜单", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                gm.EnterMainMenu();
                return;
            }
            Label(new Rect(0f, 8f, vw, 46f), "竞 速 通 关", 32, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 52f, vw, 24f), "固定怪物配置与地形 · 选择关卡挑战最短通关时间", 13, ColDim, TextAnchor.MiddleCenter);

            float gridW = Mathf.Min(980f, vw - 80f);
            float leftX = (vw - gridW) * 0.5f;
            const float rowTop = 122f;
            const float rowH = 160f;
            const float chapBarH = 28f;
            const float cardGap = 8f;
            float cardW = (gridW - cardGap * 6f) / 7f;
            const float cardH = 106f;
            Vector2 mouse = _mouse;

            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                float ry = rowTop + ch * rowH;
                Color accent = ChapterAccent[ch];
                Box(new Rect(leftX, ry, gridW, chapBarH), new Color(0.10f, 0.12f, 0.17f, 0.96f));
                Box(new Rect(leftX, ry, 4f, chapBarH), accent);
                Label(new Rect(leftX + 14f, ry, gridW * 0.55f, chapBarH), LevelDatabase.ChapterTitles[ch], 15, ColText);
                Label(new Rect(leftX, ry, gridW - 12f, chapBarH),
                    LevelDatabase.ChapterEnvs[ch].name + " · " + LevelDatabase.ChapterThemes[ch] + " · 首领 " + LevelDatabase.BossNames[ch],
                    11, ColDim, TextAnchor.MiddleRight);

                for (int st = 0; st < LevelDatabase.StagesPerChapter; st++)
                {
                    int idx = ch * LevelDatabase.StagesPerChapter + st;
                    if (idx >= LevelDatabase.Levels.Length) break;
                    LevelDef def = LevelDatabase.Levels[idx];
                    float best = meta.GetBestRaceTime(idx);
                    Rect r = new Rect(leftX + st * (cardW + cardGap), ry + chapBarH + 6f, cardW, cardH);
                    bool hover = r.Contains(mouse);

                    Box(r, hover ? new Color(0.16f, 0.20f, 0.27f, 0.99f) : new Color(0.09f, 0.11f, 0.16f, 0.96f));
                    Color cardAccent = def.IsBossStage ? new Color(0.92f, 0.42f, 0.36f, 1f)
                                      : def.type == LevelType.Defend ? ColBlue : accent;
                    Frame(r, hover ? ColGoldLight : new Color(0.20f, 0.24f, 0.31f, 1f));
                    Box(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, 3f), cardAccent);

                    Label(new Rect(r.x, r.y + 10f, r.width, 24f), def.Code, 19, hover ? ColGoldLight : ColText, TextAnchor.MiddleCenter);
                    string typeTxt = def.IsBossStage ? "首领战" : (def.type == LevelType.Defend ? "守满计时" : "到达终点");
                    Label(new Rect(r.x, r.y + 36f, r.width, 18f), typeTxt, 11, cardAccent, TextAnchor.MiddleCenter);
                    string bestTxt = best > 0f ? ("最佳 " + best.ToString("0.00") + "s") : "暂无纪录";
                    Label(new Rect(r.x, r.y + 64f, r.width, 20f), bestTxt, 12, best > 0f ? ColGoldLight : ColDim, TextAnchor.MiddleCenter);

                    if (InvisibleButton(r))
                    {
                        gm.RequestRace(idx);
                        return;
                    }
                }
            }

            Label(new Rect(0f, 642f, vw, 24f), "竞速中不产生掉落物 · 每关独立记录最佳用时，通关后结算", 13, ColDim, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 676f, vw, 22f), "点击任意关卡开始竞速 · 当前投掷瞄准：" +
                (ThrowSolver.AimMode == ThrowAimMode.ThroughCursor ? "抛物线穿准星" : "经典落点"), 11,
                new Color(0.45f, 0.51f, 0.60f, 1f), TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 营地：3×7 选关 + 局外强化
        // ==================================================================
        private int _hubFocusLevel = 0;

        private static readonly Color[] ChapterAccent =
        {
            new Color(0.86f, 0.68f, 0.46f, 1f),
            new Color(0.92f, 0.50f, 0.26f, 1f),
            new Color(0.68f, 0.52f, 0.90f, 1f)
        };

        private void DrawHub(GameManager gm, float vw, float vh)
        {
            MetaProgress meta = gm.Meta;
            DrawEmbers(vw, vh, 26, 0.65f);

            // ---------------- 顶部标题带 ----------------
            Box(new Rect(0f, 0f, vw, 88f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 86f, vw, 2f), ColGold);
            Label(new Rect(0f, 6f, vw, 46f), "余 烬 回 廊", 34, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 52f, vw, 24f), "回廊营地 · 选择关卡与局外整备", 14, ColDim, TextAnchor.MiddleCenter);

            // 左上角返回主界面
            if (Button(new Rect(24f, 26f, 104f, 34f), "← 主菜单", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                gm.EnterMainMenu();
                return;
            }

            // 右上角：二周目困难模式开关（通关全部 21 关后解锁）
            if (meta.HardModeUnlocked)
            {
                bool on = meta.HardModeActive;
                if (Button(new Rect(vw - 374f, 26f, 210f, 34f), on ? "二周目 · 困难模式：开" : "二周目 · 困难模式：关", true, 14,
                    on ? new Color(0.62f, 0.28f, 0.22f, 1f) : new Color(0.24f, 0.28f, 0.36f, 1f)))
                {
                    gm.ToggleHardMode();
                    return;
                }
            }
            else
            {
                Button(new Rect(vw - 374f, 26f, 210f, 34f), "二周目 · 困难（通关 21 关解锁）", false, 12);
            }

            // 右上角重置存档（两次确认）
            if (!_confirmReset)
            {
                if (Button(new Rect(vw - 148f, 26f, 116f, 34f), "重置存档", true, 14, new Color(0.42f, 0.21f, 0.21f, 1f)))
                    _confirmReset = true;
            }
            else
            {
                if (Button(new Rect(vw - 200f, 26f, 168f, 34f), "再点一次确认重置", true, 14, new Color(0.72f, 0.25f, 0.24f, 1f)))
                {
                    _confirmReset = false;
                    gm.ResetSave();
                    return;
                }
            }

            // ---------------- 布局 ----------------
            float margin = 36f;
            float rightW = 446f;
            float rightX = vw - margin - rightW;
            float leftX = margin;
            float leftW = rightX - 22f - leftX;
            if (leftW < 520f) leftW = 520f;   // 极窄画布的兜底

            // ---------------- 左列：3 章 × 7 关选关网格 ----------------
            const float rowTop = 100f;
            const float rowH = 150f;
            const float chapBarH = 28f;
            const float cardGap = 8f;
            float cardW = (leftW - cardGap * 6f) / 7f;
            const float cardH = 98f;

            Label(new Rect(leftX, rowTop - 30f, leftW, 26f), "选择关卡 · 3 章 × 7 关", 18, ColText);
            Label(new Rect(leftX, rowTop - 30f, leftW - 4f, 26f),
                meta.HardModeActive
                    ? "二周目困难模式：敌人数量 ×1.4 · 血量 ×1.5 · 掉落 ×2"
                    : "全部解锁 · 可自由选择任意关卡体验",
                12, meta.HardModeActive ? new Color(1f, 0.62f, 0.46f, 1f) : ColDim, TextAnchor.MiddleRight);

            Vector2 mouse = _mouse;
            int hovered = -1;

            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                float ry = rowTop + ch * rowH;
                Color accent = ChapterAccent[ch];

                // 章节标题条
                Box(new Rect(leftX, ry, leftW, chapBarH), new Color(0.10f, 0.12f, 0.17f, 0.96f));
                Box(new Rect(leftX, ry, 4f, chapBarH), accent);
                Label(new Rect(leftX + 14f, ry, leftW * 0.55f, chapBarH),
                    LevelDatabase.ChapterTitles[ch], 15, ColText);
                Label(new Rect(leftX, ry, leftW - 12f, chapBarH),
                    LevelDatabase.ChapterEnvs[ch].name + " · " + LevelDatabase.ChapterThemes[ch] + " · 首领 " + LevelDatabase.BossNames[ch],
                    11, ColDim, TextAnchor.MiddleRight);

                // 7 个关卡按钮
                for (int st = 0; st < LevelDatabase.StagesPerChapter; st++)
                {
                    int idx = ch * LevelDatabase.StagesPerChapter + st;
                    if (idx >= LevelDatabase.Levels.Length) break;
                    LevelDef def = LevelDatabase.Levels[idx];
                    bool cleared = meta.IsCleared(idx);
                    bool unlocked = meta.IsUnlocked(idx);

                    Rect r = new Rect(leftX + st * (cardW + cardGap), ry + chapBarH + 6f, cardW, cardH);
                    bool hover = unlocked && r.Contains(mouse);
                    if (hover)
                    {
                        hovered = idx;
                        _hubFocusLevel = idx;
                    }

                    Color bg = cleared ? new Color(0.09f, 0.15f, 0.15f, 0.96f) : new Color(0.09f, 0.11f, 0.16f, 0.96f);
                    if (hover) bg = cleared ? new Color(0.14f, 0.23f, 0.22f, 0.99f) : new Color(0.16f, 0.20f, 0.27f, 0.99f);
                    if (!unlocked) bg = new Color(0.07f, 0.08f, 0.11f, 0.9f);
                    Box(r, bg);

                    Color cardAccent = !unlocked ? new Color(0.30f, 0.33f, 0.38f, 1f)
                                     : cleared ? ColGreen
                                     : def.IsBossStage ? new Color(0.92f, 0.42f, 0.36f, 1f)
                                     : def.type == LevelType.Defend ? ColBlue
                                     : accent;
                    Frame(r, hover ? ColGoldLight : (def.IsBossStage ? new Color(0.48f, 0.28f, 0.26f, 0.9f) : new Color(0.20f, 0.24f, 0.31f, 1f)));
                    Box(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, 3f), cardAccent);

                    // 关卡代号（1-1 … 3-7）
                    Label(new Rect(r.x, r.y + 10f, r.width, 24f), def.Code, 19,
                        !unlocked ? new Color(0.45f, 0.49f, 0.55f, 1f) : (hover ? ColGoldLight : ColText), TextAnchor.MiddleCenter);

                    // 类型
                    string typeTxt = def.IsBossStage ? "首领战" : (def.type == LevelType.Defend ? "防守" : "推进");
                    Label(new Rect(r.x, r.y + 36f, r.width, 18f), typeTxt, 12,
                        !unlocked ? ColDim : cardAccent, TextAnchor.MiddleCenter);

                    // 底部状态
                    string status = !unlocked ? "未解锁" : (cleared ? "✔ 已通关" : "未通关");
                    Color statusCol = !unlocked ? new Color(0.42f, 0.46f, 0.52f, 1f) : (cleared ? ColGreen : ColDim);
                    Label(new Rect(r.x, r.y + 62f, r.width, 18f), status, 11, statusCol, TextAnchor.MiddleCenter);

                    if (unlocked && InvisibleButton(r))
                    {
                        gm.RequestLevel(idx);
                        return;
                    }
                }
            }

            // 选中 / 悬停关卡详情条
            float detailY = rowTop + LevelDatabase.ChapterCount * rowH + 4f;
            if (detailY + 68f > 666f) detailY = 666f - 68f;
            Box(new Rect(leftX, detailY, leftW, 68f), ColPanel);
            Frame(new Rect(leftX, detailY, leftW, 68f), new Color(0.18f, 0.22f, 0.29f, 1f));
            int focus = Mathf.Clamp(_hubFocusLevel, 0, LevelDatabase.Levels.Length - 1);
            LevelDef fd = LevelDatabase.Levels[focus];
            Box(new Rect(leftX, detailY, 4f, 68f), ChapterAccent[fd.chapter]);
            Label(new Rect(leftX + 16f, detailY + 6f, 220f, 24f), fd.Code + "  ·  " + fd.typeLabel, 16, ColGoldLight);
            Label(new Rect(leftX + 16f, detailY + 6f, leftW - 30f, 24f), fd.name, 13, ColText, TextAnchor.MiddleRight);
            Label(new Rect(leftX + 16f, detailY + 30f, leftW - 30f, 18f), fd.description, 12, ColDim);
            string detailLoot = "主产出：" + fd.lootDesc;
            if (fd.IsBossStage) detailLoot += "    ·    首领：" + LevelDatabase.BossNames[fd.chapter];
            else if (fd.type == LevelType.Defend) detailLoot += "    ·    守 " + Mathf.RoundToInt(fd.defendDuration) + " 秒";
            else detailLoot += "    ·    敌人 " + fd.spawns.Count + " 只";
            Label(new Rect(leftX + 16f, detailY + 48f, leftW - 30f, 16f), detailLoot, 11, ColGold);
            if (hovered < 0) hovered = -1;

            // ---------------- 右列：局外整备 ----------------
            // 1) 货币 + 军械升级 / 天赋树入口
            float p1 = rowTop;
            Box(new Rect(rightX, p1, rightW, 132f), ColPanel);
            Frame(new Rect(rightX, p1, rightW, 132f), new Color(0.18f, 0.22f, 0.29f, 1f));
            Label(new Rect(rightX + 20f, p1 + 8f, 100f, 16f), "强化石", 11, ColDim);
            Label(new Rect(rightX + 20f, p1 + 24f, 100f, 28f), meta.materials.ToString(), 20, ColGold);
            Label(new Rect(rightX + 128f, p1 + 8f, 100f, 16f), "武器碎片", 11, ColDim);
            Label(new Rect(rightX + 128f, p1 + 24f, 100f, 28f), meta.weaponShards.ToString(), 20, new Color(0.98f, 0.62f, 0.42f, 1f));
            Label(new Rect(rightX + 236f, p1 + 8f, 100f, 16f), "法术碎片", 11, ColDim);
            Label(new Rect(rightX + 236f, p1 + 24f, 100f, 28f), meta.spellShards.ToString(), 20, new Color(0.52f, 0.80f, 1f, 1f));
            Label(new Rect(rightX + 344f, p1 + 8f, 100f, 16f), "天赋点", 11, ColDim);
            Label(new Rect(rightX + 344f, p1 + 24f, 100f, 28f), meta.talentPoints.ToString(), 20, ColGreen);

            float halfBtnW = (rightW - 50f) * 0.5f;
            if (Button(new Rect(rightX + 20f, p1 + 76f, halfBtnW, 38f), "军械升级（武器 / 法术）", true, 14, new Color(0.46f, 0.32f, 0.20f, 1f)))
            {
                gm.OpenUpgradeScreen();
                return;
            }
            if (Button(new Rect(rightX + 30f + halfBtnW, p1 + 76f, halfBtnW, 38f), "天 赋 树", true, 14, new Color(0.24f, 0.40f, 0.30f, 1f)))
            {
                gm.OpenTalentScreen();
                return;
            }

            // 2) 符石说明（符石镶嵌已移至战前准备界面；仓库在主界面）
            float p2 = p1 + 144f;
            const float runeInfoH = 236f;
            Box(new Rect(rightX, p2, rightW, runeInfoH), ColPanel);
            Frame(new Rect(rightX, p2, rightW, runeInfoH), new Color(0.18f, 0.22f, 0.29f, 1f));
            int slots = meta.UnlockedSlotCount;
            Label(new Rect(rightX + 20f, p2 + 8f, 250f, 24f), "符石  已镶嵌 " + meta.EquippedCount + " / " + slots, 17, ColText);
            Label(new Rect(rightX + 250f, p2 + 10f, rightW - 270f, 22f), "已解锁 " + slots + " / 6 槽", 12, ColDim, TextAnchor.MiddleRight);

            int[] setCounts = RuneDatabase.CountEquippedPurplePlusByCategory(meta);
            for (int c = 0; c < RuneDatabase.CategoryCount; c++)
            {
                int cnt = setCounts[c];
                int tier = cnt >= 6 ? 6 : (cnt >= 4 ? 4 : (cnt >= 2 ? 2 : 0));
                string line = tier > 0
                    ? "● " + RuneDatabase.SetNames[c] + "  " + cnt + " 件 → " + tier + " 件套生效"
                    : "○ " + RuneDatabase.SetNames[c] + "  " + cnt + " / 6 件（紫+ 同类 2 件起）";
                Label(new Rect(rightX + 20f, p2 + 42f + c * 22f, rightW - 40f, 20f), line, 12,
                    tier > 0 ? ColGoldLight : ColDim);
            }
            Box(new Rect(rightX + 20f, p2 + 116f, rightW - 40f, 1f), new Color(0.22f, 0.26f, 0.33f, 1f));
            Label(new Rect(rightX + 20f, p2 + 126f, rightW - 40f, 20f), "· 镶嵌 / 卸下：进入关卡前的「战前准备」界面", 12, ColGoldLight);
            Label(new Rect(rightX + 20f, p2 + 150f, rightW - 40f, 20f), "· 查看 / 分解：主界面右上角「符石仓库」", 12, ColGoldLight);
            Label(new Rect(rightX + 20f, p2 + 174f, rightW - 40f, 20f), "· 紫+ 同类 2/4/6 件触发攻击 / 生存 / 功能套装", 12, ColDim);
            Label(new Rect(rightX + 20f, p2 + 198f, rightW - 40f, 20f), "· 通关掉落：普通关 4 颗 / Boss 关 8 颗（受掉落倍率影响）", 12, ColDim);

            // 3) 提示
            float p3 = p2 + runeInfoH + 12f;
            Box(new Rect(rightX, p3, rightW, 64f), new Color(0.07f, 0.09f, 0.12f, 0.88f));
            Frame(new Rect(rightX, p3, rightW, 64f), new Color(0.16f, 0.20f, 0.26f, 1f));
            Label(new Rect(rightX + 14f, p3 + 6f, rightW - 28f, 18f), "· 3 章 × 7 关全部开放，点击任意关卡即可进入体验", 11, ColDim);
            Label(new Rect(rightX + 14f, p3 + 24f, rightW - 28f, 18f), "· 军械升级：用武器 / 法术碎片 + 强化石解锁并强化每种武器与法术", 11, ColDim);
            Label(new Rect(rightX + 14f, p3 + 42f, rightW - 28f, 18f), "· 天赋树：提升武器栏位（满级 3+3）、符石槽位（满级 6 槽）、最大血量（满级 300）与掉落数量（满级翻倍）", 11, ColDim);

            // 底部操作提示
            Label(new Rect(0f, 684f, vw, 26f),
                "A / D 移动 · 空格 跳跃 · 右键 冲刺 · 左键 攻击 · 1-3 选当前栏位 · Q 切换武器 / 法术 · R 装填",
                13, new Color(0.50f, 0.56f, 0.66f, 1f), TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 军械升级：解锁 / 升级每一把武器与每一个法术（武器碎片 / 法术碎片 + 强化石）
        // ==================================================================
        private void DrawUpgradeScreen(GameManager gm, float vw, float vh)
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                gm.EnterHub();
                return;
            }
            MetaProgress meta = gm.Meta;
            DrawEmbers(vw, vh, 24, 0.6f);

            Box(new Rect(0f, 0f, vw, 86f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 84f, vw, 2f), ColGold);
            if (Button(new Rect(24f, 24f, 140f, 34f), "← 返回营地", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                gm.EnterHub();
                return;
            }
            Label(new Rect(0f, 6f, vw, 44f), "军 械 升 级", 32, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 50f, vw, 24f), "每种武器与法术单独计算解锁与升级进度 · 局内掉落碎片与强化石 · 满级 Lv10 解锁满级被动", 12, ColDim, TextAnchor.MiddleCenter);

            // 货币栏
            float barW = 560f;
            float barX = vw * 0.5f - barW * 0.5f;
            Box(new Rect(barX, 94f, barW, 40f), ColPanel);
            Frame(new Rect(barX, 94f, barW, 40f), new Color(0.18f, 0.22f, 0.29f, 1f));
            Label(new Rect(barX + 16f, 94f, 170f, 40f), "强化石  " + meta.materials, 15, ColGold);
            Label(new Rect(barX + 196f, 94f, 190f, 40f), "武器碎片  " + meta.weaponShards, 15, new Color(0.98f, 0.62f, 0.42f, 1f));
            Label(new Rect(barX + 390f, 94f, 170f, 40f), "法术碎片  " + meta.spellShards, 15, new Color(0.52f, 0.80f, 1f, 1f));

            float layoutW = Mathf.Min(1120f, vw - 48f);
            float leftX = (vw - layoutW) * 0.5f;
            float colGap = 18f;
            float colW = (layoutW - colGap) * 0.5f;
            float top = 144f;
            float panelH = 540f;

            // ---------- 左：武器（5 把） ----------
            Box(new Rect(leftX, top, colW, panelH), new Color(0.07f, 0.09f, 0.13f, 0.94f));
            Frame(new Rect(leftX, top, colW, panelH), new Color(0.18f, 0.22f, 0.29f, 1f));
            Box(new Rect(leftX, top, colW, 4f), new Color(0.86f, 0.52f, 0.30f, 1f));
            Label(new Rect(leftX + 16f, top + 8f, colW - 32f, 26f),
                "武器  " + meta.UnlockedWeaponCount + " / " + WeaponDatabase.Guns.Length + " 已解锁", 18, ColGoldLight);
            for (int i = 0; i < WeaponDatabase.Guns.Length; i++)
            {
                WeaponDef def = WeaponDatabase.Guns[i];
                bool unlocked = meta.IsWeaponUnlocked(i);
                int lv = meta.WeaponLevel(i);
                bool maxed = meta.IsWeaponMaxed(i);
                Rect r = new Rect(leftX + 14f, top + 44f + i * 98f, colW - 28f, 90f);
                Box(r, unlocked ? new Color(0.09f, 0.11f, 0.16f, 0.96f) : new Color(0.06f, 0.07f, 0.10f, 0.94f));
                Frame(r, unlocked ? new Color(0.22f, 0.26f, 0.33f, 1f) : new Color(0.15f, 0.17f, 0.22f, 1f));
                Label(new Rect(r.x + 14f, r.y + 6f, 190f, 24f), def.displayName, 18,
                    unlocked ? ColText : new Color(0.52f, 0.56f, 0.62f, 1f));
                Label(new Rect(r.x + 150f, r.y + 8f, 130f, 20f),
                    unlocked ? "Lv " + lv + " / " + MetaProgress.MaxWeaponLv : "未解锁", 13,
                    unlocked ? ColGold : new Color(0.72f, 0.52f, 0.40f, 1f));
                string line1;
                if (unlocked)
                    line1 = "伤害 ×" + meta.WeaponDamageMultiplier(i).ToString("0.00") + "（每级 +6%）"
                          + (maxed ? "  ·  满级被动已解锁" : "  ·  Lv10 解锁满级被动");
                else
                    line1 = "解锁需要 " + MetaProgress.UnlockShardCost + " 武器碎片 + " + MetaProgress.UnlockMaterialCost + " 强化石";
                Label(new Rect(r.x + 14f, r.y + 32f, r.width - 200f, 18f), line1, 11, ColDim);
                string line2 = unlocked && !maxed
                    ? "升级需要 " + MetaProgress.UpgradeShardCost(lv) + " 武器碎片 + " + MetaProgress.UpgradeMaterialCost(lv) + " 强化石"
                    : (maxed ? "已升满级" : "解锁后可在战前准备中选用");
                Label(new Rect(r.x + 14f, r.y + 52f, r.width - 200f, 18f), line2, 11, unlocked && !maxed ? ColGoldLight : ColDim);

                Rect btn = new Rect(r.x + r.width - 178f, r.y + 24f, 164f, 42f);
                if (!unlocked)
                {
                    if (Button(btn, "解 锁", meta.CanUnlockWeapon(i), 15, new Color(0.56f, 0.38f, 0.24f, 1f)))
                    {
                        gm.UnlockWeapon(i);
                        return;
                    }
                }
                else if (maxed)
                {
                    Button(btn, "已满级", false, 14);
                }
                else
                {
                    if (Button(btn, "升级 Lv" + (lv + 1), meta.CanUpgradeWeapon(i), 15, new Color(0.42f, 0.52f, 0.34f, 1f)))
                    {
                        gm.UpgradeWeapon(i);
                        return;
                    }
                }
            }

            // ---------- 右：法术（4 个） ----------
            float rx = leftX + colW + colGap;
            Box(new Rect(rx, top, colW, panelH), new Color(0.07f, 0.09f, 0.13f, 0.94f));
            Frame(new Rect(rx, top, colW, panelH), new Color(0.18f, 0.22f, 0.29f, 1f));
            Box(new Rect(rx, top, colW, 4f), new Color(0.36f, 0.58f, 0.86f, 1f));
            Label(new Rect(rx + 16f, top + 8f, colW - 32f, 26f),
                "法术  " + meta.UnlockedSpellCount + " / " + SpellDatabase.Spells.Length + " 已解锁", 18, ColBlue);
            for (int i = 0; i < SpellDatabase.Spells.Length; i++)
            {
                SpellDef def = SpellDatabase.Spells[i];
                bool unlocked = meta.IsSpellUnlocked(i);
                int lv = meta.SpellLevel(i);
                bool maxed = meta.IsSpellMaxed(i);
                Rect r = new Rect(rx + 14f, top + 44f + i * 98f, colW - 28f, 90f);
                Box(r, unlocked ? new Color(0.09f, 0.11f, 0.16f, 0.96f) : new Color(0.06f, 0.07f, 0.10f, 0.94f));
                Frame(r, unlocked ? new Color(0.22f, 0.26f, 0.33f, 1f) : new Color(0.15f, 0.17f, 0.22f, 1f));
                Label(new Rect(r.x + 14f, r.y + 6f, 190f, 24f), def.displayName, 18,
                    unlocked ? ColText : new Color(0.52f, 0.56f, 0.62f, 1f));
                Label(new Rect(r.x + 150f, r.y + 8f, 130f, 20f),
                    unlocked ? "Lv " + lv + " / " + MetaProgress.MaxWeaponLv : "未解锁", 13,
                    unlocked ? ColBlue : new Color(0.72f, 0.52f, 0.40f, 1f));
                string line1;
                if (unlocked)
                    line1 = "伤害 ×" + meta.SpellDamageMultiplier(i).ToString("0.00") + "（每级 +6%）"
                          + (maxed ? "  ·  满级被动已解锁" : "  ·  Lv10 解锁满级被动");
                else
                    line1 = "解锁需要 " + MetaProgress.UnlockShardCost + " 法术碎片 + " + MetaProgress.UnlockMaterialCost + " 强化石";
                Label(new Rect(r.x + 14f, r.y + 32f, r.width - 200f, 18f), line1, 11, ColDim);
                string line2 = unlocked && !maxed
                    ? "升级需要 " + MetaProgress.UpgradeShardCost(lv) + " 法术碎片 + " + MetaProgress.UpgradeMaterialCost(lv) + " 强化石"
                    : (maxed ? "已升满级" : "解锁后可在战前准备中选用");
                Label(new Rect(r.x + 14f, r.y + 52f, r.width - 200f, 18f), line2, 11, unlocked && !maxed ? ColBlue : ColDim);

                Rect btn = new Rect(r.x + r.width - 178f, r.y + 24f, 164f, 42f);
                if (!unlocked)
                {
                    if (Button(btn, "解 锁", meta.CanUnlockSpell(i), 15, new Color(0.32f, 0.46f, 0.64f, 1f)))
                    {
                        gm.UnlockSpell(i);
                        return;
                    }
                }
                else if (maxed)
                {
                    Button(btn, "已满级", false, 14);
                }
                else
                {
                    if (Button(btn, "升级 Lv" + (lv + 1), meta.CanUpgradeSpell(i), 15, new Color(0.34f, 0.50f, 0.62f, 1f)))
                    {
                        gm.UpgradeSpell(i);
                        return;
                    }
                }
            }
            Label(new Rect(leftX, top + panelH + 8f, layoutW, 20f),
                "武器 / 法术碎片来自关卡击杀与通关奖励；强化石来自击杀、Boss 与符石分解；通关一周目约可把一半武器与法术升满级",
                11, ColDim, TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 天赋树：武器栏位 / 符石槽位 / 最大血量 / 掉落数量
        // ==================================================================
        private void DrawTalentScreen(GameManager gm, float vw, float vh)
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                gm.EnterHub();
                return;
            }
            MetaProgress meta = gm.Meta;
            DrawEmbers(vw, vh, 24, 0.6f);

            Box(new Rect(0f, 0f, vw, 86f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 84f, vw, 2f), ColGold);
            if (Button(new Rect(24f, 24f, 140f, 34f), "← 返回营地", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                gm.EnterHub();
                return;
            }
            Label(new Rect(0f, 6f, vw, 44f), "天 赋 树", 32, ColGold, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 50f, vw, 24f), "通关获得天赋点：首领关每次 +2 · 困难模式任意关卡每次 +1（首领 +2）· 普通关仅首次 +1 · 可提升武器栏位、符石槽位、最大血量与掉落数量", 12, ColDim, TextAnchor.MiddleCenter);
            Label(new Rect(vw - 240f, 24f, 210f, 34f), "天赋点  " + meta.talentPoints, 18, ColGreen, TextAnchor.MiddleRight);

            TalentId[] ids = { TalentId.Loadout, TalentId.RuneSlot, TalentId.MaxHp, TalentId.DropRate };
            Color[] accents =
            {
                new Color(0.94f, 0.77f, 0.54f, 1f),
                new Color(0.62f, 0.56f, 0.90f, 1f),
                new Color(0.84f, 0.38f, 0.34f, 1f),
                new Color(0.56f, 0.80f, 0.56f, 1f)
            };
            string[] descs =
            {
                "武器与法术栏位上限 +1：从 2 武器 + 2 法术提升为 3 武器 + 3 法术。\n对局中 1 / 2 / 3 选择当前模式下的栏位，Q 切换武器 / 法术。",
                "符石槽位上限 +1：每级多镶嵌 1 颗强化符石（开局 3 槽 → 满级 6 槽）。\n在战前准备 / 符石仓库中镶嵌，满 6 槽可凑齐 6 件套。",
                "每级最大生命 +50：100 → 150 → 200 → 250 → 300。",
                "提高所有掉落数量：Lv1 为 ×1.5，Lv2 为 ×2（强化石、符石、武器 / 法术碎片均生效）。"
            };

            float gap = 16f;
            float cardW = Mathf.Min(336f, (vw - 48f - gap * 3f) / 4f);
            float cardH = 430f;
            float x0 = vw * 0.5f - (cardW * 4f + gap * 3f) * 0.5f;
            float y = 140f;
            for (int k = 0; k < ids.Length; k++)
            {
                TalentId id = ids[k];
                int lv = meta.TalentLevel(id);
                int maxLv = meta.TalentMaxLevel(id);
                int cost = meta.TalentNextCost(id);
                bool maxed = lv >= maxLv;
                Rect r = new Rect(x0 + k * (cardW + gap), y, cardW, cardH);
                Box(r, new Color(0.08f, 0.10f, 0.14f, 0.96f));
                Frame(r, new Color(0.20f, 0.24f, 0.31f, 1f));
                Box(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, 5f), accents[k]);

                Label(new Rect(r.x, r.y + 18f, r.width, 34f), MetaProgress.TalentName(id), 24, ColText, TextAnchor.MiddleCenter);
                string pips = "";
                for (int j = 0; j < maxLv; j++) pips += j < lv ? "● " : "○ ";
                Label(new Rect(r.x, r.y + 62f, r.width, 24f), "Lv " + lv + " / " + maxLv + "    " + pips, 15, accents[k], TextAnchor.MiddleCenter);

                float ty = r.y + 102f;
                ty += LabelWrapped(r.x + 18f, ty, r.width - 36f, descs[k], 13, ColText, 10f);
                Box(new Rect(r.x + 18f, r.y + 228f, r.width - 36f, 1f), new Color(0.22f, 0.26f, 0.33f, 1f));
                LabelWrapped(r.x + 18f, r.y + 242f, r.width - 36f, maxed ? "已达到满级" : "当前效果：" + meta.TalentEffectText(id), 13, ColGoldLight, 6f);

                if (maxed)
                {
                    Button(new Rect(r.x + 18f, r.yMax - 70f, r.width - 36f, 46f), "已 满 级", false, 16);
                }
                else
                {
                    string txt = "升级（" + cost + " 天赋点）";
                    Color btnCol = k == 0 ? new Color(0.66f, 0.54f, 0.34f, 1f)
                                 : (k == 1 ? new Color(0.42f, 0.38f, 0.62f, 1f)
                                 : (k == 2 ? new Color(0.56f, 0.30f, 0.28f, 1f) : new Color(0.32f, 0.50f, 0.34f, 1f)));
                    if (Button(new Rect(r.x + 18f, r.yMax - 70f, r.width - 36f, 46f), txt, meta.CanUpgradeTalent(id), 16, btnCol))
                    {
                        gm.UpgradeTalent(id);
                        return;
                    }
                    if (meta.talentPoints < cost)
                        Label(new Rect(r.x, r.yMax - 22f, r.width, 16f), "天赋点不足（还差 " + (cost - meta.talentPoints) + " 点）", 11, ColDim, TextAnchor.MiddleCenter);
                }
            }

            Label(new Rect(0f, 600f, vw, 22f),
                "一周目 21 关首次通关共 24 天赋点（普通关 +1 · 首领关 +2）；之后只有首领关与困难模式关卡可重复获得（普通关重复通关不再给点）。整棵天赋树共需 " + MetaProgress.TalentTreeTotalCost + " 点，一周目约可点满四成。",
                13, ColDim, TextAnchor.MiddleCenter);
            Label(new Rect(0f, 628f, vw, 22f),
                meta.HardModeUnlocked
                    ? "已解锁二周目困难模式：回营地在右上角开关（敌人数量 ×1.4 · 血量 ×1.5 · 掉落 ×2），继续通关可获得更多天赋点与碎片。"
                    : "通关全部 21 关后解锁二周目困难模式：怪物数量、血量与掉落数均会提高。",
                12, meta.HardModeUnlocked ? new Color(1f, 0.66f, 0.46f, 1f) : ColDim, TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 符石仓库（全屏展开）：按种类 / 稀有度筛选、排序、查看详情并直接镶嵌
        // ==================================================================
        private static string RuneCategoryName(RuneCategory c)
        {
            switch (c)
            {
                case RuneCategory.Attack: return "攻击";
                case RuneCategory.Survival: return "生存";
                case RuneCategory.Utility: return "功能";
                default: return "未知";
            }
        }

        private void CloseRuneWarehouse(GameManager gm, bool prepareContext)
        {
            _rareSelectMode = false;
            _rareSelected.Clear();
            _whSelected = null;
            if (prepareContext)
            {
                _prepWarehouseOpen = false;
                return;
            }
            gm.EnterMainMenu();
        }

        private void DrawRuneWarehouse(GameManager gm, float vw, float vh, bool prepareContext)
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                CloseRuneWarehouse(gm, prepareContext);
                return;
            }
            MetaProgress meta = gm.Meta;
            int slots = meta.UnlockedSlotCount;
            DrawEmbers(vw, vh, 24, 0.6f);

            // ---------- 顶部栏 ----------
            Box(new Rect(0f, 0f, vw, 76f), new Color(0.07f, 0.09f, 0.13f, 1f));
            Box(new Rect(0f, 0f, vw, 3f), new Color(0.94f, 0.77f, 0.54f, 0.45f));
            Box(new Rect(0f, 74f, vw, 2f), ColGold);
            if (Button(new Rect(24f, 21f, 148f, 34f), prepareContext ? "← 返回准备" : "← 返回主菜单", true, 14, new Color(0.24f, 0.28f, 0.36f, 1f)))
            {
                CloseRuneWarehouse(gm, prepareContext);
                return;
            }
            Label(new Rect(0f, 6f, vw, 40f), "符 石 仓 库", 30, ColGold, TextAnchor.MiddleCenter);
            string sub = "共 " + meta.stones.Count + " 颗 · 已镶嵌 " + meta.EquippedCount + " / " + slots + " 槽 · "
                       + (prepareContext
                            ? "点击符石查看详情并直接镶嵌 / 卸下；左下角可分解多余符石"
                            : "点击符石查看详情与套装效果；左下角可分解多余符石（镶嵌 / 卸下在战前准备界面进行）");
            Label(new Rect(0f, 46f, vw, 22f), sub, 12, ColDim, TextAnchor.MiddleCenter);

            float layoutW = Mathf.Min(1120f, vw - 56f);
            float leftX = (vw - layoutW) * 0.5f;

            // ---------- 筛选行 1：种类标签 + 排序 ----------
            string[] catNames = { "全部", "攻击", "生存", "功能" };
            float catX = leftX;
            for (int i = 0; i < catNames.Length; i++)
            {
                int cat = i - 1;   // -1 全部，0..2 对应 RuneCategory（攻击 / 生存 / 功能）
                bool active = _whCategory == cat;
                if (Button(new Rect(catX, 86f, 78f, 30f), catNames[i], true, 14,
                    active ? ColGold : new Color(0.16f, 0.20f, 0.27f, 1f)))
                {
                    // 点击选中该种类；再次点击已选中的种类取消（回到全部）；种类与稀有度互不影响、可同时生效
                    int nextCat = RuneDatabase.ToggleFilter(_whCategory, cat);
                    if (nextCat != _whCategory)
                    {
                        _whCategory = nextCat;
                        _whPage = 0;
                        _whSelected = null;
                    }
                }
                catX += 86f;
            }

            string[] sortNames = { "默认", "种类", "稀有度" };
            float[] sortW = { 52f, 52f, 64f };
            float sortTotal = 0f;
            for (int i = 0; i < sortW.Length; i++) sortTotal += sortW[i] + 6f;
            float sortX = leftX + layoutW - sortTotal;
            Label(new Rect(sortX - 38f, 86f, 36f, 30f), "排序", 12, ColDim, TextAnchor.MiddleRight);
            for (int i = 0; i < sortNames.Length; i++)
            {
                bool active = _whSort == i;
                if (Button(new Rect(sortX, 86f, sortW[i], 30f), sortNames[i], true, 12,
                    active ? ColGold : new Color(0.16f, 0.20f, 0.27f, 1f)))
                {
                    if (_whSort != i) { _whSort = i; _whPage = 0; }
                }
                sortX += sortW[i] + 6f;
            }

            // ---------- 筛选行 2：稀有度 ----------
            Label(new Rect(leftX, 126f, 52f, 28f), "稀有度", 12, ColDim);
            float rarX = leftX + 54f;
            if (Button(new Rect(rarX, 126f, 52f, 26f), "全部", true, 12,
                _whRarity < 0 ? ColGold : new Color(0.16f, 0.20f, 0.27f, 1f)))
            {
                int nextRarity = RuneDatabase.ToggleFilter(_whRarity, -1);
                if (nextRarity != _whRarity) { _whRarity = nextRarity; _whPage = 0; _whSelected = null; }
            }
            rarX += 58f;
            for (int r = 0; r < RuneDatabase.RarityNames.Length; r++)
            {
                Color rc = RuneUtil.RarityColorOf(r);
                bool active = _whRarity == r;
                Color fill = active ? rc : new Color(rc.r * 0.32f, rc.g * 0.32f, rc.b * 0.32f, 1f);
                if (Button(new Rect(rarX, 126f, 48f, 26f), RuneDatabase.RarityNames[r], true, 12, fill))
                {
                    // 点击选中该稀有度；再次点击已选中的稀有度取消（回到全部）
                    int nextRarity = RuneDatabase.ToggleFilter(_whRarity, r);
                    if (nextRarity != _whRarity)
                    {
                        _whRarity = nextRarity;
                        _whPage = 0;
                        _whSelected = null;
                    }
                }
                rarX += 54f;
            }

            // ---------- 筛选后的列表 ----------
            // 种类与稀有度同时生效（AND）：只选其一则只按该条件筛选，再次点击可取消该条件
            List<int> list = meta.FilterStoneIndices(_whCategory, _whRarity, _whSort);
            string filterTxt = (_whCategory < 0 ? "全部种类" : RuneCategoryName((RuneCategory)_whCategory))
                             + " · " + (_whRarity < 0 ? "全部稀有度" : RuneDatabase.RarityNames[_whRarity]);

            const float top = 162f;
            const float bottom = 676f;
            const float salvageH = 52f;
            float listBottom = bottom - salvageH - 8f;
            float detailW = layoutW < 900f ? 300f : 356f;
            float listW = layoutW - detailW - 12f;
            float listH = listBottom - top;
            const int pageSize = 7;
            int pageCount = Mathf.Max(1, Mathf.CeilToInt(list.Count / (float)pageSize));
            if (_whPage >= pageCount) _whPage = pageCount - 1;
            if (_whPage < 0) _whPage = 0;

            // 左：符石列表
            Box(new Rect(leftX, top, listW, listH), new Color(0.07f, 0.09f, 0.13f, 0.94f));
            Frame(new Rect(leftX, top, listW, listH), new Color(0.18f, 0.22f, 0.29f, 1f));
            Label(new Rect(leftX + 16f, top + 8f, listW - 150f, 22f),
                "筛选结果 " + list.Count + " 颗  ·  " + filterTxt + (list.Count > 0 ? "  ·  第 " + (_whPage + 1) + " / " + pageCount + " 页" : ""),
                13, ColText);
            if (pageCount > 1)
            {
                if (Button(new Rect(leftX + listW - 84f, top + 7f, 30f, 24f), "◀", _whPage > 0, 13, new Color(0.22f, 0.26f, 0.34f, 1f)))
                    _whPage--;
                if (Button(new Rect(leftX + listW - 48f, top + 7f, 30f, 24f), "▶", _whPage < pageCount - 1, 13, new Color(0.22f, 0.26f, 0.34f, 1f)))
                    _whPage++;
            }

            if (list.Count == 0)
            {
                Label(new Rect(leftX, top + 120f, listW, 30f),
                    meta.stones.Count == 0 ? "背包里还没有符石：通关关卡会掉落（普通关 4 颗，Boss 关 8 颗）" : "当前筛选条件下没有符石，换个种类或稀有度试试",
                    14, ColDim, TextAnchor.MiddleCenter);
            }
            else
            {
                int start = _whPage * pageSize;
                for (int r = 0; r < pageSize && start + r < list.Count; r++)
                {
                    int idx = list[start + r];
                    RuneStone st = meta.stones[idx];
                    if (st == null) continue;
                    RuneDef def = RuneDatabase.DefOf(st.id);
                    Color rc = RuneUtil.RarityColorOf(st.RarityIndex);
                    Rect row = new Rect(leftX + 12f, top + 38f + r * 50f, listW - 24f, 46f);
                    bool hover = row.Contains(_mouse);

                    if (_rareSelectMode)
                    {
                        // 紫 / 橙分解选择模式：点击未镶嵌的紫 / 橙符石选中或取消
                        bool selectable = !st.equipped && st.RarityIndex >= (int)RuneRarity.Purple;
                        bool selected = selectable && _rareSelected.Contains(st);
                        Box(row, selected ? new Color(0.24f, 0.16f, 0.32f, 0.98f)
                                         : (selectable ? new Color(0.09f, 0.10f, 0.15f, 0.95f) : new Color(0.06f, 0.07f, 0.10f, 0.9f)));
                        Frame(row, selected ? ColGoldLight : new Color(0.18f, 0.22f, 0.29f, 1f));
                        Box(new Rect(row.x + 10f, row.y + 8f, 10f, 30f), rc);
                        Label(new Rect(row.x + 28f, row.y + 3f, 42f, 18f), RuneDatabase.RarityNames[st.RarityIndex], 11,
                            RuneUtil.LightColor(st.RarityIndex));
                        Label(new Rect(row.x + 68f, row.y + 3f, row.width - 160f, 22f), def != null ? def.name : st.id, 16,
                            selectable ? (selected ? ColGoldLight : ColText) : new Color(0.42f, 0.45f, 0.50f, 1f));
                        Label(new Rect(row.x + 28f, row.y + 24f, row.width - 118f, 18f), RuneUtil.StoneLine(st), 11,
                            selectable ? ColDim : new Color(0.42f, 0.45f, 0.50f, 1f));
                        if (selectable)
                        {
                            Label(new Rect(row.x + row.width - 78f, row.y, 66f, row.height), selected ? "✔ 已选" : "选择", 12,
                                selected ? ColGoldLight : ColDim, TextAnchor.MiddleRight);
                            if (InvisibleButton(row))
                            {
                                if (!_rareSelected.Remove(st)) _rareSelected.Add(st);
                            }
                        }
                        else
                        {
                            Label(new Rect(row.x + row.width - 78f, row.y, 66f, row.height), st.equipped ? "已镶嵌" : "不可分解", 11,
                                new Color(0.42f, 0.45f, 0.50f, 1f), TextAnchor.MiddleRight);
                        }
                        continue;
                    }

                    bool sel = _whSelected == st;
                    Box(row, sel ? new Color(0.22f, 0.18f, 0.11f, 0.98f)
                                 : (hover ? new Color(0.12f, 0.15f, 0.21f, 0.98f) : new Color(0.09f, 0.11f, 0.16f, 0.96f)));
                    Frame(row, sel ? ColGold : new Color(0.18f, 0.22f, 0.29f, 1f));
                    Box(new Rect(row.x + 10f, row.y + 8f, 10f, 30f), rc);

                    Label(new Rect(row.x + 28f, row.y + 3f, 42f, 18f), RuneDatabase.RarityNames[st.RarityIndex], 11,
                        RuneUtil.LightColor(st.RarityIndex));
                    Label(new Rect(row.x + 68f, row.y + 3f, row.width - 160f, 22f), def != null ? def.name : st.id, 16,
                        sel ? ColGoldLight : ColText);
                    Label(new Rect(row.x + 28f, row.y + 24f, row.width - 118f, 18f), RuneUtil.StoneLine(st), 11, ColDim);
                    if (prepareContext && st.equipped)
                        Label(new Rect(row.x + row.width - 136f, row.y + 3f, 62f, 18f), "已镶嵌", 11, ColGold, TextAnchor.MiddleRight);

                    if (InvisibleButton(row)) _whSelected = st;

                    if (prepareContext)
                    {
                        bool canEquip = st.equipped || meta.EquippedCount < slots;
                        string action = st.equipped ? "卸下" : (canEquip ? "镶嵌" : "已满");
                        if (Button(new Rect(row.x + row.width - 68f, row.y + 12f, 58f, 22f), action, canEquip, 12,
                            st.equipped ? new Color(0.38f, 0.31f, 0.20f, 1f) : new Color(0.24f, 0.34f, 0.25f, 1f)))
                        {
                            _whSelected = st;
                            gm.TogglePrepStone(idx);
                            return;
                        }
                    }
                    else
                    {
                        Label(new Rect(row.x + row.width - 68f, row.y + 12f, 58f, 22f), st.equipped ? "已镶嵌" : "未镶嵌", 12,
                            st.equipped ? ColGold : ColDim, TextAnchor.MiddleRight);
                    }
                }
                Label(new Rect(leftX + 16f, listBottom - 24f, listW - 32f, 18f),
                    prepareContext
                        ? "点击符石行查看详情 · 右侧按钮直接镶嵌 / 卸下 · Esc 返回准备"
                        : "点击符石行查看详情与套装效果 · 在左下角分解多余符石 · Esc 返回主菜单",
                    11, new Color(0.48f, 0.54f, 0.64f, 1f));
            }

            // ---------- 左下：分解条（白绿蓝一键分解；紫 / 橙选中后确认分解） ----------
            int basicCount, basicValue, rareCount, rareValue;
            meta.CountBasicSalvage(out basicCount, out basicValue);
            meta.CountRareSalvage(out rareCount, out rareValue);
            float sy = bottom - salvageH;
            Box(new Rect(leftX, sy, listW, salvageH), new Color(0.07f, 0.09f, 0.13f, 0.94f));
            Frame(new Rect(leftX, sy, listW, salvageH), new Color(0.18f, 0.22f, 0.29f, 1f));
            float innerW = listW - 24f;
            float btnY = sy + 24f;
            const float btnH = 24f;
            if (!_rareSelectMode)
            {
                Label(new Rect(leftX + 12f, sy + 3f, innerW, 18f),
                    "可分解：白绿蓝 " + basicCount + " 颗（+" + basicValue + " 强化石）  ·  紫橙 " + rareCount + " 颗（+" + rareValue + " 强化石）",
                    11, ColDim);
                float bw = (innerW - 8f) * 0.5f;
                if (Button(new Rect(leftX + 12f, btnY, bw, btnH),
                    "分解白 / 绿 / 蓝（+" + basicValue + " 强化石）", basicCount > 0, 12, new Color(0.26f, 0.24f, 0.30f, 1f)))
                {
                    gm.SalvageBasicStones();
                    _whSelected = null;
                    _rareSelected.Clear();
                    return;
                }
                if (Button(new Rect(leftX + 12f + bw + 8f, btnY, bw, btnH),
                    "选择分解紫 / 橙（" + rareCount + " 颗）", rareCount > 0, 12, new Color(0.36f, 0.26f, 0.40f, 1f)))
                {
                    _rareSelectMode = true;
                    _rareSelected.Clear();
                }
            }
            else
            {
                int selCount = 0, selValue = 0;
                for (int i = 0; i < meta.stones.Count; i++)
                {
                    RuneStone st = meta.stones[i];
                    if (st == null || st.equipped) continue;
                    if (st.RarityIndex < (int)RuneRarity.Purple) continue;
                    if (!_rareSelected.Contains(st)) continue;
                    selCount++;
                    selValue += RuneDatabase.SalvageValue[st.RarityIndex];
                }
                Label(new Rect(leftX + 12f, sy + 3f, innerW, 18f),
                    "已选 " + selCount + " 颗紫 / 橙 → +" + selValue + " 强化石（点击列表符石选中 / 再次点击取消；只可分解未镶嵌）",
                    11, selCount > 0 ? ColGoldLight : ColDim);
                if (Button(new Rect(leftX + 12f, btnY, 88f, btnH), "取消", true, 12, new Color(0.28f, 0.31f, 0.38f, 1f)))
                {
                    _rareSelectMode = false;
                    _rareSelected.Clear();
                }
                if (Button(new Rect(leftX + 12f + 96f, btnY, innerW - 96f, btnH),
                    "确认分解已选 " + selCount + " 颗（+" + selValue + " 强化石）", selCount > 0, 12, new Color(0.72f, 0.28f, 0.26f, 1f)))
                {
                    gm.SalvageRareStones(_rareSelected);
                    _rareSelected.Clear();
                    _rareSelectMode = false;
                    _whSelected = null;
                    return;
                }
            }

            // 右：详情面板
            float dx = leftX + listW + 12f;
            Box(new Rect(dx, top, detailW, bottom - top), new Color(0.08f, 0.10f, 0.14f, 0.96f));
            Frame(new Rect(dx, top, detailW, bottom - top), new Color(0.18f, 0.22f, 0.29f, 1f));

            if (_whSelected == null)
            {
                Label(new Rect(dx + 20f, top + (bottom - top) * 0.5f - 30f, detailW - 40f, 26f), "选择一颗符石查看详情", 15, ColDim, TextAnchor.MiddleCenter);
                Label(new Rect(dx + 20f, top + (bottom - top) * 0.5f + 2f, detailW - 40f, 22f),
                    prepareContext ? "可查看词条数值、套装效果并直接镶嵌" : "可查看词条数值与套装效果；分解在左下角操作", 12, ColDim, TextAnchor.MiddleCenter);
                return;
            }

            RuneStone wst = _whSelected;
            RuneDef wdef = RuneDatabase.DefOf(wst.id);
            Color wrc = RuneUtil.RarityColorOf(wst.RarityIndex);
            Box(new Rect(dx, top, detailW, 4f), wrc);
            Label(new Rect(dx + 22f, top + 16f, detailW - 44f, 36f), wdef != null ? wdef.name : wst.id, 26, RuneUtil.LightColor(wst.RarityIndex));
            string catTxt = wdef != null ? RuneCategoryName(wdef.category) : "未知";
            Label(new Rect(dx + 22f, top + 52f, detailW - 44f, 20f),
                RuneDatabase.RarityNames[wst.RarityIndex] + "  ·  " + catTxt + (wdef != null && wdef.weaponIndex >= 0 ? "  ·  绑定 " + WeaponDatabase.Guns[wdef.weaponIndex].displayName : "") +
                (wst.equipped ? "  ·  已镶嵌" : "  ·  未镶嵌"),
                13, wrc);

            float ix = dx + 22f;
            float iw = detailW - 44f;
            float y = top + 82f;
            y += LabelWrapped(ix, y, iw, RuneUtil.StoneLine(wst), 15, ColText, 4f);

            // 选中符石后：显示「该符石种类 + 该稀有度」的数值波动范围、中间值与本次实际数值
            if (wdef != null)
            {
                Label(new Rect(ix, y, iw, 18f),
                    "数值波动范围（" + wdef.name + " · " + RuneDatabase.RarityNames[wst.RarityIndex] + "）  ·  中间值 " + RuneDatabase.ValueText(wdef, wst.RarityIndex),
                    11, ColDim);
                y += 19f;
                y += LabelWrapped(ix, y, iw,
                    "区间 " + RuneDatabase.ValueRangeText(wdef, wst.RarityIndex) + "   ·   本次 " + RuneDatabase.StoneValueText(wst),
                    13, ColGoldLight, 3f);
                y += LabelWrapped(ix, y, iw,
                    "±10% 正态波动（高于 / 低于中间值各 50%），最大值 / 最小值概率 " + Mathf.RoundToInt(RuneDatabase.ValueMaxProbability * 100f) + "%，数值保留两位小数",
                    11, ColDim, 6f);
            }

            Box(new Rect(ix, y, iw, 1f), new Color(0.22f, 0.26f, 0.33f, 1f));
            y += 10f;

            if (wdef != null)
            {
                // 同大类紫+ 已镶嵌件数（大类套装：同类任意符石混搭均计件）
                int same = 0;
                for (int i = 0; i < meta.stones.Count; i++)
                {
                    RuneStone o = meta.stones[i];
                    if (o == null || !o.equipped) continue;
                    if (o.RarityIndex < (int)RuneRarity.Purple) continue;
                    RuneDef od = RuneDatabase.DefOf(o.id);
                    if (od == null || od.category != wdef.category) continue;
                    same++;
                }
                y += LabelWrapped(ix, y, iw,
                    RuneDatabase.SetNameOf(wdef.category) + " · 同类紫+ 已镶嵌 " + same + " 件（白绿蓝不计件）",
                    13, ColGold, 4f);
                string setLabel = wdef.weaponIndex >= 0
                    ? "套装（同类紫+ 2/4/6 件累进；绑定武器仅对应武器计件）"
                    : "套装（同类紫+ 2/4/6 件累进，任意同类混搭计件）";
                y += LabelWrapped(ix, y, iw, setLabel, 11, ColDim, 4f);
                string[] tierTxt =
                {
                    "2 件：" + RuneDatabase.SetText(wdef.category, 2),
                    "4 件：" + RuneDatabase.SetText(wdef.category, 4),
                    "6 件：" + RuneDatabase.SetText(wdef.category, 6)
                };
                int[] tierNeed = { 2, 4, 6 };
                for (int i = 0; i < 3; i++)
                {
                    bool on = same >= tierNeed[i];
                    Label(new Rect(ix, y, 18f, 20f), on ? "●" : "○", 12, on ? ColGold : ColDim);
                    y += LabelWrapped(ix + 18f, y, iw - 18f, tierTxt[i], 12, on ? ColGoldLight : ColText, 6f);
                }
            }

            // 底部操作区：准备界面可镶嵌 / 卸下；主界面仓库只查看与分解
            if (_rareSelectMode)
            {
                Box(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), new Color(0.12f, 0.09f, 0.16f, 0.95f));
                Frame(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), new Color(0.42f, 0.30f, 0.50f, 1f));
                Label(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), "分解选择中：在左侧列表点击符石选中 / 取消", 12, ColGoldLight, TextAnchor.MiddleCenter);
            }
            else if (prepareContext)
            {
                bool canToggle = wst.equipped || meta.EquippedCount < slots;
                string toggleTxt = wst.equipped ? "卸下这颗符石" : (canToggle ? "镶嵌到空槽位" : "槽位已满（先卸下其他符石）");
                if (Button(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), toggleTxt, canToggle, 15,
                    wst.equipped ? new Color(0.42f, 0.33f, 0.20f, 1f) : new Color(0.26f, 0.38f, 0.26f, 1f)))
                {
                    int idx = meta.stones.IndexOf(wst);
                    if (idx >= 0) gm.TogglePrepStone(idx);
                    return;
                }
                Label(new Rect(dx + 22f, bottom - 34f, detailW - 44f, 20f),
                    "已解锁槽位 " + meta.EquippedCount + " / " + slots + " · 天赋「符石槽位」可扩到 6 槽", 11, ColDim, TextAnchor.MiddleCenter);
            }
            else
            {
                Box(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), new Color(0.10f, 0.13f, 0.18f, 0.95f));
                Frame(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), new Color(0.22f, 0.26f, 0.33f, 1f));
                Label(new Rect(dx + 22f, bottom - 78f, detailW - 44f, 40f), "镶嵌 / 卸下请在战前准备界面进行", 13, ColDim, TextAnchor.MiddleCenter);
                Label(new Rect(dx + 22f, bottom - 34f, detailW - 44f, 20f),
                    "已解锁槽位 " + meta.EquippedCount + " / " + slots + " · 左下角可分解多余符石", 11, ColDim, TextAnchor.MiddleCenter);
            }
        }

        // ==================================================================
        // 暂停菜单（Esc）：继续游戏 / 退回主界面 / 修改投掷物瞄准方式
        // ==================================================================
        private void DrawPause(GameManager gm, float vw, float vh)
        {
            // 半透明压暗整个战斗画面
            Box(new Rect(0f, 0f, vw, vh), new Color(0.02f, 0.03f, 0.05f, 0.66f));

            float pw = 460f;
            float px = vw * 0.5f - pw * 0.5f;
            float py = 108f;
            float ph = 268f;
            Box(new Rect(px, py, pw, ph), new Color(0.08f, 0.10f, 0.14f, 0.98f));
            Frame(new Rect(px, py, pw, ph), new Color(0.36f, 0.32f, 0.24f, 1f));
            Box(new Rect(px, py, pw, 4f), ColGold);

            Label(new Rect(px, py + 16f, pw, 48f), "暂 停", 36, ColGold, TextAnchor.MiddleCenter);
            string where = (gm.Level != null && gm.Level.Def != null)
                ? (gm.Level.Def.name + (gm.Mode == GameMode.Campaign ? "" : "  ·  " + gm.Level.Def.typeLabel))
                : "挑战模式";
            Label(new Rect(px + 20f, py + 66f, pw - 40f, 22f), where, 13, ColDim, TextAnchor.MiddleCenter);

            if (Button(new Rect(px + 50f, py + 100f, pw - 100f, 54f), "继续游戏（Esc）", true, 20, ColGold))
            {
                gm.ResumeGame();
                return;
            }
            if (Button(new Rect(px + 50f, py + 168f, pw - 100f, 46f), "退回主界面", true, 17, new Color(0.42f, 0.24f, 0.24f, 1f)))
            {
                gm.QuitToMainMenu();
                return;
            }
            Label(new Rect(px + 20f, py + 226f, pw - 40f, 22f), "按 Esc 可随时暂停 / 继续；退回主界面会放弃本局进度", 11, ColDim, TextAnchor.MiddleCenter);

            // 屏幕下方：修改投掷物瞄准方式（立即生效）
            bool through = ThrowSolver.AimMode == ThrowAimMode.ThroughCursor;
            float aw = 560f;
            float ax = vw * 0.5f - aw * 0.5f;
            float ay = 552f;
            float ah = 132f;
            Box(new Rect(ax, ay, aw, ah), new Color(0.07f, 0.09f, 0.13f, 0.96f));
            Frame(new Rect(ax, ay, aw, ah), new Color(0.20f, 0.25f, 0.33f, 1f));
            Label(new Rect(ax + 20f, ay + 8f, aw - 40f, 20f), "投掷物瞄准方式（修改后立即生效）", 13, ColGold, TextAnchor.MiddleCenter);
            string aimText = through
                ? "当前：抛物线穿过准星（推荐）  ·  点击切换"
                : "当前：经典落点（准星正下方平台）  ·  点击切换";
            if (Button(new Rect(ax + 24f, ay + 36f, aw - 48f, 40f), aimText, true, 15,
                through ? new Color(0.27f, 0.34f, 0.44f, 1f) : new Color(0.36f, 0.30f, 0.24f, 1f)))
            {
                gm.ToggleAimMode();
            }
            Label(new Rect(ax + 20f, ay + 82f, aw - 40f, 40f),
                through ? "准星与落点同在抛物线上，落点随准星平滑移动（炸药 / 法术瓶通用）"
                        : "初版方案：落点吸附在准星下方最近的平台上（炸药 / 法术瓶通用）",
                11, ColDim, TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 战斗 HUD
        // ==================================================================
        private void DrawPlaying(GameManager gm, float vw, float vh)
        {
            PlayerController player = PlayerController.Instance;
            PlayerShooter shooter = PlayerShooter.Instance;
            SpellCaster caster = SpellCaster.Instance;
            LevelManager level = gm.Level;
            MetaProgress meta = gm.Meta;
            DrawEmbers(vw, vh, 22, 0.55f);

            // ---------- 左上：血条 ----------
            if (player != null && player.Health != null)
            {
                Box(new Rect(18f, 16f, 250f, 54f), new Color(0.04f, 0.05f, 0.08f, 0.80f));
                Box(new Rect(26f, 25f, 234f, 21f), new Color(0.18f, 0.09f, 0.11f, 1f));
                float ratio = player.Health.HpRatio;
                Color hpCol = ratio > 0.35f ? new Color(0.79f, 0.30f, 0.30f, 1f) : new Color(0.93f, 0.24f, 0.22f, 1f);
                Box(new Rect(26f, 25f, 234f * ratio, 21f), hpCol);
                float sh = player.Health.shield + player.Health.tempShield;
                string hpText = "HP  " + Mathf.CeilToInt(player.Health.currentHp) + " / " + Mathf.RoundToInt(player.Health.maxHp)
                              + (sh > 0.5f ? "   盾 " + Mathf.CeilToInt(sh) : "");
                Label(new Rect(32f, 25f, 222f, 21f), hpText, 14, ColText);

                string dashText = player.DashCooldownRemaining <= 0f ? "就绪" : "恢复中";
                Label(new Rect(28f, 48f, 232f, 18f), "冲刺 " + dashText, 12, ColDim);

                if (player.OnElevatedPlatform)
                {
                    bool highPlat = player.OnBreakablePlatform;
                    string groundText = highPlat
                        ? "高台：俯射 +25% · 零扩散 · 装填 −15%"
                        : "高地：俯射 +15% · 零扩散";
                    Box(new Rect(18f, 74f, 250f, 24f), highPlat ? new Color(0.24f, 0.19f, 0.10f, 0.85f) : new Color(0.10f, 0.18f, 0.14f, 0.85f));
                    Label(new Rect(26f, 74f, 236f, 24f), groundText, 12,
                        highPlat ? ColGoldLight : new Color(0.66f, 0.92f, 0.74f, 1f));
                }
            }

            // ---------- 顶部：2 个武器栏位 + 2 个法术栏位（战前准备选择的搭配） ----------
            if (shooter != null)
            {
                const float gunW = 80f;
                const float spellW = 92f;
                const float gap = 5f;
                const float slotH = 52f;
                float x0 = 278f;
                float y0 = 16f;

                int gunSlots = shooter.GunCount;
                for (int i = 0; i < gunSlots; i++)
                {
                    WeaponRuntime w = shooter.GetGun(i);
                    if (w == null) continue;
                    bool active = shooter.Mode == PlayerShooter.WeaponMode.Gun && shooter.CurrentSlot == i;
                    Rect r = new Rect(x0 + i * (gunW + gap), y0, gunW, slotH);

                    Box(r, active ? new Color(0.24f, 0.20f, 0.13f, 0.94f) : new Color(0.06f, 0.08f, 0.11f, 0.80f));
                    Frame(r, active ? ColGold : new Color(0.20f, 0.24f, 0.30f, 1f));

                    Label(new Rect(r.x + 6f, r.y + 4f, gunW - 8f, 18f),
                        (i + 1) + " " + w.Def.displayName, 13, active ? ColGoldLight : ColDim);

                    // 弹药格 / 装填条
                    int mag = Mathf.Max(1, w.MaxAmmo);
                    float barX = r.x + 6f;
                    float barW = gunW - 12f;
                    if (w.Def.noReload)
                    {
                        // v5.7：无限弹药 / 无需装填（弓箭）——显示满条与 ∞ 提示，不画弹匣格
                        Box(new Rect(barX, r.y + 30f, barW, 10f), active ? ColGold : new Color(0.80f, 0.68f, 0.50f, 1f));
                        Label(new Rect(r.x + 4f, r.y + 40f, gunW - 8f, 12f), "∞ 无限弹药（无装填）", 10, ColDim, TextAnchor.MiddleCenter);
                    }
                    else if (w.IsReloading)
                    {
                        Box(new Rect(barX, r.y + 30f, barW, 10f), new Color(0.14f, 0.17f, 0.22f, 1f));
                        Box(new Rect(barX, r.y + 30f, barW * w.ReloadProgress, 10f), active ? ColGold : new Color(0.70f, 0.60f, 0.45f, 1f));
                        Label(new Rect(r.x + 4f, r.y + 40f, gunW - 8f, 12f),
                            w.Ammo > 0 ? "装填中 · 余 " + w.Ammo + " 发可射击" : "装填中", 10, ColDim, TextAnchor.MiddleCenter);
                    }
                    else
                    {
                        float step = barW / mag;
                        float pipW = Mathf.Max(2f, step - 1.2f);
                        for (int k = 0; k < mag; k++)
                        {
                            bool has = k < w.Ammo;
                            Box(new Rect(barX + k * step, r.y + 30f, pipW, 10f),
                                has ? (active ? ColGold : new Color(0.80f, 0.68f, 0.50f, 1f)) : new Color(0.16f, 0.19f, 0.24f, 1f));
                        }
                    }
                }

                // 法术栏位：2 个，Q 在已选法术间轮换
                if (caster != null)
                {
                    float sx0 = x0 + gunSlots * (gunW + gap) + 8f;
                    for (int s = 0; s < caster.SlotCount; s++)
                    {
                        SpellDef def = caster.GetSlotDef(s);
                        float cd = caster.SlotCooldownRemaining(s);
                        bool active = shooter.Mode == PlayerShooter.WeaponMode.Spell && caster.CurrentSlot == s;
                        Rect r = new Rect(sx0 + s * (spellW + gap), y0, spellW, slotH);
                        Box(r, active ? new Color(0.13f, 0.19f, 0.26f, 0.94f) : new Color(0.06f, 0.08f, 0.11f, 0.80f));
                        Frame(r, active ? ColBlue : new Color(0.20f, 0.24f, 0.30f, 1f));

                        Label(new Rect(r.x + 6f, r.y + 4f, spellW - 8f, 18f), (s + 1) + " " + def.displayName, 13, active ? ColBlue : ColDim);
                        Box(new Rect(r.x + 6f, r.y + 30f, spellW - 12f, 10f), new Color(0.14f, 0.17f, 0.22f, 1f));
                        float fill = cd <= 0f ? 1f : 1f - Mathf.Clamp01(cd / Mathf.Max(0.01f, def.cooldown));
                        Box(new Rect(r.x + 6f, r.y + 30f, (spellW - 12f) * fill, 10f),
                            cd <= 0f ? ColBlue : new Color(0.34f, 0.46f, 0.60f, 1f));
                        if (cd > 0f) Label(new Rect(r.x + 6f, r.y + 40f, spellW - 12f, 12f), cd.ToString("0.0") + "s", 10, ColDim, TextAnchor.MiddleCenter);
                    }
                }
            }

            // ---------- 右上：强化石与符文 ----------
            {
                float rx = Mathf.Max(722f, vw - 248f);
                Box(new Rect(rx, 16f, vw - rx - 18f, 54f), new Color(0.05f, 0.07f, 0.10f, 0.80f));
                Label(new Rect(rx + 10f, 20f, vw - rx - 30f, 22f), "强化石  " + meta.materials, 15, ColGold);
                RuneRuntime rrHud = RuneRuntime.Instance;
                string runeLine;
                if (rrHud == null || meta.EquippedCount == 0) runeLine = "符石  未镶嵌";
                else
                {
                    string setTxt = "";
                    for (int c = 0; c < RuneDatabase.CategoryCount; c++)
                    {
                        int cnt = rrHud.Loadout.Count((RuneCategory)c);
                        if (cnt >= 2)
                        {
                            int tier = cnt >= 6 ? 6 : (cnt >= 4 ? 4 : 2);
                            setTxt = "  ·  " + RuneDatabase.SetNames[c] + " " + tier + " 件套";
                            break;
                        }
                    }
                    runeLine = "符石 " + meta.EquippedCount + "/" + meta.UnlockedSlotCount + setTxt;
                }
                Label(new Rect(rx + 10f, 42f, vw - rx - 30f, 20f), runeLine, 12, ColDim);
            }

            // ---------- Boss 血条（多重血条：分段显示，每段对应一条血） ----------
            Enemy boss = Enemy.Boss;
            if (boss != null && boss.Health != null)
            {
                float bw = 460f;
                float bx = vw * 0.5f - bw * 0.5f;
                int bars = Mathf.Max(1, boss.BossBarTotal);
                int remaining = Mathf.Clamp(boss.BossBarsRemaining, 1, bars);
                float segGap = 5f;
                float segW = (bw - segGap * (bars - 1)) / bars;

                Box(new Rect(bx - 8f, 76f, bw + 16f, 32f), new Color(0.05f, 0.05f, 0.07f, 0.82f));
                for (int i = 0; i < bars; i++)
                {
                    float sx = bx + i * (segW + segGap);
                    Box(new Rect(sx, 84f, segW, 14f), new Color(0.20f, 0.10f, 0.08f, 1f));
                    float fill = 0f;
                    Color fillCol = new Color(0.86f, 0.48f, 0.20f, 1f);
                    if (i < remaining - 1) { fill = 1f; fillCol = new Color(0.52f, 0.28f, 0.16f, 1f); }   // 后面的血条：满
                    else if (i == remaining - 1) { fill = boss.Health.HpRatio; }                             // 当前血条
                    if (boss.IsUntargetable) fillCol = new Color(0.45f, 0.55f, 0.78f, 1f);
                    if (fill > 0f) Box(new Rect(sx, 84f, segW * Mathf.Clamp01(fill), 14f), fillCol);
                }

                string bossName = (level != null && level.Def != null && level.Def.chapter >= 0 && level.Def.chapter < LevelDatabase.BossNames.Length)
                    ? LevelDatabase.BossNames[level.Def.chapter] : "守门巨像";
                string status = boss.IsUntargetable ? "  ·  本体隐匿：击杀分身"
                              : boss.IsAimLaserLocked ? "  ·  激光锁定！快离开光路 / 冲刺"
                              : boss.IsAimingLaser ? "  ·  激光瞄准中…"
                              : boss.IsChargingBeam ? "  ·  蓄力中！"
                              : (boss.ActiveCloneCount > 0 ? "  ·  分身 ×" + boss.ActiveCloneCount : "");
                Color statusCol = boss.IsUntargetable ? ColBlue
                               : boss.IsAimLaserLocked ? new Color(1f, 0.45f, 0.60f, 1f)
                               : ColText;
                Label(new Rect(bx, 78f, bw, 22f),
                    bossName + "   第 " + remaining + " / " + bars + " 条血  " + Mathf.CeilToInt(boss.Health.currentHp) + " / " + Mathf.RoundToInt(boss.Health.maxHp) + status,
                    12, statusCol, TextAnchor.MiddleCenter);
            }

            // ---------- 怪物头顶血条（世界坐标 → 屏幕坐标） ----------
            Camera cam = Camera.main;
            if (cam != null)
            {
                float s = Mathf.Max(0.3f, Screen.height / 720f);
                for (int i = 0; i < Enemy.All.Count; i++)
                {
                    Enemy e = Enemy.All[i];
                    if (e == null || !e.IsAlive || e.Health == null) continue;

                    // 血条贴在怪物可见轮廓（双角 / 盔徽 / 法球 / 王冠）上方固定间距，避免盾兵等血条悬得太高
                    float headTop = e.VisualTop + 0.14f;
                    Vector3 sp = cam.WorldToScreenPoint(e.Center + Vector2.up * headTop);
                    if (sp.z < 0f) continue;

                    float sx = sp.x / s;
                    float sy = (Screen.height - sp.y) / s;
                    float w = Mathf.Clamp(e.Width * 44f, 34f, 120f);
                    float h = e.IsBoss ? 6f : 5f;
                    float x = sx - w * 0.5f;
                    float y = sy - h;
                    float ratio = Mathf.Clamp01(e.Health.HpRatio);

                    Box(new Rect(x - 1.5f, y - 1.5f, w + 3f, h + 3f), new Color(0.03f, 0.03f, 0.05f, 0.85f));
                    Box(new Rect(x, y, w, h), new Color(0.20f, 0.11f, 0.12f, 1f));
                    Color fill = e.IsFrozen ? new Color(0.55f, 0.85f, 1f, 1f)
                               : e.IsUntargetable ? new Color(0.45f, 0.55f, 0.78f, 0.55f)
                               : e.IsClone ? new Color(0.72f, 0.48f, 0.86f, 1f)
                               : new Color(0.88f, 0.30f, 0.28f, 1f);
                    Box(new Rect(x, y, w * ratio, h), fill);
                    Box(new Rect(x, y, w * ratio, 1f), new Color(1f, 0.80f, 0.74f, 0.35f));   // 顶部高光
                }
            }

            // ---------- 飘字（世界坐标 → 屏幕坐标） ----------
            if (cam != null)
            {
                float s = Mathf.Max(0.3f, Screen.height / 720f);
                IReadOnlyList<FloatingText> texts = FloatingText.All;
                for (int i = 0; i < texts.Count; i++)
                {
                    FloatingText t = texts[i];
                    Vector3 sp = cam.WorldToScreenPoint(t.CurrentWorldPos);
                    if (sp.z < 0f) continue;
                    float vx = sp.x / s;
                    float vy = (Screen.height - sp.y) / s;
                    Color c = t.color;
                    c.a = t.Alpha;
                    int size = Mathf.RoundToInt(14f * t.scale);
                    Label(new Rect(vx - 100f, vy - 16f, 200f, 32f), t.text, size, c, TextAnchor.MiddleCenter);
                }
            }

            // ---------- 挑战模式信息条（竞速 / 高分 / 生存） ----------
            if (gm.Mode != GameMode.Campaign) DrawChallengeBar(gm, vw);

            // ---------- 弹道瞄准预览（直线 / 抛物线虚线 + 落点标记） ----------
            AimGuide guide = AimGuide.Instance;
            DrawAimGuide(cam);

            // ---------- 关卡开场教学提示（v4.8：1-1 等带 introHint 的关卡，前 10 秒显示）----------
            if (level != null && level.Def != null && !string.IsNullOrEmpty(level.Def.introHint) && gm.RunTime < 10f)
            {
                float hintAlpha = Mathf.Clamp01((10f - gm.RunTime) / 1.5f);
                Box(new Rect(vw * 0.5f - 310f, 84f, 620f, 30f), new Color(0.08f, 0.10f, 0.14f, 0.82f * hintAlpha));
                Label(new Rect(vw * 0.5f - 310f, 84f, 620f, 30f), "提示：" + level.Def.introHint, 12,
                    new Color(0.95f, 0.88f, 0.66f, hintAlpha), TextAnchor.MiddleCenter);
            }

            // ---------- 底部：目标 + 操作提示 ----------
            if (level != null && level.Def != null)
            {
                Box(new Rect(vw * 0.5f - 210f, 652f, 420f, 30f), new Color(0.04f, 0.05f, 0.08f, 0.78f));
                Label(new Rect(vw * 0.5f - 210f, 652f, 420f, 30f),
                    level.Def.name + "  ·  " + level.GetObjectiveText(), 15, ColText, TextAnchor.MiddleCenter);
            }

            Label(new Rect(0f, 690f, vw, 22f),
                "A/D 移动 · 空格 跳跃 · 右键 冲刺 · 左键 攻击 · 1-4 枪 · Q 法术 · R 装填",
                12, new Color(0.50f, 0.56f, 0.66f, 1f), TextAnchor.MiddleCenter);

            // ---------- 准星（跟鼠标，系统光标已隐藏；暂停时显示系统光标） ----------
            if (gm.State == GameState.Playing && !gm.Paused)
            {
                float s = Mathf.Max(0.3f, Screen.height / 720f);
                float mx = Input.mousePosition.x / s;
                float my = (Screen.height - Input.mousePosition.y) / s;
                Color shadow = new Color(0f, 0f, 0f, 0.65f);
                Color cross = new Color(1f, 0.90f, 0.72f, 0.98f);
                // 先画暗描边，亮色十字压在上面，浅色背景也看得清
                Box(new Rect(mx - 12f, my - 2f, 8f, 4f), shadow);
                Box(new Rect(mx + 4f, my - 2f, 8f, 4f), shadow);
                Box(new Rect(mx - 2f, my - 12f, 4f, 8f), shadow);
                Box(new Rect(mx - 2f, my + 4f, 4f, 8f), shadow);
                Box(new Rect(mx - 2f, my - 2f, 4f, 4f), shadow);
                Box(new Rect(mx - 10f, my - 1f, 5f, 2f), cross);
                Box(new Rect(mx + 5f, my - 1f, 5f, 2f), cross);
                Box(new Rect(mx - 1f, my - 10f, 2f, 5f), cross);
                Box(new Rect(mx - 1f, my + 5f, 2f, 5f), cross);
                Box(new Rect(mx - 1.5f, my - 1.5f, 3f, 3f), cross);
                // 四角微点，增加准星的呼吸感
                if (guide != null && guide.IsThrow)
                {
                    Color corner = new Color(1f, 0.84f, 0.52f, 0.8f);
                    Box(new Rect(mx - 13f, my - 13f, 2f, 2f), corner);
                    Box(new Rect(mx + 11f, my - 13f, 2f, 2f), corner);
                    Box(new Rect(mx - 13f, my + 11f, 2f, 2f), corner);
                    Box(new Rect(mx + 11f, my + 11f, 2f, 2f), corner);
                }
            }
        }

        // ==================================================================
        // 弹道瞄准预览：直线弹道瞄准线 / 抛物线弹道轨迹，统一用虚线（短划点）绘制
        // ==================================================================
        private void DrawAimGuide(Camera cam)
        {
            AimGuide guide = AimGuide.Instance;
            if (cam == null || guide == null || !guide.Visible || guide.Points == null || guide.Points.Length < 2) return;

            float s = Mathf.Max(0.3f, Screen.height / 720f);
            Color baseCol = guide.IsThrow
                ? new Color(1f, 0.84f, 0.52f, 0.92f)     // 抛物线：暖金色
                : new Color(1f, 0.95f, 0.84f, 0.60f);    // 直线：淡米白
            Vector2[] pts = guide.Points;

            float total = 0f;
            for (int i = 0; i < pts.Length - 1; i++) total += Vector2.Distance(pts[i], pts[i + 1]);
            if (total < 0.05f) return;

            const float period = 0.34f;    // 虚线周期（世界单位）
            const float dashLen = 0.10f;   // 每段短划的长度（世界单位）
            float nextMark = 0.04f;        // 从起点稍后开始画，避免挡住角色
            float acc = 0f;

            for (int i = 0; i < pts.Length - 1; i++)
            {
                Vector2 a = pts[i];
                Vector2 b = pts[i + 1];
                float segLen = Vector2.Distance(a, b);
                if (segLen < 0.0001f) continue;

                while (nextMark <= acc + segLen)
                {
                    float t0 = (nextMark - acc) / segLen;
                    float t1 = Mathf.Min(1f, (nextMark + dashLen - acc) / segLen);
                    float fade = Mathf.Lerp(1f, 0.40f, Mathf.Clamp01(nextMark / total));
                    Color col = baseCol;
                    col.a *= fade;

                    // 短划：沿切线用 2~3 个小方点排出来
                    int dots = guide.IsThrow ? 3 : 2;
                    float size = guide.IsThrow ? 3.0f : 2.2f;
                    for (int d = 0; d < dots; d++)
                    {
                        float t = Mathf.Lerp(t0, Mathf.Max(t0, t1), dots <= 1 ? 0f : (float)d / (dots - 1));
                        Vector2 wp = Vector2.Lerp(a, b, t);
                        Vector3 sp = cam.WorldToScreenPoint(new Vector3(wp.x, wp.y, 0f));
                        if (sp.z < 0f) continue;
                        float vx = sp.x / s;
                        float vy = (Screen.height - sp.y) / s;
                        Box(new Rect(vx - size * 0.5f, vy - size * 0.5f, size, size), col);
                    }
                    nextMark += period;
                }
                acc += segLen;
            }

            // 落点标记：方框 + 中心点；有范围时再画一圈点表示作用半径
            if (guide.ShowLanding)
            {
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(guide.Landing.x, guide.Landing.y, 0f));
                if (sp.z >= 0f)
                {
                    float vx = sp.x / s;
                    float vy = (Screen.height - sp.y) / s;
                    Color mk = guide.IsThrow
                        ? new Color(1f, 0.88f, 0.56f, 0.96f)
                        : new Color(0.62f, 0.82f, 1f, 0.92f);
                    Box(new Rect(vx - 7f, vy - 7f, 14f, 2f), mk);
                    Box(new Rect(vx - 7f, vy + 5f, 14f, 2f), mk);
                    Box(new Rect(vx - 7f, vy - 7f, 2f, 14f), mk);
                    Box(new Rect(vx + 5f, vy - 7f, 2f, 14f), mk);
                    Box(new Rect(vx - 1.5f, vy - 1.5f, 3f, 3f), mk);

                    if (guide.LandingRadius > 0.2f)
                    {
                        Color rc = mk;
                        rc.a = 0.5f;
                        const int ringDots = 16;
                        for (int k = 0; k < ringDots; k++)
                        {
                            float ang = k * Mathf.PI * 2f / ringDots;
                            Vector3 ringSp = cam.WorldToScreenPoint(new Vector3(
                                guide.Landing.x + Mathf.Cos(ang) * guide.LandingRadius,
                                guide.Landing.y + Mathf.Sin(ang) * guide.LandingRadius, 0f));
                            if (ringSp.z < 0f) continue;
                            Box(new Rect(ringSp.x / s - 1.3f, (Screen.height - ringSp.y) / s - 1.3f, 2.6f, 2.6f), rc);
                        }
                    }
                }
            }
        }

        // ==================================================================
        // 挑战模式顶部信息条（在底部目标条上方）
        // ==================================================================
        private void DrawChallengeBar(GameManager gm, float vw)
        {
            if (gm.Level == null || gm.Level.Def == null) return;

            string text;
            Color accent = ColGoldLight;
            if (gm.Mode == GameMode.Race)
            {
                float best = gm.Meta.GetBestRaceTime(gm.CurrentLevelIndex);
                text = "竞速通关 · 用时 " + gm.RunTime.ToString("0.00") + "s" +
                       (best > 0f ? " · 最佳 " + best.ToString("0.00") + "s" : " · 暂无纪录");
            }
            else if (gm.Mode == GameMode.HighScore)
            {
                float rem = Mathf.Max(0f, gm.Level.Def.defendDuration - gm.Level.ChallengeTimer);
                text = "高分挑战 · 剩余 " + Mathf.CeilToInt(rem) + "s · 得分 " + gm.RunScore + " · 击杀 " + gm.RunKills;
            }
            else
            {
                text = "生存模式 · " + gm.Level.ChallengeTimer.ToString("0.0") + "s · 第 " + gm.Level.SurvivalWave +
                       " 波 · 得分 " + gm.RunScore + " · 击杀 " + gm.RunKills;
            }

            float w = 560f;
            float x = vw * 0.5f - w * 0.5f;
            float y = 612f;
            Box(new Rect(x, y, w, 34f), new Color(0.05f, 0.06f, 0.09f, 0.86f));
            Frame(new Rect(x, y, w, 34f), new Color(0.55f, 0.44f, 0.26f, 0.9f));
            Label(new Rect(x, y, w, 34f), text, 15, accent, TextAnchor.MiddleCenter);
        }

        // ==================================================================
        // 环境余烬：缓慢上飘的暖色小光点（纯 IMGUI 叠加层，不占物理与渲染资源）
        // ==================================================================
        private void DrawEmbers(float vw, float vh, int count, float strength)
        {
            float time = Time.unscaledTime;
            for (int i = 0; i < count; i++)
            {
                float seed = i * 12.9898f + 4.1414f;
                float speed = 0.012f + (i % 5) * 0.0055f;
                float phase = Mathf.Repeat(seed * 0.137f + time * speed, 1f);
                float baseX = Mathf.Repeat(Mathf.Sin(seed * 3.17f) * 0.5f + 0.5f, 1f);
                float sway = Mathf.Sin(time * 0.55f + i * 1.7f) * 0.018f;
                float x = Mathf.Repeat(baseX + sway, 1f) * vw;
                float y = vh - phase * (vh + 40f) + 20f;
                float size = 1.6f + (i % 3) * 0.9f;
                float twinkle = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(time * 1.6f + i * 2.3f));
                float fade = Mathf.Sin(Mathf.Clamp01(phase) * Mathf.PI);
                float a = (0.07f + 0.20f * twinkle) * strength * (0.35f + 0.65f * fade);
                if (a <= 0.004f) continue;
                Color warm = new Color(1f, 0.60f + 0.12f * (i % 2), 0.28f, a);
                Box(new Rect(x - 2.5f, y - 2.5f, size + 5f, size + 5f), new Color(1f, 0.52f, 0.22f, a * 0.28f));
                Box(new Rect(x, y, size, size), warm);
            }
        }

        // ==================================================================
        // 结算
        // ==================================================================
        private void DrawResult(GameManager gm, float vw, float vh)
        {
            Box(new Rect(0f, 0f, vw, vh), new Color(0f, 0f, 0f, 0.64f));

            bool isChallenge = gm.Mode != GameMode.Campaign;

            float pw = 600f, ph = 410f;
            float px = vw * 0.5f - pw * 0.5f;
            float py = 150f;
            Box(new Rect(px, py, pw, ph), new Color(0.08f, 0.10f, 0.14f, 0.97f));
            Box(new Rect(px, py, pw, 4f), gm.LastResultWon ? ColGold : (isChallenge ? ColGold : ColRed));
            Frame(new Rect(px, py, pw, ph), new Color(0.20f, 0.24f, 0.31f, 1f));

            string title;
            Color titleCol;
            if (!isChallenge)
            {
                title = gm.LastResultWon ? "回 廊 已 清" : "你 倒 下 了";
                titleCol = gm.LastResultWon ? ColGold : ColRed;
            }
            else if (gm.Mode == GameMode.Race)
            {
                title = gm.LastResultWon ? "竞 速 完 成" : "竞 速 失 败";
                titleCol = gm.LastResultWon ? ColGold : ColRed;
            }
            else if (gm.Mode == GameMode.HighScore)
            {
                title = "高 分 结 束";
                titleCol = ColGold;
            }
            else
            {
                title = "生 存 结 束";
                titleCol = ColGold;
            }
            Label(new Rect(px, py + 20f, pw, 54f), title, 38, titleCol, TextAnchor.MiddleCenter);

            string levelName;
            if (!isChallenge)
            {
                levelName = (gm.CurrentLevelIndex >= 0 && gm.CurrentLevelIndex < LevelDatabase.Levels.Length)
                    ? LevelDatabase.Levels[gm.CurrentLevelIndex].name : "";
            }
            else if (gm.Mode == GameMode.Race)
            {
                levelName = (gm.CurrentLevelIndex >= 0 && gm.CurrentLevelIndex < LevelDatabase.Levels.Length)
                    ? LevelDatabase.Levels[gm.CurrentLevelIndex].name + "  ·  竞速通关"
                    : "竞速通关";
            }
            else if (gm.Mode == GameMode.HighScore) levelName = "高分挑战";
            else levelName = "生存模式";
            Label(new Rect(px, py + 80f, pw, 26f), levelName, 18, ColText, TextAnchor.MiddleCenter);

            Box(new Rect(px + 60f, py + 118f, pw - 120f, 1f), new Color(0.24f, 0.28f, 0.35f, 1f));

            if (!isChallenge)
            {
                Label(new Rect(px, py + 134f, pw, 28f), "本局带回强化石   " + gm.RunMaterials, 20, ColGold, TextAnchor.MiddleCenter);
                string talentPart = gm.RunTalentPoints > 0
                    ? "  ·  天赋点 +" + gm.RunTalentPoints
                    : (gm.LastResultWon ? "  ·  天赋点 +0（普通关重复通关不再获得）" : "  ·  天赋点 +0");
                Label(new Rect(px, py + 164f, pw, 22f),
                    "击杀 " + gm.RunKills + "  ·  用时 " + gm.RunTime.ToString("0.0") + " 秒  ·  武器碎片 +" + gm.RunWeaponShards
                    + "  ·  法术碎片 +" + gm.RunSpellShards + talentPart,
                    13, ColDim, TextAnchor.MiddleCenter);

                if (gm.LastResultWon)
                {
                    string extra = gm.LevelNewlyCleared ? "首次通关 · 记录已保存" : "再次通关";
                    if (gm.CurrentLevelIndex >= 0 && gm.CurrentLevelIndex < LevelDatabase.Levels.Length)
                    {
                        LevelDef def = LevelDatabase.Levels[gm.CurrentLevelIndex];
                        if (def.stage == LevelDatabase.StagesPerChapter - 1 && def.chapter == LevelDatabase.ChapterCount - 1)
                            extra = gm.LevelNewlyCleared ? "三章 21 关全部通关！回廊营地已无秘密" : "裂隙化身再次倒下";
                    }
                    Label(new Rect(px, py + 200f, pw, 24f), extra, 15, ColGreen, TextAnchor.MiddleCenter);
                }
                else
                {
                    Label(new Rect(px, py + 200f, pw, 24f), "强化石与符石已保留，回营地整备后再来", 14, ColDim, TextAnchor.MiddleCenter);
                }
            }
            else
            {
                Label(new Rect(px + 20f, py + 134f, pw - 40f, 30f), gm.ChallengeRecordText, 20, ColGoldLight, TextAnchor.MiddleCenter);

                string history;
                if (gm.Mode == GameMode.Race)
                {
                    float best = gm.Meta.GetBestRaceTime(gm.CurrentLevelIndex);
                    history = best > 0f ? ("本关历史最佳：" + best.ToString("0.00") + " 秒") : "本关暂无历史纪录";
                }
                else if (gm.Mode == GameMode.HighScore)
                {
                    history = gm.Meta.bestHighScore > 0
                        ? ("历史最高分：" + gm.Meta.bestHighScore + " · 击杀 " + gm.Meta.bestHighScoreKills)
                        : "暂无历史纪录";
                }
                else
                {
                    history = gm.Meta.bestSurvivalTime > 0f
                        ? ("历史最久：" + gm.Meta.bestSurvivalTime.ToString("0.0") + " 秒 · 第 " + gm.Meta.bestSurvivalWave + " 波")
                        : "暂无历史纪录";
                }
                Label(new Rect(px, py + 172f, pw, 24f), history, 15, ColDim, TextAnchor.MiddleCenter);

                if (gm.ChallengeNewRecord)
                    Label(new Rect(px, py + 204f, pw, 24f), "★ 刷新个人最佳纪录！", 16, ColGreen, TextAnchor.MiddleCenter);
                else
                    Label(new Rect(px, py + 204f, pw, 24f), "继续挑战可以刷新个人最佳", 14, ColDim, TextAnchor.MiddleCenter);
            }

            float by = py + 276f;
            if (gm.LastResultWon)
            {
                if (Button(new Rect(px + 64f, by, 200f, 46f), "返回营地", true, 18)) { gm.EnterHub(); return; }
                if (Button(new Rect(px + pw - 264f, by, 200f, 46f), isChallenge ? "再来一次" : "再刷一次", true, 18, new Color(0.46f, 0.54f, 0.64f, 1f))) { gm.RequestRetry(); return; }
            }
            else
            {
                if (Button(new Rect(px + 64f, by, 200f, 46f), isChallenge ? "再来一次" : "重新挑战", true, 18)) { gm.RequestRetry(); return; }
                if (Button(new Rect(px + pw - 264f, by, 200f, 46f), "返回营地", true, 18, new Color(0.46f, 0.54f, 0.64f, 1f))) { gm.EnterHub(); return; }
            }

            string tip = isChallenge
                ? "提示：主界面可进入军械升级 / 天赋树 / 符石仓库；也可以切换投掷瞄准方案与进入其他挑战"
                : "提示：回营地可进入军械升级（武器 / 法术）与天赋树，用碎片和强化石强化，并镶嵌掉落的符石";
            Label(new Rect(0f, py + ph + 14f, vw, 22f), tip, 13,
                new Color(0.55f, 0.62f, 0.72f, 1f), TextAnchor.MiddleCenter);
        }
    }
}
