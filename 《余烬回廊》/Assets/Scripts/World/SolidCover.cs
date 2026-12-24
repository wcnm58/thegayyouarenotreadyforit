using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 实心掩体标记（v4.8 地形博弈，v4.9 调整）：
    /// - blockEnemyBullets：敌方子弹撞上后被挡下（可破坏高台、矮墙 / 掩体）；
    /// - blockPlayerBullets：玩家子弹也会被挡下（v4.9 起矮墙改为只挡敌方子弹、玩家子弹穿过，因此目前没有平台开启此项；
    ///   字段保留给未来「完全不透弹」的实心地形）。
    /// 薄平台（单向）不挂这个组件，双方子弹仍然穿过。
    /// </summary>
    public class SolidCover : MonoBehaviour
    {
        public static readonly List<SolidCover> All = new List<SolidCover>();

        public bool blockEnemyBullets = true;
        /// <summary>是否挡玩家子弹（v4.9：矮墙不再挡玩家子弹；目前所有地形均为 false）。</summary>
        public bool blockPlayerBullets = false;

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
