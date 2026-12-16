using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace cart_sw2449.UI
{
    /// <summary>
    /// The agent orb's UI: the toolbar on the open pill, the captions of what the model says, and the topics' labels.
    /// </summary>
    /// <remarks>
    /// Sits on the orb's GameObject, next to <see cref="Orb"/> and <see cref="OrbTopics"/>. The UI documents are on
    /// children of the orb.
    /// </remarks>
    [RequireComponent(typeof(OrbTopics))]
    public class OrbUI : AgentPartHost
    {
        [SerializeField]
        [Tooltip("The live voice session, for the captions. Empty = found in the scene.")]
        private GptLiveSession m_Session;

        [SerializeField]
        [Tooltip("The captions, the topics' labels and their summaries.")]
        private OrbCaptionsController m_Captions = new OrbCaptionsController();

        [SerializeField]
        [Tooltip("The toolbar with the mute, pause and captions buttons.")]
        private OrbToolbarController m_Toolbar = new OrbToolbarController();

        /// <summary>The live voice session, for the captions.</summary>
        public GptLiveSession session
        {
            get => m_Session;
            set => m_Session = value;
        }

        /// <summary>The captions, the topics' labels and their summaries.</summary>
        public OrbCaptionsController captions => m_Captions;

        /// <summary>The toolbar with the mute, pause and captions buttons.</summary>
        public OrbToolbarController toolbar => m_Toolbar;

        /// <inheritdoc/>
        protected override void Awake()
        {
            if (m_Session == null)
                m_Session = FindAnyObjectByType<GptLiveSession>();
            base.Awake();
        }

        /// <inheritdoc/>
        protected override AgentPart[] ListParts() => new AgentPart[] { m_Captions, m_Toolbar };
    }

    /// <summary>
    /// Live captions beside the agent orb, on one line: what the model says, below it, on an <c>OrbCaption.uxml</c> document, or
    /// laid flat near the user's edge of the tabletop while the orb is placed on the table (<see cref="OrbPlacement"/>). What
    /// you say is not captioned. Shows the end of the current turn, and fades the caption away a few seconds after the
    /// model goes quiet. Follows the orb's captions setting (<see cref="OrbControlsLogic.captionsOn"/>). Sits on
    /// a child of the orb (<see cref="holder"/>) and undoes the orb's scale, so the captions keep their size.
    /// <para>
    /// Also labels the topics on the open pill: while a ray points at one of the colors on the pill, the topic's short
    /// title (<see cref="OrbTopicsLogic.Topic.title"/>) shows just above it, on a copy of the model caption's document.
    /// Pointing at a topic that changed no objects (so nothing in the room lights up) shows the summary of the model's
    /// answers in it (<see cref="OrbTopicsLogic.Topic.summary"/>) on its own card just below the caption, on the table
    /// or below the orb, while the caption keeps showing.
    /// </para>
    /// </summary>
    [Serializable]
    public sealed class OrbCaptionsController : AgentPart
    {
        private const string k_RootName = "CaptionRoot";
        private const string k_TextName = "Text";
        private const string k_HiddenClass = "orb-caption--hidden";
        private const string k_DotName = "Dot";
        private const string k_DotClass = "orb-caption--dot";
        private const string k_FullClass = "orb-caption--full";
        private const float k_PillOpen = 0.85f;   // how open the pill must be before its colors are labelled
        private const float k_LabelHalfHeight = 0.014f;   // about half a one-line caption card, in metres

        [NonSerialized] private GptLiveSession m_Session;

        [NonSerialized] private OrbControlsLogic m_Controls;

        [SerializeField]
        [Tooltip("Object the captions sit on, a child of the orb. Kept at the orb's center, in metres.")]
        private Transform m_Holder;

        [SerializeField]
        [Tooltip("Caption of what the model says, shown below the orb.")]
        private UIDocument m_ModelCaption;

        [SerializeField]
        [Tooltip("Depth of the model's caption below the orb's center, in metres.")]
        private float m_ModelDepth = 0.085f;

        [SerializeField]
        [Tooltip("While the orb is placed on the table, lay the model's caption flat near the user's edge of the " +
                 "tabletop, square with the table's edges and readable from the user's side. Off, or while the orb follows the " +
                 "user or is held, the caption stays below the orb.")]
        private bool m_ProjectOnTable = true;

        [SerializeField]
        [Tooltip("On the table: distance from the table's edge nearest the user to the caption's centre, in metres. " +
                 "The caption is centred along that edge.")]
        private float m_TableEdgeInset = 0.1f;

        [SerializeField]
        [Tooltip("On the table: gap between the tabletop and the caption, in metres, so it does not sink into the surface.")]
        private float m_TableLift = 0.003f;

        [SerializeField]
        [Tooltip("On the table: size of the caption relative to its size below the orb, as it is seen at a slant.")]
        private float m_TableScale = 1.3f;

        [SerializeField]
        [Tooltip("Most characters kept on the caption's line: the end of the turn. The card grows to its widest and " +
                 "then shows only the end that fits, so keep this above what fits.")]
        private int m_MaxCharacters = 200;

        [SerializeField]
        [Tooltip("Seconds a caption stays after its speaker goes quiet.")]
        private float m_HoldSeconds = 3f;

        [SerializeField]
        [Tooltip("Label the topics on the open pill with their titles while a ray points at them.")]
        private bool m_TopicLabels = true;

        [SerializeField]
        [Tooltip("Gap between the top of the pill and the bottom of a topic's label, in metres.")]
        private float m_TopicLabelGap = 0.015f;

        [SerializeField]
        [Tooltip("While a ray points at a topic that changed no objects in the room, show a one-line summary of what " +
                 "the model answered in it (OrbTopicsLogic) on its own card just below the caption: on the table or " +
                 "below the orb. It stands in for the objects that light up for other topics. The pill still shows " +
                 "the topic's title.")]
        private bool m_SummaryWithoutObjects = true;

        [SerializeField]
        [Tooltip("Distance from the caption's centre to the summary card's centre, in metres (before the caption's " +
                 "table scale): one row below it.")]
        private float m_SummaryGap = 0.035f;

        private readonly StringBuilder m_ModelText = new StringBuilder();
        private float m_ModelAt = float.NegativeInfinity;
        private bool m_ModelDirty;

        [NonSerialized] private OrbTopicsLogic m_TopicsLogic;
        [NonSerialized] private OrbTopicsFeedback m_TopicsFeedback;
        [NonSerialized] private OrbControlsFeedback m_Shape;
        [NonSerialized] private OrbControlsInput m_OrbInput;
        [NonSerialized] private OrbPlacement m_Placement;
        private UIDocument m_TopicLabel;
        [NonSerialized] private TopicObjectLinks m_Links;
        private string m_LabelledText;
        private UIDocument m_SummaryCard;
        private string m_ShownSummary;   // the summary on its card now, or null
        private string m_ShownTopicId;   // whose summary it is

        /// <summary>Depth of the model's caption below the orb's center, in metres.</summary>
        public float modelDepth
        {
            get => m_ModelDepth;
            set => m_ModelDepth = value;
        }

        /// <summary>
        /// Whether the model's caption lies flat near the user's edge of the tabletop while the orb is placed on the
        /// table (<see cref="OrbPlacement.State.OnTable"/>). Otherwise it stays below the orb.
        /// </summary>
        public bool projectOnTable
        {
            get => m_ProjectOnTable;
            set => m_ProjectOnTable = value;
        }

        /// <summary>On the table: distance from the table's edge nearest the user to the caption's centre, in metres.</summary>
        public float tableEdgeInset
        {
            get => m_TableEdgeInset;
            set => m_TableEdgeInset = value;
        }

        /// <summary>On the table: gap between the tabletop and the caption, in metres.</summary>
        public float tableLift
        {
            get => m_TableLift;
            set => m_TableLift = value;
        }

        /// <summary>On the table: size of the caption relative to its size below the orb.</summary>
        public float tableScale
        {
            get => m_TableScale;
            set => m_TableScale = value;
        }

        /// <summary>Most characters kept on the caption's line; the card shows the end that fits.</summary>
        public int maxCharacters
        {
            get => m_MaxCharacters;
            set => m_MaxCharacters = Mathf.Max(10, value);
        }

        /// <summary>Seconds a caption stays after its speaker goes quiet.</summary>
        public float holdSeconds
        {
            get => m_HoldSeconds;
            set => m_HoldSeconds = value;
        }

        /// <summary>Whether the topics on the open pill are labelled with their titles while a ray points at them.</summary>
        public bool topicLabels
        {
            get => m_TopicLabels;
            set => m_TopicLabels = value;
        }

        /// <summary>
        /// Whether pointing at a topic that changed no objects shows the summary of the model's answers in it
        /// (<see cref="OrbTopicsLogic.Topic.summary"/>) on its own card below the caption, in place of the objects
        /// that light up for other topics.
        /// </summary>
        public bool summaryWithoutObjects
        {
            get => m_SummaryWithoutObjects;
            set => m_SummaryWithoutObjects = value;
        }

        /// <summary>Distance from the caption's centre to the summary card's centre, in metres.</summary>
        public float summaryGap
        {
            get => m_SummaryGap;
            set => m_SummaryGap = value;
        }

        /// <summary>Gap between the top of the pill and the bottom of a topic's label, in metres.</summary>
        public float topicLabelGap
        {
            get => m_TopicLabelGap;
            set => m_TopicLabelGap = value;
        }

        /// <summary>Object the captions sit on, a child of the orb. Kept at the orb's center, in metres.</summary>
        public Transform holder
        {
            get => m_Holder;
            set => m_Holder = value;
        }

        /// <summary>Caption of what the model says, shown below the orb.</summary>
        public UIDocument modelCaption
        {
            get => m_ModelCaption;
            set => m_ModelCaption = value;
        }

        protected internal override void OnEnable()
        {
            m_Session = ((OrbUI)host).session;
            var orb = GetComponent<Orb>();
            m_Controls = orb.controls;
            m_Shape = orb.controlsFeedback;
            m_OrbInput = orb.controlsInput;
            m_Placement = orb.placement;
            var topics = GetComponent<OrbTopics>();
            m_TopicsLogic = topics.logic;
            m_TopicsFeedback = topics.feedback;
            m_Links = topics.links;
            if (m_Session == null)
                return;
            m_Session.outputTranscriptDelta += OnModelText;
        }

        protected internal override void OnDisable()
        {
            if (m_Session == null)
                return;
            m_Session.outputTranscriptDelta -= OnModelText;
        }

        protected internal override void LateUpdate()
        {
            if (m_Holder == null)
                return;

            // In metres, whatever the orb's scale; the orb already faces the user.
            float scale = m_Holder.parent != null ? Mathf.Max(1e-4f, m_Holder.parent.lossyScale.x) : 1f;
            m_Holder.localPosition = Vector3.zero;
            m_Holder.localRotation = Quaternion.identity;
            m_Holder.localScale = Vector3.one / scale;
            bool onTable = m_ModelCaption != null && PlaceOnTable(m_ModelCaption.transform);
            if (m_ModelCaption != null && !onTable)
            {
                m_ModelCaption.transform.localPosition = new Vector3(0f, -m_ModelDepth, 0f);
                m_ModelCaption.transform.localRotation = Quaternion.identity;
                m_ModelCaption.transform.localScale = Vector3.one;
            }

            string hovered = HoveredTopic(out var place, out float diameter);
            UpdateTopicLabel(m_TopicLabels ? hovered : null, place, diameter);

            float now = Time.unscaledTime;
            bool on = m_Controls == null || m_Controls.captionsOn;
            Show(m_ModelCaption, m_ModelText, ref m_ModelDirty, on && now - m_ModelAt < m_HoldSeconds);

            // Pointing at a topic that changed no objects shows its summary on its own card just below the caption,
            // as pointing at one that did lights up its objects. Both show at once.
            UpdateSummary(SummarizedTopic(hovered));
        }

        // ---------- summaries of topics with no objects ----------

        // The topic, if it changed no objects and the model has answered in it; otherwise null.
        private OrbTopicsLogic.Topic SummarizedTopic(string id)
        {
            if (!m_SummaryWithoutObjects || id == null || m_TopicsLogic == null)
                return null;
            if (m_Links != null && m_Links.ObjectsChangedBy(id).Count > 0)
                return null;   // its objects light up instead
            foreach (var topic in m_TopicsLogic.topics)
                if (topic.id == id)
                    return string.IsNullOrWhiteSpace(topic.summary) ? null : topic;
            return null;
        }

        // The summary's card sits one row below the caption, in the caption's plane: below it under the orb, nearer
        // the user on the table. It keeps its place whether or not the caption is showing. A dot in the topic's
        // colour, as on the pill, comes before the text.
        private void UpdateSummary(OrbTopicsLogic.Topic topic)
        {
            if (topic == null && m_SummaryCard == null)
                return;
            if (m_SummaryCard == null && (m_SummaryCard = MakeCopy("Topic Summary")) == null)
                return;
            string summary = topic?.summary;
            if (summary != m_ShownSummary || topic?.id != m_ShownTopicId)
            {
                m_ShownSummary = summary;
                m_ShownTopicId = topic?.id;
                SetCardText(m_SummaryCard, summary);
                if (topic != null)
                    SetDot(m_SummaryCard, topic.color);
            }
            if (topic == null || m_ModelCaption == null)
                return;
            var caption = m_ModelCaption.transform;
            var card = m_SummaryCard.transform;
            card.localScale = caption.localScale;
            card.SetPositionAndRotation(caption.position - caption.up * (m_SummaryGap * caption.lossyScale.y), caption.rotation);
        }

        // ---------- the caption on the table ----------

        // While the orb sits on the table, lays the caption flat near the user's edge of the tabletop, centred along
        // that edge and square with the table's
        // edges, its top edge on the far side from the user so it reads like a page on the desk. It does not turn as
        // the user moves. Returns false (caption stays under the orb) while the orb follows the user or is held, or
        // when there is no table.
        private bool PlaceOnTable(Transform caption)
        {
            if (!m_ProjectOnTable || m_Placement == null || m_Placement.state != OrbPlacement.State.OnTable)
                return false;
            var table = m_Placement.roomTable;
            if (table == null || !table.hasTable)
                return false;

            var plane = table.table.transform;
            Vector3 normal = table.table.normal;
            Vector3 away = AwayAlongTableEdge(table, plane, normal, out float halfDepth);

            // Centred along the user's edge, pulled in from it by the inset (never past the table's centre line).
            float fromCenter = Mathf.Max(0f, halfDepth - m_TableEdgeInset);
            Vector3 spot = table.table.center - away * fromCenter;

            // The document faces along its forward (as under the orb, where forward points away from the user), so
            // forward goes down into the table and the text's up points away from the user.
            caption.SetPositionAndRotation(spot + normal * m_TableLift, Quaternion.LookRotation(-normal, away));
            caption.localScale = Vector3.one * Mathf.Max(0.1f, m_TableScale);
            return true;
        }

        // The table's edge direction (one of its four sides) nearest to "away from the user": the direction the room
        // table laid its objects out by, so the caption lines up with the row of objects and the table's edges.
        // Also gives half the table's depth along that direction (plane space: size.x along x, size.y along z).
        private static Vector3 AwayAlongTableEdge(RoomTable table, Transform plane, Vector3 normal, out float halfDepth)
        {
            Vector3 away = Vector3.ProjectOnPlane(table.layoutForward, normal);
            Vector3 x = Vector3.ProjectOnPlane(plane.right, normal).normalized;
            Vector3 z = Vector3.ProjectOnPlane(plane.forward, normal).normalized;
            Vector2 size = table.table.size;
            float alongX = Vector3.Dot(away, x);
            float alongZ = Vector3.Dot(away, z);
            if (away.sqrMagnitude >= 1e-6f && Mathf.Abs(alongX) >= Mathf.Abs(alongZ))
            {
                halfDepth = size.x * 0.5f;
                return x * Mathf.Sign(alongX);
            }
            halfDepth = size.y * 0.5f;
            return away.sqrMagnitude < 1e-6f ? z : z * Mathf.Sign(alongZ);
        }

        // ---------- topic labels on the pill ----------

        private void UpdateTopicLabel(string id, Vector3 place, float diameter)
        {
            if (id == null)
            {
                SetTopicLabel(null);
                return;
            }
            if (m_TopicLabel == null && (m_TopicLabel = MakeCopy("Topic Label")) == null)
                return;
            string text = TitleOf(id);   // can change while pointed at, when the topic agent refines it
            if (text != m_LabelledText)
                SetTopicLabel(text);
            // Above the pill (not just the color), clear of its edge, in the pill's plane (the orb faces the user). The
            // label's document is centred on its position, so half its card's height is added too.
            Vector3 up = m_Holder.parent != null ? m_Holder.parent.up : Vector3.up;
            float pillHalf = Mathf.Max(diameter * 0.5f, m_Shape != null ? m_Shape.openHeight * 0.5f : 0f);
            m_TopicLabel.transform.position = place + up * (pillHalf + m_TopicLabelGap + k_LabelHalfHeight);
            m_TopicLabel.transform.localRotation = Quaternion.identity;
        }

        // The topic on the open pill a ray points at: the color nearest to where the ray meets the orb, if it is on it.
        private string HoveredTopic(out Vector3 place, out float diameter)
        {
            place = default;
            diameter = 0f;
            if (m_TopicsLogic == null || m_TopicsFeedback == null || m_Shape == null || m_OrbInput == null
                || m_OrbInput.interactable == null || m_Shape.openProgress < k_PillOpen)
                return null;
            var hovering = m_OrbInput.interactable.interactorsHovering;
            if (hovering.Count == 0)
                return null;

            string best = null;
            float bestDistance = float.PositiveInfinity;
            foreach (var interactor in hovering)
            {
                if (!(interactor is IXRRayProvider ray))
                    continue;
                Vector3 point = ray.rayEndPoint;
                foreach (var topic in m_TopicsLogic.topics)
                {
                    if (!m_TopicsFeedback.TryGetTopicPlace(topic.id, out var at, out float size, out _))
                        continue;
                    // Measured across the pill's face, so the depth of the hit doesn't matter.
                    Vector3 offset = Vector3.ProjectOnPlane(point - at, m_Holder.parent != null ? m_Holder.parent.forward : Vector3.forward);
                    float distance = offset.magnitude;
                    if (distance <= size * 0.75f && distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = topic.id;
                        place = at;
                        diameter = size;
                    }
                }
            }
            return best;
        }

        private string TitleOf(string id)
        {
            foreach (var topic in m_TopicsLogic.topics)
                if (topic.id == id)
                    return string.IsNullOrWhiteSpace(topic.title) ? $"Topic {topic.number}" : topic.title;
            return null;
        }

        // A copy of the model caption's document (same layout, panel settings and theme), for a label or a card.
        private UIDocument MakeCopy(string copyName)
        {
            if (m_ModelCaption == null)
                return null;
            var copy = Instantiate(m_ModelCaption.gameObject, m_Holder, false);
            copy.name = copyName;
            copy.transform.localScale = Vector3.one;   // the caption may be enlarged on the table
            var document = copy.GetComponent<UIDocument>();
            if (document != null)
                StartCoroutine(ShowWholeLine(document));
            return document;
        }

        // A copy shows its whole line, unlike the caption, which keeps a fixed width and runs on. Its tree is built
        // a frame or so after the copy is made.
        private static IEnumerator ShowWholeLine(UIDocument document)
        {
            VisualElement root = null;
            while (document != null && (root = document.rootVisualElement?.Q<VisualElement>(k_RootName)) == null)
                yield return null;
            root?.AddToClassList(k_FullClass);
        }

        private void SetTopicLabel(string text)
        {
            m_LabelledText = text;
            SetCardText(m_TopicLabel, text);
        }

        // Shows the topic's colour dot on the card. Set here, not in the stylesheet: the colour is the topic's (data,
        // as the blobs on the pill), the one look value this document takes from code, by the user's decision.
        private static void SetDot(UIDocument document, Color color)
        {
            var root = document != null ? document.rootVisualElement?.Q<VisualElement>(k_RootName) : null;
            var dot = root?.Q<VisualElement>(k_DotName);
            if (dot == null)
                return;
            root.AddToClassList(k_DotClass);
            dot.style.backgroundColor = color;
            var round = new Length(50f, LengthUnit.Percent);
            dot.style.borderTopLeftRadius = round;
            dot.style.borderTopRightRadius = round;
            dot.style.borderBottomLeftRadius = round;
            dot.style.borderBottomRightRadius = round;
        }

        // Shows the text on a copy's card, or hides the card when the text is empty.
        private static void SetCardText(UIDocument document, string text)
        {
            var root = document != null ? document.rootVisualElement?.Q<VisualElement>(k_RootName) : null;
            if (root == null)
                return;
            root.EnableInClassList(k_HiddenClass, string.IsNullOrEmpty(text));
            var label = root.Q<Label>(k_TextName);
            if (label != null && !string.IsNullOrEmpty(text))
                label.text = text;
        }

        private void OnModelText(string delta, bool newTurn)
        {
            if (newTurn || Time.unscaledTime - m_ModelAt > m_HoldSeconds)
                m_ModelText.Clear();
            m_ModelText.Append(delta);
            m_ModelAt = Time.unscaledTime;
            m_ModelDirty = true;
        }

        private void Show(UIDocument document, StringBuilder text, ref bool dirty, bool visible)
        {
            var root = document != null ? document.rootVisualElement?.Q<VisualElement>(k_RootName) : null;
            if (root == null)
                return;
            visible &= text.Length > 0;
            root.EnableInClassList(k_HiddenClass, !visible);
            if (!visible || !dirty)
                return;
            var label = root.Q<Label>(k_TextName);
            if (label != null)
                label.text = Tail(OneLine(text.ToString()), m_MaxCharacters);
            dirty = false;
        }

        // The model's line breaks (and runs of spaces) as single spaces.
        private static string OneLine(string text)
        {
            var result = new StringBuilder(text.Length);
            bool space = false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    space = result.Length > 0;
                    continue;
                }
                if (space)
                    result.Append(' ');
                space = false;
                result.Append(c);
            }
            return result.ToString();
        }

        // The end of a long turn. Its start is cut off by the card anyway, so no ellipsis.
        private static string Tail(string text, int max)
        {
            return text.Length <= max ? text : text.Substring(text.Length - max);
        }
    }

    /// <summary>
    /// The agent orb's toolbar: binds <c>OrbToolbar.uxml</c>'s mute, pause and captions buttons to
    /// <see cref="OrbControlsLogic"/>, swaps each button's icon and tooltip with its state, shows the toolbar when
    /// <see cref="OrbControlsFeedback"/> says the pill has formed, and keeps the orb open while the pointer is on it.
    /// </summary>
    [Serializable]
    public sealed class OrbToolbarController : AgentPart
    {
        private const string k_RootName = "OrbToolbarRoot";
        private const string k_MuteButtonName = "MuteButton";
        private const string k_PauseButtonName = "PauseButton";
        private const string k_CaptionsButtonName = "CaptionsButton";
        private const string k_MuteIconName = "MuteIcon";
        private const string k_PauseIconName = "PauseIcon";
        private const string k_CaptionsIconName = "CaptionsIcon";
        private const string k_HiddenClass = "orb-toolbar--hidden";
        private const string k_MutedClass = "orb-toolbar__mute-icon--muted";
        private const string k_PausedClass = "orb-toolbar__pause-icon--paused";
        private const string k_CaptionsOffClass = "orb-toolbar__captions-icon--off";

        [NonSerialized] private OrbControlsLogic m_Logic;

        [NonSerialized] private OrbControlsFeedback m_Feedback;

        [SerializeField]
        [Tooltip("The toolbar's UI document (OrbToolbar.uxml), on a child of the orb.")]
        private UIDocument m_Document;

        private VisualElement m_Root;
        private Button m_MuteButton, m_PauseButton, m_CaptionsButton;
        private VisualElement m_MuteIcon, m_PauseIcon, m_CaptionsIcon;

        /// <summary>The toolbar's UI document (OrbToolbar.uxml), on a child of the orb.</summary>
        public UIDocument document
        {
            get => m_Document;
            set => m_Document = value;
        }

        protected internal override void OnEnable()
        {
            if (m_Document == null)
            {
                Debug.LogWarning("[OrbToolbarController] Assign the toolbar's UI document; the orb has no buttons.", host);
                return;
            }
            var orb = GetComponent<Orb>();
            m_Logic = orb.controls;
            m_Feedback = orb.controlsFeedback;
            if (m_Logic != null)
                m_Logic.stateChanged += Refresh;
            if (m_Feedback != null)
                m_Feedback.toolbarVisibleChanged += OnToolbarVisibleChanged;
            if (!TryBind())
                StartCoroutine(BindWhenReady());
        }

        protected internal override void OnDisable()
        {
            if (m_Logic != null)
            {
                m_Logic.stateChanged -= Refresh;
                m_Logic.SetHovered(this, false);
            }
            if (m_Feedback != null)
                m_Feedback.toolbarVisibleChanged -= OnToolbarVisibleChanged;
            Unbind();
        }

        private IEnumerator BindWhenReady()
        {
            // The visual tree can be built a frame after the component is enabled.
            while (!TryBind())
                yield return null;
        }

        private bool TryBind()
        {
            var root = m_Document != null ? m_Document.rootVisualElement : null;
            m_Root = root?.Q<VisualElement>(k_RootName);
            m_MuteButton = root?.Q<Button>(k_MuteButtonName);
            m_PauseButton = root?.Q<Button>(k_PauseButtonName);
            m_CaptionsButton = root?.Q<Button>(k_CaptionsButtonName);
            m_MuteIcon = root?.Q<VisualElement>(k_MuteIconName);
            m_PauseIcon = root?.Q<VisualElement>(k_PauseIconName);
            m_CaptionsIcon = root?.Q<VisualElement>(k_CaptionsIconName);
            if (m_Root == null || m_MuteButton == null || m_PauseButton == null || m_CaptionsButton == null)
                return false;

            m_MuteButton.clicked += OnMuteClicked;
            m_PauseButton.clicked += OnPauseClicked;
            m_CaptionsButton.clicked += OnCaptionsClicked;
            m_Root.RegisterCallback<PointerEnterEvent>(OnPointerEnter);
            m_Root.RegisterCallback<PointerLeaveEvent>(OnPointerLeave);

            m_Root.EnableInClassList(k_HiddenClass, m_Feedback == null || !m_Feedback.toolbarVisible);
            Refresh();
            return true;
        }

        private void Unbind()
        {
            if (m_Root == null)
                return;
            m_MuteButton.clicked -= OnMuteClicked;
            m_PauseButton.clicked -= OnPauseClicked;
            m_CaptionsButton.clicked -= OnCaptionsClicked;
            m_Root.UnregisterCallback<PointerEnterEvent>(OnPointerEnter);
            m_Root.UnregisterCallback<PointerLeaveEvent>(OnPointerLeave);
            m_Root = null;
        }

        // Shows the logic's current state without changing it.
        private void Refresh()
        {
            if (m_Root == null)
                return;
            bool hasLogic = m_Logic != null;
            m_MuteButton.SetEnabled(hasLogic);
            m_PauseButton.SetEnabled(hasLogic);
            m_CaptionsButton.SetEnabled(hasLogic);
            if (!hasLogic)
                return;

            m_MuteIcon?.EnableInClassList(k_MutedClass, m_Logic.muted);
            m_PauseIcon?.EnableInClassList(k_PausedClass, m_Logic.paused);
            m_CaptionsIcon?.EnableInClassList(k_CaptionsOffClass, !m_Logic.captionsOn);
            m_MuteButton.tooltip = m_Logic.muted ? "Unmute" : "Mute";
            m_PauseButton.tooltip = m_Logic.paused ? "Resume" : "Pause";
            m_CaptionsButton.tooltip = m_Logic.captionsOn ? "Hide captions" : "Show captions";
        }

        private void OnToolbarVisibleChanged(bool visible)
        {
            m_Root?.EnableInClassList(k_HiddenClass, !visible);
            if (!visible)
                m_Logic?.SetHovered(this, false);   // a hidden toolbar gets no leave event
        }

        private void OnPointerEnter(PointerEnterEvent evt) => m_Logic?.SetHovered(this, true);

        private void OnPointerLeave(PointerLeaveEvent evt) => m_Logic?.SetHovered(this, false);

        private void OnMuteClicked() => m_Logic?.ToggleMute();

        private void OnPauseClicked() => m_Logic?.TogglePause();

        private void OnCaptionsClicked() => m_Logic?.ToggleCaptions();
    }
}
