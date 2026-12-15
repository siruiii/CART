using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Remembers which objects each topic changed, and shows them when you point at the topic on the open pill: while a
    /// controller ray or hand hovers a topic's blob (<see cref="OrbTopicsFeedback"/>), the blob swells a little and the
    /// shadow of every object that topic's requests changed (color, size, place, through
    /// <see cref="SceneObjectSelector"/>'s tools) takes on the topic's color, fading in and out softly
    /// (<see cref="ObjectShadows"/> reads it with <see cref="TryGetTint"/>). An object belongs to every topic that
    /// changed it. The orb's own shadow never changes.
    /// </summary>
    [DefaultExecutionOrder(55)]   // after OrbTopicsFeedback has placed the blobs, before ObjectShadows draws
    public class TopicObjectLinks : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("The orb's topics. Empty = the one on this GameObject.")]
        private OrbTopicsLogic m_Topics;

        [SerializeField]
        [Tooltip("Draws the topics on the pill. Empty = the one on this GameObject.")]
        private OrbTopicsFeedback m_TopicsFeedback;

        [SerializeField]
        [Tooltip("The orb's shape: topics are pointed at only while it is open into the pill. Empty = the one on this " +
                 "GameObject.")]
        private OrbControlsFeedback m_Shape;

        [SerializeField]
        [Tooltip("Interactable that covers the orb and the pill. Empty = the orb's (OrbControlsInput).")]
        private XRBaseInteractable m_Interactable;

        [SerializeField]
        [Tooltip("The object tools' selector, whose changes are remembered. Empty = found in the scene.")]
        private SceneObjectSelector m_Selector;

        [SerializeField]
        [Tooltip("Seconds a shadow takes to take on the topic's color when you point at the topic.")]
        private float m_FadeInTime = 0.25f;

        [SerializeField]
        [Tooltip("Seconds a shadow takes to go back to dark when you point away.")]
        private float m_FadeOutTime = 0.5f;

        [SerializeField]
        [Tooltip("How open the pill must be (0 to 1) before its topics can be pointed at.")]
        [Range(0f, 1f)]
        private float m_MinOpen = 0.8f;

        [SerializeField]
        [Tooltip("Material with the CART/Aura shader (Aura): the outline around the topic's objects, in the usual " +
                 "highlight color (OrbObjectHighlighter's). Empty = no outline.")]
        private Material m_AuraMaterial;

        [SerializeField]
        [Tooltip("How much larger than the object the outline is (1.1 = 10%).")]
        private float m_AuraScale = 1.1f;

        [SerializeField]
        [Tooltip("Strength of the outline, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_AuraStrength = 0.9f;

        [SerializeField]
        [Tooltip("Log which topic is pointed at and which objects each topic is credited with, to the Console.")]
        private bool m_DebugLog = true;

        private static readonly int k_Color = Shader.PropertyToID("_Color");
        private static readonly int k_RevealCenter = Shader.PropertyToID("_RevealCenter");
        private static readonly int k_RevealRadius = Shader.PropertyToID("_RevealRadius");
        private static readonly int k_RevealSoftness = Shader.PropertyToID("_RevealSoftness");
        private static readonly int k_BoundsCenter = Shader.PropertyToID("_BoundsCenter");
        private static readonly int k_BoundsExtents = Shader.PropertyToID("_BoundsExtents");

        private sealed class Link
        {
            public Renderer Target;
            public Color Color;
            public float Shown;
        }

        private readonly Dictionary<Renderer, Renderer> m_Auras = new Dictionary<Renderer, Renderer>();
        private MaterialPropertyBlock m_Block;
        private OrbObjectHighlighter m_Highlighter;

        private const float k_SortingTimeout = 8f;   // a request that never got a topic (the sorter failed)

        private readonly Dictionary<string, List<Renderer>> m_Changed = new Dictionary<string, List<Renderer>>();
        private readonly List<Renderer> m_Waiting = new List<Renderer>();   // changed before their request had a topic
        private readonly List<Link> m_Links = new List<Link>();
        private string m_CurrentTopicId;   // the topic your latest request was sorted into
        private bool m_Sorting;            // your latest request is being sorted into a topic
        private float m_SortingSince;
        private string m_HoveredTopicId;

        /// <summary>The topic pointed at on the pill now, or null.</summary>
        public string hoveredTopicId => m_HoveredTopicId;

        /// <summary>Seconds a shadow takes to take on the topic's color when you point at the topic.</summary>
        public float fadeInTime
        {
            get => m_FadeInTime;
            set => m_FadeInTime = Mathf.Max(0.01f, value);
        }

        /// <summary>Seconds a shadow takes to go back to dark when you point away.</summary>
        public float fadeOutTime
        {
            get => m_FadeOutTime;
            set => m_FadeOutTime = Mathf.Max(0.01f, value);
        }

        private void Awake()
        {
            if (m_Topics == null)
                m_Topics = GetComponent<OrbTopicsLogic>();
            if (m_TopicsFeedback == null)
                m_TopicsFeedback = GetComponent<OrbTopicsFeedback>();
            if (m_Shape == null)
                m_Shape = GetComponent<OrbControlsFeedback>();
            if (m_Selector == null)
                m_Selector = FindAnyObjectByType<SceneObjectSelector>();
            m_Block = new MaterialPropertyBlock();
        }

        private void OnDestroy()
        {
            foreach (var aura in m_Auras.Values)
                if (aura != null)
                    Destroy(aura.gameObject);
        }

        private void OnEnable()
        {
            if (m_Topics != null)
            {
                m_Topics.utteranceStarted += OnUtteranceStarted;
                m_Topics.utteranceFinished += OnUtteranceFinished;
                m_Topics.topicDecided += OnTopicDecided;
                m_Topics.utteranceIgnored += OnUtteranceIgnored;
            }
            if (m_Selector != null)
                m_Selector.objectsChanged += OnObjectsChanged;
        }

        private void OnDisable()
        {
            if (m_Topics != null)
            {
                m_Topics.utteranceStarted -= OnUtteranceStarted;
                m_Topics.utteranceFinished -= OnUtteranceFinished;
                m_Topics.topicDecided -= OnTopicDecided;
                m_Topics.utteranceIgnored -= OnUtteranceIgnored;
            }
            if (m_Selector != null)
                m_Selector.objectsChanged -= OnObjectsChanged;
            Credit(m_CurrentTopicId);   // never lose a change
            m_Sorting = false;
            SetHovered(null);
            m_Links.Clear();
            foreach (var aura in m_Auras.Values)
                if (aura != null)
                    aura.enabled = false;
        }

        /// <summary>The objects <paramref name="topicId"/>'s requests changed (empty if none).</summary>
        public IReadOnlyList<Renderer> ObjectsChangedBy(string topicId) =>
            topicId != null && m_Changed.TryGetValue(topicId, out var list) ? list : (IReadOnlyList<Renderer>)System.Array.Empty<Renderer>();

        /// <summary>
        /// The topic color <paramref name="target"/>'s shadow takes now, and how much (0 = its usual dark, 1 = fully the
        /// topic's color). False when no topic pointed at concerns it.
        /// </summary>
        public bool TryGetTint(Renderer target, out Color color, out float amount)
        {
            foreach (var link in m_Links)
            {
                if (link.Target != target || link.Shown <= 0f)
                    continue;
                color = link.Color;
                amount = link.Shown * link.Shown * (3f - 2f * link.Shown);
                return true;
            }
            color = default;
            amount = 0f;
            return false;
        }

        // ---------- remembering ----------

        // You started or finished speaking a request: its topic is not known until the orb has sorted it.
        private void OnUtteranceStarted() => StartSorting();

        private void OnUtteranceFinished(string text) => StartSorting();

        private void StartSorting()
        {
            m_Sorting = true;
            m_SortingSince = Time.unscaledTime;
        }

        // The request has its topic: the changes made meanwhile belong to it, and so do the ones that follow.
        private void OnTopicDecided(OrbTopicsLogic.Topic topic, bool isNew)
        {
            m_CurrentTopicId = topic.id;
            m_Sorting = false;
            Credit(m_CurrentTopicId);
        }

        // Not a request (no new topic): the changes stay with the topic the conversation is on.
        private void OnUtteranceIgnored(string text)
        {
            m_Sorting = false;
            Credit(m_CurrentTopicId);
        }

        // A tool changed objects: they belong to the topic of the request, once it is known.
        private void OnObjectsChanged(string toolName, IReadOnlyList<Renderer> changed)
        {
            foreach (var r in changed)
                if (r != null && !m_Waiting.Contains(r))
                    m_Waiting.Add(r);
            if (!m_Sorting)
                Credit(m_CurrentTopicId);
        }

        // The changes waiting for their topic go to this one (they keep waiting if there is no topic yet).
        private void Credit(string topicId)
        {
            if (topicId == null || m_Waiting.Count == 0)
                return;
            if (!m_Changed.TryGetValue(topicId, out var list))
                m_Changed[topicId] = list = new List<Renderer>();
            foreach (var r in m_Waiting)
                if (r != null && !list.Contains(r))
                    list.Add(r);
            if (m_DebugLog)
                Debug.Log($"[TopicObjectLinks] Topic '{TopicName(topicId)}' changed: {string.Join(", ", list.ConvertAll(r => r != null ? r.name : "?"))}", this);
            m_Waiting.Clear();
        }

        // ---------- pointing at a topic ----------

        private void LateUpdate()
        {
            if (m_Sorting && Time.unscaledTime - m_SortingSince > k_SortingTimeout)
            {
                m_Sorting = false;   // never sorted: the changes stay with the topic the conversation is on
                Credit(m_CurrentTopicId);
            }
            SetHovered(FindHoveredTopic());
            UpdateTints();
        }

        private void SetHovered(string topicId)
        {
            if (m_DebugLog && topicId != m_HoveredTopicId && topicId != null)
                Debug.Log($"[TopicObjectLinks] Pointing at topic '{TopicName(topicId)}': " +
                          $"{ObjectsChangedBy(topicId).Count} object(s) to outline", this);
            m_HoveredTopicId = topicId;
            if (m_TopicsFeedback != null)
                m_TopicsFeedback.highlightedTopicId = topicId;
        }

        // The topic whose blob the pointer is on, while the pill is open.
        private string FindHoveredTopic()
        {
            if (m_Interactable == null)
            {
                // OrbControlsInput may add the orb's interactable only when it starts.
                var input = GetComponent<OrbControlsInput>();
                m_Interactable = input != null && input.interactable != null ? input.interactable : GetComponent<XRBaseInteractable>();
            }
            if (m_Topics == null || m_TopicsFeedback == null || m_Interactable == null || !m_Interactable.isHovered)
                return null;
            if (m_Shape != null && m_Shape.openProgress < m_MinOpen)
                return null;
            if (!TryGetHoverPoint(out Vector3 point))
                return null;

            string best = null;
            float bestDistance = float.PositiveInfinity;
            foreach (var topic in m_Topics.topics)
            {
                if (!m_TopicsFeedback.TryGetTopicPlace(topic.id, out Vector3 center, out float diameter, out _))
                    continue;
                // Generous: the blob and a little around it, so the pointer doesn't slip off between them.
                float reach = Mathf.Max(diameter * 0.75f, m_TopicsFeedback.topicWidth * 0.5f);
                // On the pill's plane: the ray hits the front of the pill's collider, a radius in front of the colors.
                Vector3 offset = transform.InverseTransformVector(point - center);
                offset.z = 0f;
                float distance = transform.TransformVector(offset).magnitude;
                if (distance <= reach && distance < bestDistance)
                {
                    bestDistance = distance;
                    best = topic.id;
                }
            }
            return best;
        }

        private bool TryGetHoverPoint(out Vector3 point)
        {
            foreach (var interactor in m_Interactable.interactorsHovering)
            {
                if (interactor is ICurveInteractionDataProvider curve && curve.TryGetCurveEndPoint(out point) != EndPointType.None)
                    return true;
                point = interactor.GetAttachTransform(m_Interactable).position;
                return true;
            }
            point = default;
            return false;
        }

        // ---------- the shadows' tint ----------

        // The hovered topic's objects ease toward its color; the others ease back to dark.
        private void UpdateTints()
        {
            Color color = default;
            bool hasColor = m_HoveredTopicId != null
                            && m_TopicsFeedback.TryGetTopicPlace(m_HoveredTopicId, out _, out _, out color);
            var wanted = hasColor ? ObjectsChangedBy(m_HoveredTopicId) : null;
            if (wanted != null)
                foreach (var r in wanted)
                    if (r != null && FindLink(r) == null)
                        m_Links.Add(new Link { Target = r, Color = color });

            float dt = Time.unscaledDeltaTime;
            for (int i = m_Links.Count - 1; i >= 0; i--)
            {
                var link = m_Links[i];
                bool on = link.Target != null && wanted != null && Contains(wanted, link.Target);
                if (on)
                {
                    // Switching straight from another topic: the color moves over rather than jumping.
                    link.Color = link.Shown > 0f ? Color.Lerp(link.Color, color, 1f - Mathf.Exp(-dt / 0.1f)) : color;
                }
                float pace = on ? m_FadeInTime : m_FadeOutTime;
                link.Shown = Mathf.MoveTowards(link.Shown, on ? 1f : 0f, dt / Mathf.Max(0.01f, pace));
                DrawOutline(link);
                if (link.Target == null || (!on && link.Shown <= 0f))
                    m_Links.RemoveAt(i);
            }
        }

        // ---------- the outlines ----------

        // The topic's color around the object: a slightly larger copy of its mesh, on it, so it follows it.
        private void DrawOutline(Link link)
        {
            if (m_AuraMaterial == null || link.Target == null)
                return;
            if (!m_Auras.TryGetValue(link.Target, out var aura) || aura == null)
            {
                if (!link.Target.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
                    return;
                var go = new GameObject("Topic Outline");
                go.transform.SetParent(link.Target.transform, false);
                go.transform.localScale = Vector3.one * m_AuraScale;
                go.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                aura = go.AddComponent<MeshRenderer>();
                aura.sharedMaterial = m_AuraMaterial;
                aura.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                aura.receiveShadows = false;
                m_Auras[link.Target] = aura;
            }

            float shown = link.Shown * link.Shown * (3f - 2f * link.Shown);
            aura.enabled = shown > 0.001f && link.Target.enabled;
            if (!aura.enabled)
                return;
            // The usual highlight color (the tools' outline), not the topic's.
            if (m_Highlighter == null)
                m_Highlighter = FindAnyObjectByType<OrbObjectHighlighter>();
            var c = m_Highlighter != null ? m_Highlighter.workingColor : new Color(0.7f, 0.7f, 0.72f, 1f);
            c.a = m_AuraStrength * shown;
            var mesh = aura.GetComponent<MeshFilter>().sharedMesh;
            aura.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, c);
            m_Block.SetVector(k_RevealCenter, link.Target.bounds.center);
            m_Block.SetFloat(k_RevealRadius, 100f);   // all of it at once
            m_Block.SetFloat(k_RevealSoftness, 0.05f);
            m_Block.SetVector(k_BoundsCenter, mesh.bounds.center);
            m_Block.SetVector(k_BoundsExtents, mesh.bounds.extents);
            aura.SetPropertyBlock(m_Block);
        }

        private string TopicName(string topicId)
        {
            if (m_Topics != null)
                foreach (var topic in m_Topics.topics)
                    if (topic.id == topicId)
                        return topic.title;
            return topicId;
        }

        private Link FindLink(Renderer target)
        {
            foreach (var link in m_Links)
                if (link.Target == target)
                    return link;
            return null;
        }

        private static bool Contains(IReadOnlyList<Renderer> list, Renderer r)
        {
            foreach (var item in list)
                if (item == r)
                    return true;
            return false;
        }
    }
}
