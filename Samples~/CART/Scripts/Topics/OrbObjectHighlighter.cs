using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace XRC.Projects.CART
{
    /// <summary>
    /// While the backend works on an object (a delegation after you mention it, or one that calls the color tool), the
    /// object is outlined by a soft, flowing aura in a neutral gray (or, with Use Topic Color, in the current topic's
    /// color, drawn out of the orb), in four clear stages:
    /// <list type="number">
    /// <item><b>Working:</b> the current topic's color thins in the orb, and a faint outline in that topic's color
    /// seeps over the object the tool guesses from what you said ("the cylinder", "the left one"), else the one you
    /// are looking at.</item>
    /// <item><b>Color chosen:</b> when the tool is called, the outline moves to the object it picked and grows
    /// stronger, still in the topic's color.</item>
    /// <item><b>Changing:</b> once the outline is at full strength, the object changes from its old color to the new
    /// one smoothly (the tool's color is held back until then).</item>
    /// <item><b>Done:</b> only after the color has finished changing, the outline holds a moment, then fades, and the
    /// topic's color seeps back into its place in the orb.</item>
    /// </list>
    /// Strands of wind from the orb to the object can be turned on with Show Wind; they are off by default. Works
    /// with <see cref="OrbTopicsFeedback"/>.
    /// </summary>
    [DefaultExecutionOrder(60)]   // after OrbTopicsFeedback has placed the colors this frame
    public class OrbObjectHighlighter : MonoBehaviour
    {
        private static readonly int k_Color = Shader.PropertyToID("_Color");
        private static readonly int k_RevealCenter = Shader.PropertyToID("_RevealCenter");
        private static readonly int k_RevealRadius = Shader.PropertyToID("_RevealRadius");
        private static readonly int k_RevealSoftness = Shader.PropertyToID("_RevealSoftness");
        private static readonly int k_BoundsCenter = Shader.PropertyToID("_BoundsCenter");
        private static readonly int k_BoundsExtents = Shader.PropertyToID("_BoundsExtents");
        private static readonly int k_Seed = Shader.PropertyToID("_Seed");
        private static readonly int k_FlowDir = Shader.PropertyToID("_FlowDir");

        // Phases of the morph (0 = the color at home in the orb, 1 = the aura covering the cube).
        private const float k_DrainEnd = 0.3f;           // the color has left the orb
        private const float k_TravelSpan = 0.6f;         // share of the morph a strand takes to pass through its path
        private const float k_StrandStagger = 0.12f;     // the last strand leaves this much later than the first
        private const float k_ArriveAt = 0.42f;          // the first strands reach the cube: the aura starts to seep in
        private const float k_SpreadEnd = 0.85f;         // the aura covers the cube
        private const float k_ApplyColorAt = 0.78f;      // the cube takes its new color

        private const int k_MaxStrands = 8;
        private const int k_TravelPoints = 40;           // path samples from the orb to the cube
        private const int k_WrapPoints = 24;             // path samples around the cube
        private const int k_PathPoints = k_TravelPoints + k_WrapPoints;
        private const int k_StrandPoints = 32;           // points of a visible strand

        [SerializeField]
        [Tooltip("The live voice session. Empty = found in the scene.")]
        private GptLiveSession m_Session;

        [SerializeField]
        [Tooltip("The cube tool: its target gets the aura, a call to it means the work is about the cube, and its " +
                 "color is applied when the aura covers the cube.")]
        private CubeColorTool m_Tool;

        [SerializeField]
        [Tooltip("The orb's colors. Empty = the one on this GameObject.")]
        private OrbTopicsFeedback m_Topics;

        [SerializeField]
        [Tooltip("Material with the CART/Aura shader (Aura): the soft, flowing aura around the cube.")]
        private Material m_AuraMaterial;

        [SerializeField]
        [FormerlySerializedAs("m_BeamMaterial")]
        [Tooltip("Material with the CART/Wind shader (Wind): the strands of wind the color drifts in.")]
        private Material m_WindMaterial;

        [SerializeField]
        [Tooltip("Words in what you say that mean the next backend work is about the cube.")]
        private string[] m_Keywords = { "cube", "box", "block" };

        [SerializeField]
        [Tooltip("Seconds the aura stays after the cube has taken its new color, before the color goes home.")]
        private float m_HoldAfterColor = 1.2f;

        [SerializeField]
        [Tooltip("Seconds the aura stays after the backend has finished, when no color was set.")]
        private float m_HoldTime = 1.5f;

        [SerializeField]
        [Tooltip("Seconds to wait for a topic color before showing the aura without one.")]
        private float m_TopicWait = 3f;

        [SerializeField]
        [Tooltip("Seconds from leaving the orb to the aura covering the cube (and the same to come back).")]
        private float m_MorphTime = 2.8f;

        [SerializeField]
        [Tooltip("Number of strands of wind in the gust.")]
        [Range(1, k_MaxStrands)]
        private int m_StrandCount = 5;

        [SerializeField]
        [Tooltip("Width of a strand, in metres.")]
        private float m_StrandWidth = 0.012f;

        [SerializeField]
        [Tooltip("Length of a strand, as a share of its way.")]
        [Range(0.1f, 1f)]
        private float m_StrandLength = 0.5f;

        [SerializeField]
        [Tooltip("How far apart the strands fan out midway, in metres.")]
        private float m_GustSpread = 0.045f;

        [SerializeField]
        [Tooltip("How far the strands sway as they go, in metres.")]
        private float m_Sway = 0.018f;

        [SerializeField]
        [Tooltip("How far the strands curl around the cube, in degrees.")]
        private float m_WrapAngle = 220f;

        [SerializeField]
        [Tooltip("Longest a strand gets, in metres, however far the object is: short wisps, never lines across the room.")]
        private float m_MaxStrandLength = 0.14f;

        [SerializeField]
        [Tooltip("Opacity of the strands, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_StrandOpacity = 0.4f;

        [SerializeField]
        [Tooltip("How much larger than the cube the aura is (1.08 = 8%).")]
        private float m_AuraScale = 1.08f;

        [SerializeField]
        [Tooltip("Strength of the aura, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_AuraStrength = 0.75f;

        [SerializeField]
        [Tooltip("Softness of the aura's spreading front, as a share of the cube's size.")]
        private float m_SpreadSoftness = 0.45f;

        [SerializeField]
        [FormerlySerializedAs("m_DefaultColor")]
        [Tooltip("Color of the outline (and the wind). With Use Topic Color on, used only when there is no topic " +
                 "color in the orb.")]
        private Color m_WorkingColor = new Color(0.7f, 0.7f, 0.72f, 1f);

        [SerializeField]
        [Tooltip("Outline the object in the current topic's color, drawn out of the orb. Off = a neutral gray " +
                 "(Working Color), and the orb keeps its colors.")]
        private bool m_UseTopicColor;

        [SerializeField]
        [Tooltip("Strength of the outline while the agent works, before the new color is known, relative to Aura Strength.")]
        [Range(0f, 1f)]
        private float m_WorkingStrength = 0.45f;

        [SerializeField]
        [Tooltip("Seconds the outline takes to grow from its working strength to full strength once the color is chosen.")]
        private float m_ColorShiftTime = 0.5f;

        [SerializeField]
        [Tooltip("Seconds the object takes to change from its old color to the new one, once the outline is at full strength.")]
        private float m_ColorBlendTime = 1f;

        [SerializeField]
        [Tooltip("Seconds the outline takes to fade away once the color is done (and the topic's color to return to " +
                 "the orb).")]
        private float m_ReturnTime = 0.9f;

        [SerializeField]
        [Tooltip("Show strands of wind travelling from the orb to the object. Off = only the outline on the object.")]
        private bool m_ShowWind;

        // One aura per object; it seeps in and draws back on its own, so the work can move to another object.
        private sealed class AuraState
        {
            public Renderer Target;
            public Renderer Aura;
            public float Reveal;
            public bool HasNewColor;      // the tool has said which color this object gets
            public Color NewColor;
            public float NewColorSince;
            public Color Shown;           // the outline's color now, easing toward the working or the new color
            public float ShownStrength;   // the outline's strength now, relative to Aura Strength
        }

        // An object changing from its old color to its new one.
        private sealed class ColorBlend
        {
            public Renderer Target;
            public Color From;
            public Color To;
            public float Start;
        }

        private readonly List<ColorBlend> m_Blends = new List<ColorBlend>();
        private OrbTopicsLogic m_TopicsLogic;
        private ObjectTweener m_Tweener;      // where a scaled or moved object is going: its aura goes there first
        private bool m_TopicSorting;        // your latest prompt hasn't been sorted into a topic yet
        private string m_DecidedTopicId;    // the topic your latest prompt was sorted into
        private float m_SortingSince;
        private const float k_SortingTimeout = 8f;   // a prompt that went unsorted (empty, or the sorter failed)

        private readonly List<Renderer> m_Targets = new List<Renderer>();   // the cubes the color goes to
        private readonly List<Renderer> m_PreviousTargets = new List<Renderer>();
        private readonly List<AuraState> m_Auras = new List<AuraState>();
        private readonly List<Renderer> m_PendingTargets = new List<Renderer>();
        private readonly List<Color> m_PendingColors = new List<Color>();
        private bool m_TargetsFromCall;   // the tool said which cubes; until then, the cube you look at is assumed
        private int m_RequestFrame = -1;
        private readonly Vector3[] m_GoalCenter = new Vector3[k_MaxStrands];
        private readonly float[] m_GoalSize = new float[k_MaxStrands];
        private readonly bool[] m_GoalSet = new bool[k_MaxStrands];
        private readonly LineRenderer[] m_Strands = new LineRenderer[k_MaxStrands];
        private MaterialPropertyBlock m_Block;
        private MaterialPropertyBlock m_StrandBlock;
        private readonly Vector3[] m_Corners = new Vector3[8];
        private readonly Vector3[] m_Path = new Vector3[k_PathPoints];
        private readonly float[] m_PathLength = new float[k_PathPoints];
        private readonly Vector3[] m_StrandPositions = new Vector3[k_StrandPoints];
        private float m_Morph;
        private float m_Gust;          // the strands' clock: the morph, but starts over when the tool picks another cube
        private float m_FlowDir = 1f;
        private float m_Until = float.NegativeInfinity;
        private float m_WantedSince = float.NegativeInfinity;
        private bool m_AboutCube;
        private bool m_ColorDone;      // the cube has its new color: the color comes home after a moment
        private string m_UserTurn = "";
        private string m_TopicId;
        private Color m_TopicColor;
        private Vector3 m_Home;
        private float m_PendingSince;

        /// <summary>Whether the aura is showing, or the color is on its way.</summary>
        public bool isHighlighted => m_Morph > 0.001f;

        /// <summary>Seconds the aura stays after the cube has taken its new color.</summary>
        public float holdAfterColor
        {
            get => m_HoldAfterColor;
            set => m_HoldAfterColor = Mathf.Max(0f, value);
        }

        /// <summary>Seconds from leaving the orb to the aura covering the cube (and back).</summary>
        public float morphTime
        {
            get => m_MorphTime;
            set => m_MorphTime = Mathf.Max(0.05f, value);
        }

        /// <summary>Color of the outline; with <see cref="useTopicColor"/> on, only when there is no topic color.</summary>
        public Color workingColor
        {
            get => m_WorkingColor;
            set => m_WorkingColor = value;
        }

        /// <summary>
        /// Whether the outline takes the current topic's color out of the orb, rather than the neutral
        /// <see cref="workingColor"/>.
        /// </summary>
        public bool useTopicColor
        {
            get => m_UseTopicColor;
            set => m_UseTopicColor = value;
        }

        /// <summary>Number of strands of wind in the gust.</summary>
        public int strandCount
        {
            get => m_StrandCount;
            set => m_StrandCount = Mathf.Clamp(value, 1, k_MaxStrands);
        }

        private void Awake()
        {
            if (m_Session == null)
                m_Session = FindAnyObjectByType<GptLiveSession>();
            if (m_Tool == null)
                m_Tool = FindAnyObjectByType<CubeColorTool>();
            m_Tweener = m_Tool != null ? m_Tool.GetComponent<ObjectTweener>() : null;
            if (m_Topics == null)
                m_Topics = GetComponent<OrbTopicsFeedback>();
            m_TopicsLogic = m_Topics != null ? m_Topics.GetComponent<OrbTopicsLogic>() : null;
            m_Block = new MaterialPropertyBlock();
            m_StrandBlock = new MaterialPropertyBlock();
            if (m_WindMaterial != null)
                for (int i = 0; i < k_MaxStrands; i++)
                    m_Strands[i] = MakeStrand(i);
        }

        private void OnEnable()
        {
            if (m_Tool != null)
            {
                m_Tool.DeferColor = true;
                m_Tool.ColorRequested += OnColorRequested;
                m_Tool.Selector.objectsChanged += OnObjectsChanged;
            }
            if (m_TopicsLogic != null)
            {
                m_TopicsLogic.utteranceStarted += OnUtteranceStarted;
                m_TopicsLogic.utteranceFinished += OnUtteranceFinished;
                m_TopicsLogic.topicDecided += OnTopicDecided;
                m_TopicsLogic.utteranceIgnored += OnUtteranceIgnored;
            }
            if (m_Session == null)
                return;
            m_Session.InputTranscriptDelta += OnUserText;
            m_Session.ToolCalled += OnToolCalled;
            m_Session.DelegationStarted += OnDelegationStarted;
            m_Session.DelegationFinished += OnDelegationFinished;
            m_Session.SessionClosed += OnSessionClosed;
        }

        private void OnDisable()
        {
            if (m_Tool != null)
            {
                m_Tool.ColorRequested -= OnColorRequested;
                m_Tool.Selector.objectsChanged -= OnObjectsChanged;
                m_Tool.DeferColor = false;
            }
            if (m_TopicsLogic != null)
            {
                m_TopicsLogic.utteranceStarted -= OnUtteranceStarted;
                m_TopicsLogic.utteranceFinished -= OnUtteranceFinished;
                m_TopicsLogic.topicDecided -= OnTopicDecided;
                m_TopicsLogic.utteranceIgnored -= OnUtteranceIgnored;
            }
            m_TopicSorting = false;
            if (m_Session != null)
            {
                m_Session.InputTranscriptDelta -= OnUserText;
                m_Session.ToolCalled -= OnToolCalled;
                m_Session.DelegationStarted -= OnDelegationStarted;
                m_Session.DelegationFinished -= OnDelegationFinished;
                m_Session.SessionClosed -= OnSessionClosed;
            }
            ApplyPendingColors();   // never lose a requested color
            m_Morph = 0f;
            m_Gust = 0f;
            m_TargetsFromCall = false;
            m_RequestFrame = -1;
            m_ColorDone = false;
            ReleaseTopic();
            HideStrands(0);
            foreach (var state in m_Auras)
            {
                state.Reveal = 0f;
                if (state.Aura != null)
                    state.Aura.enabled = false;
            }
        }

        private void OnDestroy()
        {
            foreach (var strand in m_Strands)
                if (strand != null)
                    Destroy(strand.gameObject);
            foreach (var state in m_Auras)
                if (state.Aura != null)
                    Destroy(state.Aura.gameObject);
        }

        /// <summary>Shows the aura for <paramref name="seconds"/> (default: the hold time), sending the color out.</summary>
        public void Highlight(float seconds = -1f) =>
            m_Until = Mathf.Max(m_Until, Time.unscaledTime + (seconds < 0f ? m_HoldTime : seconds));

        /// <summary>Plays the effect without the live session: out to the cube, a few seconds there, then home.</summary>
        [ContextMenu("Simulate cube work")]
        public void SimulateCubeWork()
        {
            if (Application.isPlaying)
                Highlight(5f);
        }

        // ---------- which topic's color ----------

        private void OnUtteranceStarted() => StartSorting();

        private void OnUtteranceFinished(string text) => StartSorting();

        private void StartSorting()
        {
            m_TopicSorting = true;
            m_SortingSince = Time.unscaledTime;
        }

        private void OnUtteranceIgnored(string text) => m_TopicSorting = false;   // not a request: no new topic

        // Your prompt has its topic: the outline takes that topic's color, even if it had taken another meanwhile.
        private void OnTopicDecided(OrbTopicsLogic.Topic topic, bool isNew)
        {
            m_TopicSorting = false;
            m_DecidedTopicId = topic.id;
            if (m_TopicId != null && m_TopicId != topic.id)
                ReleaseTopic();   // claimed again next frame, as soon as the new topic's color is in the orb
        }

        // ---------- triggers: backend work about the cube ----------

        private void OnUserText(string delta, bool newTurn)
        {
            m_UserTurn = newTurn ? delta : m_UserTurn + delta;
            if (MentionsCube(m_UserTurn))
                m_AboutCube = true;   // the backend work this starts is about the cube
        }

        private void OnDelegationStarted(string id)
        {
            if (m_AboutCube)
            {
                m_ColorDone = false;
                Highlight();
            }
        }

        private void OnToolCalled(string delegationId, string toolName, string arguments, string result)
        {
            if (m_Tool == null || toolName != m_Tool.ToolName)
                return;
            m_AboutCube = true;
            Highlight();
        }

        // The tool was called: hold its color until the aura covers the cube. One call raises this once per cube it
        // colors, all in the same frame; a later call starts over with its own cubes.
        private void OnColorRequested(Renderer target, Color color)
        {
            if (target == null)
                return;
            if (Time.frameCount != m_RequestFrame)
            {
                ApplyPendingColors();   // an earlier call's colors are never lost
                m_PreviousTargets.Clear();
                m_PreviousTargets.AddRange(m_Targets);
                m_Targets.Clear();
                m_RequestFrame = Time.frameCount;
                m_TargetsFromCall = true;
            }
            if (!m_Targets.Contains(target))
                m_Targets.Add(target);
            // If the gust went to another object (the one you looked at), strands still on their way bend over to this
            // one, and that object's aura hands over to this one's; no second gust is sent.
            m_PendingTargets.Add(target);
            m_PendingColors.Add(color);
            // The outline grows to full strength on this object from now on (in the topic's color).
            var state = FindAura(target) ?? MakeAura(target);
            if (state != null)
            {
                state.HasNewColor = true;
                state.NewColor = color;
                state.NewColorSince = Time.unscaledTime;
            }
            m_PendingSince = Time.unscaledTime;
            m_AboutCube = true;
            m_ColorDone = false;
            Highlight();
        }

        // Another object tool (scale, move, arrange) changed objects: the outline goes to them at full strength while
        // they glide, then fades as after a color. The color tool's own calls come through OnColorRequested.
        private void OnObjectsChanged(string toolName, IReadOnlyList<Renderer> changed)
        {
            if (m_Tool != null && toolName == m_Tool.ToolName)
                return;
            if (!m_TargetsFromCall)
            {
                m_Targets.Clear();   // drop the guess: these are the objects
                m_TargetsFromCall = true;
            }
            m_RequestFrame = Time.frameCount;
            foreach (var target in changed)
            {
                if (target == null)
                    continue;
                if (!m_Targets.Contains(target))
                    m_Targets.Add(target);
                var state = FindAura(target) ?? MakeAura(target);
                if (state != null)
                {
                    state.HasNewColor = true;   // full strength, as once a color is chosen
                    state.NewColorSince = Time.unscaledTime;
                }
            }
            m_AboutCube = true;
            m_ColorDone = false;
            // Long enough for the outline to cover them and for them to fade over to it, then a moment.
            float change = m_Tweener != null ? m_Tweener.totalTime : 0f;
            Highlight(Mathf.Max(m_MorphTime, change) + m_HoldAfterColor);
        }

        private void OnDelegationFinished(string id, bool succeeded)
        {
            if (!m_AboutCube || m_Session.ActiveDelegationCount > 0)
                return;
            m_AboutCube = false;
            m_UserTurn = "";
            if (!m_ColorDone)
                Highlight();   // no color was set: stays a moment, then goes home
        }

        private void OnSessionClosed(string reason)
        {
            m_AboutCube = false;
            m_UserTurn = "";
        }

        private bool MentionsCube(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;
            foreach (string keyword in m_Keywords)
                if (!string.IsNullOrEmpty(keyword) && text.IndexOf(keyword, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return m_Tool != null && m_Tool.IsMentioned(text);   // "the sphere", "the ball", ...
        }

        // ---------- out and back ----------

        private void LateUpdate()
        {
            float now = Time.unscaledTime;
            // Stays out while the backend works on the cube, until the cube has its new color.
            if (m_AboutCube && !m_ColorDone && m_Session != null && m_Session.ActiveDelegationCount > 0)
                m_Until = Mathf.Max(m_Until, now + 0.5f);
            // Until the tool says which objects, the outline goes to the tool's best guess from what you said ("the
            // cylinder", "the left one"), else to the one you look at.
            m_Targets.RemoveAll(t => t == null);
            if (!m_TargetsFromCall && !m_ColorDone && now < m_Until && m_Tool != null)
                m_Tool.GuessTargets(m_UserTurn, m_Targets);

            bool wanted = now < m_Until && m_Targets.Count > 0;
            if (!wanted)
                m_WantedSince = float.NegativeInfinity;
            else if (float.IsNegativeInfinity(m_WantedSince))
                m_WantedSince = now;

            // Take the topic's color out of the orb once it is there: the topic your latest prompt was sorted into,
            // never an older one while that prompt is still being sorted (its color would be the previous topic's).
            if (m_TopicSorting && now - m_SortingSince > k_SortingTimeout)
                m_TopicSorting = false;
            if (!m_UseTopicColor)
            {
                ReleaseTopic();   // in case it was turned off while out
                m_Home = m_Topics != null ? m_Topics.transform.position : transform.position;
            }
            else if (wanted && m_TopicId == null && !m_TopicSorting && m_Topics != null)
            {
                string id = m_DecidedTopicId ?? m_Topics.newestTopicId;
                if (id != null && m_Topics.TryGetTopicPlace(id, out m_Home, out _, out m_TopicColor))
                {
                    m_Topics.Claim(id, Smooth(0f, k_DrainEnd, m_Morph));   // drawn out gradually
                    m_TopicId = id;
                }
            }

            bool ready = !m_UseTopicColor || m_TopicId != null || now - m_WantedSince > m_TopicWait;
            float goal = wanted && ready ? 1f : 0f;
            float previous = m_Morph;
            float pace = goal < m_Morph ? m_ReturnTime : m_MorphTime;   // fades away faster than it comes
            m_Morph = Mathf.MoveTowards(m_Morph, goal, Time.unscaledDeltaTime / Mathf.Max(0.05f, pace));
            if (m_Morph != previous)
                m_FlowDir = m_Morph > previous ? 1f : -1f;
            // Going out, a restarted gust catches up with the morph at the same pace; coming home, it follows it.
            m_Gust = m_FlowDir < 0f || m_Gust > m_Morph
                ? m_Morph
                : Mathf.MoveTowards(m_Gust, m_Morph, Time.unscaledDeltaTime / Mathf.Max(0.05f, m_MorphTime));

            UpdateAuraReveals();

            // Each object starts changing to its new color once its outline covers it at full strength (or
            // after a while, if no outline comes). The outline stays while the color changes; once every object has
            // its new color, it holds a moment, then fades and the color goes home.
            bool late = now - m_PendingSince > m_TopicWait + m_MorphTime + 1f;
            for (int i = m_PendingTargets.Count - 1; i >= 0; i--)
            {
                var state = FindAura(m_PendingTargets[i]);
                bool canChange = state != null
                    ? state.Reveal >= 0.85f && now - state.NewColorSince >= m_ColorShiftTime
                    : m_Morph >= k_ApplyColorAt;
                if (canChange || late || m_PendingTargets[i] == null)
                    StartBlend(i);
            }
            UpdateBlends(now);
            if (m_PendingTargets.Count > 0 || m_Blends.Count > 0)
                m_Until = Mathf.Max(m_Until, now + 0.5f);   // the outline never leaves before the color is done
            else if (m_TargetsFromCall && !m_ColorDone && m_RequestFrame >= 0)
            {
                m_ColorDone = true;
                m_Until = Mathf.Max(m_Until, now + m_HoldAfterColor);
            }

            if (m_TopicId != null)
                m_Topics.SetClaimAmount(m_TopicId, Smooth(0f, k_DrainEnd, m_Morph));
            if (previous > 0f && m_Morph <= 0f)
            {
                ReleaseTopic();   // home: it has seeped back into its place
                m_ColorDone = false;
                m_TargetsFromCall = false;
                m_RequestFrame = -1;
                foreach (var state in m_Auras)
                    state.HasNewColor = false;   // the next time starts with the working color
            }
            UpdateVisuals();
        }

        // Applies every requested color at once (finishing changes under way), so none is ever lost.
        private void ApplyPendingColors()
        {
            foreach (var blend in m_Blends)
                CubeColorTool.ApplyColor(blend.Target, blend.To);
            m_Blends.Clear();
            for (int i = m_PendingTargets.Count - 1; i >= 0; i--)
            {
                CubeColorTool.ApplyColor(m_PendingTargets[i], m_PendingColors[i]);
                m_PendingTargets.RemoveAt(i);
                m_PendingColors.RemoveAt(i);
            }
        }

        private void StartBlend(int index)
        {
            var target = m_PendingTargets[index];
            if (target != null)
            {
                m_Blends.RemoveAll(b => b.Target == target);
                m_Blends.Add(new ColorBlend
                {
                    Target = target,
                    From = CubeColorTool.CurrentColor(target),
                    To = m_PendingColors[index],
                    Start = Time.unscaledTime,
                });
            }
            m_PendingTargets.RemoveAt(index);
            m_PendingColors.RemoveAt(index);
        }

        // The objects change from their old color to their new one, smoothly.
        private void UpdateBlends(float now)
        {
            for (int i = m_Blends.Count - 1; i >= 0; i--)
            {
                var blend = m_Blends[i];
                float t = Smooth(0f, 1f, (now - blend.Start) / Mathf.Max(0.01f, m_ColorBlendTime));
                CubeColorTool.ApplyColor(blend.Target, Color.Lerp(blend.From, blend.To, t));
                if (t >= 1f || blend.Target == null)
                    m_Blends.RemoveAt(i);
            }
        }

        private void UpdateVisuals()
        {
            if (m_TopicId != null && m_Topics.TryGetTopicPlace(m_TopicId, out var home, out _, out _))
                m_Home = home;

            foreach (var state in m_Auras)
                UpdateAura(state);

            if (!m_ShowWind || m_Morph <= 0f || m_Targets.Count == 0)
            {
                HideStrands(0);
                for (int i = 0; i < k_MaxStrands; i++)
                    m_GoalSet[i] = false;
                return;
            }
            UpdateStrands(m_Home, m_UseTopicColor && m_TopicId != null ? m_TopicColor : m_WorkingColor);
        }

        // Where a cube is for the gust: its center, its size, and the direction from it toward the orb.
        private void Measure(Renderer target, out Vector3 center, out float size, out Vector3 facing)
        {
            Bounds bounds = target.bounds;
            center = bounds.center;
            size = bounds.size.magnitude / Mathf.Sqrt(3f);
            Vector3 toOrb = Vector3.ProjectOnPlane(m_Home - center, Vector3.up);
            facing = toOrb.sqrMagnitude > 1e-6f ? toOrb.normalized : Vector3.forward;
        }

        // ---------- the gust ----------

        // Each strand is a window sliding along its own path: a lazy curve from the orb to a ring around the cube, then
        // around that ring. The strands leave a little apart in time, fan out midway and sway with slow waves that
        // travel along them, so the gust reads as moving air. Coming back, the windows slide the other way.
        // With several cubes, the strands share themselves out between them. Each strand's destination glides when the
        // cube it heads for changes, so a gust already on its way bends over to the right cube.
        private void UpdateStrands(Vector3 from, Color color)
        {
            if ((m_UseTopicColor && m_TopicId == null) || m_WindMaterial == null)
            {
                HideStrands(0);   // no color came from the orb
                return;
            }
            int count = Mathf.Clamp(m_StrandCount, 1, k_MaxStrands);
            float time = Time.unscaledTime;
            float glide = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 3f);
            for (int i = 0; i < count; i++)
            {
                var strand = m_Strands[i];
                float k = count == 1 ? 0.5f : i / (count - 1f);
                float delay = k * k_StrandStagger;
                float progress = Smoother(Mathf.Clamp01((m_Gust - delay) / k_TravelSpan));
                if (progress <= 0.0005f || progress >= 0.9995f)
                {
                    strand.enabled = false;
                    m_GoalSet[i] = false;   // not in flight: the next gust starts straight for its object
                    continue;
                }

                Measure(m_Targets[i % m_Targets.Count], out var center, out float size, out _);
                if (!m_GoalSet[i])
                {
                    m_GoalCenter[i] = center;
                    m_GoalSize[i] = size;
                    m_GoalSet[i] = true;
                }
                else
                {
                    m_GoalCenter[i] = Vector3.Lerp(m_GoalCenter[i], center, glide);
                    m_GoalSize[i] = Mathf.Lerp(m_GoalSize[i], size, glide);
                }
                Vector3 toOrb = Vector3.ProjectOnPlane(from - m_GoalCenter[i], Vector3.up);
                Vector3 facing = toOrb.sqrMagnitude > 1e-6f ? toOrb.normalized : Vector3.forward;

                BuildPath(i, k, from, m_GoalCenter[i], m_GoalSize[i], facing, time);
                // A short wisp: a share of its way, but never longer than the most metres allowed.
                float total = Mathf.Max(1e-4f, m_PathLength[k_PathPoints - 1]);
                float length = Mathf.Min(m_StrandLength * (0.8f + 0.4f * Hash01(i, 1)),
                    m_MaxStrandLength * (0.75f + 0.5f * Hash01(i, 9)) / total);
                float head = progress * (1f + length);
                float tail = head - length;
                if (head <= 0.001f || tail >= 0.999f)
                {
                    strand.enabled = false;
                    continue;
                }
                float a = Mathf.Max(0f, tail), b = Mathf.Min(1f, head);
                bool finite = true;
                for (int p = 0; p < k_StrandPoints; p++)
                {
                    m_StrandPositions[p] = SamplePath(Mathf.Lerp(a, b, p / (k_StrandPoints - 1f)));
                    finite &= IsFinite(m_StrandPositions[p]);
                }
                if (!finite)
                {
                    strand.enabled = false;   // never hand a renderer a broken position
                    continue;
                }
                strand.SetPositions(m_StrandPositions);
                strand.widthMultiplier = m_StrandWidth * (0.6f + 0.7f * Hash01(i, 2)) * Mathf.Lerp(0.6f, 1f, (b - a) / length);

                var c = color;
                c.a = m_StrandOpacity * (0.7f + 0.3f * Hash01(i, 3));
                strand.startColor = c;
                strand.endColor = c;
                strand.GetPropertyBlock(m_StrandBlock);
                m_StrandBlock.SetFloat(k_Seed, i * 1.37f);
                m_StrandBlock.SetFloat(k_FlowDir, m_FlowDir);
                strand.SetPropertyBlock(m_StrandBlock);
                strand.enabled = true;
            }
            HideStrands(count);
        }

        private void BuildPath(int index, float k, Vector3 from, Vector3 center, float size, Vector3 facing, float time)
        {
            // The strand's ring around the cube: strands spread over its height, at slightly different distances.
            float ring = size * (0.62f + 0.14f * Hash01(index, 4));
            float height = size * Mathf.Lerp(-0.3f, 0.35f, Hash01(index, 5));
            float entryAngle = -30f + 20f * Hash01(index, 6);   // enters a little before the side facing the orb
            Vector3 entry = Ring(center, facing, ring, height, entryAngle);
            Vector3 entryTangent = (Ring(center, facing, ring, height, entryAngle + 2f) - entry).normalized;

            // From the orb: a lazy curve that leans to the side it will curl around, and rises only a little.
            Vector3 toEntry = entry - from;
            float distance = toEntry.magnitude;
            Vector3 side = Vector3.Cross(Vector3.up, toEntry).normalized;
            if (side.sqrMagnitude < 1e-6f)
                side = Vector3.right;
            Vector3 c1 = from + toEntry * 0.3f - side * (distance * 0.12f) + Vector3.up * (distance * 0.06f);
            Vector3 c2 = entry - entryTangent * (distance * 0.35f);

            // Fan out midway: each strand has its own offset across the gust.
            float fanAngle = (k - 0.5f) * Mathf.PI * 1.3f + Hash01(index, 7);
            Vector2 fan = new Vector2(Mathf.Cos(fanAngle), Mathf.Sin(fanAngle)) * m_GustSpread;
            float seed = Hash01(index, 8) * 6.2832f;

            for (int p = 0; p < k_PathPoints; p++)
            {
                Vector3 point;
                float sway;
                if (p < k_TravelPoints)
                {
                    float u = p / (float)(k_TravelPoints - 1);
                    point = Bezier(from, c1, c2, entry, u);
                    // Clamped: sin(PI) is a hair below zero in floats, and a negative to a fractional power is NaN.
                    float envelope = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(Mathf.PI * u)), 0.7f);
                    Vector3 tangent = BezierTangent(from, c1, c2, entry, u);
                    Vector3 across = Vector3.Cross(tangent, Vector3.up).normalized;
                    Vector3 lift = Vector3.Cross(across, tangent).normalized;
                    point += across * (fan.x * envelope) + lift * (fan.y * envelope);
                    sway = envelope;
                    point += across * (m_Sway * sway * Mathf.Sin(u * 10.7f - time * 2.6f + seed))
                             + lift * (m_Sway * 0.7f * sway * Mathf.Sin(u * 6.9f - time * 1.9f + seed * 1.3f));
                }
                else
                {
                    // Around the cube: tightening a little and settling toward its middle as it curls.
                    float w = (p - k_TravelPoints + 1) / (float)k_WrapPoints;
                    float angle = entryAngle + m_WrapAngle * w;
                    point = Ring(center, facing, ring * Mathf.Lerp(1f, 0.82f, w), height * (1f - 0.5f * w), angle);
                    point += Vector3.up * (m_Sway * 0.6f * Mathf.Sin(w * 9f - time * 2.2f + seed));
                }
                m_Path[p] = point;
                m_PathLength[p] = p == 0 ? 0f : m_PathLength[p - 1] + (point - m_Path[p - 1]).magnitude;
            }
        }

        // A point on the path at a share of its length.
        private Vector3 SamplePath(float s)
        {
            float total = m_PathLength[k_PathPoints - 1];
            if (total <= 1e-6f)
                return m_Path[0];
            float target = Mathf.Clamp01(s) * total;
            int lo = 0, hi = k_PathPoints - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (m_PathLength[mid] < target)
                    lo = mid;
                else
                    hi = mid;
            }
            float span = m_PathLength[hi] - m_PathLength[lo];
            return Vector3.Lerp(m_Path[lo], m_Path[hi], span > 1e-6f ? (target - m_PathLength[lo]) / span : 0f);
        }

        private static Vector3 Ring(Vector3 center, Vector3 facing, float radius, float height, float degrees) =>
            center + Quaternion.AngleAxis(degrees, Vector3.up) * facing * radius + Vector3.up * height;

        private static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float u = 1f - t;
            return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
        }

        private static Vector3 BezierTangent(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float u = 1f - t;
            Vector3 tangent = 3f * u * u * (b - a) + 6f * u * t * (c - b) + 3f * t * t * (d - c);
            return tangent.sqrMagnitude > 1e-8f ? tangent.normalized : (d - a).normalized;
        }

        private void HideStrands(int from)
        {
            for (int i = from; i < k_MaxStrands; i++)
                if (m_Strands[i] != null)
                    m_Strands[i].enabled = false;
        }

        // ---------- the aura ----------

        // Each object's aura seeps in as the work starts (with wind: as the strands arrive), and draws back when the
        // color goes home or the work turns to another object.
        private void UpdateAuraReveals()
        {
            m_Auras.RemoveAll(s => s.Target == null || s.Aura == null);
            foreach (var target in m_Targets)
                if (FindAura(target) == null)
                    MakeAura(target);
            float from = m_ShowWind ? k_ArriveAt - 0.04f : 0.08f;
            float to = m_ShowWind ? k_SpreadEnd : 0.55f;
            float pace = m_FlowDir < 0f ? m_ReturnTime : m_MorphTime;
            float rate = Time.unscaledDeltaTime / Mathf.Max(0.05f, (to - from) * pace);
            foreach (var state in m_Auras)
            {
                float goal = m_Targets.Contains(state.Target) && m_Morph > 0f
                    ? Mathf.Clamp01((m_Gust - from) / (to - from))
                    : 0f;
                state.Reveal = Mathf.MoveTowards(state.Reveal, goal, rate);
            }
        }

        private AuraState FindAura(Renderer target)
        {
            foreach (var state in m_Auras)
                if (state.Target == target)
                    return state;
            return null;
        }

        // The aura seeps over the object from the side facing the orb, with a wispy front; its currents move on their
        // own. It is a neutral gray, or with Use Topic Color the topic's color (the color segment from the orb); while
        // the agent works it is faint, and once the new color is known it strengthens, so each stage reads clearly.
        private void UpdateAura(AuraState state)
        {
            var target = state.Target;
            Color goalColor = m_UseTopicColor && m_TopicId != null ? m_TopicColor : m_WorkingColor;
            float goalStrength = state.HasNewColor ? 1f : m_WorkingStrength;
            if (state.Reveal <= 0f)
            {
                state.Shown = goalColor;   // starts in its stage's color, without easing in from an old one
                state.ShownStrength = goalStrength;
            }
            float ease = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 4f / Mathf.Max(0.05f, m_ColorShiftTime));
            state.Shown = Color.Lerp(state.Shown, goalColor, ease);
            state.ShownStrength = Mathf.Lerp(state.ShownStrength, goalStrength, ease);

            float strength = m_AuraStrength * state.ShownStrength * Smooth(0f, 0.35f, state.Reveal);
            if (strength <= 0.005f)
            {
                state.Aura.enabled = false;
                return;
            }
            Color color = state.Shown;
            PlaceAura(state);
            // Measured on the aura itself: it may be where the object is going, not where it is.
            ComputeCorners(state.Aura.transform, MeshBounds(target));
            var bounds = new Bounds(m_Corners[0], Vector3.zero);
            for (int i = 1; i < 8; i++)
                bounds.Encapsulate(m_Corners[i]);
            Vector3 center = bounds.center;
            float size = bounds.size.magnitude / Mathf.Sqrt(3f);
            Vector3 toOrb = Vector3.ProjectOnPlane(m_Home - center, Vector3.up);
            Vector3 facing = toOrb.sqrMagnitude > 1e-6f ? toOrb.normalized : Vector3.forward;
            // The gust arrives on the side facing the orb, a little above the middle.
            Vector3 arrival = bounds.ClosestPoint(center + facing * size + Vector3.up * (size * 0.15f));
            float reach = 0f;
            for (int i = 0; i < 8; i++)
                reach = Mathf.Max(reach, (m_Corners[i] - arrival).magnitude);
            float softness = Mathf.Max(0.01f, size * m_SpreadSoftness);
            float radius = Smooth(0f, 1f, state.Reveal) * (reach + softness * 1.4f);

            state.Aura.enabled = radius > 0.001f;
            if (!state.Aura.enabled)
                return;
            color.a = strength;
            Bounds local = MeshBounds(target);
            state.Aura.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, color);
            m_Block.SetVector(k_RevealCenter, arrival);
            m_Block.SetFloat(k_RevealRadius, radius);
            m_Block.SetFloat(k_RevealSoftness, softness);
            m_Block.SetVector(k_BoundsCenter, local.center);
            m_Block.SetVector(k_BoundsExtents, local.extents);
            state.Aura.SetPropertyBlock(m_Block);
        }

        // The aura: a slightly larger copy of the cube's mesh, on the cube, so it follows it.
        private AuraState MakeAura(Renderer target)
        {
            if (target == null || m_AuraMaterial == null)
                return null;
            if (!target.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
                return null;
            var go = new GameObject("Aura");
            go.transform.SetParent(target.transform, false);
            go.transform.localScale = Vector3.one * m_AuraScale;
            go.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var aura = go.AddComponent<MeshRenderer>();
            aura.sharedMaterial = m_AuraMaterial;
            aura.shadowCastingMode = ShadowCastingMode.Off;
            aura.receiveShadows = false;
            aura.enabled = false;
            var state = new AuraState { Target = target, Aura = aura, Shown = m_WorkingColor };
            m_Auras.Add(state);
            return state;
        }

        private static Bounds MeshBounds(Renderer target) =>
            target.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null
                ? filter.sharedMesh.bounds
                : new Bounds(Vector3.zero, Vector3.one);

        // The eight corners of a mesh's bounds in world space, on a transform (so a turned object is followed exactly).
        private void ComputeCorners(Transform transform, Bounds local)
        {
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    (i & 1) == 0 ? local.min.x : local.max.x,
                    (i & 2) == 0 ? local.min.y : local.max.y,
                    (i & 4) == 0 ? local.min.z : local.max.z);
                m_Corners[i] = transform.TransformPoint(corner);
            }
        }

        // The aura sits on its object; while a scale or move tool is changing the object, it sits where the object is
        // going, at its new size, so you see the result outlined before the object fades over to it.
        private void PlaceAura(AuraState state)
        {
            var aura = state.Aura.transform;
            var target = state.Target.transform;
            if (m_Tweener != null && m_Tweener.TryGetGoal(target, out var position, out var rotation, out var worldScale))
            {
                aura.SetPositionAndRotation(position, rotation);
                Vector3 parent = target.lossyScale;
                aura.localScale = new Vector3(
                    Ratio(worldScale.x, parent.x), Ratio(worldScale.y, parent.y), Ratio(worldScale.z, parent.z)) * m_AuraScale;
                return;
            }
            aura.localPosition = Vector3.zero;
            aura.localRotation = Quaternion.identity;
            aura.localScale = Vector3.one * m_AuraScale;
        }

        private static float Ratio(float a, float b) => Mathf.Abs(b) > 1e-6f ? a / b : 1f;

        private void ReleaseTopic()
        {
            if (m_Topics != null && m_TopicId != null)
                m_Topics.Release(m_TopicId);
            m_TopicId = null;
        }

        private static float Smooth(float from, float to, float x)
        {
            float t = Mathf.Clamp01((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        private static bool IsFinite(Vector3 v) =>
            !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
            && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);

        // Ease in and out with no overshoot, softer at the ends than smoothstep: the gust gathers and settles.
        private static float Smoother(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        // A fixed pseudo-random value in [0, 1) per strand and purpose, so each strand keeps its character.
        private static float Hash01(int index, int salt)
        {
            float x = Mathf.Sin(index * 12.9898f + salt * 78.233f) * 43758.5453f;
            return x - Mathf.Floor(x);
        }

        private LineRenderer MakeStrand(int index)
        {
            var line = new GameObject($"{name} Wind {index}").AddComponent<LineRenderer>();
            line.sharedMaterial = m_WindMaterial;
            line.useWorldSpace = true;
            line.positionCount = k_StrandPoints;
            line.widthMultiplier = m_StrandWidth;
            line.widthCurve = new AnimationCurve(
                new Keyframe(0f, 0.35f), new Keyframe(0.55f, 1f), new Keyframe(1f, 0.5f));
            line.numCapVertices = 4;
            line.numCornerVertices = 2;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.enabled = false;
            return line;
        }
    }
}
