using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Takes objects to where the object tools put them. A tool calls <see cref="Begin"/> for each object it is about
    /// to change, sets the object's final position, rotation and scale (so everything it measures afterwards, such as
    /// bounds, is already final), then calls <see cref="Play"/>: each object goes back to where it was and changes over.
    /// <para>With <see cref="TransitionStyle.Fade"/> (default), the object first stays where it is for the preview time
    /// (while <see cref="OrbObjectHighlighter"/> outlines where it will be). Then it crossfades: a copy of it thins away
    /// where it was, from the top down like lifting mist, while the object itself gathers at its new place and size from
    /// the bottom up. With <see cref="TransitionStyle.Glide"/>, it slides there.</para>
    /// An object a hand grabs stops changing at once.
    /// </summary>
    public class ObjectTweener : MonoBehaviour
    {
        /// <summary>How an object changes over to its new place and size.</summary>
        public enum TransitionStyle
        {
            /// <summary>Crossfades: thins away where it is, and gathers at its new place and size.</summary>
            Fade,
            /// <summary>Slides and grows or shrinks to its new place and size.</summary>
            Glide,
        }

        private static readonly int k_BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int k_Metallic = Shader.PropertyToID("_Metallic");
        private static readonly int k_Smoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int k_Fade = Shader.PropertyToID("_Fade");
        private static readonly int k_EdgeColor = Shader.PropertyToID("_EdgeColor");
        private static readonly int k_NoiseScale = Shader.PropertyToID("_NoiseScale");
        private static readonly int k_HeightRange = Shader.PropertyToID("_HeightRange");

        [SerializeField]
        [Tooltip("Fade: the object crossfades to its new place and size. Glide: it slides there.")]
        private TransitionStyle m_Style = TransitionStyle.Fade;

        [SerializeField]
        [Tooltip("Fade: seconds the object stays where it is before fading, while its new place is outlined.")]
        private float m_PreviewTime = 1f;

        [SerializeField]
        [Tooltip("Fade: seconds the old copy takes to thin away, and the object to gather at its new place.")]
        private float m_FadeTime = 0.8f;

        [SerializeField]
        [Tooltip("Fade: how much the two overlap, 0 to 1 (0 = gone before it starts to gather, 1 = at the same time).")]
        [Range(0f, 1f)]
        private float m_Overlap = 0.55f;

        [SerializeField]
        [Tooltip("Fade: how much the old copy swells as it thins away (0.04 = 4%).")]
        private float m_DriftScale = 0.04f;

        [SerializeField]
        [Tooltip("Fade: how far the old copy rises as it thins away, in metres.")]
        private float m_DriftRise = 0.015f;

        [SerializeField]
        [Tooltip("Glide: seconds to slide to the new place, rotation and size.")]
        private float m_GlideTime = 0.7f;

        [SerializeField]
        [Tooltip("Shader objects are drawn with while they fade (CART/ObjectFade). Set here so builds include it.")]
        private Shader m_FadeShader;

        [SerializeField]
        [Tooltip("Color of the faint glow along the front while an object fades.")]
        private Color m_EdgeColor = new Color(0.7f, 0.7f, 0.72f, 1f);

        private sealed class Tween
        {
            public Transform Target;
            public Renderer Renderer;
            public Vector3 FromPosition, ToPosition;
            public Quaternion FromRotation, ToRotation;
            public Vector3 FromScale, ToScale;
            public float Start;
            public bool Fades;                 // crossfades (else glides), decided when it starts
            public bool Arrived;               // Fade: at its new place, gathering
            public Material[] OwnMaterials;    // Fade: the object's materials, put back after
            public Material FadeMaterial;      // Fade: the object while it gathers
            public float CurrentFade;          // Fade: how far gone the object is now, 0 to 1
            public GameObject Ghost;           // Fade: the copy thinning away where it was
            public Material GhostMaterial;
            public Vector3 GhostScale;
            public Vector3 GhostPosition;
        }

        private readonly List<Tween> m_Tweens = new List<Tween>();
        private readonly List<Tween> m_Begun = new List<Tween>();

        /// <summary>How an object changes over to its new place and size.</summary>
        public TransitionStyle style
        {
            get => m_Style;
            set => m_Style = value;
        }

        /// <summary>Fade: seconds the object stays where it is before fading, while its new place is outlined.</summary>
        public float previewTime
        {
            get => m_PreviewTime;
            set => m_PreviewTime = Mathf.Max(0f, value);
        }

        /// <summary>Fade: seconds the old copy takes to thin away, and the object to gather at its new place.</summary>
        public float fadeTime
        {
            get => m_FadeTime;
            set => m_FadeTime = Mathf.Max(0.01f, value);
        }

        /// <summary>Fade: how much thinning away and gathering overlap, 0 to 1.</summary>
        public float overlap
        {
            get => m_Overlap;
            set => m_Overlap = Mathf.Clamp01(value);
        }

        /// <summary>Fade: how much the old copy swells as it thins away (0.04 = 4%).</summary>
        public float driftScale
        {
            get => m_DriftScale;
            set => m_DriftScale = value;
        }

        /// <summary>Fade: how far the old copy rises as it thins away, in metres.</summary>
        public float driftRise
        {
            get => m_DriftRise;
            set => m_DriftRise = value;
        }

        /// <summary>Glide: seconds to slide to the new place, rotation and size.</summary>
        public float glideTime
        {
            get => m_GlideTime;
            set => m_GlideTime = Mathf.Max(0f, value);
        }

        /// <summary>Shader objects are drawn with while they fade (CART/ObjectFade).</summary>
        public Shader fadeShader
        {
            get => m_FadeShader;
            set => m_FadeShader = value;
        }

        /// <summary>Color of the faint glow along the front while an object fades.</summary>
        public Color edgeColor
        {
            get => m_EdgeColor;
            set => m_EdgeColor = value;
        }

        /// <summary>Seconds from <see cref="Play"/> until an object is at its new place, solid again.</summary>
        public float totalTime => m_Style == TransitionStyle.Fade
            ? m_PreviewTime + m_FadeTime * (2f - m_Overlap)
            : m_GlideTime;

        private void Awake()
        {
            if (m_FadeShader == null)
                m_FadeShader = Shader.Find("CART/ObjectFade");
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            for (int i = m_Tweens.Count - 1; i >= 0; i--)
            {
                var tween = m_Tweens[i];
                if (tween.Target == null || IsHeld(tween.Target))
                {
                    EndFade(tween);   // the hand has it now: solid, where the hand holds it
                    m_Tweens.RemoveAt(i);
                    continue;
                }
                if (tween.Fades ? UpdateFade(tween, now) : UpdateGlide(tween, now))
                    m_Tweens.RemoveAt(i);
            }
        }

        private void OnDisable()
        {
            foreach (var tween in m_Tweens)
                End(tween);   // never leave an object halfway
            m_Tweens.Clear();
            m_Begun.Clear();
        }

        /// <summary>
        /// Remembers where <paramref name="target"/> is now, before a tool changes it. An object still changing from
        /// an earlier call is put at its final place first.
        /// </summary>
        public void Begin(Transform target)
        {
            if (target == null)
                return;
            Finish(target);
            foreach (var begun in m_Begun)
                if (begun.Target == target)
                    return;
            m_Begun.Add(new Tween
            {
                Target = target,
                Renderer = target.GetComponent<Renderer>(),
                FromPosition = target.position,
                FromRotation = target.rotation,
                FromScale = target.localScale,
            });
        }

        /// <summary>
        /// Every object given to <see cref="Begin"/> since the last call goes back to where it was and changes over to
        /// where it is now.
        /// </summary>
        public void Play()
        {
            float now = Time.unscaledTime;
            foreach (var tween in m_Begun)
            {
                if (tween.Target == null)
                    continue;
                tween.ToPosition = tween.Target.position;
                tween.ToRotation = tween.Target.rotation;
                tween.ToScale = tween.Target.localScale;
                tween.Start = now;
                tween.Fades = m_Style == TransitionStyle.Fade && m_FadeShader != null
                              && tween.Renderer != null && tween.Target.TryGetComponent<MeshFilter>(out _);
                if (tween.FromPosition == tween.ToPosition && tween.FromRotation == tween.ToRotation
                    && tween.FromScale == tween.ToScale)
                    continue;   // not changed
                SetPose(tween, 0f);
                m_Tweens.Add(tween);
            }
            m_Begun.Clear();
        }

        /// <summary>Puts <paramref name="target"/> at its final place, solid, at once, if it is changing.</summary>
        public void Finish(Transform target)
        {
            for (int i = m_Tweens.Count - 1; i >= 0; i--)
            {
                if (m_Tweens[i].Target != target)
                    continue;
                End(m_Tweens[i]);
                m_Tweens.RemoveAt(i);
            }
        }

        /// <summary>
        /// Where <paramref name="target"/> is going, while it is changing: its final position, rotation and world
        /// scale. False if it is not changing.
        /// </summary>
        public bool TryGetGoal(Transform target, out Vector3 position, out Quaternion rotation, out Vector3 worldScale)
        {
            foreach (var tween in m_Tweens)
            {
                if (tween.Target != target)
                    continue;
                position = tween.ToPosition;
                rotation = tween.ToRotation;
                worldScale = WorldScale(target, tween.ToScale);
                return true;
            }
            position = default;
            rotation = default;
            worldScale = default;
            return false;
        }

        /// <summary>
        /// How much of <paramref name="target"/> is visible now: 1 normally, less while it gathers at its new place after
        /// a fade (for things that go with it, such as its shadow).
        /// </summary>
        public float Visibility(Transform target)
        {
            foreach (var tween in m_Tweens)
                if (tween.Target == target && tween.FadeMaterial != null)
                    return 1f - tween.CurrentFade;
            return 1f;
        }

        // ---------- glide ----------

        private bool UpdateGlide(Tween tween, float now)
        {
            float t = m_GlideTime <= 0f ? 1f : Mathf.Clamp01((now - tween.Start) / m_GlideTime);
            SetPose(tween, Ease(t));
            return t >= 1f;
        }

        // ---------- fade ----------

        // Stays for the preview, then crossfades: the copy thins away where it was while the object gathers at its new
        // place. True when it is done.
        private bool UpdateFade(Tween tween, float now)
        {
            float elapsed = now - tween.Start - m_PreviewTime;
            if (elapsed < 0f)
                return false;   // its new place is being outlined
            if (!tween.Arrived)
                StartCrossfade(tween);

            float outT = Mathf.Clamp01(elapsed / m_FadeTime);
            float inT = Mathf.Clamp01((elapsed - m_FadeTime * (1f - m_Overlap)) / m_FadeTime);

            // The old copy: thins away, swelling a little and rising, like mist lifting off.
            if (tween.Ghost != null)
            {
                float gone = Ease(outT);
                tween.GhostMaterial.SetFloat(k_Fade, gone);
                tween.Ghost.transform.localScale = tween.GhostScale * (1f + m_DriftScale * gone);
                tween.Ghost.transform.position = tween.GhostPosition + Vector3.up * (m_DriftRise * gone);
                if (outT >= 1f)
                    DestroyGhost(tween);
            }

            // The object: gathers at its new place.
            float fade = 1f - Ease(inT);
            tween.CurrentFade = fade;
            tween.FadeMaterial.SetFloat(k_Fade, fade);
            // A color set meanwhile goes to a copy Renderer.material made of the fade material: fade that too.
            var current = tween.Renderer.sharedMaterial;
            if (current != null && current != tween.FadeMaterial && current.shader == m_FadeShader)
                current.SetFloat(k_Fade, fade);

            if (inT < 1f)
                return false;
            EndFade(tween);
            return true;
        }

        // A copy of the object is left where it was, to thin away; the object goes to its new place, unseen, to gather.
        private void StartCrossfade(Tween tween)
        {
            var r = tween.Renderer;
            var own = r.sharedMaterial;
            Color color = SceneObjectSelector.CurrentColor(r);
            float metallic = own != null && own.HasProperty(k_Metallic) ? own.GetFloat(k_Metallic) : 0f;
            float smoothness = own != null && own.HasProperty(k_Smoothness) ? own.GetFloat(k_Smoothness) : 0.5f;

            // The copy, where the object is now.
            Bounds before = r.bounds;
            tween.GhostMaterial = MakeFadeMaterial(color, metallic, smoothness, before, 0f);
            var ghost = new GameObject($"{tween.Target.name} (fading)");
            ghost.transform.SetPositionAndRotation(tween.Target.position, tween.Target.rotation);
            ghost.transform.localScale = tween.GhostScale = tween.Target.lossyScale;
            tween.GhostPosition = tween.Target.position;
            ghost.AddComponent<MeshFilter>().sharedMesh = tween.Target.GetComponent<MeshFilter>().sharedMesh;
            var ghostRenderer = ghost.AddComponent<MeshRenderer>();
            ghostRenderer.sharedMaterial = tween.GhostMaterial;
            ghostRenderer.shadowCastingMode = ShadowCastingMode.Off;
            tween.Ghost = ghost;

            // The object, at its new place and size, not yet there.
            SetPose(tween, 1f);
            tween.Arrived = true;
            tween.OwnMaterials = r.sharedMaterials;
            tween.FadeMaterial = MakeFadeMaterial(color, metallic, smoothness, r.bounds, 1f);
            var materials = new Material[tween.OwnMaterials.Length];
            for (int i = 0; i < materials.Length; i++)
                materials[i] = tween.FadeMaterial;
            r.sharedMaterials = materials;
        }

        private Material MakeFadeMaterial(Color color, float metallic, float smoothness, Bounds bounds, float fade)
        {
            var material = new Material(m_FadeShader) { name = "Object Fade (Instance)" };
            material.SetColor(k_BaseColor, color);
            material.SetFloat(k_Metallic, metallic);
            material.SetFloat(k_Smoothness, smoothness);
            material.SetColor(k_EdgeColor, m_EdgeColor);
            material.SetFloat(k_Fade, fade);
            // Wisps sized to the object (a few across it), and the height it fades over.
            float size = Mathf.Max(0.01f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)));
            material.SetFloat(k_NoiseScale, Mathf.Clamp(3.5f / size, 8f, 80f));
            material.SetVector(k_HeightRange, new Vector4(bounds.min.y, bounds.max.y, 0f, 0f));
            return material;
        }

        // Its own materials back, in the color it has now (a color may have been set while it faded).
        private void EndFade(Tween tween)
        {
            DestroyGhost(tween);
            if (tween.FadeMaterial == null)
                return;
            var r = tween.Renderer;
            if (r != null)
            {
                Color color = CurrentFadeColor(r, tween.FadeMaterial);
                r.sharedMaterials = tween.OwnMaterials;
                if (SceneObjectSelector.CurrentColor(r) != color)
                    SceneObjectSelector.ApplyColor(r, color);
            }
            Destroy(tween.FadeMaterial);
            tween.FadeMaterial = null;
            tween.OwnMaterials = null;
        }

        private static void DestroyGhost(Tween tween)
        {
            if (tween.Ghost != null)
                Destroy(tween.Ghost);
            if (tween.GhostMaterial != null)
                Destroy(tween.GhostMaterial);
            tween.Ghost = null;
            tween.GhostMaterial = null;
        }

        // The fading object's color now: a color tool may have changed it, on the fade material or on a copy of it.
        private static Color CurrentFadeColor(Renderer r, Material fade)
        {
            var current = r.sharedMaterial;
            if (current != null && current != fade && current.HasProperty(k_BaseColor))
            {
                Color color = current.GetColor(k_BaseColor);
                if (current.shader == fade.shader)
                    Destroy(current);   // the copy Renderer.material made of the fade material
                return color;
            }
            return fade.GetColor(k_BaseColor);
        }

        // ---------- both ----------

        private void End(Tween tween)
        {
            if (tween.Target == null)
            {
                DestroyGhost(tween);
                return;
            }
            SetPose(tween, 1f);
            EndFade(tween);
        }

        private static void SetPose(Tween tween, float t)
        {
            var target = tween.Target;
            target.SetPositionAndRotation(
                Vector3.LerpUnclamped(tween.FromPosition, tween.ToPosition, t),
                Quaternion.SlerpUnclamped(tween.FromRotation, tween.ToRotation, t));
            target.localScale = Vector3.LerpUnclamped(tween.FromScale, tween.ToScale, t);
        }

        private static Vector3 WorldScale(Transform target, Vector3 localScale)
        {
            var parent = target.parent;
            return parent != null ? Vector3.Scale(parent.lossyScale, localScale) : localScale;
        }

        // Eases in and out like a breath: gentle at both ends, no sudden start or stop.
        private static float Ease(float t) => 0.5f - 0.5f * Mathf.Cos(Mathf.PI * Mathf.Clamp01(t));

        private static bool IsHeld(Transform target) =>
            target.TryGetComponent<XRGrabInteractable>(out var grab) && grab.isSelected;
    }
}
