using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 实心掩体标记（v4.8 地形博弈）：
    /// - blockEnemyBullets：敌方子弹撞上后被挡下（可破坏高台、矮墙 / 掩体）；
    /// - blockPlayerBullets：玩家子弹也会被挡下（仅矮墙 / 掩体，需要跳上墙顶或绕侧射击；可破坏高台不挡玩家子弹）。
    /// 薄平台（单向）不挂这个组件，双方子弹仍然穿过。
    /// </summary>
    public class SolidCover : MonoBehaviour
    {
        public static readonly List<SolidCover> All = new List<SolidCover>();

        public bool blockEnemyBullets = true;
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
