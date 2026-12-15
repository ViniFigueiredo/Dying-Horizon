using UnityEngine;

namespace DyingHorizon.Client
{
    // Kept in its own file so Unity Main Camera serialization stays intact under WebGL High code stripping.
    [DisallowMultipleComponent]
    public sealed class ClientCameraFollow2D : MonoBehaviour
    {
        public Transform target;
        public float smoothSpeed = 8f;
        public float zOffset = -10f;

        private float _shakeAmplitude;
        private float _shakeTimer;
        private float _shakeDuration;

        public void SnapToTarget()
        {
            if (target == null)
            {
                return;
            }

            transform.position = new Vector3(target.position.x, target.position.y, zOffset);
        }

        public void TriggerShake(float amplitude, float duration)
        {
            if (amplitude <= 0f || duration <= 0f)
            {
                return;
            }

            if (amplitude >= _shakeAmplitude || _shakeTimer <= 0f)
            {
                _shakeAmplitude = Mathf.Min(amplitude, 0.35f);
                _shakeDuration = duration;
                _shakeTimer = duration;
            }
        }

        private void LateUpdate()
        {
            if (target == null)
            {
                return;
            }

            Vector3 desired = new Vector3(target.position.x, target.position.y, zOffset);
            float t = 1f - Mathf.Exp(-smoothSpeed * Time.deltaTime);
            Vector3 nextPos = Vector3.Lerp(transform.position, desired, t);
            nextPos.z = zOffset;

            if (_shakeTimer > 0f)
            {
                _shakeTimer = Mathf.Max(0f, _shakeTimer - Time.deltaTime);
                float falloff = _shakeDuration > 1e-4f ? (_shakeTimer / _shakeDuration) : 0f;
                float mag = _shakeAmplitude * falloff;
                float phase = Time.unscaledTime * 73.1f;
                nextPos.x += Mathf.Sin(phase) * mag;
                nextPos.y += Mathf.Cos(phase * 1.37f) * mag;
            }

            transform.position = nextPos;
        }
    }
}
