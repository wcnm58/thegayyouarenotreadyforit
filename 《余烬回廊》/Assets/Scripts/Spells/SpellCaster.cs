using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 法术槽：战前准备选择 2 个法术栏位；维护全部法术各自的冷却，Q 键在已选 2 个法术间轮换。
    /// 当前槽位 _slot（0 / 1）→ 全局法术下标 _spellIds[_slot]（SpellId 0..3）。
    /// 火球在准星处延迟 0.08 秒直接结算；寒霜 / 磐岩 / 毒药是「投掷法术」：
    /// 生成一个法术瓶沿抛物线飞向【鼠标下方最近平台上的落点】，落地后由 SpellWorld 结算。
    /// </summary>
    public class SpellCaster : MonoBehaviour
    {
        public static SpellCaster Instance { get; private set; }

        [Tooltip("法术目标点离玩家最远的距离（世界单位）；超出的部分会被拉回到这个半径上")]
        public float maxCastDistance = 9.5f;

        private float[] _cooldowns;    // 按全局法术下标（0..3）存冷却
        private float[] _hitReduced;   // 回流符石对每个法术累计减少的冷却（上限：基础冷却的 50%）
        private int[] _spellIds = { 0, 1 };   // 当前法术栏位里的 2 个全局法术下标（按选择顺序）
        private int _slot;             // 当前激活的法术槽位 0 / 1

        /// <summary>当前激活的法术槽位（0 或 1）。</summary>
        public int CurrentSlot { get { return _slot; } }
        /// <summary>当前法术对应的全局法术下标（0 火球 / 1 寒霜 / 2 磐岩 / 3 毒药）。</summary>
        public int CurrentIndex { get { return _spellIds[_slot]; } }
        public SpellDef Current { get { return SpellDatabase.Spells[CurrentIndex]; } }
        /// <summary>法术栏位数量（初始 2 个）。</summary>
        public int Count { get { return _spellIds.Length; } }
        public int SlotCount { get { return _spellIds.Length; } }

        /// <summary>某个法术槽位对应的全局法术下标。</summary>
        public int GetSpellId(int slot)
        {
            int s = Mathf.Clamp(slot, 0, _spellIds.Length - 1);
            return _spellIds[s];
        }

        /// <summary>某个法术槽位上的法术定义。</summary>
        public SpellDef GetSlotDef(int slot)
        {
            return SpellDatabase.Spells[GetSpellId(slot)];
        }

        /// <summary>某个法术槽位的剩余冷却。</summary>
        public float SlotCooldownRemaining(int slot)
        {
            return CooldownRemaining(GetSpellId(slot));
        }

        /// <summary>投掷物出手点（与瞄准预览 AimGuide 使用的点一致）。</summary>
        public Vector2 ThrowOrigin
        {
            get
            {
                if (PlayerController.Instance != null) return PlayerController.Instance.ThrowOrigin;
                return (Vector2)transform.position + new Vector2(0f, 0.25f);
            }
        }

        /// <summary>按法术槽位取法术定义（0 / 1）。</summary>
        public SpellDef GetDef(int slot)
        {
            return GetSlotDef(slot);
        }

        public float CooldownRemaining(int index)
        {
            int i = Mathf.Clamp(index, 0, _cooldowns.Length - 1);
            return _cooldowns[i];
        }

        public bool IsReady(int index)
        {
            return CooldownRemaining(index) <= 0f;
        }

        private void Awake()
        {
            Instance = this;
            _cooldowns = new float[SpellDatabase.Spells.Length];
            _hitReduced = new float[SpellDatabase.Spells.Length];
            RefreshLoadout();
        }

        /// <summary>从存档读取法术栏位（起始默认 2 个；测试切换搭配时也可调用）。</summary>
        public void RefreshLoadout()
        {
            MetaProgress meta = GameManager.Instance != null ? GameManager.Instance.Meta : null;
            _spellIds = meta != null ? meta.GetSpellLoadout() : new[] { 0, 1 };
            _slot = 0;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Update()
        {
            if (GameManager.Instance != null && (GameManager.Instance.State != GameState.Playing || GameManager.Instance.Paused)) return;
            float dt = Time.deltaTime;
            for (int i = 0; i < _cooldowns.Length; i++)
            {
                if (_cooldowns[i] > 0f) _cooldowns[i] = Mathf.Max(0f, _cooldowns[i] - dt);
            }
        }

        /// <summary>Q 键：在已选的 2 个法术槽位之间轮换。</summary>
        public void Cycle()
        {
            if (_spellIds == null || _spellIds.Length == 0) return;
            _slot = (_slot + 1) % _spellIds.Length;
        }

        /// <summary>直接选中某个法术槽位（0 / 1）。</summary>
        public void SelectSlot(int slot)
        {
            if (_spellIds == null || _spellIds.Length == 0) return;
            _slot = Mathf.Clamp(slot, 0, _spellIds.Length - 1);
        }

        public void ResetCooldowns()
        {
            for (int i = 0; i < _cooldowns.Length; i++) _cooldowns[i] = 0f;
            if (_hitReduced != null)
            {
                for (int i = 0; i < _hitReduced.Length; i++) _hitReduced[i] = 0f;
            }
        }

        /// <summary>
        /// 回流 / 收割符石：减少所有冷却中法术的剩余冷却。
        /// respectBudget = true（回流）：同一技能两次施放之间，由回流减少的冷却不超过其基础冷却的 50%（防止技能无限刷新）；
        /// respectBudget = false（收割）：按击杀结算，不受该预算限制。
        /// </summary>
        public void ReduceCooldowns(float seconds, bool respectBudget = true)
        {
            if (seconds <= 0f || _cooldowns == null) return;
            for (int i = 0; i < _cooldowns.Length; i++)
            {
                if (_cooldowns[i] <= 0f) continue;
                if (respectBudget)
                {
                    float baseCd = SpellDatabase.Spells[i].cooldown;
                    float budget = 0.5f * baseCd - _hitReduced[i];
                    if (budget <= 0f) continue;
                    float red = Mathf.Min(seconds, Mathf.Min(_cooldowns[i], budget));
                    _cooldowns[i] -= red;
                    _hitReduced[i] += red;
                }
                else
                {
                    _cooldowns[i] = Mathf.Max(0f, _cooldowns[i] - seconds);
                }
            }
        }

        /// <summary>把鼠标目标点限制在最大施法距离与关卡边界内（预览与真实施法共用）。</summary>
        public Vector2 ClampCastTarget(Vector2 worldTarget)
        {
            Vector2 origin = transform.position;
            Vector2 delta = worldTarget - origin;
            if (delta.magnitude > maxCastDistance)
            {
                worldTarget = origin + delta.normalized * maxCastDistance;
            }

            if (LevelManager.Instance != null && LevelManager.Instance.Active && LevelManager.Instance.Def != null)
            {
                LevelDef def = LevelManager.Instance.Def;
                worldTarget.x = Mathf.Clamp(worldTarget.x, 0.5f, def.width - 0.5f);
                worldTarget.y = Mathf.Clamp(worldTarget.y, -1f, def.height - 0.5f);
            }
            return worldTarget;
        }

        /// <summary>只限制在关卡边界内（投掷法术不限制距离：抛物线要穿过真实鼠标准星）。</summary>
        public Vector2 ClampToLevel(Vector2 worldTarget)
        {
            if (LevelManager.Instance != null && LevelManager.Instance.Active && LevelManager.Instance.Def != null)
            {
                LevelDef def = LevelManager.Instance.Def;
                worldTarget.x = Mathf.Clamp(worldTarget.x, 0.5f, def.width - 0.5f);
                worldTarget.y = Mathf.Clamp(worldTarget.y, -1f, def.height - 0.5f);
            }
            return worldTarget;
        }

        /// <summary>对世界坐标 worldTarget 释放当前法术。冷却中返回 false。</summary>
        public bool TryCast(Vector2 worldTarget)
        {
            if (_cooldowns == null || _spellIds == null || _spellIds.Length == 0) return false;
            int spellIndex = _spellIds[_slot];
            if (spellIndex < 0 || spellIndex >= _cooldowns.Length) return false;
            if (_cooldowns[spellIndex] > 0f) return false;

            SpellWorld world = SpellWorld.Instance;
            if (world == null) return false;

            MetaProgress meta = GameManager.Instance != null ? GameManager.Instance.Meta : null;
            RuneRuntime runes = RuneRuntime.Instance;
            // 每个法术单独计算强化等级与满级被动
            float dmgMul = (meta != null ? meta.SpellDamageMultiplier(spellIndex) : 1f) * (runes != null ? runes.OutgoingDamageMul() : 1f);
            bool maxed = meta != null && meta.IsSpellMaxed(spellIndex);

            SpellDef spell = Current;

            // 迅捷符石：冷却缩短；迅捷 6 件「回响施法」：每 12 秒下一次施法不进入冷却
            float cdMul = 1f - (runes != null ? runes.SpellCooldownReduction() : 0f);
            float cd = spell.cooldown * Mathf.Clamp(cdMul, 0.55f, 1f);
            if (runes != null && runes.TryConsumeFreeCast()) cd = 0f;

            if (spell.id == SpellId.Fireball)
            {
                // 火球：直线弹道，到准星位置爆炸（受最大施法距离限制）
                Vector2 target = ClampCastTarget(worldTarget);
                _cooldowns[spellIndex] = cd;
                _hitReduced[spellIndex] = 0f;
                world.Enqueue(spell.id, target, dmgMul, maxed);
            }
            else
            {
                // 投掷法术：抛物线精确穿过准星，落到准星下方最近平台的顶面上
                Vector2 cursor = ClampToLevel(worldTarget);
                Vector2 origin = ThrowOrigin;
                _cooldowns[spellIndex] = cd;
                _hitReduced[spellIndex] = 0f;
                // 预览与施法共用 LevelManager.ResolveThrow，保证所见即所得
                ThrowSolver.Solution s = (LevelManager.Instance != null && LevelManager.Instance.Active)
                    ? LevelManager.Instance.ResolveThrow(origin, cursor, SpellDatabase.ThrowGravity)
                    : ThrowSolver.Direct(origin, cursor, SpellDatabase.ThrowGravity);
                world.ThrowSpell(spell.id, s, dmgMul, maxed);
            }
            return true;
        }
    }
}
