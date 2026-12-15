using UnityEngine;

namespace DyingHorizon.Client
{
    // Maps Y position into sortingOrder [100..30000] so entities stay above ground tilemaps (-25..-10) and below projectiles (31000).
    [DisallowMultipleComponent]
    public sealed class ClientYSort2D : MonoBehaviour
    {
        public const int BaseSortingOffset = 16000;
        public const int MinSortingOrder = 100;
        public const int MaxSortingOrder = 30000;

        public float pivotOffsetY = 0f;
        public int sortingOrderOffset = 0;
        public bool isStatic = false;

        private SpriteRenderer _sr;
        private SpriteRenderer _shadowSr;

        private void Awake()
        {
            CacheRenderers();
            UpdateSortOrder();
        }

        private void LateUpdate()
        {
            if (!isStatic)
            {
                UpdateSortOrder();
            }
        }

        public void CacheRenderers()
        {
            if (_sr == null)
            {
                _sr = GetComponent<SpriteRenderer>();
            }

            if (_shadowSr == null)
            {
                Transform shadowTr = transform.Find("Shadow");
                if (shadowTr != null)
                {
                    _shadowSr = shadowTr.GetComponent<SpriteRenderer>();
                }
            }
        }

        public void UpdateSortOrder()
        {
            if (_sr == null)
            {
                _sr = GetComponent<SpriteRenderer>();
                if (_sr == null)
                {
                    return;
                }
            }

            Vector3 pos = transform.position;
            if (pos.z != 0f)
            {
                pos.z = 0f;
                transform.position = pos;
            }

            float baseY = pos.y + pivotOffsetY;
            int order = Mathf.Clamp(
                BaseSortingOffset - Mathf.RoundToInt(baseY * 16f) + sortingOrderOffset,
                MinSortingOrder,
                MaxSortingOrder);
            _sr.sortingOrder = order;

            if (_shadowSr != null)
            {
                _shadowSr.sortingOrder = Mathf.Max(50, order - 2);
            }
        }
    }

    // Fades tree canopies when the local player walks under them using distance checks instead of Physics2D triggers.
    [DisallowMultipleComponent]
    public sealed class ClientCanopyFader2D : MonoBehaviour
    {
        public static Transform LocalPlayerTransform;

        [Range(0.1f, 1.0f)]
        public float fadeAlpha = 0.40f;
        public float fadeSpeed = 8f;
        public Vector2 canopyOffset = new Vector2(0f, 0.35f);
        public float canopyRadius = 0.90f;

        private SpriteRenderer _sr;

        private void Awake()
        {
            _sr = GetComponent<SpriteRenderer>();
        }

        private void OnEnable()
        {
            if (_sr == null)
            {
                _sr = GetComponent<SpriteRenderer>();
            }

            if (_sr != null)
            {
                Color c = _sr.color;
                c.a = 1f;
                _sr.color = c;
            }
        }

        private void Update()
        {
            if (_sr == null)
            {
                return;
            }

            bool playerUnderCanopy = false;
            if (LocalPlayerTransform != null)
            {
                Vector3 p = LocalPlayerTransform.position;
                Vector3 t = transform.position;
                float dx = p.x - (t.x + canopyOffset.x);
                float dy = p.y - (t.y + canopyOffset.y);
                if ((dx * dx) + (dy * dy) <= canopyRadius * canopyRadius)
                {
                    playerUnderCanopy = true;
                }
            }

            float targetA = playerUnderCanopy ? fadeAlpha : 1f;
            Color color = _sr.color;
            if (Mathf.Abs(color.a - targetA) > 0.005f)
            {
                color.a = Mathf.MoveTowards(color.a, targetA, Time.deltaTime * fadeSpeed);
                _sr.color = color;
            }
        }
    }
}
