using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 可站立表面的标记组件。玩家 / 敌人的地面探测、弹道的地面判定、投掷落点搜索都靠它，
    /// 不需要配置 Layer 或 Tag，新场景零配置就能运行。
    /// </summary>
    public class GroundMarker : MonoBehaviour
    {
        /// <summary>场上所有存活的平台 / 地面标记。</summary>
        public static readonly List<GroundMarker> All = new List<GroundMarker>();

        private Collider2D _collider;

        public Collider2D SurfaceCollider
        {
            get
            {
                if (_collider == null) _collider = GetComponent<Collider2D>();
                return _collider;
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
    }
}
