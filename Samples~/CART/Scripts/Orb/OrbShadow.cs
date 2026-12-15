using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace XRC.Projects.CART
{
    /// <summary>
    /// A soft contact shadow under the agent orb, on the surface below it: the real table (through
    /// <see cref="RoomTable"/>'s tabletop collider), the virtual floor, or another collider that is not an
    /// interactable (it never falls on objects people pick up, such as the Interactable). Follows the orb's shape
    /// from <see cref="OrbControlsFeedback"/>, so it stretches into a pill when the orb opens, and grows softer, wider
    /// and fainter the higher the orb floats above the surface.
    /// </summary>
    [DefaultExecutionOrder(100)]   // after OrbControlsFeedback has set this frame's shape
    public class OrbShadow : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Material with the CART/SoftShadow shader (OrbShadow).")]
        private Material m_ShadowMaterial;

        [SerializeField]
        [Tooltip("Gives the orb's current shape. Empty = the one on this GameObject; without one the shadow stays round.")]
        private OrbControlsFeedback m_Feedback;

        [SerializeField]
        [Tooltip("Layers the shadow can fall on.")]
        private LayerMask m_SurfaceLayers = ~0;

        [SerializeField]
        [Tooltip("Height above a surface, in metres, at which the shadow has faded out.")]
        private float m_MaxHeight = 1.2f;

        [SerializeField]
        [Tooltip("Darkness of the shadow right under the orb, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_Opacity = 0.45f;

        [SerializeField]
        [Tooltip("Blur of the shadow's edge when the orb touches the surface, in metres.")]
        private float m_BaseBlur = 0.01f;

        [SerializeField]
        [Tooltip("Extra blur per metre of height.")]
        private float m_BlurPerMetre = 0.12f;

        [SerializeField]
        [Tooltip("How much wider the shadow gets per metre of height, as a fraction of the orb's size.")]
        private float m_SpreadPerMetre = 0.6f;

        [SerializeField]
        [Tooltip("Material with the CART/SoftGlow shader (OrbGlowReflection): the orb's glow reflected on the surface " +
                 "while the backend works. Empty = no reflection.")]
        private Material m_GlowMaterial;

        [SerializeField]
        [Tooltip("Gives the orb's glow. Empty = the one on this GameObject.")]
        private OrbTopicsFeedback m_GlowSource;

        [SerializeField]
        [Tooltip("Brightness of the reflected glow, relative to the glow around the orb.")]
        private float m_GlowReflection = 0.9f;

        [SerializeField]
        [Tooltip("How much wider the reflected glow is than the shadow.")]
        private float m_GlowSpread = 1.8f;

        private static readonly int k_Color = Shader.PropertyToID("_Color");
        private static readonly int k_Size = Shader.PropertyToID("_Size");
        private static readonly int k_Radius = Shader.PropertyToID("_Radius");
        private static readonly int k_HalfLength = Shader.PropertyToID("_HalfLength");
        private static readonly int k_Blur = Shader.PropertyToID("_Blur");
        private const float k_SurfaceOffset = 0.002f;   // above the surface, so it does not flicker into it

        private readonly RaycastHit[] m_Hits = new RaycastHit[8];
        private Transform m_Shadow;
        private Renderer m_Renderer;
        private Transform m_GlowPatch;
        private Renderer m_GlowRenderer;
        private MaterialPropertyBlock m_Block;

        /// <summary>Material with the CART/SoftGlow shader: the orb's glow reflected on the surface.</summary>
        public Material glowMaterial
        {
            get => m_GlowMaterial;
            set => m_GlowMaterial = value;
        }

        /// <summary>Brightness of the reflected glow, relative to the glow around the orb.</summary>
        public float glowReflection
        {
            get => m_GlowReflection;
            set => m_GlowReflection = Mathf.Max(0f, value);
        }

        /// <summary>How much wider the reflected glow is than the shadow.</summary>
        public float glowSpread
        {
            get => m_GlowSpread;
            set => m_GlowSpread = Mathf.Max(1f, value);
        }

        /// <summary>Material with the CART/SoftShadow shader.</summary>
        public Material shadowMaterial
        {
            get => m_ShadowMaterial;
            set => m_ShadowMaterial = value;
        }

        /// <summary>Gives the orb's current shape.</summary>
        public OrbControlsFeedback feedback
        {
            get => m_Feedback;
            set => m_Feedback = value;
        }

        /// <summary>Layers the shadow can fall on.</summary>
        public LayerMask surfaceLayers
        {
            get => m_SurfaceLayers;
            set => m_SurfaceLayers = value;
        }

        /// <summary>Height above a surface, in metres, at which the shadow has faded out.</summary>
        public float maxHeight
        {
            get => m_MaxHeight;
            set => m_MaxHeight = value;
        }

        /// <summary>Darkness of the shadow right under the orb, 0 to 1.</summary>
        public float opacity
        {
            get => m_Opacity;
            set => m_Opacity = Mathf.Clamp01(value);
        }

        /// <summary>Blur of the shadow's edge when the orb touches the surface, in metres.</summary>
        public float baseBlur
        {
            get => m_BaseBlur;
            set => m_BaseBlur = value;
        }

        /// <summary>Extra blur per metre of height.</summary>
        public float blurPerMetre
        {
            get => m_BlurPerMetre;
            set => m_BlurPerMetre = value;
        }

        /// <summary>How much wider the shadow gets per metre of height, as a fraction of the orb's size.</summary>
        public float spreadPerMetre
        {
            get => m_SpreadPerMetre;
            set => m_SpreadPerMetre = value;
        }

        private void Awake()
        {
            if (m_Feedback == null)
                m_Feedback = GetComponent<OrbControlsFeedback>();
            m_Block = new MaterialPropertyBlock();
            if (m_ShadowMaterial == null)
            {
                Debug.LogWarning("[OrbShadow] Assign the OrbShadow material; the orb will cast no shadow.", this);
                return;
            }

            // Not under the orb, so the orb's scale and rotation do not affect it.
            var go = new GameObject($"{name} Shadow");
            m_Shadow = go.transform;
            go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            m_Renderer = go.AddComponent<MeshRenderer>();
            m_Renderer.sharedMaterial = m_ShadowMaterial;
            m_Renderer.shadowCastingMode = ShadowCastingMode.Off;
            m_Renderer.receiveShadows = false;
            m_Renderer.enabled = false;

            if (m_GlowSource == null)
                m_GlowSource = GetComponent<OrbTopicsFeedback>();
            if (m_GlowMaterial != null)
            {
                var glow = new GameObject($"{name} Glow Reflection");
                m_GlowPatch = glow.transform;
                glow.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
                m_GlowRenderer = glow.AddComponent<MeshRenderer>();
                m_GlowRenderer.sharedMaterial = m_GlowMaterial;
                m_GlowRenderer.shadowCastingMode = ShadowCastingMode.Off;
                m_GlowRenderer.receiveShadows = false;
                m_GlowRenderer.enabled = false;
            }
        }

        private void OnDisable()
        {
            if (m_Renderer != null)
                m_Renderer.enabled = false;
            if (m_GlowRenderer != null)
                m_GlowRenderer.enabled = false;
        }

        private void OnDestroy()
        {
            if (m_Shadow != null)
                Destroy(m_Shadow.gameObject);
            if (m_GlowPatch != null)
                Destroy(m_GlowPatch.gameObject);
        }

        private void LateUpdate()
        {
            if (m_Renderer == null)
                return;
            if (!TryFindSurface(out var hit))
            {
                m_Renderer.enabled = false;
                if (m_GlowRenderer != null)
                    m_GlowRenderer.enabled = false;
                return;
            }

            float height = hit.distance;
            float fade = 1f - Mathf.Clamp01(height / Mathf.Max(0.01f, m_MaxHeight));
            float orbRadius = m_Feedback != null && m_Feedback.shapeRadius > 0f ? m_Feedback.shapeRadius : 0.5f * transform.lossyScale.x;
            float orbHalf = m_Feedback != null ? m_Feedback.shapeHalfLength : 0f;
            float spread = 1f + height * m_SpreadPerMetre;
            float radius = orbRadius * spread;
            float half = orbHalf * spread;
            float blur = m_BaseBlur + height * m_BlurPerMetre;
            var size = new Vector2(2f * (half + radius + blur), 2f * (radius + blur)) * 1.1f;

            // Lie on the surface with the shadow's length along the orb's right axis (the pill's length).
            Vector3 normal = hit.normal;
            Vector3 right = Vector3.ProjectOnPlane(transform.right, normal);
            if (right.sqrMagnitude < 1e-6f)
                right = Vector3.ProjectOnPlane(Vector3.right, normal);
            right.Normalize();
            Vector3 forward = Vector3.Cross(right, normal);
            var lying = Quaternion.LookRotation(forward, normal) * Quaternion.Euler(90f, 0f, 0f);   // the quad faces up
            m_Shadow.SetPositionAndRotation(hit.point + normal * k_SurfaceOffset, lying);
            m_Shadow.localScale = new Vector3(size.x, size.y, 1f);

            m_Renderer.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, new UnityEngine.Color(0f, 0f, 0f, m_Opacity * fade));
            m_Block.SetVector(k_Size, size);
            m_Block.SetFloat(k_Radius, radius);
            m_Block.SetFloat(k_HalfLength, half);
            m_Block.SetFloat(k_Blur, blur);
            m_Renderer.SetPropertyBlock(m_Block);
            m_Renderer.enabled = fade > 0.001f;

            UpdateGlowReflection(hit, lying, radius, half, blur, fade);
        }

        // The orb's glow (backend at work) lighting the surface: a wider, softer patch of its color over the shadow,
        // brighter the closer the orb is.
        private void UpdateGlowReflection(RaycastHit hit, Quaternion lying, float radius, float half, float blur, float fade)
        {
            if (m_GlowRenderer == null)
                return;
            float strength = m_GlowSource != null ? m_GlowSource.currentGlow * m_GlowReflection * fade : 0f;
            m_GlowRenderer.enabled = strength > 0.001f;
            if (!m_GlowRenderer.enabled)
                return;

            float glowRadius = radius * m_GlowSpread;
            float glowBlur = blur * m_GlowSpread + radius;
            var size = new Vector2(2f * (half + glowRadius + glowBlur), 2f * (glowRadius + glowBlur)) * 1.1f;
            m_GlowPatch.SetPositionAndRotation(hit.point + hit.normal * (2f * k_SurfaceOffset), lying);
            m_GlowPatch.localScale = new Vector3(size.x, size.y, 1f);

            var color = m_GlowSource.currentGlowColor;
            m_GlowRenderer.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, new UnityEngine.Color(color.r, color.g, color.b, strength));
            m_Block.SetVector(k_Size, size);
            m_Block.SetFloat(k_Radius, glowRadius);
            m_Block.SetFloat(k_HalfLength, half);
            m_Block.SetFloat(k_Blur, glowBlur);
            m_GlowRenderer.SetPropertyBlock(m_Block);
        }

        // The nearest upward-facing surface straight below the orb, ignoring the orb's own colliders.
        private bool TryFindSurface(out RaycastHit surface)
        {
            surface = default;
            int count = Physics.RaycastNonAlloc(transform.position, Vector3.down, m_Hits, m_MaxHeight,
                m_SurfaceLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = m_Hits[i];
                if (hit.collider.transform.IsChildOf(transform) || hit.normal.y < 0.5f || hit.distance >= best)
                    continue;
                // Only on surfaces (the table, the floor), never on objects people pick up, such as the Interactable.
                if (hit.collider.GetComponentInParent<XRBaseInteractable>() != null)
                    continue;
                best = hit.distance;
                surface = hit;
            }
            return best < float.PositiveInfinity;
        }
    }
}
