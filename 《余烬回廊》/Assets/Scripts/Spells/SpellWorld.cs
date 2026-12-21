using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 法术结算中心（挂在 GameManager 物体上，随场景常驻）：
    /// - 火球：延迟 0.08 秒在目标点直接结算（Enqueue）
    /// - 寒霜 / 磐岩 / 毒药：投掷法术瓶，沿抛物线飞到落点后调用 ResolveLanding 结算（ThrowSpell）
    /// - 负责生成 / 清理冰山、岩土山、毒云、法术瓶，并结算火球与磐岩的即时伤害
    /// 具体持续效果由 Iceberg / RockWall / PoisonCloud 自己的 Update 驱动。
    /// </summary>
    public class SpellWorld : MonoBehaviour
    {
        public static SpellWorld Instance { get; private set; }

        private struct PendingCast
        {
            public SpellId id;
            public Vector2 pos;
            public float dmgMul;
            public bool maxed;
            public float delay;
        }

        private readonly List<PendingCast> _pending = new List<PendingCast>();

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>延迟后在指定点直接结算（火球走这里；其他法术保留给测试 / 兼容旧调用）。</summary>
        public void Enqueue(SpellId id, Vector2 pos, float dmgMul, bool maxed)
        {
            float delay = SpellDatabase.FireballDelay;
            if (id == SpellId.Frost) delay = SpellDatabase.FrostDelay;
            else if (id == SpellId.Rock) delay = SpellDatabase.RockDelay;
            else if (id == SpellId.Poison) delay = SpellDatabase.PoisonDelay;

            _pending.Add(new PendingCast { id = id, pos = pos, dmgMul = dmgMul, maxed = maxed, delay = delay });
        }

        /// <summary>
        /// 投掷法术：生成法术瓶，沿抛物线解 solution 从出手点飞过准星并落到 landing，落地后结算效果。
        /// 返回飞行时间（秒）。
        /// </summary>
        public float ThrowSpell(SpellId id, ThrowSolver.Solution solution, float dmgMul, bool maxed)
        {
            SpellBottle.Launch(id, solution, dmgMul, maxed);
            return solution.flightTime;
        }

        /// <summary>法术瓶落地：在落点结算对应法术。</summary>
        public void ResolveLanding(SpellId id, Vector2 pos, float dmgMul, bool maxed)
        {
            ResolveAt(id, pos, dmgMul, maxed);
        }

        private void Update()
        {
            if (GameManager.Instance == null || GameManager.Instance.State != GameState.Playing || GameManager.Instance.Paused) return;

            float dt = Time.deltaTime;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                PendingCast c = _pending[i];
                c.delay -= dt;
                if (c.delay <= 0f)
                {
                    _pending.RemoveAt(i);
                    ResolveAt(c.id, c.pos, c.dmgMul, c.maxed);
                }
                else
                {
                    _pending[i] = c;
                }
            }
        }

        private void ResolveAt(SpellId id, Vector2 pos, float dmgMul, bool maxed)
        {
            switch (id)
            {
                case SpellId.Fireball: ResolveFireball(pos, dmgMul); break;
                case SpellId.Frost: ResolveFrost(pos, dmgMul, maxed); break;
                case SpellId.Rock: ResolveRock(pos, dmgMul, maxed); break;
                case SpellId.Poison: ResolvePoison(pos, dmgMul, maxed); break;
            }
        }

        private static float TouchRadius(Enemy e)
        {
            return Mathf.Min(e.Width, e.Height) * 0.35f;
        }

        /// <summary>把落点吸附到正下方最近的地面 / 平台顶面；落点本身就在平台顶面时结果不变（幂等）。</summary>
        private static Vector2 SnapToGround(Vector2 pos)
        {
            float topY;
            if (LevelManager.Instance != null && LevelManager.Instance.TryFindGroundTopBelow(pos.x, pos.y + 0.8f, out topY))
            {
                return new Vector2(pos.x, topY);
            }
            return pos;
        }

        private void ResolveFireball(Vector2 pos, float dmgMul)
        {
            float radius = SpellDatabase.FireballRadius;
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                if (Vector2.Distance(e.Center, pos) <= radius + TouchRadius(e))
                {
                    e.TakeDamage(SpellDatabase.FireballDamage * dmgMul, DamageSource.Spell, 0f);
                }
            }
            FlashEffect.Spawn(pos, radius, new Color(1f, 0.55f, 0.2f, 0.9f), 0.26f);
            CameraFollow.Shake(0.25f, 0.14f);
        }

        private void ResolveFrost(Vector2 pos, float dmgMul, bool maxed)
        {
            Vector2 ground = SnapToGround(pos);
            // 落地先来一圈减速，0.35 秒后冰山成形再冰冻
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e == null || !e.IsAlive) continue;
                if (Vector2.Distance(e.Center, ground) <= SpellDatabase.FrostSlowRadius + TouchRadius(e))
                {
                    e.ApplySlow(SpellDatabase.FrostSlowDuration, SpellDatabase.FrostSlowFactor);
                }
            }
            Iceberg.Spawn(ground, dmgMul, maxed);
        }

        private void ResolveRock(Vector2 pos, float dmgMul, bool maxed)
        {
            Vector2 ground = SnapToGround(pos);
            Vector2 center = new Vector2(ground.x, ground.y + SpellDatabase.RockHeight * 0.5f + 0.02f);

            RockWall.Spawn(center, maxed, dmgMul);

            if (maxed)
            {
                // 满级被动：生成瞬间击飞范围内敌人
                for (int i = Enemy.All.Count - 1; i >= 0; i--)
                {
                    Enemy e = Enemy.All[i];
                    if (e == null || !e.IsAlive) continue;
                    if (Mathf.Abs(e.Center.x - center.x) <= SpellDatabase.RockKnockRadius + e.Width * 0.5f &&
                        Mathf.Abs(e.Center.y - center.y) <= SpellDatabase.RockHeight * 0.5f + 1.2f)
                    {
                        float dir = e.Center.x >= center.x ? 1f : -1f;
                        e.ApplyKnockback(dir * 2.0f, SpellDatabase.RockKnockUpSpeed, SpellDatabase.RockKnockStun);
                    }
                }
                FlashEffect.Spawn(center, SpellDatabase.RockKnockRadius, new Color(1f, 0.78f, 0.45f, 0.8f), 0.25f);
                CameraFollow.Shake(0.22f, 0.14f);
            }
        }

        private void ResolvePoison(Vector2 pos, float dmgMul, bool maxed)
        {
            Vector2 ground = SnapToGround(pos);
            PoisonCloud.Spawn(ground + new Vector2(0f, 0.6f), dmgMul, maxed);
        }

        public void Clear()
        {
            _pending.Clear();
            SpellBottle.ClearAll();
            Iceberg.ClearAll();
            RockWall.ClearAll();
            PoisonCloud.ClearAll();
        }
    }
}
