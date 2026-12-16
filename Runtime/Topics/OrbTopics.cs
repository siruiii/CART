using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;
using UnityEngine.Serialization;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace cart_sw2449
{
    /// <summary>
    /// The conversation's topics in the agent orb: hears your prompts and sorts them into topics, shows each topic as a
    /// color inside the orb, outlines the objects the agent works on, and remembers which objects each topic changed.
    /// </summary>
    /// <remarks>Sits on the orb's GameObject, next to <see cref="Orb"/>.</remarks>
    [RequireComponent(typeof(Orb))]
    [DefaultExecutionOrder(50)]   // after Orb has shaped the orb this frame, before ObjectTools draws the shadows
    public class OrbTopics : AgentPartHost
    {
        [SerializeField]
        [Tooltip("The live voice session. Empty = found in the scene. Its transcript is used only while it is connected.")]
        private GptLiveSession m_Session;

        [SerializeField]
        [Tooltip("The tools that change the objects, whose work is outlined and remembered. Empty = found in the scene.")]
        private ObjectTools m_Tools;

        [SerializeField]
        [Tooltip("Hears your prompts, sorts them into topics and summarizes the answers.")]
        private OrbTopicsLogic m_Logic = new OrbTopicsLogic();

        [SerializeField]
        [Tooltip("Shows the topics as colors inside the orb, and the drop that falls in with each prompt.")]
        private OrbTopicsFeedback m_Feedback = new OrbTopicsFeedback();

        [SerializeField]
        [Tooltip("Remembers which objects each topic changed, and shows them when you point at the topic.")]
        private TopicObjectLinks m_Links = new TopicObjectLinks();

        [SerializeField]
        [Tooltip("Outlines the objects the agent is working on.")]
        private OrbObjectHighlighter m_Highlighter = new OrbObjectHighlighter();

        /// <summary>The live voice session.</summary>
        public GptLiveSession session
        {
            get => m_Session;
            set => m_Session = value;
        }

        /// <summary>The tools that change the objects, whose work is outlined and remembered.</summary>
        public ObjectTools tools
        {
            get => m_Tools;
            set => m_Tools = value;
        }

        /// <summary>Hears your prompts, sorts them into topics and summarizes the answers.</summary>
        public OrbTopicsLogic logic => m_Logic;

        /// <summary>Shows the topics as colors inside the orb, and the drop that falls in with each prompt.</summary>
        public OrbTopicsFeedback feedback => m_Feedback;

        /// <summary>Remembers which objects each topic changed, and shows them when you point at the topic.</summary>
        public TopicObjectLinks links => m_Links;

        /// <summary>Outlines the objects the agent is working on.</summary>
        public OrbObjectHighlighter highlighter => m_Highlighter;

        /// <inheritdoc/>
        protected override void Awake()
        {
            if (m_Session == null)
                m_Session = FindAnyObjectByType<GptLiveSession>();
            if (m_Tools == null)
                m_Tools = FindAnyObjectByType<ObjectTools>();
            base.Awake();
        }

        /// <inheritdoc/>
        protected override AgentPart[] ListParts() =>
            new AgentPart[] { m_Logic, m_Feedback, m_Links, m_Highlighter };

        [ContextMenu("Simulate a prompt")]
        private void SimulatePrompt() => m_Logic.SimulatePrompt();

        [ContextMenu("Simulate model speaking")]
        private void SimulateModelSpeaking() => m_Logic.SimulateModelSpeaking();

        [ContextMenu("Simulate backend work")]
        private void SimulateBackendWork() => m_Logic.SimulateBackendWork();

        [ContextMenu("Simulate cube work")]
        private void SimulateCubeWork() => m_Highlighter.SimulateCubeWork();

        [ContextMenu("Clear topics")]
        private void ClearTopics() => m_Logic.ClearTopics();
    }

    /// <summary>
    /// The conversation's topics for the agent orb. Hears what you say, and when you finish a prompt, a topic agent (a
    /// normal model) sorts it into a new topic, merges it into an existing one, or
    /// ignores it. Each topic gets a color. <see cref="OrbTopicsFeedback"/> shows it: a drop above the orb while you
    /// speak, which falls into the orb in the topic's color.
    /// </summary>
    /// <remarks>
    /// Where your voice comes from:
    /// <list type="bullet">
    /// <item>The live session (<see cref="GptLiveSession"/>), while it is connected: its transcript and mic level.</item>
    /// <item>Rehearsal, while it is not: the local microphone, with a sample prompt standing in for each thing you
    /// say. No live session tokens; the topic agent still runs if it is on (a few hundred tokens per prompt).</item>
    /// <item>Simulate a prompt (component menu of <see cref="OrbTopics"/>): a made-up voice, no microphone needed.</item>
    /// </list>
    /// </remarks>
    [Serializable]
    public class OrbTopicsLogic : AgentPart
    {
        /// <summary>A topic of the conversation.</summary>
        public sealed class Topic
        {
            private readonly List<string> m_Requests = new List<string>();

            internal Topic(string id, int number, int colorIndex)
            {
                this.id = id;
                this.number = number;
                this.colorIndex = colorIndex;
            }

            /// <summary>Stable id, such as "t3".</summary>
            public string id { get; }

            /// <summary>1 for the first topic of the conversation, 2 for the second, and so on.</summary>
            public int number { get; }

            /// <summary>A short name the topic agent gave it, such as "Boston weather".</summary>
            public string title { get; internal set; }

            /// <summary>Index into <see cref="palette"/>.</summary>
            public int colorIndex { get; }

            /// <summary>The topic's color.</summary>
            public UnityEngine.Color color => palette[colorIndex];

            /// <summary>The prompts sorted into it, oldest first.</summary>
            public IReadOnlyList<string> requests => m_Requests;

            /// <summary>When a prompt was last sorted into it (unscaled time).</summary>
            public float updatedAt { get; internal set; }

            /// <summary>
            /// One line with what the model answered in this topic so far, such as "Boston: 12°C, rain after 3 pm;
            /// tomorrow sunny". Empty until the model has answered a prompt of the topic.
            /// </summary>
            public string summary { get; internal set; } = "";

            internal void AddRequest(string text) => m_Requests.Add(text);
        }

        private static readonly UnityEngine.Color[] k_Palette =
        {
            Hex("#5B5BD6"), Hex("#0D9488"), Hex("#EA7A1A"), Hex("#DB2777"),
            Hex("#0284C7"), Hex("#CA8A04"), Hex("#9333EA"), Hex("#16A34A"),
        };

        private const string k_TopicUrl = "https://api.openai.com/v1/responses";
        private const string k_TopicInstructions =
@"You organize a live voice conversation into topics for a ""context"" visualization.
You get the existing topics (id, title, the requests already in it) and ONE new thing the user just said,
plus the assistant's most recent reply for context. Decide exactly one action:

- ""ignore"": it is not a request. Examples: greetings, thanks, ""okay"", ""hmm"", ""never mind"", filler, small talk
  with no ask, the user talking to someone else, or a fragment with no clear intent.
- ""merge"": it continues an existing topic: a follow-up, refinement, correction, or anything that only makes sense
  with that topic (""what about tomorrow?"", ""make it shorter"", ""and in Paris?""). Set topic_id to that topic's id.
- ""new"": a request about something not covered by any existing topic.

title: for ""new"", a 2–5 word noun phrase naming the topic (e.g. ""Boston weather"", ""Living room lamp"").
For ""merge"", the topic's title, optionally refined so it covers everything in it now. For ""ignore"", """".
topic_id: the merged topic's id for ""merge"", otherwise """".
reason: a short phrase explaining the decision (max ~10 words).
Prefer merging when the new request clearly depends on an earlier one. Never invent topic ids.";

        private const string k_SummaryInstructions =
@"You keep a one-line summary of what a voice assistant has answered on one topic of a conversation, shown to the
user in a small label so they can recall the answer at a glance.
You get the topic's title, the user's requests in it, the previous summary (may be empty) and the newest material:
what the assistant said, or the result of a search or task the assistant ran in the background.
Write the new summary: the answer itself (facts, numbers, names, decisions, results), not the question and not a
description of the conversation. Combine it with the previous summary; newer information replaces older.
Holding or progress lines are NOT answers: ""let me look that up"", ""searching now"", ""one moment"", ""I'll check"",
""I can't do that yet"", ""not provided yet"". If the newest material holds no actual answer, return the previous
summary unchanged, or an empty line if there is none. Never summarize that something is being looked up.
At most 80 characters, one line, no quotes, no preamble, telegraphic style, in the user's language.
Example: ""Boston: 12°C, rain after 3 pm; tomorrow sunny, 15°C"".";

        private const float k_AnswerQuiet = 2.5f;   // seconds without the model's words that end its answer

        [NonSerialized] private GptLiveSession m_Session;

        [SerializeField]
        [Tooltip("Sort prompts with the topic agent (a small model call per prompt). Off: every prompt is a new topic, no call.")]
        private bool m_UseTopicAgent = true;

        [SerializeField]
        [Tooltip("Keep a one-line summary of the model's answers in each topic (a small model call per answer). Off, " +
                 "or without an API key: the start of the newest answer.")]
        private bool m_SummarizeAnswers = true;

        [SerializeField]
        [Tooltip("Model of the topic agent.")]
        private string m_TopicModel = "gpt-5.6-terra";

        [SerializeField]
        [Tooltip("Reasoning effort of the topic agent: none, minimal, low, medium, high, or default (send none).")]
        private string m_TopicEffort = "low";

        [SerializeField]
        [Tooltip("Most topics kept in view; a new one pushes the oldest out.")]
        private int m_MaxTopics = 6;

        [SerializeField]
        [Tooltip("While the live session is not connected, listen to the local microphone and sort a sample prompt " +
                 "each time you stop speaking. Uses no live session tokens.")]
        private bool m_Rehearse = true;

        [SerializeField]
        [Tooltip("Microphone for rehearsal. Empty = system default. Full name or part of it.")]
        private string m_MicrophoneDevice = "";

        [SerializeField]
        [Tooltip("Voice level (0 to 1) above which you count as speaking, in rehearsal.")]
        [Range(0f, 1f)]
        private float m_VoiceThreshold = 0.3f;

        [SerializeField]
        [Tooltip("Seconds of silence that end a prompt, in rehearsal and simulation.")]
        private float m_SilenceToEnd = 0.8f;

        [SerializeField]
        [Tooltip("Seconds without new words that end a prompt in the live session (its transcript arrives in bursts). " +
                 "A prompt also ends as soon as the model starts answering.")]
        private float m_LiveSilenceToEnd = 2f;

        [SerializeField]
        [Tooltip("Prompts that stand in for what you say in rehearsal and simulation, used in turn. Follow-ups show merging.")]
        private string[] m_SamplePrompts =
        {
            "What's the weather in Boston today?",
            "And what about tomorrow?",
            "Turn on the living room lamp.",
            "Thanks!",
            "Find me a pasta recipe for dinner.",
            "Make it vegetarian.",
        };

        private readonly List<Topic> m_AllTopics = new List<Topic>();
        private readonly List<Topic> m_Topics = new List<Topic>();
        private readonly Queue<(string text, string lastReply, int session, int prompt)> m_Queue =
            new Queue<(string, string, int, int)>();

        // Answers to each prompt that wait for its topic, and each prompt's topic (null = ignored). An answer is what
        // the model says after the prompt, in one or more bursts, or the result of a background task it started.
        private readonly Dictionary<int, string> m_Answers = new Dictionary<int, string>();
        private readonly Dictionary<int, Topic> m_PromptTopics = new Dictionary<int, Topic>();
        private readonly StringBuilder m_Answer = new StringBuilder();
        private readonly Dictionary<string, int> m_DelegationPrompts = new Dictionary<string, int>();
        private readonly Dictionary<string, StringBuilder> m_DelegationText = new Dictionary<string, StringBuilder>();
        private readonly Queue<(Topic topic, string answer, int session)> m_SummaryQueue =
            new Queue<(Topic, string, int)>();
        private bool m_Summarizing;
        private int m_NextPrompt = 1;
        private int m_AnsweredPrompt;   // the prompt the model's words now belong to, until you speak again; 0 = none
        private float m_LastAnswerAt;
        private readonly float[] m_Samples = new float[512];

        private bool m_Hearing;
        private string m_HeardText = "";
        private float m_LastVoiceAt;
        private int m_Pending;
        private bool m_Classifying;
        private bool m_WarnedAgent;
        private int m_NextTopic = 1;
        private int m_SessionKey = 1;
        private int m_SampleIndex;
        private string m_LastReply = "";
        private float m_Level;
        private float m_SimulatedLevel;
        private int m_Simulations;
        private float m_ModelLevel;
        private float m_LastModelVoiceAt = float.NegativeInfinity;
        private float m_SimulatedModelLevel;
        private float m_SimulatedDelegationUntil;
        private bool m_Delegating;
        private AudioClip m_MicClip;
        private string m_MicDevice;
        private bool m_MicStarting;

        /// <summary>Raised when you start a prompt.</summary>
        public event Action utteranceStarted;

        /// <summary>Raised with the prompt's text when you finish it and it goes to be sorted.</summary>
        public event Action<string> utteranceFinished;

        /// <summary>Raised when a prompt is sorted into a topic: the topic, and whether it is new.</summary>
        public event Action<Topic, bool> topicDecided;

        /// <summary>Raised with the prompt's text when the topic agent ignores it (not a request).</summary>
        public event Action<string> utteranceIgnored;

        /// <summary>Raised when a topic's <see cref="Topic.summary"/> of the model's answers changes.</summary>
        public event Action<Topic> topicSummarized;

        /// <summary>The color of each topic, in order of the topics' creation.</summary>
        public static IReadOnlyList<UnityEngine.Color> palette => k_Palette;

        /// <summary>Whether prompts are sorted by the topic agent; off, every prompt is a new topic.</summary>
        public bool useTopicAgent
        {
            get => m_UseTopicAgent;
            set => m_UseTopicAgent = value;
        }

        /// <summary>Whether each topic keeps a model-written one-line summary of the answers in it.</summary>
        public bool summarizeAnswers
        {
            get => m_SummarizeAnswers;
            set => m_SummarizeAnswers = value;
        }

        /// <summary>Model of the topic agent.</summary>
        public string topicModel
        {
            get => m_TopicModel;
            set => m_TopicModel = value;
        }

        /// <summary>Reasoning effort of the topic agent.</summary>
        public string topicEffort
        {
            get => m_TopicEffort;
            set => m_TopicEffort = value;
        }

        /// <summary>Most topics kept in view.</summary>
        public int maxTopics
        {
            get => m_MaxTopics;
            set => m_MaxTopics = Mathf.Max(1, value);
        }

        /// <summary>Whether the local microphone is used while the live session is not connected.</summary>
        public bool rehearse
        {
            get => m_Rehearse;
            set => m_Rehearse = value;
        }

        /// <summary>Microphone for rehearsal; empty is the system default.</summary>
        public string microphoneDevice
        {
            get => m_MicrophoneDevice;
            set => m_MicrophoneDevice = value;
        }

        /// <summary>Voice level above which you count as speaking, in rehearsal.</summary>
        public float voiceThreshold
        {
            get => m_VoiceThreshold;
            set => m_VoiceThreshold = Mathf.Clamp01(value);
        }

        /// <summary>Seconds of silence that end a prompt.</summary>
        public float silenceToEnd
        {
            get => m_SilenceToEnd;
            set => m_SilenceToEnd = Mathf.Max(0.1f, value);
        }

        /// <summary>Seconds without new words that end a prompt in the live session.</summary>
        public float liveSilenceToEnd
        {
            get => m_LiveSilenceToEnd;
            set => m_LiveSilenceToEnd = Mathf.Max(0.3f, value);
        }

        /// <summary>Prompts that stand in for what you say in rehearsal and simulation.</summary>
        public string[] samplePrompts
        {
            get => m_SamplePrompts;
            set => m_SamplePrompts = value;
        }

        /// <summary>The topics in view, oldest first (the newest is last), at most <see cref="maxTopics"/>.</summary>
        public IReadOnlyList<Topic> topics => m_Topics;

        /// <summary>Whether you are saying a prompt right now.</summary>
        public bool isHearing => m_Hearing;

        /// <summary>Whether a finished prompt is waiting for the topic agent.</summary>
        public bool isSorting => m_Pending > 0;

        /// <summary>Your voice level, 0 to 1, smoothed.</summary>
        public float voiceLevel => m_Level;

        /// <summary>What you have said of the current prompt so far (empty in rehearsal until it is finished).</summary>
        public string heardText => m_HeardText;

        /// <summary>Whether the live session is connected and is the voice source.</summary>
        public bool isLive => m_Session != null && m_Session.isConnected;

        /// <summary>The model's voice level, 0 to 1, smoothed.</summary>
        public float modelLevel => m_ModelLevel;

        /// <summary>Whether the model has been speaking in the last moment.</summary>
        public bool isModelSpeaking => Time.unscaledTime - m_LastModelVoiceAt < 0.45f;

        /// <summary>Whether the backend is working on something the model handed off (a delegation).</summary>
        public bool isDelegating => m_Delegating;

        protected internal override void Awake()
        {
            m_Session = ((OrbTopics)host).session;
        }

        protected internal override void OnEnable()
        {
            if (m_Session == null)
                return;
            m_Session.inputTranscriptDelta += OnInputTranscript;
            m_Session.outputTranscriptDelta += OnOutputTranscript;
            m_Session.delegationStarted += OnDelegationStarted;
            m_Session.delegateTextDelta += OnDelegateText;
            m_Session.delegationFinished += OnDelegationFinished;
        }

        protected internal override void OnDisable()
        {
            if (m_Session != null)
            {
                m_Session.inputTranscriptDelta -= OnInputTranscript;
                m_Session.outputTranscriptDelta -= OnOutputTranscript;
                m_Session.delegationStarted -= OnDelegationStarted;
                m_Session.delegateTextDelta -= OnDelegateText;
                m_Session.delegationFinished -= OnDelegationFinished;
            }
            StopMicrophone();
        }

        protected internal override void Update()
        {
            float now = Time.unscaledTime;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            bool live = isLive;

            // The local microphone is ours only while the session is fully disconnected (it opens the same device).
            bool sessionIdle = m_Session == null || m_Session.status == GptLiveSession.SessionStatus.Disconnected;
            if (m_Rehearse && sessionIdle && isActiveAndEnabled)
                StartMicrophone();
            else
                StopMicrophone();

            // The model: its voice level, and whether the backend is working on something.
            float modelRaw = live ? m_Session.outputLevel01 : m_SimulatedModelLevel;
            m_ModelLevel += (modelRaw - m_ModelLevel) * (1f - Mathf.Exp(-dt / (modelRaw > m_ModelLevel ? 0.05f : 0.15f)));
            if (modelRaw > 0.1f)
                m_LastModelVoiceAt = now;
            m_Delegating = (live && m_Session.activeDelegationCount > 0) || now < m_SimulatedDelegationUntil;

            // The model's answer is over once it has been quiet for a moment (its transcript has no end marker).
            if (m_AnsweredPrompt != 0 && m_Answer.Length > 0 && now - m_LastAnswerAt > k_AnswerQuiet && !isModelSpeaking)
                FinishAnswer();

            // Your voice. While the model is speaking, the microphone also hears it from the speakers, so it does not
            // count as you speaking.
            bool modelAudible = now - m_LastModelVoiceAt < 0.3f;
            float raw = live ? m_Session.micLevel01 : Mathf.Max(LocalMicLevel(), m_SimulatedLevel);
            if (modelAudible && m_SimulatedLevel <= 0f)
                raw = 0f;
            m_Level += (raw - m_Level) * (1f - Mathf.Exp(-dt / (raw > m_Level ? 0.04f : 0.12f)));

            if (live)
            {
                // You are heard as soon as you speak (the transcript arrives later). The prompt ends after a pause
                // once its words have come in, or as soon as the model starts answering; a sound that never becomes
                // words is dropped after a while.
                if (raw > m_VoiceThreshold)
                {
                    if (!m_Hearing)
                        BeginUtterance();
                    m_LastVoiceAt = now;
                }
                if (m_Hearing)
                {
                    float quiet = now - m_LastVoiceAt;
                    bool hasWords = m_HeardText.Trim().Length > 0;
                    if (quiet > m_LiveSilenceToEnd && (hasWords || quiet > m_LiveSilenceToEnd + 3f))
                        EndUtterance();
                }
                return;
            }

            if (!m_Rehearse && m_Simulations == 0)
                return;
            if (raw > m_VoiceThreshold)
            {
                if (!m_Hearing)
                    BeginUtterance();
                m_LastVoiceAt = now;
            }
            else if (m_Hearing && now - m_LastVoiceAt > m_SilenceToEnd)
            {
                EndUtterance();
            }
        }

        /// <summary>
        /// Says a sample prompt with a made-up voice, without the microphone or the live session, so the drop, the
        /// topic agent and the splash can be seen.
        /// </summary>
        public void SimulatePrompt()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning("[OrbTopicsLogic] Simulate a prompt works in Play mode.", host);
                return;
            }
            StartCoroutine(SimulateVoice(1.6f));
        }

        /// <summary>The model speaks for a few seconds with a made-up voice, without the live session.</summary>
        public void SimulateModelSpeaking()
        {
            if (Application.isPlaying)
                StartCoroutine(SimulateModelVoice(3.5f));
        }

        /// <summary>The backend works on a handed-off task for a few seconds, without the live session.</summary>
        public void SimulateBackendWork()
        {
            if (Application.isPlaying)
                m_SimulatedDelegationUntil = Time.unscaledTime + 5f;
        }

        /// <summary>Forgets every topic, for a new conversation.</summary>
        public void ClearTopics()
        {
            m_SessionKey++;   // drops answers still on their way
            m_AllTopics.Clear();
            m_Topics.Clear();
            m_Answers.Clear();
            m_PromptTopics.Clear();
            m_Answer.Clear();
            m_DelegationPrompts.Clear();
            m_DelegationText.Clear();
            m_SummaryQueue.Clear();
            m_AnsweredPrompt = 0;
            m_Pending = 0;
            m_NextTopic = 1;
        }

        // ---------- voice ----------

        private IEnumerator SimulateVoice(float seconds)
        {
            m_Simulations++;
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < seconds)
            {
                float t = Time.unscaledTime - start;
                m_SimulatedLevel = 0.45f + 0.45f * Mathf.Abs(Mathf.Sin(t * 9f) * Mathf.Sin(t * 3.7f));
                yield return null;
            }
            m_SimulatedLevel = 0f;
            yield return new WaitForSecondsRealtime(m_SilenceToEnd + 0.2f);   // let the prompt end
            m_Simulations--;
        }

        private IEnumerator SimulateModelVoice(float seconds)
        {
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < seconds)
            {
                float t = Time.unscaledTime - start;
                m_SimulatedModelLevel = 0.25f + 0.5f * Mathf.Abs(Mathf.Sin(t / 0.105f) * Mathf.Sin(t / 0.27f));
                yield return null;
            }
            m_SimulatedModelLevel = 0f;
        }

        private void OnInputTranscript(string delta, bool newTurn)
        {
            if (!m_Hearing)
                BeginUtterance();
            m_HeardText += delta;
            m_LastVoiceAt = Time.unscaledTime;
        }

        private void OnOutputTranscript(string delta, bool newTurn)
        {
            if (newTurn)
                m_LastReply = "";
            m_LastReply += delta;
            if (m_Hearing)
                EndUtterance();   // the model is answering, so the prompt is over
            if (m_AnsweredPrompt == 0)
                return;
            m_Answer.Append(delta);
            m_LastAnswerAt = Time.unscaledTime;
        }

        private void BeginUtterance()
        {
            FinishAnswer();   // you speak again: what the model said so far was its whole answer
            m_AnsweredPrompt = 0;
            m_Hearing = true;
            m_HeardText = "";
            m_LastVoiceAt = Time.unscaledTime;
            utteranceStarted?.Invoke();
        }

        private void EndUtterance()
        {
            m_Hearing = false;
            string text = m_HeardText.Trim();
            if (text.Length == 0 && !isLive)
                text = NextSamplePrompt();
            m_HeardText = text;
            if (text.Length == 0)
                return;

            m_Pending++;
            int prompt = m_NextPrompt++;
            m_AnsweredPrompt = prompt;   // what the model says next answers this prompt
            m_Answer.Clear();
            m_Queue.Enqueue((text, m_LastReply.Trim(), m_SessionKey, prompt));
            utteranceFinished?.Invoke(text);
            if (!m_Classifying)
                StartCoroutine(ClassifyLoop());
        }

        private string NextSamplePrompt()
        {
            if (m_SamplePrompts == null || m_SamplePrompts.Length == 0)
                return "Sample prompt";
            string text = m_SamplePrompts[m_SampleIndex % m_SamplePrompts.Length];
            m_SampleIndex++;
            return text;
        }

        private void StartMicrophone()
        {
            if (m_MicClip != null || m_MicStarting)
                return;
            StartCoroutine(StartMicrophoneRoutine());
        }

        private IEnumerator StartMicrophoneRoutine()
        {
            m_MicStarting = true;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                Permission.RequestUserPermission(Permission.Microphone);
                float until = Time.unscaledTime + 10f;
                while (!Permission.HasUserAuthorizedPermission(Permission.Microphone) && Time.unscaledTime < until)
                    yield return null;
            }
#endif
            yield return null;
            m_MicDevice = FindMicrophone();
            if (Microphone.devices.Length > 0)
                m_MicClip = Microphone.Start(m_MicDevice, true, 1, 16000);
            m_MicStarting = false;
        }

        private void StopMicrophone()
        {
            if (m_MicClip == null)
                return;
            Microphone.End(m_MicDevice);
            m_MicClip = null;
        }

        private string FindMicrophone()
        {
            if (string.IsNullOrEmpty(m_MicrophoneDevice))
                return null;
            foreach (string device in Microphone.devices)
                if (device.IndexOf(m_MicrophoneDevice, StringComparison.OrdinalIgnoreCase) >= 0)
                    return device;
            return null;
        }

        private float LocalMicLevel()
        {
            if (m_MicClip == null)
                return 0f;
            int position = Microphone.GetPosition(m_MicDevice) - m_Samples.Length;
            if (position < 0)
                return 0f;
            m_MicClip.GetData(m_Samples, position);
            float sum = 0f;
            foreach (float s in m_Samples)
                sum += s * s;
            float rms = Mathf.Sqrt(sum / m_Samples.Length);
            float db = 20f * Mathf.Log10(rms + 1e-7f);
            return Mathf.Clamp01((db + 50f) / 35f);   // -50 dB silent, -15 dB loud
        }

        // ---------- topic agent ----------

        private IEnumerator ClassifyLoop()
        {
            m_Classifying = true;
            while (m_Queue.Count > 0)
            {
                var job = m_Queue.Dequeue();
                yield return Classify(job.text, job.lastReply, job.session, job.prompt);
            }
            m_Classifying = false;
        }

        private IEnumerator Classify(string text, string lastReply, int session, int prompt)
        {
            JObject decision = null;
            string apiKey = m_UseTopicAgent ? GptLiveSession.LoadApiKey() : null;
            if (!string.IsNullOrEmpty(apiKey))
            {
                using (var request = new UnityWebRequest(k_TopicUrl, UnityWebRequest.kHttpVerbPOST))
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(BuildTopicRequest(text, lastReply)));
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Authorization", "Bearer " + apiKey);
                    request.SetRequestHeader("Content-Type", "application/json");
                    request.timeout = 20;
                    yield return request.SendWebRequest();

                    if (request.result == UnityWebRequest.Result.Success)
                        decision = ParseDecision(request.downloadHandler.text);
                    else if (!m_WarnedAgent)
                    {
                        m_WarnedAgent = true;
                        Debug.LogWarning($"[OrbTopicsLogic] Topic agent call failed ({request.responseCode}): " +
                                         $"{request.downloadHandler.text}. Prompts become separate topics.", host);
                    }
                }
            }
            else
            {
                yield return new WaitForSecondsRealtime(0.6f);   // a moment of sorting, so the drop can be seen waiting
            }

            if (session != m_SessionKey)
                yield break;   // the topics were cleared meanwhile
            decision ??= new JObject { ["action"] = "new", ["title"] = Clip(text, 32), ["reason"] = "no topic agent" };
            SetPromptTopic(prompt, ApplyDecision(text, decision));   // null when ignored: its answers go nowhere
        }

        private string BuildTopicRequest(string text, string lastReply)
        {
            var topics = new JArray();
            for (int i = Mathf.Max(0, m_AllTopics.Count - 20); i < m_AllTopics.Count; i++)
            {
                var t = m_AllTopics[i];
                var requests = new JArray();
                for (int j = Mathf.Max(0, t.requests.Count - 4); j < t.requests.Count; j++)
                    requests.Add(Clip(t.requests[j], 200));
                topics.Add(new JObject { ["id"] = t.id, ["title"] = Clip(t.title, 80), ["requests"] = requests });
            }
            var input = new JObject
            {
                ["existing_topics"] = topics,
                ["assistant_last_reply"] = lastReply.Length > 400 ? lastReply.Substring(lastReply.Length - 400) : lastReply,
                ["new_user_utterance"] = Clip(text, 600),
            };
            var schema = new JObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JArray("action", "topic_id", "title", "reason"),
                ["properties"] = new JObject
                {
                    ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("new", "merge", "ignore") },
                    ["topic_id"] = new JObject { ["type"] = "string" },
                    ["title"] = new JObject { ["type"] = "string" },
                    ["reason"] = new JObject { ["type"] = "string" },
                },
            };
            var payload = new JObject
            {
                ["model"] = m_TopicModel,
                ["instructions"] = k_TopicInstructions,
                ["input"] = input.ToString(Formatting.None),
                ["text"] = new JObject
                {
                    ["format"] = new JObject { ["type"] = "json_schema", ["name"] = "topic_decision", ["strict"] = true, ["schema"] = schema },
                },
                ["store"] = false,
            };
            if (!string.IsNullOrEmpty(m_TopicEffort) && m_TopicEffort != "default")
                payload["reasoning"] = new JObject { ["effort"] = m_TopicEffort };
            return payload.ToString(Formatting.None);
        }

        private static JObject ParseDecision(string responseText)
        {
            try
            {
                string json = OutputText(responseText);
                return string.IsNullOrEmpty(json) ? null : JObject.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // The text a Responses API answer holds, or null.
        private static string OutputText(string responseText)
        {
            try
            {
                var response = JObject.Parse(responseText);
                if (response["output_text"]?.Type == JTokenType.String)
                    return (string)response["output_text"];
                string text = null;
                if (response["output"] is JArray output)
                {
                    foreach (var item in output)
                    {
                        if ((string)item["type"] != "message" || !(item["content"] is JArray content))
                            continue;
                        foreach (var part in content)
                            if ((string)part["type"] == "output_text")
                                text = (string)part["text"];
                    }
                }
                return text;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // ---------- summaries of the answers ----------

        // A burst of the model's speech about the current prompt is over: it goes to the prompt's topic.
        private void FinishAnswer()
        {
            if (m_AnsweredPrompt == 0 || m_Answer.Length == 0)
                return;
            int prompt = m_AnsweredPrompt;
            string answer = m_Answer.ToString().Trim();
            m_Answer.Clear();
            AddAnswer(prompt, answer);   // the prompt stays current: the model may speak again with the result
        }

        // A background task (such as a web search) the model started belongs to the prompt being answered.
        private void OnDelegationStarted(string id)
        {
            int prompt = m_AnsweredPrompt != 0 ? m_AnsweredPrompt : m_NextPrompt - 1;
            if (prompt > 0)
                m_DelegationPrompts[id] = prompt;
        }

        private void OnDelegateText(string id, string delta)
        {
            if (!m_DelegationPrompts.ContainsKey(id))
                return;
            if (!m_DelegationText.TryGetValue(id, out var text))
                m_DelegationText[id] = text = new StringBuilder();
            text.Append(delta);
        }

        // The task's result is the real answer to its prompt, even when the model only said "let me look".
        private void OnDelegationFinished(string id, bool succeeded)
        {
            m_DelegationText.TryGetValue(id, out var text);
            m_DelegationText.Remove(id);
            if (!m_DelegationPrompts.TryGetValue(id, out int prompt))
                return;
            m_DelegationPrompts.Remove(id);
            if (succeeded && text != null && text.Length > 0)
                AddAnswer(prompt, text.ToString().Trim());
        }

        // An answer to a prompt: summarized into its topic now, or kept until the topic agent has sorted the prompt.
        private void AddAnswer(int prompt, string answer)
        {
            if (string.IsNullOrWhiteSpace(answer))
                return;
            if (m_PromptTopics.TryGetValue(prompt, out var topic))
            {
                if (topic != null)   // null: the prompt was ignored, so its answers belong to no topic
                    QueueSummary(topic, answer);
                return;
            }
            m_Answers[prompt] = m_Answers.TryGetValue(prompt, out string earlier) ? earlier + "\n" + answer : answer;
        }

        // The prompt has its topic (or was ignored): answers that came first are summarized now.
        private void SetPromptTopic(int prompt, Topic topic)
        {
            m_PromptTopics[prompt] = topic;
            if (!m_Answers.TryGetValue(prompt, out string answer))
                return;
            m_Answers.Remove(prompt);
            if (topic != null)
                QueueSummary(topic, answer);
        }

        // One summary at a time, so each one builds on the summary before it.
        private void QueueSummary(Topic topic, string answer)
        {
            m_SummaryQueue.Enqueue((topic, answer, m_SessionKey));
            if (!m_Summarizing)
                StartCoroutine(SummaryLoop());
        }

        private IEnumerator SummaryLoop()
        {
            m_Summarizing = true;
            while (m_SummaryQueue.Count > 0)
            {
                var job = m_SummaryQueue.Dequeue();
                yield return Summarize(job.topic, job.answer, job.session);
            }
            m_Summarizing = false;
        }

        private IEnumerator Summarize(Topic topic, string answer, int session)
        {
            if (session != m_SessionKey)
                yield break;
            bool asked = false;
            string summary = null;
            string apiKey = m_SummarizeAnswers ? GptLiveSession.LoadApiKey() : null;
            if (!string.IsNullOrEmpty(apiKey))
            {
                using (var request = new UnityWebRequest(k_TopicUrl, UnityWebRequest.kHttpVerbPOST))
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(BuildSummaryRequest(topic, answer)));
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Authorization", "Bearer " + apiKey);
                    request.SetRequestHeader("Content-Type", "application/json");
                    request.timeout = 20;
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        summary = OutputText(request.downloadHandler.text) ?? "";
                        asked = true;
                    }
                    else
                        Debug.LogWarning($"[OrbTopicsLogic] Summary call failed ({request.responseCode}): " +
                                         $"{request.downloadHandler.text}. The answer's start is shown instead.", host);
                }
            }
            if (session != m_SessionKey)
                yield break;   // the topics were cleared meanwhile
            if (!asked)
                summary = FirstSentence(answer);
            summary = Clip(summary.Replace('\n', ' ').Trim().Trim('"'), 90);
            if (summary.Length == 0 || summary == topic.summary)
                yield break;   // no answer in it yet (such as "let me look that up"): keep the summary as it was
            topic.summary = summary;
            Debug.Log($"[OrbTopicsLogic] {topic.title}: {topic.summary}");
            topicSummarized?.Invoke(topic);
        }

        private string BuildSummaryRequest(Topic topic, string answer)
        {
            var requests = new JArray();
            for (int j = Mathf.Max(0, topic.requests.Count - 4); j < topic.requests.Count; j++)
                requests.Add(Clip(topic.requests[j], 200));
            var input = new JObject
            {
                ["topic_title"] = Clip(topic.title, 80),
                ["user_requests"] = requests,
                ["previous_summary"] = topic.summary ?? "",
                ["assistant_newest_reply"] = Clip(answer, 1500),
            };
            var payload = new JObject
            {
                ["model"] = m_TopicModel,
                ["instructions"] = k_SummaryInstructions,
                ["input"] = input.ToString(Formatting.None),
                ["store"] = false,
            };
            if (!string.IsNullOrEmpty(m_TopicEffort) && m_TopicEffort != "default")
                payload["reasoning"] = new JObject { ["effort"] = m_TopicEffort };
            return payload.ToString(Formatting.None);
        }

        private static string FirstSentence(string text)
        {
            text = text.Trim();
            int end = text.IndexOfAny(new[] { '.', '!', '?' });
            return end > 0 ? text.Substring(0, end + 1) : text;
        }

        // The topic the prompt went into, or null when it was ignored.
        private Topic ApplyDecision(string text, JObject d)
        {
            m_Pending = Mathf.Max(0, m_Pending - 1);
            string action = (string)d["action"];
            string reason = (string)d["reason"];
            if (action == "ignore")
            {
                Debug.Log($"[OrbTopicsLogic] \"{Clip(text, 60)}\" → ignored ({reason})");
                utteranceIgnored?.Invoke(text);
                return null;
            }

            string title = (string)d["title"];
            Topic topic = action == "merge" ? m_AllTopics.Find(t => t.id == (string)d["topic_id"]) : null;   // unknown id → new
            bool isNew = topic == null;
            if (isNew)
            {
                topic = new Topic("t" + m_NextTopic, m_NextTopic, (m_NextTopic - 1) % k_Palette.Length)
                {
                    title = string.IsNullOrWhiteSpace(title) ? Clip(text, 32) : title,
                };
                m_NextTopic++;
                m_AllTopics.Add(topic);
            }
            else if (!string.IsNullOrWhiteSpace(title))
            {
                topic.title = title;
            }
            topic.AddRequest(text);
            topic.updatedAt = Time.unscaledTime;
            RefreshTopics();
            Debug.Log($"[OrbTopicsLogic] \"{Clip(text, 60)}\" → {(isNew ? "new topic" : "merged into")} {topic.title} ({reason})");
            topicDecided?.Invoke(topic, isNew);
            return topic;
        }

        // The newest topics, oldest first.
        private void RefreshTopics()
        {
            m_Topics.Clear();
            m_Topics.AddRange(m_AllTopics);
            m_Topics.Sort((a, b) => a.updatedAt.CompareTo(b.updatedAt));
            if (m_Topics.Count > m_MaxTopics)
                m_Topics.RemoveRange(0, m_Topics.Count - m_MaxTopics);
        }

        private static string Clip(string s, int max)
        {
            s = s?.Trim() ?? "";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        private static UnityEngine.Color Hex(string hex) =>
            ColorUtility.TryParseHtmlString(hex, out var c) ? c : UnityEngine.Color.grey;
    }

    /// <summary>
    /// Shows <see cref="OrbTopicsLogic"/> on the agent orb, recreating the web animation "drop splashes into the orb".
    /// The colors inside are soft shapes on a disc at the orb's center facing the user (<c>CART/OrbSplash</c>):
    /// each topic is a soft blob at its slot. While you speak, a small pearl bead hangs above the orb and swells with
    /// your voice; while the topic agent sorts the prompt it waits, bobbing. Once sorted, a teardrop falls from there,
    /// grey turning to the topic's color, and at the impact an ink wash blooms and four wobbly wisps drift down; a new
    /// topic's color grows in with a springy overshoot while the others shrink and spring back, or the topic the
    /// prompt joined jumps and sharpens. An ignored prompt's drop rises, grows and blurs away. Everything is clipped to
    /// the glass except the drop; the orb itself never changes. When the orb opens into the pill, each topic becomes
    /// its own round blob on the pill, left of the buttons (<see cref="OrbControlsFeedback.extraOpenWidth"/>). Every
    /// number of the animation is in <see cref="settings"/>.
    /// </summary>
    [Serializable]
    public class OrbTopicsFeedback : AgentPart
    {
        /// <summary>What a splash does with its topic.</summary>
        public enum SplashKind
        {
            /// <summary>A new topic: its color grows in, the others make room.</summary>
            New,

            /// <summary>The prompt joined a topic: that color jumps and sharpens.</summary>
            Merge,

            /// <summary>Not a request: the drop rises and blurs away, no splash.</summary>
            Ignore,
        }

        private sealed class TopicView
        {
            public string Id;
            public UnityEngine.Color Color;
            public float Seed;
            public int Slot = -1;
            public Vector2 FromPos, ToPos;
            public float FromDiameter, ToDiameter;
            public float MoveStart = float.NegativeInfinity;
            public float SoftFrom, SoftStart = float.NegativeInfinity, SoftSeconds = 1f;
            public Vector4 SoftEase;
            public float PulseFrom = 1f, PulseStart = float.NegativeInfinity, PulseSeconds = 1f;
            public Vector4 PulseEase;
            public float VisibleFrom;
            public Vector2 PillPos;
            public float PillDiameter;
            public bool Leaving;
            public float LeaveStart;
            public Vector2 LastAt;        // where it was last drawn (D), even while claimed
            public float LastDiameter;    // its size there (D)
            public bool HasPlace;
            public float Hover;           // pointed at on the pill, 0 to 1, eased
        }

        private sealed class SplashSprite
        {
            public bool Wisp;
            public float Start, Seconds;
            public Vector2 From, To;
            public float FromScale, ToScale;
            public Vector2 Radius;   // at scale 1 (D)
            public float Rotation;   // radians
            public UnityEngine.Color Color;
            public float Seed;
        }

        private const int k_MaxBlobs = 6;     // matches MAX_BLOBS in OrbSplash.shader
        private const int k_MaxSprites = 5;   // matches MAX_SPRITES
        private static readonly Vector4 k_CssEase = new Vector4(0.25f, 0.1f, 0.25f, 1f);

        [SerializeField]
        [Tooltip("Material with the CART/OrbSplash shader (OrbSplash): the colors, the splash and the falling drop.")]
        private Material m_SplashMaterial;

        [SerializeField]
        [Tooltip("Material of the bead above the orb while you speak: the orb's pearl (PearlOrb).")]
        private Material m_DropMaterial;

        [NonSerialized] private OrbControlsFeedback m_Shape;

        [SerializeField]
        [Tooltip("Width each topic takes on the open pill, in metres.")]
        private float m_TopicWidth = 0.032f;

        [SerializeField]
        [Tooltip("How much the bead swells with your voice while you speak (1 = twice its size at full voice).")]
        private float m_VoiceSwell = 1.3f;

        [SerializeField]
        [Tooltip("Shifts the drop, its fall and the impact sideways (D): positive to the user's right. 0 = as the web version.")]
        private float m_DropOffsetX;

        [SerializeField]
        [Tooltip("Every number of the drop, the splash and the colors.")]
        private OrbSplashSettings m_Settings = new OrbSplashSettings();

        private static readonly int k_BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int k_Diameter = Shader.PropertyToID("_Diameter");
        private static readonly int k_QuadSize = Shader.PropertyToID("_QuadSize");
        private static readonly int k_QuadOffset = Shader.PropertyToID("_QuadOffset");
        private static readonly int k_ClipRadius = Shader.PropertyToID("_ClipRadius");
        private static readonly int k_ClipHalfLength = Shader.PropertyToID("_ClipHalfLength");
        private static readonly int k_BlobA = Shader.PropertyToID("_BlobA");
        private static readonly int k_BlobB = Shader.PropertyToID("_BlobB");
        private static readonly int k_BlobC = Shader.PropertyToID("_BlobC");
        private static readonly int k_BlobCount = Shader.PropertyToID("_BlobCount");
        private static readonly int k_SpriteA = Shader.PropertyToID("_SpriteA");
        private static readonly int k_SpriteB = Shader.PropertyToID("_SpriteB");
        private static readonly int k_SpriteC = Shader.PropertyToID("_SpriteC");
        private static readonly int k_SpriteD = Shader.PropertyToID("_SpriteD");
        private static readonly int k_SpriteE = Shader.PropertyToID("_SpriteE");
        private static readonly int k_SpriteCount = Shader.PropertyToID("_SpriteCount");
        private static readonly int k_DropA = Shader.PropertyToID("_DropA");
        private static readonly int k_DropB = Shader.PropertyToID("_DropB");
        private static readonly int k_DropC = Shader.PropertyToID("_DropC");
        private static readonly int k_Glow = Shader.PropertyToID("_Glow");
        private static readonly int k_GlowWidth = Shader.PropertyToID("_GlowWidth");

        [NonSerialized] private OrbTopicsLogic m_Logic;
        private Transform m_Root;
        private Renderer m_Disc, m_Bead;
        private UnityEngine.Color m_BeadBase = UnityEngine.Color.white;
        private MaterialPropertyBlock m_Block;
        private readonly Dictionary<string, TopicView> m_Views = new Dictionary<string, TopicView>();
        private readonly List<TopicView> m_Order = new List<TopicView>();
        private readonly List<SplashSprite> m_Sprites = new List<SplashSprite>();
        private readonly Dictionary<string, float> m_Claimed = new Dictionary<string, float>();   // how far each color is drawn out
        private readonly List<string> m_Remove = new List<string>();
        private readonly HashSet<string> m_Keep = new HashSet<string>();
        private readonly Vector4[] m_BlobA = new Vector4[k_MaxBlobs];
        private readonly Vector4[] m_BlobB = new Vector4[k_MaxBlobs];
        private readonly Vector4[] m_BlobC = new Vector4[k_MaxBlobs];
        private readonly Vector4[] m_SpriteA = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteB = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteC = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteD = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteE = new Vector4[k_MaxSprites];

        private float m_FallStart = float.NegativeInfinity, m_IgnoreStart = float.NegativeInfinity;
        private UnityEngine.Color m_FallColor;
        private float m_BeadAlpha;
        private float m_DriftTime, m_SwayTime;
        private float m_Glow;

        /// <summary>Material with the CART/OrbSplash shader: the colors, the splash and the falling drop.</summary>
        public Material splashMaterial
        {
            get => m_SplashMaterial;
            set => m_SplashMaterial = value;
        }

        /// <summary>Material of the bead above the orb while you speak.</summary>
        public Material dropMaterial
        {
            get => m_DropMaterial;
            set => m_DropMaterial = value;
        }

        /// <summary>Width each topic takes on the open pill, in metres.</summary>
        public float topicWidth
        {
            get => m_TopicWidth;
            set => m_TopicWidth = value;
        }

        /// <summary>How much the bead swells with your voice while you speak.</summary>
        public float voiceSwell
        {
            get => m_VoiceSwell;
            set => m_VoiceSwell = value;
        }

        /// <summary>Shifts the drop, its fall and the impact sideways (D).</summary>
        public float dropOffsetX
        {
            get => m_DropOffsetX;
            set => m_DropOffsetX = value;
        }

        /// <summary>Every number of the drop, the splash and the colors.</summary>
        public OrbSplashSettings settings => m_Settings;

        /// <summary>Color of the glow around the orb while the backend works.</summary>
        public UnityEngine.Color currentGlowColor { get; private set; }

        /// <summary>Strength of that glow right now, pulse included; 0 when the backend is idle.</summary>
        public float currentGlow { get; private set; }

        protected internal override void Awake()
        {
            m_Logic = ((OrbTopics)host).logic;
            if (TryGetComponent<Orb>(out var orb))
                m_Shape = orb.controlsFeedback;
            m_Block = new MaterialPropertyBlock();

            // Laid out in metres, so the root undoes the orb's scale; it keeps the orb's rotation, which faces the user.
            m_Root = new GameObject("Topics").transform;
            m_Root.SetParent(transform, false);
            if (m_SplashMaterial == null)
            {
                Debug.LogWarning("[OrbTopicsFeedback] Assign the OrbSplash material; the drop and topics will not show.", host);
                return;
            }
            m_Disc = MakeRenderer("Colors", Resources.GetBuiltinResource<Mesh>("Quad.fbx"), m_SplashMaterial);
            if (m_DropMaterial != null)
            {
                m_Bead = MakeRenderer("Bead", Resources.GetBuiltinResource<Mesh>("Sphere.fbx"), m_DropMaterial);
                if (m_DropMaterial.HasProperty(k_BaseColor))
                    m_BeadBase = m_DropMaterial.GetColor(k_BaseColor);
            }
        }

        protected internal override void OnEnable()
        {
            m_Logic.topicDecided += OnTopicDecided;
            m_Logic.utteranceIgnored += OnIgnored;
        }

        protected internal override void OnDisable()
        {
            m_Logic.topicDecided -= OnTopicDecided;
            m_Logic.utteranceIgnored -= OnIgnored;
            if (m_Shape != null)
                m_Shape.extraOpenWidth = 0f;
        }

        protected internal override void LateUpdate()
        {
            if (m_Disc == null)
                return;
            float now = Time.unscaledTime;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            float diameter = Mathf.Max(1e-4f, transform.lossyScale.x);
            m_Root.localPosition = Vector3.zero;
            m_Root.localRotation = Quaternion.identity;
            m_Root.localScale = Vector3.one / diameter;

            var topics = m_Logic.topics;
            if (m_Shape != null)
                m_Shape.extraOpenWidth = topics.Count > 0 ? topics.Count * m_TopicWidth + 0.008f : 0f;

            SyncTopics(topics, now, diameter);
            DrawDisc(now, diameter);
            UpdateBead(now, dt, diameter);
        }

        /// <summary>
        /// Plays the drop and its splash in <paramref name="color"/>, starting now: it falls and splashes
        /// (<see cref="SplashKind.New"/>, <see cref="SplashKind.Merge"/>), or rises and blurs away
        /// (<see cref="SplashKind.Ignore"/>). The topic colors are changed only for prompts the topic agent sorted.
        /// </summary>
        /// <param name="color">The topic's color.</param>
        /// <param name="kind">What happens with the topic.</param>
        public void Splash(UnityEngine.Color color, SplashKind kind)
        {
            float now = Time.unscaledTime;
            if (kind == SplashKind.Ignore)
            {
                m_IgnoreStart = now;
                return;
            }

            var s = m_Settings;
            m_FallStart = now;
            m_FallColor = color;
            float impact = now + s.impactTime;
            Vector2 offset = new Vector2(m_DropOffsetX, 0f);

            // The splash: the ink wash, then the wisps. Older splash sprites make room.
            while (m_Sprites.Count > k_MaxSprites - 1 - s.wisps.Length && m_Sprites.Count > 0)
                m_Sprites.RemoveAt(0);
            m_Sprites.Add(new SplashSprite
            {
                Wisp = false, Start = impact, Seconds = s.inkSeconds,
                From = s.inkCenter + offset, To = s.inkCenter + offset, FromScale = 0f, ToScale = 1f,
                Radius = Vector2.one * (s.inkDiameter * 0.5f), Color = color,
            });
            foreach (var w in s.wisps)
            {
                if (m_Sprites.Count >= k_MaxSprites)
                    break;
                var end = w.endOffset + new Vector2(Random.Range(-s.randomOffset, s.randomOffset), Random.Range(-s.randomOffset, s.randomOffset));
                m_Sprites.Add(new SplashSprite
                {
                    Wisp = true, Start = impact + Random.Range(0f, s.randomDelay), Seconds = s.wispSeconds,
                    From = s.impactPoint + offset, To = s.impactPoint + offset + end,
                    FromScale = s.wispStartScale, ToScale = 1f,
                    Radius = new Vector2(w.width * 0.5f, w.width * s.wispAspect * 0.5f),
                    Rotation = (w.rotation + Random.Range(-s.randomRotation, s.randomRotation)) * Mathf.Deg2Rad,
                    Color = color, Seed = Random.Range(0f, 6.2832f),
                });
            }
        }

        /// <summary>
        /// The topic pointed at on the open pill (<see cref="TopicObjectLinks"/>): its blob swells a little. Null for
        /// none.
        /// </summary>
        public string highlightedTopicId { get; set; }

        /// <summary>The newest topic in the orb (the one the conversation is on), or null if there is none.</summary>
        public string newestTopicId
        {
            get
            {
                for (int i = m_Order.Count - 1; i >= 0; i--)
                    if (!m_Order[i].Leaving)
                        return m_Order[i].Id;
                return null;
            }
        }

        /// <summary>
        /// Where a topic's color is now: its center in world space, its diameter in metres and its color. False if the
        /// topic is not in the orb, or has not appeared yet (its drop is still falling).
        /// </summary>
        /// <param name="topicId">The topic's id.</param>
        /// <param name="world">The center, in world space.</param>
        /// <param name="diameter">The diameter, in metres.</param>
        /// <param name="color">The topic's color.</param>
        /// <returns>True if the topic shows in the orb.</returns>
        public bool TryGetTopicPlace(string topicId, out Vector3 world, out float diameter, out UnityEngine.Color color)
        {
            world = default;
            diameter = 0f;
            color = m_Settings.pendingColor;
            if (topicId == null || !m_Views.TryGetValue(topicId, out var v) || !v.HasPlace
                || Time.unscaledTime < v.VisibleFrom || m_Root == null)
                return false;
            float d = transform.lossyScale.x;
            world = m_Root.TransformPoint(new Vector3(v.LastAt.x * d, v.LastAt.y * d, 0f));
            diameter = v.LastDiameter * d;
            color = v.Color;
            return true;
        }

        /// <summary>
        /// Takes a topic's color out of the orb, for an errand elsewhere, until <see cref="Release"/>. With
        /// <paramref name="amount"/> below 1 the color is only partly drawn out: it thins and diffuses in its place, so
        /// it can be blown out of the orb and seep back in gradually (see <see cref="SetClaimAmount"/>).
        /// </summary>
        /// <param name="topicId">The topic's id.</param>
        /// <param name="amount">How far the color is drawn out: 0 = fully in its place, 1 = gone.</param>
        public void Claim(string topicId, float amount = 1f)
        {
            if (topicId != null)
                m_Claimed[topicId] = Mathf.Clamp01(amount);
        }

        /// <summary>How far a claimed color is drawn out of the orb: 0 = fully in its place, 1 = gone.</summary>
        /// <param name="topicId">The topic's id.</param>
        /// <param name="amount">The new amount, 0 to 1.</param>
        public void SetClaimAmount(string topicId, float amount)
        {
            if (topicId != null && m_Claimed.ContainsKey(topicId))
                m_Claimed[topicId] = Mathf.Clamp01(amount);
        }

        /// <summary>Puts a claimed color back in its place; it settles in softly, sharpening as it does.</summary>
        /// <param name="topicId">The topic's id.</param>
        public void Release(string topicId)
        {
            if (topicId == null || !m_Claimed.TryGetValue(topicId, out float amount) || !m_Claimed.Remove(topicId)
                || !m_Views.TryGetValue(topicId, out var v))
                return;
            float now = Time.unscaledTime;
            v.SoftFrom = Mathf.Lerp(m_Settings.blobSoftness, m_Settings.mergeSoftness, 0.5f + 0.5f * amount);
            v.SoftStart = now;
            v.SoftSeconds = m_Settings.mergeSeconds;
            v.SoftEase = k_CssEase;
        }

        // ---------- events ----------

        private void OnTopicDecided(OrbTopicsLogic.Topic topic, bool isNew)
        {
            float now = Time.unscaledTime;
            var s = m_Settings;
            bool isNewView = isNew || !m_Views.ContainsKey(topic.id);
            Splash(topic.color, isNewView ? SplashKind.New : SplashKind.Merge);
            float impact = now + s.impactTime;

            // Everyone glides to their new slots from the impact on; the color that was hit jumps or grows in.
            var topics = m_Logic.topics;
            int n = topics.Count;
            for (int i = 0; i < n; i++)
            {
                var t = topics[i];
                int slot = Mathf.Min(n - 1 - i, s.slots.Length - 1);   // 0 = newest
                if (!m_Views.TryGetValue(t.id, out var v))
                {
                    v = NewView(t);
                    m_Views[t.id] = v;
                    if (t.id == topic.id)
                    {
                        // Appears at the impact as a small, sharp dot and grows into its slot.
                        v.FromPos = s.newStart + new Vector2(m_DropOffsetX, 0f);
                        v.FromDiameter = s.newStartDiameter;
                        v.VisibleFrom = impact;
                        v.SoftFrom = s.newStartSoftness;
                        v.SoftStart = impact;
                        v.SoftSeconds = s.newSoftnessSeconds;
                        v.SoftEase = k_CssEase;
                    }
                }
                else
                {
                    Pose(v, now, out v.FromPos, out v.FromDiameter);
                    if (t.id == topic.id)
                    {
                        // Joined: jumps and sharpens, then eases back.
                        v.PulseFrom = s.mergeScale;
                        v.PulseStart = impact;
                        v.PulseSeconds = s.mergeSeconds;
                        v.PulseEase = s.mergeEase;
                        v.SoftFrom = s.mergeSoftness;
                        v.SoftStart = impact;
                        v.SoftSeconds = s.mergeSeconds;
                        v.SoftEase = s.mergeEase;
                    }
                    else if (isNewView)
                    {
                        // Makes room: shrinks, then springs back.
                        v.PulseFrom = s.othersShrink;
                        v.PulseStart = impact;
                        v.PulseSeconds = s.othersSeconds;
                        v.PulseEase = s.othersEase;
                    }
                }
                Vector3 target = s.slots[slot];
                v.Slot = slot;
                v.ToPos = new Vector2(target.x, target.y);
                v.ToDiameter = target.z;
                v.MoveStart = impact;
            }
        }

        private void OnIgnored(string text) => Splash(m_Settings.pendingColor, SplashKind.Ignore);

        // ---------- topics ----------

        private float Open => m_Shape != null ? m_Shape.openProgress : 0f;

        private TopicView NewView(OrbTopicsLogic.Topic topic) => new TopicView
        {
            Id = topic.id,
            Color = topic.color,
            Seed = Random.Range(0f, 6.2832f),
            SoftFrom = m_Settings.blobSoftness,
        };

        // Keeps the views in step with the topics (a topic pushed out fades; one that appeared without a splash, such
        // as after Clear topics, takes its slot at once), and sets each one's place on the pill.
        private void SyncTopics(IReadOnlyList<OrbTopicsLogic.Topic> topics, float now, float diameter)
        {
            var s = m_Settings;
            int n = topics.Count;
            float pillHeight = m_Shape != null ? m_Shape.openHeight : 0.05f;
            float pillLeft = m_Shape != null ? -m_Shape.fullOpenWidth * 0.5f : 0f;

            m_Keep.Clear();
            m_Order.Clear();
            for (int i = 0; i < n; i++)
            {
                var t = topics[i];
                m_Keep.Add(t.id);
                int slot = Mathf.Min(n - 1 - i, s.slots.Length - 1);
                if (!m_Views.TryGetValue(t.id, out var v))
                {
                    v = NewView(t);
                    m_Views[t.id] = v;
                }
                if (v.Slot != slot && now >= v.MoveStart)
                {
                    // Not placed by a splash: glides to its slot from where it is.
                    if (v.Slot < 0)
                    {
                        Vector3 at = s.slots[slot];
                        v.FromPos = new Vector2(at.x, at.y);
                        v.FromDiameter = at.z;
                    }
                    else
                    {
                        Pose(v, now, out v.FromPos, out v.FromDiameter);
                    }
                    Vector3 target = s.slots[slot];
                    v.Slot = slot;
                    v.ToPos = new Vector2(target.x, target.y);
                    v.ToDiameter = target.z;
                    v.MoveStart = now;
                }
                v.Leaving = false;

                // On the pill: oldest on the left, left of the buttons, a round blob.
                v.PillPos = new Vector2(pillLeft + pillHeight * 0.35f + (i + 0.5f) * m_TopicWidth, 0f) / diameter;
                v.PillDiameter = Mathf.Min(m_TopicWidth * 0.76f, pillHeight * 0.6f) / diameter;
                m_Order.Add(v);
            }

            m_Remove.Clear();
            foreach (var v in m_Views.Values)
            {
                if (m_Keep.Contains(v.Id))
                    continue;
                if (!v.Leaving)
                {
                    v.Leaving = true;
                    v.LeaveStart = now;
                }
                if (now - v.LeaveStart > s.leaveSeconds)
                    m_Remove.Add(v.Id);
                else
                    m_Order.Insert(0, v);   // drawn beneath the others while it fades
            }
            foreach (string id in m_Remove)
                m_Views.Remove(id);
        }

        // Where a color is inside the orb at a moment, gliding from its last place to its slot.
        private void Pose(TopicView v, float now, out Vector2 pos, out float diameter)
        {
            float k = now < v.MoveStart ? 0f : OrbSplashSettings.Ease(m_Settings.moveEase, (now - v.MoveStart) / m_Settings.moveSeconds);
            pos = Vector2.LerpUnclamped(v.FromPos, v.ToPos, k);
            diameter = Mathf.LerpUnclamped(v.FromDiameter, v.ToDiameter, k);
        }

        private static float Track(float now, float start, float seconds, Vector4 ease, float from, float to)
        {
            if (now < start)
                return from;
            return Mathf.LerpUnclamped(from, to, OrbSplashSettings.Ease(ease, (now - start) / Mathf.Max(1e-4f, seconds)));
        }

        // ---------- disc ----------

        private void DrawDisc(float now, float diameter)
        {
            var s = m_Settings;
            float open = Open;
            float closed = 1f - open;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            // The model speaking: the colors drift faster and further, sway around the center and swell with its
            // voice (inside the orb only; on the pill they stay in their places).
            float voice = m_Logic.modelLevel * closed;
            m_DriftTime += dt * s.idleSpeed * (1f + s.modelDriftBoost * voice);
            m_SwayTime += dt * (0.9f + 1.5f * voice);
            float driftAmount = Mathf.Lerp(s.idleDrift, s.modelDrift, Mathf.Clamp01(voice * 2.5f)) * closed;
            float sway = Mathf.Sin(m_SwayTime * 2.2f) * s.modelSway * Mathf.Deg2Rad * voice;
            float swell = 1f + s.modelSwell * voice;

            // The backend at work: a soft glow pulses around the glass.
            m_Glow += ((m_Logic.isDelegating ? 1f : 0f) - m_Glow) * (1f - Mathf.Exp(-dt / (m_Logic.isDelegating ? 0.35f : 0.6f)));

            // The disc covers the glass (circle or pill), the glow around it and the drop's path above it.
            float glass = m_Shape != null && m_Shape.shapeRadius > 0f ? m_Shape.shapeRadius : 0.5f * diameter;
            float half = m_Shape != null ? m_Shape.shapeHalfLength : 0f;
            float reach = 2.5f * s.glowWidth * diameter;
            float width = 2f * (Mathf.Max(half + glass, 0.5f * diameter) + reach) + 0.01f;
            float bottom = -Mathf.Max(glass, 0.5f * diameter) - reach - 0.01f;
            float top = (s.dropHang.y + s.ignoreRise + s.dropSize.y * s.ignoreScale) * diameter;
            var quadSize = new Vector2(width, top - bottom);
            var quadCenter = new Vector2(0f, (top + bottom) * 0.5f);
            m_Disc.transform.localPosition = quadCenter;
            m_Disc.transform.localRotation = Quaternion.identity;
            m_Disc.transform.localScale = new Vector3(quadSize.x, quadSize.y, 1f);

            // Blobs.
            int blobs = 0;
            foreach (var v in m_Order)
            {
                if (blobs >= k_MaxBlobs)
                    break;
                if (now < v.VisibleFrom)
                    continue;
                Pose(v, now, out var pos, out float size);
                float pulse = now < v.PulseStart ? 1f : Track(now, v.PulseStart, v.PulseSeconds, v.PulseEase, v.PulseFrom, 1f);
                float soft = now < v.SoftStart ? v.SoftFrom : Track(now, v.SoftStart, v.SoftSeconds, v.SoftEase, v.SoftFrom, s.blobSoftness);
                if (now >= v.SoftStart + v.SoftSeconds)
                    soft = s.blobSoftness;
                pos += new Vector2(Mathf.Sin(m_DriftTime + v.Seed), Mathf.Sin(m_DriftTime * 0.83f + v.Seed * 1.7f)) * driftAmount;
                if (sway != 0f)
                {
                    float c = Mathf.Cos(sway), sn = Mathf.Sin(sway);
                    pos = new Vector2(c * pos.x - sn * pos.y, sn * pos.x + c * pos.y);
                }
                float opacity = s.blobOpacity * (v.Leaving ? 1f - (now - v.LeaveStart) / s.leaveSeconds : 1f);

                Vector2 at = Vector2.Lerp(pos, v.PillPos, open);
                float d = Mathf.Lerp(size * pulse * swell, v.PillDiameter, open);
                // Pointed at on the pill: it swells a little and comes to full strength.
                float hovered = v.Id == highlightedTopicId ? 1f : 0f;
                v.Hover += (hovered - v.Hover) * (1f - Mathf.Exp(-dt / 0.08f));
                d *= 1f + 0.25f * v.Hover * open;
                opacity = Mathf.Lerp(opacity, 1f, v.Hover * open);
                v.LastAt = at;
                v.LastDiameter = d;
                v.HasPlace = true;
                float sigma = Mathf.Lerp(soft, 0.03f, open);
                if (m_Claimed.TryGetValue(v.Id, out float drawn))
                {
                    // Out of the orb on an errand (OrbObjectHighlighter); its place is kept for its return. Partly
                    // drawn out, it thins and diffuses outward, like ink caught by a draft.
                    if (drawn >= 0.999f)
                        continue;
                    opacity *= 1f - drawn;
                    sigma += drawn * 0.12f;
                    d *= 1f + 0.3f * drawn;
                }
                m_BlobA[blobs] = new Vector4(at.x, at.y, d * 0.5f, d * 0.5f);
                m_BlobB[blobs] = new Vector4(0f, sigma, opacity, 0f);
                m_BlobC[blobs] = v.Color;
                blobs++;
            }

            // No colors yet while the model speaks: a soft grey mist pulses with its voice.
            if (blobs == 0 && voice > 0.01f)
            {
                float d = s.mistDiameter * (0.75f + 0.55f * voice);
                m_BlobA[0] = new Vector4(0f, -0.04f, d * 0.5f, d * 0.5f);
                m_BlobB[0] = new Vector4(0f, 0.12f, Mathf.Clamp01(s.mistOpacity * (0.4f + 0.9f * voice)), 0f);
                m_BlobC[0] = s.pendingColor;
                blobs = 1;
            }

            // Splash sprites (they belong to the sphere: gone quickly if the orb opens).
            float sphere = 1f - Mathf.SmoothStep(0f, 1f, open / 0.25f);
            int sprites = 0;
            for (int i = m_Sprites.Count - 1; i >= 0; i--)
                if (now - m_Sprites[i].Start > m_Sprites[i].Seconds || now > m_Sprites[i].Start + s.spriteLifetime + s.randomDelay)
                    m_Sprites.RemoveAt(i);
            foreach (var sp in m_Sprites)
            {
                if (sprites >= k_MaxSprites)
                    break;
                float k = (now - sp.Start) / sp.Seconds;
                if (k < 0f)
                    continue;
                Vector4 ease = sp.Wisp ? s.wispEase : s.inkEase;
                Vector3 op = sp.Wisp ? s.wispOpacity : s.inkOpacity;
                float e = OrbSplashSettings.Ease(ease, k);
                Vector2 at = Vector2.LerpUnclamped(sp.From, sp.To, e);
                float scale = Mathf.LerpUnclamped(sp.FromScale, sp.ToScale, e);
                float opacity = k < op.z ? Mathf.Lerp(op.x, op.y, k / op.z) : Mathf.Lerp(op.y, 0f, (k - op.z) / (1f - op.z));
                m_SpriteA[sprites] = new Vector4(at.x, at.y, sp.Radius.x * scale, sp.Radius.y * scale);
                m_SpriteB[sprites] = new Vector4(sp.Rotation, sp.Wisp ? s.wispSoftness : 0.001f, opacity * sphere, sp.Wisp ? 1f : 0f);
                m_SpriteC[sprites] = sp.Color;
                m_SpriteD[sprites] = sp.Wisp ? s.wispGradient : s.inkGradient;
                m_SpriteE[sprites] = new Vector4(s.wispWobble, sp.Seed, now - sp.Start, 0f);
                sprites++;
            }

            // The drop: falling, or rising away when ignored.
            Vector4 dropA = Vector4.zero, dropB = Vector4.zero;
            UnityEngine.Color dropC = s.pendingColor;
            Vector2 hang = s.dropHang + new Vector2(m_DropOffsetX, 0f);
            float fall = (now - m_FallStart) / s.fallSeconds;
            float rise = (now - m_IgnoreStart) / s.ignoreSeconds;
            if (fall >= 0f && fall < 1f)
            {
                float y = hang.y - s.fallDistance * OrbSplashSettings.Ease(s.fallEase, fall);
                Vector2 scale;
                float opacity;
                if (fall < s.stretchAt)
                {
                    scale = Vector2.Lerp(Vector2.one, s.stretchScale, OrbSplashSettings.Ease(s.fallEase, fall / s.stretchAt));
                    opacity = 1f;
                }
                else
                {
                    float k = OrbSplashSettings.Ease(s.fallEase, (fall - s.stretchAt) / (1f - s.stretchAt));
                    scale = Vector2.Lerp(s.stretchScale, s.impactScale, k);
                    opacity = 1f - k;
                }
                dropA = new Vector4(hang.x, y, s.dropSize.x * 0.5f * scale.x, s.dropSize.y * 0.5f * scale.y);
                dropB = new Vector4(s.dropSoftness, opacity, s.dropPinch, 0f);
                dropC = UnityEngine.Color.Lerp(s.pendingColor, m_FallColor, Mathf.Clamp01((now - m_FallStart) / s.colorCrossfade));
            }
            else if (rise >= 0f && rise < 1f)
            {
                float e = OrbSplashSettings.Ease(s.ignoreEase, rise);
                float scale = Mathf.Lerp(1f, s.ignoreScale, e);
                dropA = new Vector4(hang.x, hang.y + s.ignoreRise * e, s.dropSize.x * 0.5f * scale, s.dropSize.y * 0.5f * scale);
                dropB = new Vector4(Mathf.Lerp(s.dropSoftness, s.ignoreSoftness, e), 1f - e, s.dropPinch, 0f);
            }

            m_Block.Clear();
            m_Block.SetFloat(k_Diameter, diameter);
            m_Block.SetVector(k_QuadSize, quadSize);
            m_Block.SetVector(k_QuadOffset, quadCenter);
            m_Block.SetFloat(k_ClipRadius, glass * 0.985f);
            m_Block.SetFloat(k_ClipHalfLength, half);
            m_Block.SetVectorArray(k_BlobA, m_BlobA);
            m_Block.SetVectorArray(k_BlobB, m_BlobB);
            m_Block.SetVectorArray(k_BlobC, m_BlobC);
            m_Block.SetFloat(k_BlobCount, blobs);
            m_Block.SetVectorArray(k_SpriteA, m_SpriteA);
            m_Block.SetVectorArray(k_SpriteB, m_SpriteB);
            m_Block.SetVectorArray(k_SpriteC, m_SpriteC);
            m_Block.SetVectorArray(k_SpriteD, m_SpriteD);
            m_Block.SetVectorArray(k_SpriteE, m_SpriteE);
            m_Block.SetFloat(k_SpriteCount, sprites);
            m_Block.SetVector(k_DropA, dropA);
            m_Block.SetVector(k_DropB, dropB);
            m_Block.SetVector(k_DropC, dropC);

            // The glow takes the newest topic's color (the one being worked on, most likely).
            var glowColor = m_Order.Count > 0 ? m_Order[m_Order.Count - 1].Color : s.glowColor;
            float pulse01 = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * now / Mathf.Max(0.1f, s.glowPulseSeconds));
            float glow = m_Glow * s.glowStrength * Mathf.Lerp(0.55f, 1f, pulse01);
            m_Block.SetVector(k_Glow, new Vector4(glowColor.r, glowColor.g, glowColor.b, glow));
            currentGlowColor = glowColor;
            currentGlow = glow;
            m_Block.SetFloat(k_GlowWidth, s.glowWidth * diameter);
            m_Disc.SetPropertyBlock(m_Block);
            m_Disc.enabled = blobs > 0 || sprites > 0 || dropB.y > 0.001f || glow > 0.001f;
        }

        // ---------- bead ----------

        // The pearl bead while you speak and while the topic agent sorts; the falling or rising drop replaces it.
        private void UpdateBead(float now, float dt, float diameter)
        {
            if (m_Bead == null)
                return;
            var s = m_Settings;
            bool dropping = (now - m_FallStart) < s.fallSeconds || (now - m_IgnoreStart) < s.ignoreSeconds;
            float size = s.dropSize.x * diameter;
            Vector2 hang = (s.dropHang + new Vector2(m_DropOffsetX, 0f)) * diameter;
            Vector3 pos = new Vector3(hang.x, hang.y, 0f);
            float target;
            if (dropping)
            {
                target = 0f;
                m_BeadAlpha = 0f;   // the drop takes its place at once
            }
            else if (m_Logic.isSorting && !m_Logic.isHearing)
            {
                // Waits, bobbing gently.
                pos.y += 0.25f * size * (0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * now));
                target = 1f;
            }
            else
            {
                // Swells with your voice.
                size *= 1f + m_Logic.voiceLevel * m_VoiceSwell;
                target = m_Logic.isHearing ? 1f : 0f;
            }
            m_BeadAlpha += (target - m_BeadAlpha) * (1f - Mathf.Exp(-dt / 0.08f));
            float alpha = m_BeadAlpha * (1f - Mathf.SmoothStep(0f, 1f, Open / 0.3f));   // steps aside on the pill

            m_Bead.transform.localPosition = pos;
            // Quivers with your voice: a quick squash and stretch on top of the swell.
            float quiver = m_Logic.isHearing ? m_Logic.voiceLevel * 0.1f * Mathf.Sin(now * 31f) : 0f;
            m_Bead.transform.localScale = new Vector3(1f + quiver, 1f - quiver, 1f + quiver) * size;
            m_Bead.enabled = alpha > 0.005f;
            if (!m_Bead.enabled)
                return;
            var tint = m_BeadBase;
            tint.a = m_BeadBase.a * alpha;
            m_Block.Clear();
            m_Block.SetColor(k_BaseColor, tint);
            m_Bead.SetPropertyBlock(m_Block);
        }

        private Renderer MakeRenderer(string objectName, Mesh mesh, Material material)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(m_Root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return r;
        }
    }

    /// <summary>
    /// Every number of the agent orb's "drop splashes into the orb" effect (<see cref="OrbTopicsFeedback"/>), matching
    /// the web animation. Sizes and positions are fractions of the orb's diameter D, relative to its center, +y up;
    /// times are in seconds; easing curves are CSS cubic-bezier control points (x1, y1, x2, y2).
    /// </summary>
    [Serializable]
    public class OrbSplashSettings
    {
        /// <summary>One wisp of the splash.</summary>
        [Serializable]
        public struct Wisp
        {
            [SerializeField]
            [Tooltip("Width (D). Its height is Wisp Aspect × width.")]
            private float m_Width;

            [SerializeField]
            [Tooltip("Where it drifts to, relative to the impact point (D).")]
            private Vector2 m_EndOffset;

            [SerializeField]
            [Tooltip("Rotation (degrees).")]
            private float m_Rotation;

            /// <summary>Width (D). Its height is Wisp Aspect × width.</summary>
            public float width
            {
                get => m_Width;
                set => m_Width = value;
            }

            /// <summary>Where it drifts to, relative to the impact point (D).</summary>
            public Vector2 endOffset
            {
                get => m_EndOffset;
                set => m_EndOffset = value;
            }

            /// <summary>How far the wisp is turned (degrees).</summary>
            public float rotation
            {
                get => m_Rotation;
                set => m_Rotation = value;
            }

            /// <summary>Makes a wisp.</summary>
            /// <param name="width">Width (D).</param>
            /// <param name="dx">How far it drifts sideways from the impact point (D).</param>
            /// <param name="dy">How far it drifts up from the impact point (D).</param>
            /// <param name="rotation">Rotation (degrees).</param>
            public Wisp(float width, float dx, float dy, float rotation)
            {
                m_Width = width;
                m_EndOffset = new Vector2(dx, dy);
                m_Rotation = rotation;
            }
        }

        [Header("Resting colors (blobs)")]
        [SerializeField]
        [Tooltip("Edge softness σ of a resting color (D).")]
        private float m_BlobSoftness = 0.08f;

        [SerializeField]
        [Tooltip("Opacity of a resting color.")]
        private float m_BlobOpacity = 0.88f;

        [SerializeField]
        [Tooltip("Slots, newest first: center x, y and diameter (D).")]
        private Vector3[] m_Slots =
        {
            new Vector3(0f, 0.18f, 0.60f), new Vector3(-0.18f, -0.11f, 0.52f), new Vector3(0.18f, -0.11f, 0.52f),
            new Vector3(0f, -0.29f, 0.43f), new Vector3(-0.25f, 0.13f, 0.40f), new Vector3(0.25f, 0.13f, 0.40f),
        };

        [SerializeField]
        [Tooltip("Gentle drift of the resting colors (D); not in the web version. 0 = still.")]
        private float m_IdleDrift = 0.02f;

        [SerializeField]
        [Tooltip("Speed of the drift (radians per second).")]
        private float m_IdleSpeed = 0.5f;

        [SerializeField]
        [Tooltip("Seconds a color pushed out of view (a 7th topic) takes to fade.")]
        private float m_LeaveSeconds = 0.3f;

        [Header("Model speaking")]
        [SerializeField]
        [Tooltip("How much the colors swell at the model's full voice (0.2 = 20% larger).")]
        private float m_ModelSwell = 0.2f;

        [SerializeField]
        [Tooltip("How much faster the colors drift at the model's full voice (2 = three times as fast).")]
        private float m_ModelDriftBoost = 2.5f;

        [SerializeField]
        [Tooltip("How far the colors sway around the orb's center at the model's full voice (degrees).")]
        private float m_ModelSway = 14f;

        [SerializeField]
        [Tooltip("How far the colors drift while the model speaks (D), in place of the idle drift.")]
        private float m_ModelDrift = 0.045f;

        [SerializeField]
        [Tooltip("Opacity of the grey mist that pulses with the model's voice while the orb has no colors yet.")]
        private float m_MistOpacity = 0.55f;

        [SerializeField]
        [Tooltip("Diameter of the grey mist that shows while the orb has no colors yet (D).")]
        private float m_MistDiameter = 0.6f;

        [Header("Backend at work")]
        [SerializeField]
        [Tooltip("Strength of the glow around the orb while the backend works on a handed-off task.")]
        private float m_GlowStrength = 0.22f;

        [SerializeField]
        [Tooltip("How far the glow reaches past the glass (D).")]
        private float m_GlowWidth = 0.055f;

        [SerializeField]
        [Tooltip("Seconds per pulse of the glow.")]
        private float m_GlowPulseSeconds = 1.6f;

        [SerializeField]
        [Tooltip("Color of the glow before there is a topic (it takes the newest topic's color otherwise).")]
        private Color m_GlowColor = new Color(0.9f, 0.9f, 1f, 1f);

        [Header("Drop")]
        [SerializeField]
        [Tooltip("Width and height of the teardrop (D).")]
        private Vector2 m_DropSize = new Vector2(0.095f, 0.116f);

        [SerializeField]
        [Tooltip("Edge softness σ of the drop (D).")]
        private float m_DropSoftness = 0.006f;

        [SerializeField]
        [Tooltip("How much narrower the drop's lower half is, 0 to 1 (rounder at the top).")]
        private float m_DropPinch = 0.15f;

        [SerializeField]
        [Tooltip("Where the drop hangs, x and y of its center (D).")]
        private Vector2 m_DropHang = new Vector2(0f, 0.89f);

        [SerializeField]
        [Tooltip("Color of the drop before its topic is known.")]
        private Color m_PendingColor = new Color(0.631f, 0.631f, 0.667f, 1f);   // #A1A1AA

        [SerializeField]
        [Tooltip("How far the drop falls (D).")]
        private float m_FallDistance = 0.5f;

        [SerializeField]
        [Tooltip("Seconds the fall takes.")]
        private float m_FallSeconds = 0.5f;

        [SerializeField]
        [Tooltip("Easing of the drop's fall (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_FallEase = new Vector4(0.42f, 0f, 1f, 1f);

        [SerializeField]
        [Tooltip("Seconds the drop takes to turn from grey to its color.")]
        private float m_ColorCrossfade = 0.35f;

        [SerializeField]
        [Tooltip("Share of the fall at which the drop is stretched the most, still fully visible.")]
        private float m_StretchAt = 0.75f;

        [SerializeField]
        [Tooltip("The drop's width and height when it is stretched the most, as a scale.")]
        private Vector2 m_StretchScale = new Vector2(0.9f, 1.2f);

        [SerializeField]
        [Tooltip("The drop's scale at the end of the fall, when it has faded out.")]
        private Vector2 m_ImpactScale = new Vector2(1.4f, 0.5f);

        [Header("Impact")]
        [SerializeField]
        [Tooltip("Seconds after the fall starts when the drop hits.")]
        private float m_ImpactTime = 0.43f;

        [SerializeField]
        [Tooltip("Where the drop hits (D): the top inside edge of the orb.")]
        private Vector2 m_ImpactPoint = new Vector2(0f, 0.42f);

        [SerializeField]
        [Tooltip("Seconds after the impact when the splash is cleared.")]
        private float m_SpriteLifetime = 1.4f - 0.43f;

        [Header("Ink wash")]
        [SerializeField]
        [Tooltip("Center of the ink wash (D).")]
        private Vector2 m_InkCenter = new Vector2(0f, 0.44f);

        [SerializeField]
        [Tooltip("Diameter the ink wash grows to (D).")]
        private float m_InkDiameter = 1.6f;

        [SerializeField]
        [Tooltip("Seconds the ink wash grows for.")]
        private float m_InkSeconds = 1.1f;

        [SerializeField]
        [Tooltip("Easing of the ink wash's growth (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_InkEase = new Vector4(0.15f, 0.7f, 0.3f, 1f);

        [SerializeField]
        [Tooltip("The ink wash's gradient: alpha at the center, alpha at the middle stop, middle stop, transparent stop.")]
        private Vector4 m_InkGradient = new Vector4(0.7f, 0.25f, 0.35f, 0.62f);

        [SerializeField]
        [Tooltip("The ink wash's opacity: at the start, at the middle, the middle's share of the time (0 at the end).")]
        private Vector3 m_InkOpacity = new Vector3(0.9f, 0.55f, 0.6f);

        [Header("Wisps")]
        [SerializeField]
        [Tooltip("The wisps: width, end offset and rotation.")]
        private Wisp[] m_Wisps =
        {
            new Wisp(0.70f, -0.21f, -0.17f, -18f), new Wisp(0.64f, 0.17f, -0.18f, 22f),
            new Wisp(0.90f, 0f, -0.37f, 0f), new Wisp(0.46f, -0.03f, -0.07f, 40f),
        };

        [SerializeField]
        [Tooltip("Height of a wisp as a share of its width.")]
        private float m_WispAspect = 0.7f;

        [SerializeField]
        [Tooltip("Edge softness σ of a wisp (D).")]
        private float m_WispSoftness = 0.05f;

        [SerializeField]
        [Tooltip("Scale a wisp starts at.")]
        private float m_WispStartScale = 0.15f;

        [SerializeField]
        [Tooltip("Seconds a wisp lasts.")]
        private float m_WispSeconds = 1.25f;

        [SerializeField]
        [Tooltip("Easing of a wisp's growth and drift (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_WispEase = new Vector4(0.2f, 0.75f, 0.25f, 1f);

        [SerializeField]
        [Tooltip("A wisp's gradient: alpha at the center, alpha at the middle stop, middle stop, transparent stop.")]
        private Vector4 m_WispGradient = new Vector4(1f, 0.55f, 0.45f, 0.72f);

        [SerializeField]
        [Tooltip("A wisp's opacity: at the start, at the middle, the middle's share of the time (0 at the end).")]
        private Vector3 m_WispOpacity = new Vector3(0.95f, 0.85f, 0.35f);

        [SerializeField]
        [Tooltip("How much a wisp's outline wobbles, as a share of its radius.")]
        private float m_WispWobble = 0.12f;

        [SerializeField]
        [Tooltip("Random change of each wisp's end offset, per splash (D).")]
        private float m_RandomOffset = 0.05f;

        [SerializeField]
        [Tooltip("Random change of each wisp's rotation, per splash (degrees).")]
        private float m_RandomRotation = 7f;

        [SerializeField]
        [Tooltip("Random delay of each wisp's start, per splash (seconds).")]
        private float m_RandomDelay = 0.08f;

        [Header("New color")]
        [SerializeField]
        [Tooltip("Where a new color appears (D).")]
        private Vector2 m_NewStart = new Vector2(0f, 0.45f);

        [SerializeField]
        [Tooltip("Diameter a new color appears at (D).")]
        private float m_NewStartDiameter = 0.04f;

        [SerializeField]
        [Tooltip("Edge softness σ a new color appears with (D).")]
        private float m_NewStartSoftness = 0.03f;

        [SerializeField]
        [Tooltip("Seconds a new color's edge takes to ease to the resting colors' softness.")]
        private float m_NewSoftnessSeconds = 0.7f;

        [SerializeField]
        [Tooltip("Seconds colors take to glide to new slots (and a new color to grow).")]
        private float m_MoveSeconds = 1.1f;

        [SerializeField]
        [Tooltip("Easing of the glide to new slots, with an overshoot (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_MoveEase = new Vector4(0.22f, 1.3f, 0.36f, 1f);

        [SerializeField]
        [Tooltip("Scale the other colors shrink to when a new color arrives.")]
        private float m_OthersShrink = 0.82f;

        [SerializeField]
        [Tooltip("Seconds the other colors take to spring back after a new color arrives.")]
        private float m_OthersSeconds = 0.45f;

        [SerializeField]
        [Tooltip("Easing of the other colors' spring back (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_OthersEase = new Vector4(0.3f, 1.6f, 0.5f, 1f);

        [Header("Merge")]
        [SerializeField]
        [Tooltip("Scale a color jumps to when a prompt joins its topic.")]
        private float m_MergeScale = 1.28f;

        [SerializeField]
        [Tooltip("Edge softness σ a color sharpens to when a prompt joins its topic (D).")]
        private float m_MergeSoftness = 0.04f;

        [SerializeField]
        [Tooltip("Seconds a joined color takes to ease back.")]
        private float m_MergeSeconds = 0.75f;

        [SerializeField]
        [Tooltip("Easing of a joined color's return (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_MergeEase = new Vector4(0.25f, 0.1f, 0.25f, 1f);

        [Header("Ignored")]
        [SerializeField]
        [Tooltip("How far the drop of an ignored prompt rises (D).")]
        private float m_IgnoreRise = 0.14f;

        [SerializeField]
        [Tooltip("Scale an ignored prompt's drop grows to.")]
        private float m_IgnoreScale = 2.4f;

        [SerializeField]
        [Tooltip("Edge softness σ an ignored prompt's drop blurs out to (D).")]
        private float m_IgnoreSoftness = 0.12f;

        [SerializeField]
        [Tooltip("Seconds an ignored prompt's drop takes to fade.")]
        private float m_IgnoreSeconds = 0.8f;

        [SerializeField]
        [Tooltip("Easing of an ignored prompt's drop as it rises and fades (cubic bezier: x1, y1, x2, y2).")]
        private Vector4 m_IgnoreEase = new Vector4(0.25f, 0.1f, 0.25f, 1f);

        /// <summary>Edge softness σ of a resting color (D).</summary>
        public float blobSoftness
        {
            get => m_BlobSoftness;
            set => m_BlobSoftness = value;
        }

        /// <summary>Opacity of a resting color.</summary>
        public float blobOpacity
        {
            get => m_BlobOpacity;
            set => m_BlobOpacity = value;
        }

        /// <summary>Slots, newest first: center x, y and diameter (D).</summary>
        public Vector3[] slots
        {
            get => m_Slots;
            set => m_Slots = value;
        }

        /// <summary>Gentle drift of the resting colors (D); not in the web version. 0 = still.</summary>
        public float idleDrift
        {
            get => m_IdleDrift;
            set => m_IdleDrift = value;
        }

        /// <summary>Speed of the drift (radians per second).</summary>
        public float idleSpeed
        {
            get => m_IdleSpeed;
            set => m_IdleSpeed = value;
        }

        /// <summary>Seconds a color pushed out of view (a 7th topic) takes to fade.</summary>
        public float leaveSeconds
        {
            get => m_LeaveSeconds;
            set => m_LeaveSeconds = value;
        }

        /// <summary>How much the colors swell at the model's full voice (0.2 = 20% larger).</summary>
        public float modelSwell
        {
            get => m_ModelSwell;
            set => m_ModelSwell = value;
        }

        /// <summary>How much faster the colors drift at the model's full voice (2 = three times as fast).</summary>
        public float modelDriftBoost
        {
            get => m_ModelDriftBoost;
            set => m_ModelDriftBoost = value;
        }

        /// <summary>How far the colors sway around the orb's center at the model's full voice (degrees).</summary>
        public float modelSway
        {
            get => m_ModelSway;
            set => m_ModelSway = value;
        }

        /// <summary>How far the colors drift while the model speaks (D), in place of the idle drift.</summary>
        public float modelDrift
        {
            get => m_ModelDrift;
            set => m_ModelDrift = value;
        }

        /// <summary>
        /// Opacity of the grey mist that pulses with the model's voice while the orb has no colors yet.
        /// </summary>
        public float mistOpacity
        {
            get => m_MistOpacity;
            set => m_MistOpacity = value;
        }

        /// <summary>Diameter of the grey mist that shows while the orb has no colors yet (D).</summary>
        public float mistDiameter
        {
            get => m_MistDiameter;
            set => m_MistDiameter = value;
        }

        /// <summary>Strength of the glow around the orb while the backend works on a handed-off task.</summary>
        public float glowStrength
        {
            get => m_GlowStrength;
            set => m_GlowStrength = value;
        }

        /// <summary>How far the glow reaches past the glass (D).</summary>
        public float glowWidth
        {
            get => m_GlowWidth;
            set => m_GlowWidth = value;
        }

        /// <summary>Seconds per pulse of the glow.</summary>
        public float glowPulseSeconds
        {
            get => m_GlowPulseSeconds;
            set => m_GlowPulseSeconds = value;
        }

        /// <summary>Color of the glow before there is a topic (it takes the newest topic's color otherwise).</summary>
        public Color glowColor
        {
            get => m_GlowColor;
            set => m_GlowColor = value;
        }

        /// <summary>Width and height of the teardrop (D).</summary>
        public Vector2 dropSize
        {
            get => m_DropSize;
            set => m_DropSize = value;
        }

        /// <summary>Edge softness σ of the drop (D).</summary>
        public float dropSoftness
        {
            get => m_DropSoftness;
            set => m_DropSoftness = value;
        }

        /// <summary>How much narrower the drop's lower half is, 0 to 1 (rounder at the top).</summary>
        public float dropPinch
        {
            get => m_DropPinch;
            set => m_DropPinch = value;
        }

        /// <summary>Where the drop hangs, x and y of its center (D).</summary>
        public Vector2 dropHang
        {
            get => m_DropHang;
            set => m_DropHang = value;
        }

        /// <summary>Color of the drop before its topic is known.</summary>
        public Color pendingColor
        {
            get => m_PendingColor;
            set => m_PendingColor = value;
        }

        /// <summary>How far the drop falls (D).</summary>
        public float fallDistance
        {
            get => m_FallDistance;
            set => m_FallDistance = value;
        }

        /// <summary>Seconds the fall takes.</summary>
        public float fallSeconds
        {
            get => m_FallSeconds;
            set => m_FallSeconds = value;
        }

        /// <summary>Easing of the drop's fall (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 fallEase
        {
            get => m_FallEase;
            set => m_FallEase = value;
        }

        /// <summary>Seconds the drop takes to turn from grey to its color.</summary>
        public float colorCrossfade
        {
            get => m_ColorCrossfade;
            set => m_ColorCrossfade = value;
        }

        /// <summary>Share of the fall at which the drop is stretched the most, still fully visible.</summary>
        public float stretchAt
        {
            get => m_StretchAt;
            set => m_StretchAt = value;
        }

        /// <summary>The drop's width and height when it is stretched the most, as a scale.</summary>
        public Vector2 stretchScale
        {
            get => m_StretchScale;
            set => m_StretchScale = value;
        }

        /// <summary>The drop's scale at the end of the fall, when it has faded out.</summary>
        public Vector2 impactScale
        {
            get => m_ImpactScale;
            set => m_ImpactScale = value;
        }

        /// <summary>Seconds after the fall starts when the drop hits.</summary>
        public float impactTime
        {
            get => m_ImpactTime;
            set => m_ImpactTime = value;
        }

        /// <summary>Where the drop hits (D): the top inside edge of the orb.</summary>
        public Vector2 impactPoint
        {
            get => m_ImpactPoint;
            set => m_ImpactPoint = value;
        }

        /// <summary>Seconds after the impact when the splash is cleared.</summary>
        public float spriteLifetime
        {
            get => m_SpriteLifetime;
            set => m_SpriteLifetime = value;
        }

        /// <summary>Center of the ink wash (D).</summary>
        public Vector2 inkCenter
        {
            get => m_InkCenter;
            set => m_InkCenter = value;
        }

        /// <summary>Diameter the ink wash grows to (D).</summary>
        public float inkDiameter
        {
            get => m_InkDiameter;
            set => m_InkDiameter = value;
        }

        /// <summary>Seconds the ink wash grows for.</summary>
        public float inkSeconds
        {
            get => m_InkSeconds;
            set => m_InkSeconds = value;
        }

        /// <summary>Easing of the ink wash's growth (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 inkEase
        {
            get => m_InkEase;
            set => m_InkEase = value;
        }

        /// <summary>
        /// The ink wash's gradient: alpha at the center, alpha at the middle stop, middle stop, transparent stop.
        /// </summary>
        public Vector4 inkGradient
        {
            get => m_InkGradient;
            set => m_InkGradient = value;
        }

        /// <summary>
        /// The ink wash's opacity: at the start, at the middle, the middle's share of the time (0 at the end).
        /// </summary>
        public Vector3 inkOpacity
        {
            get => m_InkOpacity;
            set => m_InkOpacity = value;
        }

        /// <summary>The wisps: width, end offset and rotation.</summary>
        public Wisp[] wisps
        {
            get => m_Wisps;
            set => m_Wisps = value;
        }

        /// <summary>Height of a wisp as a share of its width.</summary>
        public float wispAspect
        {
            get => m_WispAspect;
            set => m_WispAspect = value;
        }

        /// <summary>Edge softness σ of a wisp (D).</summary>
        public float wispSoftness
        {
            get => m_WispSoftness;
            set => m_WispSoftness = value;
        }

        /// <summary>Scale a wisp starts at.</summary>
        public float wispStartScale
        {
            get => m_WispStartScale;
            set => m_WispStartScale = value;
        }

        /// <summary>Seconds a wisp lasts.</summary>
        public float wispSeconds
        {
            get => m_WispSeconds;
            set => m_WispSeconds = value;
        }

        /// <summary>Easing of a wisp's growth and drift (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 wispEase
        {
            get => m_WispEase;
            set => m_WispEase = value;
        }

        /// <summary>
        /// A wisp's gradient: alpha at the center, alpha at the middle stop, middle stop, transparent stop.
        /// </summary>
        public Vector4 wispGradient
        {
            get => m_WispGradient;
            set => m_WispGradient = value;
        }

        /// <summary>
        /// A wisp's opacity: at the start, at the middle, the middle's share of the time (0 at the end).
        /// </summary>
        public Vector3 wispOpacity
        {
            get => m_WispOpacity;
            set => m_WispOpacity = value;
        }

        /// <summary>How much a wisp's outline wobbles, as a share of its radius.</summary>
        public float wispWobble
        {
            get => m_WispWobble;
            set => m_WispWobble = value;
        }

        /// <summary>Random change of each wisp's end offset, per splash (D).</summary>
        public float randomOffset
        {
            get => m_RandomOffset;
            set => m_RandomOffset = value;
        }

        /// <summary>Random change of each wisp's rotation, per splash (degrees).</summary>
        public float randomRotation
        {
            get => m_RandomRotation;
            set => m_RandomRotation = value;
        }

        /// <summary>Random delay of each wisp's start, per splash (seconds).</summary>
        public float randomDelay
        {
            get => m_RandomDelay;
            set => m_RandomDelay = value;
        }

        /// <summary>Where a new color appears (D).</summary>
        public Vector2 newStart
        {
            get => m_NewStart;
            set => m_NewStart = value;
        }

        /// <summary>Diameter a new color appears at (D).</summary>
        public float newStartDiameter
        {
            get => m_NewStartDiameter;
            set => m_NewStartDiameter = value;
        }

        /// <summary>Edge softness σ a new color appears with (D).</summary>
        public float newStartSoftness
        {
            get => m_NewStartSoftness;
            set => m_NewStartSoftness = value;
        }

        /// <summary>Seconds a new color's edge takes to ease to the resting colors' softness.</summary>
        public float newSoftnessSeconds
        {
            get => m_NewSoftnessSeconds;
            set => m_NewSoftnessSeconds = value;
        }

        /// <summary>Seconds colors take to glide to new slots (and a new color to grow).</summary>
        public float moveSeconds
        {
            get => m_MoveSeconds;
            set => m_MoveSeconds = value;
        }

        /// <summary>Easing of the glide to new slots, with an overshoot (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 moveEase
        {
            get => m_MoveEase;
            set => m_MoveEase = value;
        }

        /// <summary>Scale the other colors shrink to when a new color arrives.</summary>
        public float othersShrink
        {
            get => m_OthersShrink;
            set => m_OthersShrink = value;
        }

        /// <summary>Seconds the other colors take to spring back after a new color arrives.</summary>
        public float othersSeconds
        {
            get => m_OthersSeconds;
            set => m_OthersSeconds = value;
        }

        /// <summary>Easing of the other colors' spring back (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 othersEase
        {
            get => m_OthersEase;
            set => m_OthersEase = value;
        }

        /// <summary>Scale a color jumps to when a prompt joins its topic.</summary>
        public float mergeScale
        {
            get => m_MergeScale;
            set => m_MergeScale = value;
        }

        /// <summary>Edge softness σ a color sharpens to when a prompt joins its topic (D).</summary>
        public float mergeSoftness
        {
            get => m_MergeSoftness;
            set => m_MergeSoftness = value;
        }

        /// <summary>Seconds a joined color takes to ease back.</summary>
        public float mergeSeconds
        {
            get => m_MergeSeconds;
            set => m_MergeSeconds = value;
        }

        /// <summary>Easing of a joined color's return (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 mergeEase
        {
            get => m_MergeEase;
            set => m_MergeEase = value;
        }

        /// <summary>How far the drop of an ignored prompt rises (D).</summary>
        public float ignoreRise
        {
            get => m_IgnoreRise;
            set => m_IgnoreRise = value;
        }

        /// <summary>Scale an ignored prompt's drop grows to.</summary>
        public float ignoreScale
        {
            get => m_IgnoreScale;
            set => m_IgnoreScale = value;
        }

        /// <summary>Edge softness σ an ignored prompt's drop blurs out to (D).</summary>
        public float ignoreSoftness
        {
            get => m_IgnoreSoftness;
            set => m_IgnoreSoftness = value;
        }

        /// <summary>Seconds an ignored prompt's drop takes to fade.</summary>
        public float ignoreSeconds
        {
            get => m_IgnoreSeconds;
            set => m_IgnoreSeconds = value;
        }

        /// <summary>Easing of an ignored prompt's drop as it rises and fades (cubic bezier: x1, y1, x2, y2).</summary>
        public Vector4 ignoreEase
        {
            get => m_IgnoreEase;
            set => m_IgnoreEase = value;
        }

        /// <summary>A CSS cubic-bezier easing: the curve's y where its x is <paramref name="x"/> (0 to 1).</summary>
        /// <param name="curve">The curve's two control points: x1, y1, x2, y2.</param>
        /// <param name="x">How far along the curve, 0 to 1.</param>
        /// <returns>The eased value; 0 at the start and 1 at the end.</returns>
        public static float Ease(Vector4 curve, float x)
        {
            if (x <= 0f)
                return 0f;
            if (x >= 1f)
                return 1f;
            // Solve x(t) = x for t (Newton, then bisection as a fallback), then return y(t).
            float t = x;
            for (int i = 0; i < 8; i++)
            {
                float error = Bezier(curve.x, curve.z, t) - x;
                if (Mathf.Abs(error) < 1e-5f)
                    return Bezier(curve.y, curve.w, t);
                float slope = BezierSlope(curve.x, curve.z, t);
                if (Mathf.Abs(slope) < 1e-6f)
                    break;
                t -= error / slope;
            }
            float lo = 0f, hi = 1f;
            t = x;
            for (int i = 0; i < 30; i++)
            {
                float value = Bezier(curve.x, curve.z, t);
                if (Mathf.Abs(value - x) < 1e-5f)
                    break;
                if (value < x) lo = t; else hi = t;
                t = (lo + hi) * 0.5f;
            }
            return Bezier(curve.y, curve.w, t);
        }

        private static float Bezier(float p1, float p2, float t)
        {
            float u = 1f - t;
            return 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t;
        }

        private static float BezierSlope(float p1, float p2, float t)
        {
            float u = 1f - t;
            return 3f * u * u * p1 + 6f * u * t * (p2 - p1) + 3f * t * t * (1f - p2);
        }
    }

    /// <summary>
    /// Remembers which objects each topic changed, and shows them when you point at the topic on the open pill: while a
    /// controller ray or hand hovers a topic's blob (<see cref="OrbTopicsFeedback"/>), the blob swells a little and the
    /// shadow of every object that topic's requests changed (color, size, place, through
    /// <see cref="SceneObjectSelector"/>'s tools) takes on the topic's color, fading in and out softly
    /// (<see cref="ObjectShadows"/> reads it with <see cref="TryGetTint"/>). An object belongs to every topic that
    /// changed it. The orb's own shadow never changes.
    /// </summary>
    [Serializable]
    public class TopicObjectLinks : AgentPart
    {
        [NonSerialized] private OrbTopicsLogic m_Topics;

        [NonSerialized] private OrbTopicsFeedback m_TopicsFeedback;

        [NonSerialized] private OrbControlsFeedback m_Shape;

        [SerializeField]
        [Tooltip("Interactable that covers the orb and the pill. Empty = the orb's (OrbControlsInput).")]
        private XRBaseInteractable m_Interactable;

        [NonSerialized] private SceneObjectSelector m_Selector;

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
        [NonSerialized] private OrbObjectHighlighter m_Highlighter;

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

        /// <summary>Interactable that covers the orb and the pill. Empty = the orb's (OrbControlsInput).</summary>
        public XRBaseInteractable interactable
        {
            get => m_Interactable;
            set => m_Interactable = value;
        }

        /// <summary>How open the pill must be (0 to 1) before its topics can be pointed at.</summary>
        public float minOpen
        {
            get => m_MinOpen;
            set => m_MinOpen = value;
        }

        /// <summary>
        /// Material with the CART/Aura shader (Aura): the outline around the topic's objects, in the usual highlight
        /// color (OrbObjectHighlighter's). Empty = no outline.
        /// </summary>
        public Material auraMaterial
        {
            get => m_AuraMaterial;
            set => m_AuraMaterial = value;
        }

        /// <summary>How much larger than the object the outline is (1.1 = 10%).</summary>
        public float auraScale
        {
            get => m_AuraScale;
            set => m_AuraScale = value;
        }

        /// <summary>Strength of the outline, 0 to 1.</summary>
        public float auraStrength
        {
            get => m_AuraStrength;
            set => m_AuraStrength = value;
        }

        /// <summary>
        /// Log which topic is pointed at and which objects each topic is credited with, to the Console.
        /// </summary>
        public bool debugLog
        {
            get => m_DebugLog;
            set => m_DebugLog = value;
        }

        protected internal override void Awake()
        {
            var topics = (OrbTopics)host;
            m_Topics = topics.logic;
            m_TopicsFeedback = topics.feedback;
            m_Highlighter = topics.highlighter;
            m_Selector = topics.tools != null ? topics.tools.selector : null;
            m_Shape = GetComponent<Orb>().controlsFeedback;
            m_Block = new MaterialPropertyBlock();
        }

        protected internal override void OnDestroy()
        {
            foreach (var aura in m_Auras.Values)
                if (aura != null)
                    Destroy(aura.gameObject);
        }

        protected internal override void OnEnable()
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

        protected internal override void OnDisable()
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
        /// <param name="topicId">The topic's id.</param>
        /// <returns>The objects.</returns>
        public IReadOnlyList<Renderer> ObjectsChangedBy(string topicId) =>
            topicId != null && m_Changed.TryGetValue(topicId, out var list) ? list : (IReadOnlyList<Renderer>)System.Array.Empty<Renderer>();

        /// <summary>
        /// The topic color <paramref name="target"/>'s shadow takes now, and how much (0 = its usual dark, 1 = fully the
        /// topic's color). False when no topic pointed at concerns it.
        /// </summary>
        /// <param name="target">The object whose shadow it is.</param>
        /// <param name="color">The topic's color.</param>
        /// <param name="amount">How much of the color the shadow takes, 0 to 1.</param>
        /// <returns>True if the shadow takes a color now.</returns>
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
                Debug.Log($"[TopicObjectLinks] Topic '{TopicName(topicId)}' changed: {string.Join(", ", list.ConvertAll(r => r != null ? r.name : "?"))}", host);
            m_Waiting.Clear();
        }

        // ---------- pointing at a topic ----------

        protected internal override void LateUpdate()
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
                          $"{ObjectsChangedBy(topicId).Count} object(s) to outline", host);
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
                var input = GetComponent<Orb>().controlsInput;
                m_Interactable = input.interactable != null ? input.interactable : GetComponent<XRBaseInteractable>();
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
            var c = m_Highlighter.workingColor;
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
    [Serializable]
    public class OrbObjectHighlighter : AgentPart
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

        [NonSerialized] private GptLiveSession m_Session;

        [NonSerialized] private CubeColorTool m_Tool;
        [NonSerialized] private SceneObjectSelector m_Selector;

        [NonSerialized] private OrbTopicsFeedback m_Topics;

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
        [NonSerialized] private OrbTopicsLogic m_TopicsLogic;
        [NonSerialized] private ObjectTweener m_Tweener;      // where a scaled or moved object is going: its aura goes there first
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

        /// <summary>Material with the CART/Aura shader (Aura): the soft, flowing aura around the cube.</summary>
        public Material auraMaterial
        {
            get => m_AuraMaterial;
            set => m_AuraMaterial = value;
        }

        /// <summary>Material with the CART/Wind shader (Wind): the strands of wind the color drifts in.</summary>
        public Material windMaterial
        {
            get => m_WindMaterial;
            set => m_WindMaterial = value;
        }

        /// <summary>Words in what you say that mean the next backend work is about the cube.</summary>
        public string[] keywords
        {
            get => m_Keywords;
            set => m_Keywords = value;
        }

        /// <summary>Seconds the aura stays after the backend has finished, when no color was set.</summary>
        public float holdTime
        {
            get => m_HoldTime;
            set => m_HoldTime = value;
        }

        /// <summary>Seconds to wait for a topic color before showing the aura without one.</summary>
        public float topicWait
        {
            get => m_TopicWait;
            set => m_TopicWait = value;
        }

        /// <summary>Width of a strand, in metres.</summary>
        public float strandWidth
        {
            get => m_StrandWidth;
            set => m_StrandWidth = value;
        }

        /// <summary>Length of a strand, as a share of its way.</summary>
        public float strandLength
        {
            get => m_StrandLength;
            set => m_StrandLength = value;
        }

        /// <summary>How far apart the strands fan out midway, in metres.</summary>
        public float gustSpread
        {
            get => m_GustSpread;
            set => m_GustSpread = value;
        }

        /// <summary>How far the strands sway as they go, in metres.</summary>
        public float sway
        {
            get => m_Sway;
            set => m_Sway = value;
        }

        /// <summary>How far the strands curl around the cube, in degrees.</summary>
        public float wrapAngle
        {
            get => m_WrapAngle;
            set => m_WrapAngle = value;
        }

        /// <summary>
        /// Longest a strand gets, in metres, however far the object is: short wisps, never lines across the room.
        /// </summary>
        public float maxStrandLength
        {
            get => m_MaxStrandLength;
            set => m_MaxStrandLength = value;
        }

        /// <summary>Opacity of the strands, 0 to 1.</summary>
        public float strandOpacity
        {
            get => m_StrandOpacity;
            set => m_StrandOpacity = value;
        }

        /// <summary>How much larger than the cube the aura is (1.08 = 8%).</summary>
        public float auraScale
        {
            get => m_AuraScale;
            set => m_AuraScale = value;
        }

        /// <summary>Strength of the aura, 0 to 1.</summary>
        public float auraStrength
        {
            get => m_AuraStrength;
            set => m_AuraStrength = value;
        }

        /// <summary>Softness of the aura's spreading front, as a share of the cube's size.</summary>
        public float spreadSoftness
        {
            get => m_SpreadSoftness;
            set => m_SpreadSoftness = value;
        }

        /// <summary>
        /// Strength of the outline while the agent works, before the new color is known, relative to Aura Strength.
        /// </summary>
        public float workingStrength
        {
            get => m_WorkingStrength;
            set => m_WorkingStrength = value;
        }

        /// <summary>
        /// Seconds the outline takes to grow from its working strength to full strength once the color is chosen.
        /// </summary>
        public float colorShiftTime
        {
            get => m_ColorShiftTime;
            set => m_ColorShiftTime = value;
        }

        /// <summary>
        /// Seconds the object takes to change from its old color to the new one, once the outline is at full strength.
        /// </summary>
        public float colorBlendTime
        {
            get => m_ColorBlendTime;
            set => m_ColorBlendTime = value;
        }

        /// <summary>
        /// Seconds the outline takes to fade away once the color is done (and the topic's color to return to the orb).
        /// </summary>
        public float returnTime
        {
            get => m_ReturnTime;
            set => m_ReturnTime = value;
        }

        /// <summary>
        /// Show strands of wind travelling from the orb to the object. Off = only the outline on the object.
        /// </summary>
        public bool showWind
        {
            get => m_ShowWind;
            set => m_ShowWind = value;
        }

        protected internal override void Awake()
        {
            var topics = (OrbTopics)host;
            m_Session = topics.session;
            m_Topics = topics.feedback;
            m_TopicsLogic = topics.logic;
            if (topics.tools != null)
            {
                m_Tool = topics.tools.colorTool;
                m_Selector = topics.tools.selector;
                m_Tweener = topics.tools.tweener;
            }
            m_Block = new MaterialPropertyBlock();
            m_StrandBlock = new MaterialPropertyBlock();
            if (m_WindMaterial != null)
                for (int i = 0; i < k_MaxStrands; i++)
                    m_Strands[i] = MakeStrand(i);
        }

        protected internal override void OnEnable()
        {
            if (m_Tool != null)
            {
                m_Tool.deferColor = true;
                m_Tool.colorRequested += OnColorRequested;
                m_Selector.objectsChanged += OnObjectsChanged;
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
            m_Session.inputTranscriptDelta += OnUserText;
            m_Session.toolCalled += OnToolCalled;
            m_Session.delegationStarted += OnDelegationStarted;
            m_Session.delegationFinished += OnDelegationFinished;
            m_Session.sessionClosed += OnSessionClosed;
        }

        protected internal override void OnDisable()
        {
            if (m_Tool != null)
            {
                m_Tool.colorRequested -= OnColorRequested;
                m_Selector.objectsChanged -= OnObjectsChanged;
                m_Tool.deferColor = false;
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
                m_Session.inputTranscriptDelta -= OnUserText;
                m_Session.toolCalled -= OnToolCalled;
                m_Session.delegationStarted -= OnDelegationStarted;
                m_Session.delegationFinished -= OnDelegationFinished;
                m_Session.sessionClosed -= OnSessionClosed;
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

        protected internal override void OnDestroy()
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
            if (m_Tool == null || toolName != m_Tool.toolName)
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
            if (m_Tool != null && toolName == m_Tool.toolName)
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
            if (!m_AboutCube || m_Session.activeDelegationCount > 0)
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

        protected internal override void LateUpdate()
        {
            float now = Time.unscaledTime;
            // Stays out while the backend works on the cube, until the cube has its new color.
            if (m_AboutCube && !m_ColorDone && m_Session != null && m_Session.activeDelegationCount > 0)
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
