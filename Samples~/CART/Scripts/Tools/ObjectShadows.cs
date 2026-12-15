using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Soft contact shadows under the objects the object tools work on (<see cref="SceneObjectSelector"/>), on the
    /// room's real table (<see cref="RoomTable"/>): an object over the table casts a shadow that is dark and crisp when
    /// it rests on the tabletop, and grows wider, softer and fainter as it rises, gone above Max Height. A cube casts a
    /// rounded square that turns with it (rounder the higher it is), a sphere or a cylinder a round shadow.
    /// <para>With Show Topic Color on, while you point at a topic on the orb's pill, the shadows of the objects that
    /// topic changed take on its color (<see cref="TopicObjectLinks"/>), and go back to dark when you point away. Only
    /// these objects' shadows change; the orb's own shadow (<see cref="OrbShadow"/>) never does.</para>
    /// </summary>
    [DefaultExecutionOrder(100)]   // after the objects have moved this frame
    [RequireComponent(typeof(SceneObjectSelector))]
    public class ObjectShadows : MonoBehaviour
    {
        private static readonly int k_Color = Shader.PropertyToID("_Color");
        private static readonly int k_Size = Shader.PropertyToID("_Size");
        private static readonly int k_Radius = Shader.PropertyToID("_Radius");
        private static readonly int k_HalfLength = Shader.PropertyToID("_HalfLength");
        private static readonly int k_HalfWidth = Shader.PropertyToID("_HalfWidth");
        private static readonly int k_Blur = Shader.PropertyToID("_Blur");
        private const float k_SurfaceOffset = 0.002f;   // above the tabletop, so it does not flicker into it

        [SerializeField]
        [Tooltip("Material with the CART/SoftShadow shader (OrbShadow).")]
        private Material m_ShadowMaterial;

        [SerializeField]
        [Tooltip("The room's table the shadows fall on. Empty = found in the scene.")]
        private RoomTable m_Table;

        [SerializeField]
        [Tooltip("Height of an object's bottom above the table, in metres, at which its shadow has faded out.")]
        private float m_MaxHeight = 0.35f;

        [SerializeField]
        [Tooltip("Darkness of a shadow when its object rests on the table, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_Opacity = 0.55f;

        [SerializeField]
        [Tooltip("Blur of the shadow's edge when the object rests on the table, in metres.")]
        private float m_BaseBlur = 0.008f;

        [SerializeField]
        [Tooltip("Extra blur per metre of height.")]
        private float m_BlurPerMetre = 0.25f;

        [SerializeField]
        [Tooltip("How much wider the shadow gets per metre of height, as a fraction of the object's footprint.")]
        private float m_SpreadPerMetre = 1.5f;

        [SerializeField]
        [Tooltip("Roundness of a cube's shadow corners when it rests on the table, as a share of its half width.")]
        [Range(0f, 1f)]
        private float m_CornerRoundness = 0.18f;

        [SerializeField]
        [Tooltip("Tint a shadow with a topic's color while you point at that topic on the orb's pill. Off = the " +
                 "shadows always stay dark.")]
        private bool m_ShowTopicColor;

        [SerializeField]
        [Tooltip("Gives each shadow's topic color while you point at a topic on the orb's pill. Empty = found in the " +
                 "scene; none = the shadows stay dark.")]
        private TopicObjectLinks m_TopicLinks;

        [SerializeField]
        [Tooltip("Brightness of the topic's color in a shadow, 0 to 1 (lower = a deeper shade of it).")]
        [Range(0f, 1f)]
        private float m_TopicBrightness = 0.85f;

        [SerializeField]
        [Tooltip("Opacity of a shadow in a topic's color, 0 to 1 (a little stronger than a plain shadow, so it reads).")]
        [Range(0f, 1f)]
        private float m_TopicOpacity = 0.75f;

        private sealed class Shadow
        {
            public Renderer Target;
            public Transform Quad;
            public Renderer Renderer;
        }

        private readonly List<Shadow> m_Shadows = new List<Shadow>();
        private SceneObjectSelector m_Selector;
        private ObjectTweener m_Tweener;
        private MaterialPropertyBlock m_Block;
        private Mesh m_Quad;

        /// <summary>Material with the CART/SoftShadow shader.</summary>
        public Material shadowMaterial
        {
            get => m_ShadowMaterial;
            set => m_ShadowMaterial = value;
        }

        /// <summary>The room's table the shadows fall on.</summary>
        public RoomTable table
        {
            get => m_Table;
            set => m_Table = value;
        }

        /// <summary>Height of an object's bottom above the table, in metres, at which its shadow has faded out.</summary>
        public float maxHeight
        {
            get => m_MaxHeight;
            set => m_MaxHeight = Mathf.Max(0.01f, value);
        }

        /// <summary>Darkness of a shadow when its object rests on the table, 0 to 1.</summary>
        public float opacity
        {
            get => m_Opacity;
            set => m_Opacity = Mathf.Clamp01(value);
        }

        /// <summary>Blur of the shadow's edge when the object rests on the table, in metres.</summary>
        public float baseBlur
        {
            get => m_BaseBlur;
            set => m_BaseBlur = Mathf.Max(0f, value);
        }

        /// <summary>Extra blur per metre of height.</summary>
        public float blurPerMetre
        {
            get => m_BlurPerMetre;
            set => m_BlurPerMetre = Mathf.Max(0f, value);
        }

        /// <summary>How much wider the shadow gets per metre of height, as a fraction of the object's footprint.</summary>
        public float spreadPerMetre
        {
            get => m_SpreadPerMetre;
            set => m_SpreadPerMetre = Mathf.Max(0f, value);
        }

        /// <summary>Roundness of a cube's shadow corners when it rests on the table, as a share of its half width.</summary>
        public float cornerRoundness
        {
            get => m_CornerRoundness;
            set => m_CornerRoundness = Mathf.Clamp01(value);
        }

        /// <summary>Whether a shadow takes a topic's color while you point at that topic on the orb's pill.</summary>
        public bool showTopicColor
        {
            get => m_ShowTopicColor;
            set => m_ShowTopicColor = value;
        }

        /// <summary>Gives each shadow's topic color while you point at a topic on the orb's pill.</summary>
        public TopicObjectLinks topicLinks
        {
            get => m_TopicLinks;
            set => m_TopicLinks = value;
        }

        /// <summary>Brightness of the topic's color in a shadow, 0 to 1.</summary>
        public float topicBrightness
        {
            get => m_TopicBrightness;
            set => m_TopicBrightness = Mathf.Clamp01(value);
        }

        /// <summary>Opacity of a shadow in a topic's color, 0 to 1.</summary>
        public float topicOpacity
        {
            get => m_TopicOpacity;
            set => m_TopicOpacity = Mathf.Clamp01(value);
        }

        private void Awake()
        {
            m_Selector = GetComponent<SceneObjectSelector>();
            m_Tweener = GetComponent<ObjectTweener>();
            if (m_Table == null)
                m_Table = FindAnyObjectByType<RoomTable>();
            if (m_TopicLinks == null)
                m_TopicLinks = FindAnyObjectByType<TopicObjectLinks>();
            m_Block = new MaterialPropertyBlock();
            m_Quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            if (m_ShadowMaterial == null)
                Debug.LogWarning("[ObjectShadows] Assign the OrbShadow material; the objects will cast no shadows.", this);
        }

        private void OnDisable()
        {
            foreach (var shadow in m_Shadows)
                if (shadow.Renderer != null)
                    shadow.Renderer.enabled = false;
        }

        private void OnDestroy()
        {
            foreach (var shadow in m_Shadows)
                if (shadow.Quad != null)
                    Destroy(shadow.Quad.gameObject);
        }

        private void LateUpdate()
        {
            if (m_ShadowMaterial == null || m_Selector == null)
                return;
            foreach (var r in m_Selector.objects)
                if (r != null && Find(r) == null)
                    m_Shadows.Add(MakeShadow(r));

            for (int i = m_Shadows.Count - 1; i >= 0; i--)
            {
                var shadow = m_Shadows[i];
                if (shadow.Target == null)
                {
                    if (shadow.Quad != null)
                        Destroy(shadow.Quad.gameObject);
                    m_Shadows.RemoveAt(i);
                    continue;
                }
                UpdateShadow(shadow);
            }
        }

        // Under the object on the tabletop, when it is over the table and not too high above it.
        private void UpdateShadow(Shadow shadow)
        {
            var r = shadow.Target;
            Bounds bounds = r.bounds;
            if (!r.enabled || m_Table == null || !m_Table.TryGetPointAbove(bounds.center, 0f, out Vector3 onTable))
            {
                shadow.Renderer.enabled = false;
                return;
            }
            float height = Mathf.Max(0f, bounds.min.y - onTable.y);
            float heightShare = Mathf.Clamp01(height / m_MaxHeight);
            float fade = (1f - heightShare) * (1f - heightShare);   // fades quickly at first, like a real contact shadow
            if (m_Tweener != null)
                fade *= m_Tweener.Visibility(r.transform);
            if (fade <= 0.001f)
            {
                shadow.Renderer.enabled = false;
                return;
            }

            // The object's footprint along its own sides, laid flat.
            var t = r.transform;
            Vector3 size = SceneObjectSelector.Size(r);
            Vector3 alongX = Vector3.ProjectOnPlane(t.right, Vector3.up);
            Vector3 alongZ = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            float footX = Mathf.Abs(size.x) * Mathf.Max(alongX.magnitude, 0.01f);
            float footZ = Mathf.Abs(size.z) * Mathf.Max(alongZ.magnitude, 0.01f);
            float spread = 1f + height * m_SpreadPerMetre;
            float blur = m_BaseBlur + height * m_BlurPerMetre;

            Vector3 axis;              // the quad's x
            float halfLength, halfWidth, radius;
            if (SceneObjectSelector.Shape(r) == "cube")
            {
                // A rounded rectangle along the cube's sides, its corners rounder the higher it is.
                axis = alongX;
                float halfX = 0.5f * footX * spread;
                float halfZ = 0.5f * footZ * spread;
                radius = Mathf.Min(halfX, halfZ) * Mathf.Lerp(m_CornerRoundness, 0.7f, heightShare);
                halfLength = halfX - radius;
                halfWidth = halfZ - radius;
            }
            else
            {
                // Round (a sphere, a cylinder), or a capsule along the longer side.
                axis = footX >= footZ ? alongX : alongZ;
                radius = 0.5f * Mathf.Min(footX, footZ) * 0.92f * spread;
                halfLength = 0.5f * Mathf.Abs(footX - footZ) * spread;
                halfWidth = 0f;
            }
            if (axis.sqrMagnitude < 1e-6f)
                axis = Vector3.right;
            axis.Normalize();
            var quadSize = new Vector2(2f * (halfLength + radius + blur), 2f * (halfWidth + radius + blur)) * 1.1f;

            Vector3 under = new Vector3(bounds.center.x, onTable.y, bounds.center.z);
            Vector3 forward = Vector3.Cross(axis, Vector3.up);
            var lying = Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);   // the quad faces up
            shadow.Quad.SetPositionAndRotation(under + Vector3.up * k_SurfaceOffset, lying);
            shadow.Quad.localScale = new Vector3(quadSize.x, quadSize.y, 1f);

            // Dark, or the color of the topic pointed at on the pill, if that topic changed this object.
            var color = new Color(0f, 0f, 0f, m_Opacity);
            if (m_ShowTopicColor && m_TopicLinks != null && m_TopicLinks.TryGetTint(r, out Color topic, out float amount))
            {
                Color tinted = topic * m_TopicBrightness;
                tinted.a = Mathf.Max(m_Opacity, m_TopicOpacity);
                color = Color.Lerp(color, tinted, amount);
            }
            color.a *= fade;
            shadow.Renderer.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, color);
            m_Block.SetVector(k_Size, quadSize);
            m_Block.SetFloat(k_Radius, radius);
            m_Block.SetFloat(k_HalfLength, halfLength);
            m_Block.SetFloat(k_HalfWidth, halfWidth);
            m_Block.SetFloat(k_Blur, blur);
            shadow.Renderer.SetPropertyBlock(m_Block);
            shadow.Renderer.enabled = true;
        }

        private Shadow MakeShadow(Renderer target)
        {
            // Not under the object, so its scale and rotation do not affect the shadow.
            var go = new GameObject($"{target.name} Shadow");
            go.AddComponent<MeshFilter>().sharedMesh = m_Quad;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = m_ShadowMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            return new Shadow { Target = target, Quad = go.transform, Renderer = renderer };
        }

        private Shadow Find(Renderer target)
        {
            foreach (var shadow in m_Shadows)
                if (shadow.Target == target)
                    return shadow;
            return null;
        }
    }
}
