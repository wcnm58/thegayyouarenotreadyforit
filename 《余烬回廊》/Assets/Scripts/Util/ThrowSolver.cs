using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 投掷物抛物线求解器（纯数学，不依赖场景）。
    ///
    /// 两种用法：
    /// 1) Solve(start, landing, g)：给定起点与落点反解初速度，保证起点与落点分居对称轴两侧、顶点严格在两点之间。
    /// 2) SolveThroughCursor(start, cursor, g, out cursorTime)：
    ///    投掷瞄准用。抛物线从出手点出发，精确穿过鼠标准星（准星位于下降段）：
    ///    - 飞行到准星的时刻 tC 由 CursorFlightTime 给出，保证准星在下降段；
    ///    - 之后继续沿同一轨迹下落，具体落点由 LevelManager.ResolveThrow 沿轨迹找「第一个碰到顶面的平台」，
    ///      落点不再被限制/吸附在平台边缘：准星移动时落点平滑跟随，越过平台就掉出平台（onGround=false）。
    ///      （角色掉出屏幕判定死亡是另一条规则，见 LevelManager.Update 的 FallDeathY）
    ///
    /// 轨迹公式：P(t) = start + (vx·t, vy·t − 0.5·g·t²)。
    /// 预览虚线与实际弹道、法术瓶共用同一套公式与常量，做到「所见即所得」。
    /// </summary>
    /// <summary>投掷瞄准方案：New/ThroughCursor 为当前默认；Legacy 为初版「落点 = 准星正下方平台点」方案。</summary>
    public enum ThrowAimMode
    {
        ThroughCursor = 0,        // 当前方案：抛物线精确穿过准星，落点由轨迹与地形求交（可平滑跟随 / 越界掉出）
        LegacyNearestPlatform = 1 // 初版方案：落点 = 准星正下方最近平台上离准星最近的点，再连抛物线（保留作为可选项）
    }

    public static class ThrowSolver
    {
        /// <summary>当前投掷瞄准方案（默认穿过准星）。可在主菜单的设置里切换。</summary>
        public static ThrowAimMode AimMode = ThrowAimMode.ThroughCursor;

        public const float HorizontalSpeed = 8f;   // 水平距离 / 飞行时间 的基准速度
        public const float MinFlightTime = 0.85f;  // 到准星的最短滞空时间
        public const float MaxFlightTime = 1.9f;   // 到准星的最长基准滞空时间
        private const float MaxArcHeight = 4.6f;   // 准星极高时，上升段需要的时间上限

        /// <summary>
        /// v5.6 投掷物（炸药 / 寒霜 / 磐岩 / 毒药法术瓶）飞行速度倍率：
        /// 解析抛物线轨迹、落点、准星交点完全不变，只把整条弧线按 1/倍率 的时间飞完（默认 1.5 倍速）。
        /// 由 ApplyFlightSpeed 作用在 ResolveThrow / Direct 返回的解上，瞄准预览、实际弹体、法术瓶共用同一个解，所见即所得。
        /// </summary>
        public const float FlightSpeedMul = 1.5f;

        /// <summary>一次投掷的完整解：出手点、准星、落点、初速度、重力与两个关键时刻。</summary>
        public struct Solution
        {
            public Vector2 origin;      // 出手点
            public Vector2 cursor;      // 鼠标准星（世界坐标）
            public Vector2 landing;     // 落点（在平台顶面上）
            public Vector2 velocity;    // 初速度
            public float gravity;       // 重力加速度（正数，向下）
            public float cursorTime;    // 飞到准星的时刻
            public float flightTime;    // 飞到落点 / 掉出关卡的时刻
            public bool cursorOnArc;    // 准星是否精确位于这条抛物线上
            public bool onGround;       // 落点是否落在平台 / 地面上；false = 掉出平台（飞出关卡后回收）

            /// <summary>飞行到准星时的速度方向。</summary>
            public Vector2 VelocityAtCursor { get { return new Vector2(velocity.x, velocity.y - gravity * cursorTime); } }
        }

        // ------------------------------------------------------------------
        // 基本公式
        // ------------------------------------------------------------------
        public static Vector2 PositionAt(Vector2 start, Vector2 velocity, float gravity, float t)
        {
            return new Vector2(
                start.x + velocity.x * t,
                start.y + velocity.y * t - 0.5f * gravity * t * t);
        }

        public static Vector2 VelocityAt(Vector2 velocity, float gravity, float t)
        {
            return new Vector2(velocity.x, velocity.y - gravity * t);
        }

        /// <summary>到达顶点（竖直速度为 0）的时刻，夹在 [0, flightTime] 内。</summary>
        public static float VertexTime(Vector2 velocity, float gravity, float flightTime)
        {
            if (gravity <= 0f) return 0f;
            return Mathf.Clamp(velocity.y / gravity, 0f, flightTime);
        }

        public static Vector2 Vertex(Vector2 start, Vector2 velocity, float gravity, float flightTime)
        {
            return PositionAt(start, velocity, gravity, VertexTime(velocity, gravity, flightTime));
        }

        /// <summary>顶点是否严格位于起点与落点之间（起止点分居对称轴左右两侧）。</summary>
        public static bool IsAxisBetween(Vector2 start, Vector2 landing, Vector2 velocity, float gravity, float flightTime)
        {
            float dx = landing.x - start.x;
            if (Mathf.Abs(dx) < 0.05f) return false;
            float tv = VertexTime(velocity, gravity, flightTime);
            float xv = start.x + velocity.x * tv;
            float minX = Mathf.Min(start.x, landing.x);
            float maxX = Mathf.Max(start.x, landing.x);
            return xv > minX + 0.001f && xv < maxX - 0.001f;
        }

        // ------------------------------------------------------------------
        // 1) 起点 → 目标点（旧用法：目标点就是落点）
        // ------------------------------------------------------------------
        /// <summary>求从 start 抛出并精确落在 landing 的初速度；flightTime 输出飞行时间。</summary>
        public static Vector2 Solve(Vector2 start, Vector2 landing, float gravity, out float flightTime)
        {
            gravity = Mathf.Max(0.1f, gravity);
            float dx = landing.x - start.x;
            float dy = landing.y - start.y;

            float t = Mathf.Clamp(Mathf.Abs(dx) / HorizontalSpeed, MinFlightTime, MaxFlightTime);

            // 顶点落在 (0, T) 之间的条件：T² > 2|dy|/g（误差放大 18% 再留 0.06 秒余量）
            float need = Mathf.Sqrt(2f * Mathf.Abs(dy) / gravity) * 1.18f + 0.06f;
            if (need > t) t = Mathf.Min(MaxFlightTime, need);

            flightTime = t;
            return new Vector2(dx / t, dy / t + 0.5f * gravity * t);
        }

        /// <summary>
        /// v5.6：把解按飞行速度倍率加速——P'(t) = origin + (v·k)t − 0.5·(g·k²)t² = P(k·t)；
        /// 落点 / 准星 / 弧线形状完全不变，飞行时间（cursorTime、flightTime）缩短为 1/k。
        /// </summary>
        public static Solution ApplyFlightSpeed(Solution s, float mul = FlightSpeedMul)
        {
            if (mul <= 0f || Mathf.Approximately(mul, 1f)) return s;
            float k = mul;
            s.velocity *= k;
            s.gravity *= k * k;
            s.cursorTime /= k;
            s.flightTime /= k;
            return s;
        }

        /// <summary>没有地形可落时（或旧调用）：把目标点直接当作落点（原始速度，未加速；仅供内部组合）。</summary>
        public static Solution DirectRaw(Vector2 start, Vector2 target, float gravity)
        {
            gravity = Mathf.Max(0.1f, gravity);
            float t;
            Vector2 v = Solve(start, target, gravity, out t);
            return new Solution
            {
                origin = start,
                cursor = target,
                landing = target,
                velocity = v,
                gravity = gravity,
                cursorTime = t,
                flightTime = t,
                cursorOnArc = true,
                onGround = true
            };
        }

        /// <summary>没有地形可落时（或旧调用）：把目标点直接当作落点（v5.6：按 FlightSpeedMul 加速，轨迹不变、时间缩短）。</summary>
        public static Solution Direct(Vector2 start, Vector2 target, float gravity)
        {
            return ApplyFlightSpeed(DirectRaw(start, target, gravity));
        }

        // ------------------------------------------------------------------
        // 2) 起点 → 准星（落点由 LevelManager 沿轨迹求第一个平台交点）
        // ------------------------------------------------------------------
        /// <summary>飞过准星（要求准星位于下降段）所需的滞空时间。</summary>
        public static float CursorFlightTime(Vector2 start, Vector2 cursor, float gravity)
        {
            gravity = Mathf.Max(0.1f, gravity);
            float dx = cursor.x - start.x;
            float dy = cursor.y - start.y;

            float t = Mathf.Clamp(Mathf.Abs(dx) / HorizontalSpeed, MinFlightTime, MaxFlightTime);

            // 准星高于出手点时，必须满足 t² > 2·dy/g，才能让准星落在顶点之后的下降段；
            // 弧线越高越接近垂直，加快上升段（不封顶到 MaxFlightTime，否则高准星永远够不到下降段）。
            float need = 0f;
            if (dy > 0f)
            {
                need = Mathf.Sqrt(2f * dy / gravity) * 1.18f + 0.06f;
                need = Mathf.Min(need, MaxArcHeight);
            }
            if (need > t) t = need;
            return t;
        }

        /// <summary>沿轨迹继续下降到高度 height 的时刻（取下降段那个根，且不早于 minTime）。</summary>
        public static float TimeToHeight(Vector2 start, Vector2 velocity, float gravity, float height, float minTime)
        {
            gravity = Mathf.Max(0.1f, gravity);
            float disc = velocity.y * velocity.y - 2f * gravity * (height - start.y);
            if (disc < 0f) return minTime;
            float t = (velocity.y + Mathf.Sqrt(disc)) / gravity;
            return Mathf.Max(t, minTime + 0.0001f);
        }

        /// <summary>
        /// 求一条「精确穿过准星（准星在下降段）」的抛物线初速度。
        /// 只做纯数学：落点不在这一步决定（由 LevelManager 沿轨迹找第一个平台交点，掉出平台则判死）。
        /// </summary>
        public static Vector2 SolveThroughCursor(Vector2 start, Vector2 cursor, float gravity, out float cursorTime)
        {
            gravity = Mathf.Max(0.1f, gravity);
            float dx = cursor.x - start.x;
            float dy = cursor.y - start.y;
            float tC = CursorFlightTime(start, cursor, gravity);
            cursorTime = tC;
            return new Vector2(dx / tC, dy / tC + 0.5f * gravity * tC);
        }

        // ------------------------------------------------------------------
        // 采样（供预览与测试）
        // ------------------------------------------------------------------
        /// <summary>采样整条抛物线（含起点与落点），count 为采样点个数（≥ 2）。</summary>
        public static Vector2[] Sample(Vector2 start, Vector2 velocity, float gravity, float flightTime, int count)
        {
            return SampleRange(start, velocity, gravity, 0f, flightTime, count);
        }

        /// <summary>采样时间段 [t0, t1] 内的抛物线弧（含两端），count 为采样点个数（≥ 2）。</summary>
        public static Vector2[] SampleRange(Vector2 start, Vector2 velocity, float gravity, float t0, float t1, int count)
        {
            if (count < 2) count = 2;
            Vector2[] pts = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                float t = Mathf.Lerp(t0, t1, (float)i / (count - 1));
                pts[i] = PositionAt(start, velocity, gravity, t);
            }
            return pts;
        }

        /// <summary>
        /// 采样经过准星的抛物线，并在准星时刻插入精确的准星点（保证预览折线上一定有准星这个顶点）。
        /// cursorIndex 输出准星点在返回数组中的下标。
        /// </summary>
        public static Vector2[] SampleSolution(Solution sol, int totalSamples, out int cursorIndex)
        {
            int total = Mathf.Max(totalSamples, 8);
            cursorIndex = -1;
            if (!sol.cursorOnArc || sol.cursorTime <= 0.02f || sol.cursorTime >= sol.flightTime - 0.02f)
            {
                Vector2[] plain = Sample(sol.origin, sol.velocity, sol.gravity, sol.flightTime, total);
                plain[plain.Length - 1] = sol.landing;
                return plain;
            }

            int n1 = Mathf.Clamp(Mathf.RoundToInt(total * (sol.cursorTime / Mathf.Max(0.05f, sol.flightTime))), 4, total - 4);
            int n2 = total - n1 + 1;
            Vector2[] a = SampleRange(sol.origin, sol.velocity, sol.gravity, 0f, sol.cursorTime, n1);
            Vector2[] b = SampleRange(sol.origin, sol.velocity, sol.gravity, sol.cursorTime, sol.flightTime, n2);

            Vector2[] pts = new Vector2[n1 + n2 - 1];
            for (int i = 0; i < n1; i++) pts[i] = a[i];
            pts[n1 - 1] = sol.cursor;               // 精确准星点
            for (int i = 1; i < n2; i++) pts[n1 - 1 + i] = b[i];   // 跳过 b[0]（与准星同一点）
            pts[pts.Length - 1] = sol.landing;       // 精确落点
            pts[0] = sol.origin;
            cursorIndex = n1 - 1;
            return pts;
        }

        /// <summary>直线弹道采样（含起点与终点）。</summary>
        public static Vector2[] SampleLine(Vector2 origin, Vector2 dir, float length, int count)
        {
            if (count < 2) count = 2;
            Vector2 d = dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.right;
            Vector2[] pts = new Vector2[count];
            for (int i = 0; i < count; i++) pts[i] = origin + d * (length * i / (count - 1));
            return pts;
        }
    }
}
