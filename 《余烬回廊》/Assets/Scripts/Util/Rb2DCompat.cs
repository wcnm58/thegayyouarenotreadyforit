using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// Rigidbody2D.velocity 在 Unity 6 改名成了 linearVelocity。
    /// 用扩展方法把差异收在这一处，业务代码里统一写 rb.GetVelocity() / rb.SetVelocity(v)。
    /// 顺便提醒：Vector2 是值类型，直接改 rb.velocity.x 是无效的，必须整体赋值回去。
    /// </summary>
    public static class Rb2DCompat
    {
        public static Vector2 GetVelocity(this Rigidbody2D rb)
        {
#if UNITY_6000_0_OR_NEWER
            return rb.linearVelocity;
#else
            return rb.velocity;
#endif
        }

        public static void SetVelocity(this Rigidbody2D rb, Vector2 v)
        {
#if UNITY_6000_0_OR_NEWER
            rb.linearVelocity = v;
#else
            rb.velocity = v;
#endif
        }
    }
}
