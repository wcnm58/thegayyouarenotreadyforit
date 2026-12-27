using System;

namespace EmberCorridor
{
    /// <summary>
    /// 一把武器的运行时状态：当前弹药、冷却、是否在装填、装填进度。
    /// 刻意不引用 UnityEngine —— 这样可以直接用 dotnet 做单元测试。
    /// PlayerShooter 为每把枪各持有一个实例，切枪时状态互不影响。
    ///
    /// 装填规则（v4.5）：
    /// - 装填时长取决于「已使用子弹数」：ReloadDuration = reloadTime × 已用子弹数 / 弹匣上限，
    ///   即剩余未使用子弹越多、装填越快；打空后补满整匣 = reloadTime（最长）。
    /// - 装填过程中只要弹匣里还有剩余子弹，仍然可以开火（CanFire 不再要求 !IsReloading）；
    ///   开火会取消本次装填并消耗 1 发，之后按常规规则重新进入停火延迟 / 空仓装填。
    /// - 打空最后一发立刻进入整匣装填（不等停火延迟）；未打空时停火 reloadDelay 秒后自动装填。
    /// </summary>
    public class WeaponRuntime
    {
        public readonly WeaponDef Def;

        /// <summary>弹匣上限（基础弹匣 + 贯通符石 4 件的 +2）。</summary>
        public readonly int MaxAmmo;
        /// <summary>装填时间倍率（贯通 4 件 0.85；站在可破坏高台上时由 PlayerShooter 再乘 0.85，v4.8）。</summary>
        public float ReloadMul { get; set; }
        private readonly float _fireIntervalMul; // 射击间隔倍率（风语 4 件 1/1.15）

        /// <summary>当前弹匣里的子弹数。</summary>
        public int Ammo { get; private set; }

        /// <summary>距离下一次可以开火还剩多少秒。</summary>
        public float Cooldown { get; private set; }

        /// <summary>是否正在装填。</summary>
        public bool IsReloading { get; private set; }

        /// <summary>装填还剩多少秒。</summary>
        public float ReloadRemaining { get; private set; }

        /// <summary>本次装填的总时长（按开始装填时的已用子弹数计算，用于画进度条）。</summary>
        public float ReloadTotal { get; private set; }

        /// <summary>本次装填要补几发（= 开始装填时的已使用子弹数；未在装填时为 0）。</summary>
        public int ReloadBullets { get; private set; }

        /// <summary>距离停火自动装填的倒计时。</summary>
        private float _reloadDelayTimer;

        public WeaponRuntime(WeaponDef def, int magBonus = 0, float reloadMul = 1f, float fireIntervalMul = 1f)
        {
            if (def == null) throw new ArgumentNullException("def");
            Def = def;
            MaxAmmo = def.magSize + (magBonus > 0 ? magBonus : 0);
            ReloadMul = reloadMul > 0f ? reloadMul : 1f;
            _fireIntervalMul = fireIntervalMul > 0f ? fireIntervalMul : 1f;
            Ammo = MaxAmmo;
            Cooldown = 0f;
            IsReloading = false;
            ReloadRemaining = 0f;
            ReloadTotal = 0f;
            ReloadBullets = 0;
            _reloadDelayTimer = 0f;
        }

        /// <summary>
        /// 装填总时长：整匣装填时间 × 已使用子弹数 / 弹匣上限（剩余未使用子弹越多越短；打空补满 = 整匣时间）。
        /// </summary>
        public static float ReloadDuration(WeaponDef def, int maxAmmo, int usedBullets, float reloadMul = 1f)
        {
            if (def == null || maxAmmo <= 0) return 0f;
            int used = usedBullets < 1 ? 1 : (usedBullets > maxAmmo ? maxAmmo : usedBullets);
            float mul = reloadMul > 0f ? reloadMul : 1f;
            return def.reloadTime * ((float)used / maxAmmo) * mul;
        }

        /// <summary>v5.7：本武器是否为「无限弹药 / 无需装填」（弓箭）。</summary>
        public bool NoReload { get { return Def != null && Def.noReload; } }

        /// <summary>现在是否能开火：冷却好了且还有子弹；无限弹药武器只受冷却限制。装填中只要还有剩余子弹也能开火（会取消本次装填）。</summary>
        public bool CanFire
        {
            get { return Cooldown <= 0f && (NoReload || Ammo > 0); }
        }

        /// <summary>当前是否处于「还有剩余子弹的装填中」（此时可以开火打断装填）。</summary>
        public bool CanFireWhileReloading
        {
            get { return !NoReload && IsReloading && Ammo > 0; }
        }

        /// <summary>装填进度 0~1，未在装填时返回 0。</summary>
        public float ReloadProgress
        {
            get
            {
                if (!IsReloading || ReloadTotal <= 0f) return 0f;
                float p = 1f - (ReloadRemaining / ReloadTotal);
                if (p < 0f) return 0f;
                if (p > 1f) return 1f;
                return p;
            }
        }

        /// <summary>
        /// 尝试开火：成功则消耗 1 发子弹并返回 true。
        /// - 装填中且还有剩余子弹：取消本次装填并直接打出这发（打空则立刻进入整匣装填，否则进入停火延迟）。
        /// - 打空最后一发时立刻进入整匣装填；未打空时只记录停火延迟，停火超过 reloadDelay 才会自动装填。
        /// </summary>
        public bool TryFire()
        {
            if (!CanFire) return false;

            // v5.7 无限弹药 / 无需装填（弓箭）：不消耗弹匣、不进入装填，只走射击间隔冷却
            if (NoReload)
            {
                Ammo = MaxAmmo;
                Cooldown = Def.fireInterval * _fireIntervalMul;
                return true;
            }

            // 装填中开火：中断本次装填，使用弹匣里剩余的子弹
            if (IsReloading) CancelReload();

            Ammo--;
            Cooldown = Def.fireInterval * _fireIntervalMul;

            if (Ammo <= 0)
            {
                StartReload();
            }
            else
            {
                _reloadDelayTimer = Def.reloadDelay;
            }
            return true;
        }

        /// <summary>
        /// 每帧推进时间。所有武器每帧都应该调用，哪怕当前没拿着它，
        /// 这样切走时正在装填的枪也会在后台装好。
        /// </summary>
        public void Tick(float dt)
        {
            if (dt < 0f) dt = 0f;

            if (Cooldown > 0f) Cooldown = Math.Max(0f, Cooldown - dt);

            // v5.7 无限弹药 / 无需装填：弹药常驻满值，永不进入装填
            if (NoReload)
            {
                Ammo = MaxAmmo;
                IsReloading = false;
                ReloadRemaining = 0f;
                ReloadTotal = 0f;
                ReloadBullets = 0;
                _reloadDelayTimer = 0f;
                return;
            }

            if (IsReloading)
            {
                ReloadRemaining -= dt;
                if (ReloadRemaining <= 0f)
                {
                    ReloadRemaining = 0f;
                    ReloadTotal = 0f;
                    ReloadBullets = 0;
                    IsReloading = false;
                    Ammo = MaxAmmo;
                }
                return;
            }

            // 没在装填、但弹匣不满 → 停火计时结束后自动开始装填
            if (Ammo < MaxAmmo)
            {
                if (_reloadDelayTimer > 0f)
                {
                    _reloadDelayTimer -= dt;
                }
                else
                {
                    StartReload();
                }
            }
        }

        /// <summary>按下 R 时调用：立刻开始装填（弹匣满或已在装填则无效）。</summary>
        public void ForceReload()
        {
            if (NoReload) { Ammo = MaxAmmo; return; }   // v5.7：无限弹药武器无需装填
            if (IsReloading || Ammo >= MaxAmmo) return;
            StartReload();
        }

        /// <summary>重置为满弹匣（开局 / 复活时用）。</summary>
        public void Refill()
        {
            Ammo = MaxAmmo;
            Cooldown = 0f;
            IsReloading = false;
            ReloadRemaining = 0f;
            ReloadTotal = 0f;
            ReloadBullets = 0;
            _reloadDelayTimer = 0f;
        }

        /// <summary>开始装填：时长按当前已使用子弹数计算（剩余越多越短）。</summary>
        private void StartReload()
        {
            int used = MaxAmmo - Ammo;
            if (used <= 0) return;
            IsReloading = true;
            ReloadBullets = used;
            ReloadTotal = ReloadDuration(Def, MaxAmmo, used, ReloadMul);
            ReloadRemaining = ReloadTotal;
            _reloadDelayTimer = 0f;
        }

        /// <summary>取消当前装填（装填中开火时调用）：不补弹，进度清零。</summary>
        private void CancelReload()
        {
            IsReloading = false;
            ReloadRemaining = 0f;
            ReloadTotal = 0f;
            ReloadBullets = 0;
        }
    }
}
