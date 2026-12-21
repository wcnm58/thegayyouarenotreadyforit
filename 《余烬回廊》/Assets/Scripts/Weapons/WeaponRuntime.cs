using System;

namespace EmberCorridor
{
    /// <summary>
    /// 一把武器的运行时状态：当前弹药、冷却、是否在装填、装填进度。
    /// 刻意不引用 UnityEngine —— 这样可以直接用 dotnet 做单元测试。
    /// PlayerShooter 为每把枪各持有一个实例，切枪时状态互不影响。
    /// </summary>
    public class WeaponRuntime
    {
        public readonly WeaponDef Def;

        /// <summary>弹匣上限（基础弹匣 + 贯通符石 4 件的 +2）。</summary>
        public readonly int MaxAmmo;
        private readonly float _reloadMul;       // 装填时间倍率（贯通 4 件 0.85）
        private readonly float _fireIntervalMul; // 射击间隔倍率（风语 4 件 1/1.15）

        /// <summary>当前弹匣里的子弹数。</summary>
        public int Ammo { get; private set; }

        /// <summary>距离下一次可以开火还剩多少秒。</summary>
        public float Cooldown { get; private set; }

        /// <summary>是否正在装填。</summary>
        public bool IsReloading { get; private set; }

        /// <summary>装填还剩多少秒。</summary>
        public float ReloadRemaining { get; private set; }

        /// <summary>本次装填的总时长（用于画进度条）。</summary>
        public float ReloadTotal { get; private set; }

        /// <summary>距离停火自动装填的倒计时。</summary>
        private float _reloadDelayTimer;

        public WeaponRuntime(WeaponDef def, int magBonus = 0, float reloadMul = 1f, float fireIntervalMul = 1f)
        {
            if (def == null) throw new ArgumentNullException("def");
            Def = def;
            MaxAmmo = def.magSize + (magBonus > 0 ? magBonus : 0);
            _reloadMul = reloadMul > 0f ? reloadMul : 1f;
            _fireIntervalMul = fireIntervalMul > 0f ? fireIntervalMul : 1f;
            Ammo = MaxAmmo;
            Cooldown = 0f;
            IsReloading = false;
            ReloadRemaining = 0f;
            ReloadTotal = 0f;
            _reloadDelayTimer = 0f;
        }

        /// <summary>现在是否能开火（没在装填、冷却好了、有子弹）。</summary>
        public bool CanFire
        {
            get { return !IsReloading && Cooldown <= 0f && Ammo > 0; }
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
        /// 打空最后一发时立刻进入「空仓装填」（更快）；
        /// 未打空时只记录一个停火延迟，停火超过 reloadDelay 才会自动补满。
        /// </summary>
        public bool TryFire()
        {
            if (!CanFire) return false;

            Ammo--;
            Cooldown = Def.fireInterval * _fireIntervalMul;

            if (Ammo <= 0)
            {
                StartReload(true);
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

            if (IsReloading)
            {
                ReloadRemaining -= dt;
                if (ReloadRemaining <= 0f)
                {
                    ReloadRemaining = 0f;
                    ReloadTotal = 0f;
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
                    StartReload(Ammo <= 0);
                }
            }
        }

        /// <summary>按下 R 时调用：立刻开始装填（弹匣满或已在装填则无效）。</summary>
        public void ForceReload()
        {
            if (IsReloading || Ammo >= MaxAmmo) return;
            StartReload(Ammo <= 0);
        }

        /// <summary>重置为满弹匣（开局 / 复活时用）。</summary>
        public void Refill()
        {
            Ammo = MaxAmmo;
            Cooldown = 0f;
            IsReloading = false;
            ReloadRemaining = 0f;
            ReloadTotal = 0f;
            _reloadDelayTimer = 0f;
        }

        private void StartReload(bool empty)
        {
            IsReloading = true;
            ReloadTotal = (empty ? Def.reloadEmptyTime : Def.reloadTime) * _reloadMul;
            ReloadRemaining = ReloadTotal;
            _reloadDelayTimer = 0f;
        }
    }
}
