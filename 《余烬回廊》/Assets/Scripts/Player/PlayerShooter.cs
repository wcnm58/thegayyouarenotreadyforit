using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 玩家武器槽（战前准备选择的 2 个武器栏位 + 2 个法术栏位）：
    /// - 鼠标瞄准，角色朝向跟随鼠标
    /// - 左键使用当前槽位：枪械模式开枪（按住连发），法术模式对鼠标位置施法
    /// - 数字键 1 / 2 / 3 选当前模式下的栏位（武器模式选武器栏位，法术模式选法术栏位，共用 1234）；
    ///   Q 在「武器 / 法术」两种模式之间切换
    /// - 切换槽位 / 选枪都有 0.22 秒前摇，期间不能攻击
    /// - R 手动装填；每把枪弹药与装填状态独立保存在 WeaponRuntime 里
    /// - 高地优势（v4.8）：站在任意高处的平台且朝下射击 → 伤害 +15%、弹道零扩散（薄平台 / 矮墙顶）；
    ///   站在可破坏高台上更强：伤害 +25%、弹道零扩散、装填时间 −15%
    /// </summary>
    public class PlayerShooter : MonoBehaviour
    {
        public static PlayerShooter Instance { get; private set; }

        public enum WeaponMode
        {
            Gun,
            Spell
        }

        [Header("模型引用")]
        [Tooltip("方块小人的「枪」占位方块：跟随鼠标方向旋转")]
        public Transform weaponVisual;

        [Tooltip("切换枪械 / 法术槽位的前摇时间")]
        public float weaponSwitchDelay = 0.22f;

        /// <summary>高地优势：薄平台 / 矮墙顶（档位 1）朝下射击的伤害加成。</summary>
        public const float HighGroundThinBonus = 0.15f;
        /// <summary>高地优势：可破坏高台（档位 2）朝下射击的伤害加成。</summary>
        public const float HighGroundHighBonus = 0.25f;
        /// <summary>可破坏高台：站在上面时装填时间倍率（−15%）。</summary>
        public const float HighGroundReloadMul = 0.85f;

        private WeaponRuntime[] _allGuns;   // 全部武器运行时（按全局武器下标：0 弓 / 1 火枪 / 2 火炮 / 3 炸药 / 4 烟花炮）
        private float[] _baseReloadMul;     // 每把枪的基准装填倍率（贯通 4 件 0.85；高台加成在此基础上再乘）
        private float _lastHighGroundHintTime = -99f;
        private int[] _weaponIds;           // 当前武器栏位里的 2 个全局武器下标（按选择顺序）
        private int _slot;                  // 当前武器槽位 0..1
        private WeaponMode _mode = WeaponMode.Gun;
        private float _switchTimer;
        private PlayerController _player;
        private SpellCaster _spells;
        private Camera _cam;
        private Vector2 _aimDir = Vector2.right;

        public WeaponRuntime CurrentGun { get { return _allGuns[CurrentGunIndex]; } }
        /// <summary>当前武器槽位对应的全局武器下标（0 弓 / 1 火枪 / 2 火炮 / 3 炸药 / 4 烟花炮）。</summary>
        public int CurrentGunIndex { get { return _weaponIds[_slot]; } }
        /// <summary>当前激活的武器槽位（0 或 1）。</summary>
        public int CurrentSlot { get { return _slot; } }
        /// <summary>武器栏位数量（初始 2 个）。</summary>
        public int GunCount { get { return _weaponIds != null ? _weaponIds.Length : 0; } }
        /// <summary>全部武器数量（含未选入栏位的）。</summary>
        public int TotalGunCount { get { return _allGuns != null ? _allGuns.Length : 0; } }
        public WeaponMode Mode { get { return _mode; } }
        public float SwitchTimer { get { return _switchTimer; } }
        public Vector2 AimDir { get { return _aimDir; } }
        /// <summary>当前所在地形的高地档位（0 地面 / 1 薄平台或矮墙顶 / 2 可破坏高台）。</summary>
        public int HighGroundTier { get { return _player != null ? _player.HighGroundTier : 0; } }
        /// <summary>当前是否站在任意高处平台（HUD 提示用）。</summary>
        public bool OnHighGround { get { return HighGroundTier > 0; } }
        /// <summary>档位对应的朝下射击伤害加成。</summary>
        public static float HighGroundBonusFor(int tier)
        {
            if (tier >= 2) return HighGroundHighBonus;
            if (tier == 1) return HighGroundThinBonus;
            return 0f;
        }

        /// <summary>按武器槽位取武器运行时（0 / 1 对应栏位顺序，不是全局武器下标）。</summary>
        public WeaponRuntime GetGun(int slot)
        {
            if (_allGuns == null || _weaponIds == null || slot < 0 || slot >= _weaponIds.Length) return null;
            return _allGuns[_weaponIds[slot]];
        }

        /// <summary>按武器槽位取全局武器下标。</summary>
        public int GetGunId(int slot)
        {
            if (_weaponIds == null || slot < 0 || slot >= _weaponIds.Length) return -1;
            return _weaponIds[slot];
        }

        private void Awake()
        {
            Instance = this;
            _player = GetComponent<PlayerController>();
            _spells = GetComponent<SpellCaster>();

            MetaProgress meta = GameManager.Instance != null ? GameManager.Instance.Meta : null;
            _weaponIds = meta != null ? meta.GetWeaponLoadout() : new[] { 0, 1 };

            WeaponDef[] defs = WeaponDatabase.Guns;
            _allGuns = new WeaponRuntime[defs.Length];
            _baseReloadMul = new float[defs.Length];
            for (int i = 0; i < defs.Length; i++)
            {
                // 攻击 4 / 6 件武器强化按当前武器结算：给每把枪单独 BuildLoadout(i)，只有匹配的武器拿到对应强化
                RuneLoadout lo = meta != null ? meta.BuildLoadout(i) : null;
                int magBonus = lo != null ? lo.WeaponMagBonus : 0;
                float reloadMul = lo != null ? lo.WeaponReloadMul : 1f;
                float fireMul = lo != null && lo.WeaponFireRateBonus > 0f ? 1f / (1f + lo.WeaponFireRateBonus) : 1f;
                _baseReloadMul[i] = reloadMul;
                _allGuns[i] = new WeaponRuntime(defs[i], magBonus, reloadMul, fireMul);
            }
            _slot = 0;
            _mode = WeaponMode.Gun;
        }

        /// <summary>重新读取存档里的武器栏位（准备界面确认后进入关卡时由新 Player 自动读取；测试切换搭配时也可调用）。</summary>
        public void RefreshLoadout()
        {
            MetaProgress meta = GameManager.Instance != null ? GameManager.Instance.Meta : null;
            _weaponIds = meta != null ? meta.GetWeaponLoadout() : new[] { 0, 1 };
            _slot = 0;
            _mode = WeaponMode.Gun;
            _switchTimer = 0f;
        }

        private void Start()
        {
            _cam = Camera.main;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Update()
        {
            if (GameManager.Instance != null && GameManager.Instance.Paused) return;
            float dt = Time.deltaTime;

            if (_player == null) return;

            // v4.8：站在可破坏高台上 → 所有枪的装填时间 ×0.85（新开始的装填按当前所在位置结算）
            bool onHighPlatform = _player.OnBreakablePlatform;
            if (_allGuns != null)
            {
                for (int i = 0; i < _allGuns.Length; i++)
                {
                    _allGuns[i].ReloadMul = _baseReloadMul[i] * (onHighPlatform ? HighGroundReloadMul : 1f);
                }
            }

            // 所有枪每帧推进计时：切走的枪若在装填，也会在后台装完
            if (_allGuns != null)
            {
                for (int i = 0; i < _allGuns.Length; i++) _allGuns[i].Tick(dt);
            }
            if (_switchTimer > 0f) _switchTimer -= dt;

            bool playing = GameManager.Instance == null || GameManager.Instance.State == GameState.Playing;
            if (!playing || (_player.Health != null && _player.Health.IsDead))
            {
                _player.ShootingSlow = false;
                return;
            }

            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;

            // ---------- 数字键 1 / 2 / 3 / 4：选当前模式下的栏位（武器与法术共用）----------
            int keyCount = _mode == WeaponMode.Gun
                ? _weaponIds.Length
                : (_spells != null ? _spells.SlotCount : 0);
            keyCount = Mathf.Min(keyCount, 4);
            for (int i = 0; i < keyCount; i++)
            {
                if (!Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha1 + i))) continue;
                if (_mode == WeaponMode.Gun) SelectSlot(i);
                else SelectSpellSlot(i);
            }

            // ---------- Q：切换武器 / 法术模式 ----------
            if (Input.GetKeyDown(KeyCode.Q)) ToggleMode();

            // ---------- R：手动装填当前枪 ----------
            if (Input.GetKeyDown(KeyCode.R)) CurrentGun.ForceReload();

            // ---------- 鼠标瞄准 ----------
            Vector3 mouseWorld = _cam.ScreenToWorldPoint(Input.mousePosition);
            Vector2 toMouse = (Vector2)mouseWorld - (Vector2)transform.position;
            if (toMouse.sqrMagnitude > 0.0001f)
            {
                _aimDir = toMouse.normalized;
                _player.Facing = _aimDir.x >= 0f ? 1 : -1;
            }
            UpdateWeaponVisual();

            // ---------- 左键攻击 ----------
            // 开局 0.12 秒内忽略鼠标按下：避免在营地点「进入关卡」的那一下顺手打出一枪
            float playingTime = GameManager.Instance != null ? GameManager.Instance.PlayingTime : 1f;
            bool holdingFire = Input.GetMouseButton(0) && playingTime > 0.12f;
            _player.ShootingSlow = holdingFire && _mode == WeaponMode.Gun;

            if (!holdingFire || _switchTimer > 0f) return;

            if (_mode == WeaponMode.Gun)
            {
                if (CurrentGun.TryFire()) FireGun(CurrentGun.Def, mouseWorld);
            }
            else if (_spells != null)
            {
                _spells.TryCast(mouseWorld);
            }
        }

        /// <summary>选武器槽位（数字键 1 / 2 与测试共用）：slotIndex 为栏位 0 或 1，切换有前摇。</summary>
        public void SelectSlot(int slotIndex)
        {
            if (_weaponIds == null || slotIndex < 0 || slotIndex >= _weaponIds.Length) return;
            if (slotIndex == _slot && _mode == WeaponMode.Gun) return;
            _slot = slotIndex;
            _mode = WeaponMode.Gun;
            _switchTimer = weaponSwitchDelay;
        }

        /// <summary>兼容旧调用：参数现在是武器槽位（0 / 1），等同于 SelectSlot。</summary>
        public void SelectGun(int slotIndex)
        {
            SelectSlot(slotIndex);
        }

        /// <summary>Q 键：在武器模式与法术模式之间切换（各自保留上次选中的栏位）。</summary>
        public void ToggleMode()
        {
            _mode = _mode == WeaponMode.Gun ? WeaponMode.Spell : WeaponMode.Gun;
            _switchTimer = weaponSwitchDelay;
        }

        /// <summary>数字键（法术模式）：选中第 slotIndex 个法术栏位并切到法术模式。</summary>
        public void SelectSpellSlot(int slotIndex)
        {
            if (_spells == null || slotIndex < 0 || slotIndex >= _spells.SlotCount) return;
            if (_mode == WeaponMode.Spell && _spells.CurrentSlot == slotIndex) return;
            _spells.SelectSlot(slotIndex);
            _mode = WeaponMode.Spell;
            _switchTimer = weaponSwitchDelay;
        }

        /// <summary>轮换法术并切到法术槽（旧接口与测试共用）。</summary>
        public void CycleSpell()
        {
            if (_spells == null) return;
            _spells.Cycle();
            _mode = WeaponMode.Spell;
            _switchTimer = weaponSwitchDelay;
        }

        /// <summary>武器方块跟随瞄准方向旋转并贴在身前。</summary>
        private void UpdateWeaponVisual()
        {
            if (weaponVisual == null) return;
            weaponVisual.localPosition = new Vector3(_aimDir.x * 0.48f, 0.1f + _aimDir.y * 0.20f, 0f);
            float angle = Mathf.Atan2(_aimDir.y, _aimDir.x) * Mathf.Rad2Deg;
            weaponVisual.localRotation = Quaternion.Euler(0f, 0f, angle);
        }

        private void FireGun(WeaponDef def, Vector2 aimTarget)
        {
            MetaProgress meta = GameManager.Instance != null ? GameManager.Instance.Meta : null;
            RuneRuntime runes = RuneRuntime.Instance;
            RuneLoadout lo = runes != null ? runes.Loadout : null;
            int weaponId = CurrentGunIndex;   // 全局武器下标：0 弓 / 1 火枪 / 2 火炮 / 3 炸药 / 4 烟花炮
            bool maxedPassive = meta != null && meta.IsWeaponMaxed(weaponId);   // 每把武器单独计算满级被动

            // 伤害倍率：该武器的独立强化等级 × 符石（攻击类增伤）× 当前武器的绑定符石（风语 / 贯通 / 震爆 / 爆裂）
            float dmgMul = (meta != null ? meta.WeaponDamageMultiplier(weaponId) : 1f)
                         * (runes != null ? runes.OutgoingDamageMul() : 1f)
                         * (runes != null ? runes.WeaponDamageMul() : 1f);

            // 炸药：抛物线投掷物。抛物线从出手点出发、精确穿过鼠标准星，再落到准星下方最近平台上；
            // 与瞄准预览 AimGuide 共用 LevelManager.ResolveThrow，保证预览线、实际弹道、落点完全一致。
            if (def.kind == ProjectileKind.Bomb)
            {
                Vector2 throwOrigin = _player.ThrowOrigin;
                float gravity = 9.81f * Mathf.Max(0.05f, def.gravityScale);
                ThrowSolver.Solution sol = (LevelManager.Instance != null && LevelManager.Instance.Active)
                    ? LevelManager.Instance.ResolveThrow(throwOrigin, aimTarget, gravity)
                    : ThrowSolver.Direct(throwOrigin, aimTarget, gravity);
                float radiusMul = 1f + (lo != null && weaponId == 3 ? lo.WeaponRadiusBonus : 0f);
                // 攻击 6 件终极效果（炸药）：二次爆破 —— 爆炸 0.4 秒后原地再爆炸一次（50% 伤害、70% 范围）
                bool doubleBomb = lo != null && weaponId == 3 && lo.Set6(RuneCategory.Attack);
                Projectile.LaunchThrown(def, sol, dmgMul, false, false, radiusMul, doubleBomb);
                return;
            }

            // 高地优势（v4.8）：站在任意高处平台（薄平台 / 矮墙顶 +15%，可破坏高台 +25%）且朝下射击 → 伤害加成、弹道零扩散
            // 注意 Unity 里 y 轴向上，所以「朝下」是 _aimDir.y < -0.35
            float bonus = 0f;
            float spread = def.spreadDeg;
            int highTier = HighGroundTier;
            if (highTier > 0 && _aimDir.y < -0.35f)
            {
                bonus = HighGroundBonusFor(highTier);
                spread = 0f;
                // 飘字反馈：让高地收益一眼可见（节流，避免连发刷屏）
                if (Time.time - _lastHighGroundHintTime > 0.7f)
                {
                    _lastHighGroundHintTime = Time.time;
                    string label = highTier >= 2 ? "高台 +25%" : "高地 +15%";
                    FloatingText.Spawn((Vector2)transform.position + Vector2.up * 1.25f, label,
                        highTier >= 2 ? new Color(1f, 0.80f, 0.42f, 1f) : new Color(0.62f, 0.95f, 0.72f, 1f), 0.8f);
                }
            }

            Vector2 origin = (Vector2)transform.position + _aimDir * 0.48f;
            float baseAngle = Mathf.Atan2(_aimDir.y, _aimDir.x) * Mathf.Rad2Deg;
            float deg = baseAngle + Random.Range(-spread, spread);
            float rad = deg * Mathf.Deg2Rad;
            Vector2 dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));

            BreakablePlatform standingOn = _player.OnBreakablePlatform ? _player.GroundBreakable : null;

            // 攻击 4 件当前武器强化（火炮）：溅射范围 +25%；攻击 6 件终极效果：震荡（溅射击退 + 眩晕 0.5 秒）
            float splashMul = 1f + (lo != null && weaponId == 2 ? lo.WeaponSplashBonus : 0f);
            bool stunSplash = lo != null && weaponId == 2 && lo.Set6(RuneCategory.Attack);
            // 攻击 6 件终极效果（火枪）：「贯穿」子弹穿透敌人
            bool pierce = lo != null && weaponId == 1 && lo.Set6(RuneCategory.Attack);

            // 烟花炮满级被动：灼烧命中的敌人（每秒 5% 最大生命，持续 3 秒）
            bool fireworkBurn = def.kind == ProjectileKind.Firework && maxedPassive;
            // v5.6 弓箭满级被动：主箭无限穿透、命中首个目标 150% 伤害，并额外射出 2 支无限穿透箭矢（上下 30°）
            bool bowPassive = def.kind == ProjectileKind.Arrow && maxedPassive;
            // v4.7 烟花炮专属符石联动：攻击 4 件路径爆炸范围 +15%；攻击 6 件「连环爆」终点爆炸后再触发一次小型二次爆炸
            float fwPathRadiusMul = 1f + (lo != null && weaponId == 4 ? lo.WeaponFireworkBlastBonus : 0f);
            bool fwSecondary = lo != null && weaponId == 4 && lo.Set6(RuneCategory.Attack);
            Projectile.Launch(def, origin, dir, false, dmgMul * (1f + bonus), false, false, standingOn,
                splashMul, 1f, pierce, stunSplash, false, fireworkBurn, fwPathRadiusMul, fwSecondary,
                bowPassive, bowPassive ? WeaponDatabase.BowMaxPassiveFirstHitMul : 1f, bowPassive);

            // v5.6 弓箭满级被动：每次射击额外射出 2 支无限穿透箭矢（各 100% 普通箭矢伤害），与主箭成上下 30° 分散
            // v5.7：3 支箭都带「索敌」——未命中敌人的箭会在屏幕内拐弯追踪其他敌人（≤90° 弹道限制）
            if (bowPassive)
            {
                for (int k = -1; k <= 1; k += 2)
                {
                    float a = (deg + k * WeaponDatabase.BowMaxPassiveSpreadDeg) * Mathf.Deg2Rad;
                    Vector2 d2 = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    Projectile.Launch(def, origin, d2, false, dmgMul * (1f + bonus) * WeaponDatabase.BowMaxPassiveExtraDamageMul,
                        false, false, standingOn, splashMul, 1f, false, false, false, false, 1f, false,
                        true, 1f, true);
                }
            }

            // 攻击 6 件终极效果（弓箭）：「箭雨」——每第 5 发箭额外射出 2 支散射箭（各 60% 伤害）
            if (weaponId == 0 && runes != null && runes.OnBowShot())
            {
                for (int k = -1; k <= 1; k += 2)
                {
                    float a = (baseAngle + k * 15f) * Mathf.Deg2Rad;
                    Vector2 d2 = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    Projectile.Launch(def, origin, d2, false, dmgMul * (1f + bonus) * 0.6f, false, false, standingOn);
                }
                FloatingText.Spawn((Vector2)transform.position + Vector2.up * 1.1f, "箭雨",
                    new Color(1f, 0.86f, 0.52f, 1f), 0.85f);
            }
        }
    }
}
