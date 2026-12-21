using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 2D 摄像机跟随：指数平滑跟随玩家，并限制在关卡边界内（窄于屏幕时居中）。
    /// 同时提供轻量的震屏（CameraFollow.Shake）。
    /// 游戏开局在营地时玩家不存在，摄像机停在营地视角。
    /// </summary>
    public class CameraFollow : MonoBehaviour
    {
        public static CameraFollow Instance { get; private set; }

        [Header("跟随")]
        public Vector3 offset = new Vector3(0f, 0.9f, -10f);
        public float smoothTime = 0.12f;

        private Camera _cam;
        private bool _boundsSet;
        private float _minX, _maxX, _minY, _maxY;
        private Vector3 _smoothVel;

        private float _shakeTime;
        private float _shakeDuration;
        private float _shakeMagnitude;

        private void Awake()
        {
            Instance = this;
            _cam = GetComponent<Camera>();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public void SetBounds(float minX, float maxX, float minY, float maxY)
        {
            _minX = minX; _maxX = maxX; _minY = minY; _maxY = maxY;
            _boundsSet = true;
        }

        public void ClearBounds()
        {
            _boundsSet = false;
        }

        /// <summary>回营地时把镜头放回固定位置。</summary>
        public void SnapToHub()
        {
            _smoothVel = Vector3.zero;
            transform.position = new Vector3(0f, 2.2f, -10f);
        }

        /// <summary>开局时立刻对准目标，不要从上一个关卡的位置滑过来。</summary>
        public void SnapToTarget()
        {
            _smoothVel = Vector3.zero;
            PlayerController p = PlayerController.Instance;
            if (p == null) return;
            Vector3 target = ClampToBounds((Vector3)p.transform.position + offset);
            transform.position = target;
        }

        private Vector3 ClampToBounds(Vector3 target)
        {
            if (!_boundsSet || _cam == null) return target;

            float halfH = _cam.orthographicSize;
            float halfW = halfH * Mathf.Max(0.1f, _cam.aspect);

            if (_maxX - _minX > halfW * 2f) target.x = Mathf.Clamp(target.x, _minX + halfW, _maxX - halfW);
            else target.x = (_minX + _maxX) * 0.5f;

            if (_maxY - _minY > halfH * 2f) target.y = Mathf.Clamp(target.y, _minY + halfH, _maxY - halfH);
            else target.y = (_minY + _maxY) * 0.5f;

            return target;
        }

        private void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            Vector3 basePos = transform.position;

            PlayerController p = PlayerController.Instance;
            if (p != null)
            {
                Vector3 desired = ClampToBounds((Vector3)p.transform.position + offset);
                desired.z = -10f;
                basePos = Vector3.SmoothDamp(transform.position, desired, ref _smoothVel, Mathf.Max(0.001f, smoothTime), 200f, dt);
            }

            // 震屏
            Vector3 shakeOffset = Vector3.zero;
            if (_shakeTime > 0f)
            {
                _shakeTime -= dt;
                float k = _shakeDuration > 0f ? Mathf.Clamp01(_shakeTime / _shakeDuration) : 0f;
                float mag = _shakeMagnitude * k;
                shakeOffset = new Vector3(Random.Range(-mag, mag), Random.Range(-mag, mag), 0f);
                if (_shakeTime <= 0f) _shakeMagnitude = 0f;
            }

            transform.position = basePos + shakeOffset;
        }

        /// <summary>震屏：magnitude 建议 0.15 ~ 0.5（世界单位），duration 0.1 ~ 0.3 秒。</summary>
        public static void Shake(float magnitude, float duration)
        {
            if (Instance == null) return;
            if (magnitude < Instance._shakeMagnitude * (Instance._shakeTime / Mathf.Max(0.001f, Instance._shakeDuration))) return;
            Instance._shakeMagnitude = magnitude;
            Instance._shakeDuration = Mathf.Max(0.01f, duration);
            Instance._shakeTime = Instance._shakeDuration;
        }
    }
}
