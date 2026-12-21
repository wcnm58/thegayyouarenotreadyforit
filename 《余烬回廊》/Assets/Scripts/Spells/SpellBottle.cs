using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 投掷法术（寒霜 / 磐岩 / 毒药）的法术瓶：
    /// 从玩家出手点沿抛物线飞到「鼠标下方最近平台的落点」，落地那一帧结算法术。
    /// 位置用 ThrowSolver.PositionAt 的解析公式计算，与瞄准预览虚线完全一致。
    /// </summary>
    public class SpellBottle : MonoBehaviour
    {
        public static readonly List<SpellBottle> All = new List<SpellBottle>();

        public SpellId Id { get; private set; }
        public Vector2 Landing { get; private set; }
        public float FlightTime { get; private set; }

        private Vector2 _origin;
        private Vector2 _velocity;
        private float _gravity;
        private float _flight;
        private float _elapsed;
        private float _dmgMul;
        private bool _maxed;
        private bool _resolved;
        private bool _onGround;   // 落点是否在平台上；false = 掉出平台（飞出关卡后回收，不结算法术）

        public static SpellBottle Launch(SpellId id, ThrowSolver.Solution sol, float dmgMul, bool maxed)
        {
            Vector2 origin = sol.origin;
            GameObject go = new GameObject("SpellBottle_" + id);
            go.transform.position = new Vector3(origin.x, origin.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            SpriteFactory.AddSquare(go, ColorFor(id), 7, 0.28f, 0.28f);

            SpellBottle b = go.AddComponent<SpellBottle>();
            b.Id = id;
            b.Landing = sol.landing;
            b._origin = sol.origin;
            b._velocity = sol.velocity;
            b._gravity = sol.gravity;
            b._flight = Mathf.Max(0.05f, sol.flightTime);
            b.FlightTime = b._flight;
            b._dmgMul = dmgMul;
            b._maxed = maxed;
            b._onGround = sol.onGround;
            return b;
        }

        public static Color ColorFor(SpellId id)
        {
            switch (id)
            {
                case SpellId.Frost: return new Color(0.62f, 0.86f, 1f, 1f);
                case SpellId.Rock: return new Color(0.74f, 0.60f, 0.44f, 1f);
                case SpellId.Poison: return new Color(0.52f, 0.84f, 0.36f, 1f);
                default: return new Color(1f, 0.60f, 0.24f, 1f);
            }
        }

        private void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
        }

        private void OnDisable()
        {
            All.Remove(this);
        }

        private void Update()
        {
            if (_resolved) return;

            _elapsed += Time.deltaTime;
            float t = Mathf.Min(_elapsed, _flight);
            Vector2 pos = ThrowSolver.PositionAt(_origin, _velocity, _gravity, t);
            transform.position = new Vector3(pos.x, pos.y, 0f);

            // 瓶子朝速度方向倾斜，看起来像被抛出去的
            Vector2 vel = ThrowSolver.VelocityAt(_velocity, _gravity, t);
            if (vel.sqrMagnitude > 0.0001f)
            {
                transform.rotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(vel.y, vel.x) * Mathf.Rad2Deg);
            }

            if (_elapsed >= _flight) Land();
        }

        private void Land()
        {
            if (_resolved) return;
            _resolved = true;
            // 掉出平台（没落到任何平台上）：飞出关卡后直接消失，不生成冰山 / 岩土山 / 毒云
            if (_onGround && SpellWorld.Instance != null)
            {
                SpellWorld.Instance.ResolveLanding(Id, Landing, _dmgMul, _maxed);
            }
            Destroy(gameObject);
        }

        /// <summary>关卡切换 / 回营地时直接清理，不结算效果。</summary>
        public static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                SpellBottle b = All[i];
                if (b != null)
                {
                    b._resolved = true;
                    Destroy(b.gameObject);
                }
            }
            All.Clear();
        }
    }
}
