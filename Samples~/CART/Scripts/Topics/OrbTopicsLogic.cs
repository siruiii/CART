using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace XRC.Projects.CART
{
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
    /// <item>Simulate a prompt (component menu): a made-up voice, no microphone needed.</item>
    /// </list>
    /// </remarks>
    public class OrbTopicsLogic : MonoBehaviour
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

        [SerializeField]
        [Tooltip("The live voice session. Empty = found in the scene. Its transcript is used only while it is connected.")]
        private GptLiveSession m_Session;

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

        /// <summary>The live voice session.</summary>
        public GptLiveSession session
        {
            get => m_Session;
            set => m_Session = value;
        }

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
        public bool isLive => m_Session != null && m_Session.IsConnected;

        /// <summary>The model's voice level, 0 to 1, smoothed.</summary>
        public float modelLevel => m_ModelLevel;

        /// <summary>Whether the model has been speaking in the last moment.</summary>
        public bool isModelSpeaking => Time.unscaledTime - m_LastModelVoiceAt < 0.45f;

        /// <summary>Whether the backend is working on something the model handed off (a delegation).</summary>
        public bool isDelegating => m_Delegating;

        private void Awake()
        {
            if (m_Session == null)
                m_Session = FindAnyObjectByType<GptLiveSession>();
        }

        private void OnEnable()
        {
            if (m_Session == null)
                return;
            m_Session.InputTranscriptDelta += OnInputTranscript;
            m_Session.OutputTranscriptDelta += OnOutputTranscript;
            m_Session.DelegationStarted += OnDelegationStarted;
            m_Session.DelegateTextDelta += OnDelegateText;
            m_Session.DelegationFinished += OnDelegationFinished;
        }

        private void OnDisable()
        {
            if (m_Session != null)
            {
                m_Session.InputTranscriptDelta -= OnInputTranscript;
                m_Session.OutputTranscriptDelta -= OnOutputTranscript;
                m_Session.DelegationStarted -= OnDelegationStarted;
                m_Session.DelegateTextDelta -= OnDelegateText;
                m_Session.DelegationFinished -= OnDelegationFinished;
            }
            StopMicrophone();
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            bool live = isLive;

            // The local microphone is ours only while the session is fully disconnected (it opens the same device).
            bool sessionIdle = m_Session == null || m_Session.Status == GptLiveSession.SessionStatus.Disconnected;
            if (m_Rehearse && sessionIdle && isActiveAndEnabled)
                StartMicrophone();
            else
                StopMicrophone();

            // The model: its voice level, and whether the backend is working on something.
            float modelRaw = live ? m_Session.OutputLevel01 : m_SimulatedModelLevel;
            m_ModelLevel += (modelRaw - m_ModelLevel) * (1f - Mathf.Exp(-dt / (modelRaw > m_ModelLevel ? 0.05f : 0.15f)));
            if (modelRaw > 0.1f)
                m_LastModelVoiceAt = now;
            m_Delegating = (live && m_Session.ActiveDelegationCount > 0) || now < m_SimulatedDelegationUntil;

            // The model's answer is over once it has been quiet for a moment (its transcript has no end marker).
            if (m_AnsweredPrompt != 0 && m_Answer.Length > 0 && now - m_LastAnswerAt > k_AnswerQuiet && !isModelSpeaking)
                FinishAnswer();

            // Your voice. While the model is speaking, the microphone also hears it from the speakers, so it does not
            // count as you speaking.
            bool modelAudible = now - m_LastModelVoiceAt < 0.3f;
            float raw = live ? m_Session.MicLevel01 : Mathf.Max(LocalMicLevel(), m_SimulatedLevel);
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
        [ContextMenu("Simulate a prompt")]
        public void SimulatePrompt()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning("[OrbTopicsLogic] Simulate a prompt works in Play mode.", this);
                return;
            }
            StartCoroutine(SimulateVoice(1.6f));
        }

        /// <summary>The model speaks for a few seconds with a made-up voice, without the live session.</summary>
        [ContextMenu("Simulate model speaking")]
        public void SimulateModelSpeaking()
        {
            if (Application.isPlaying)
                StartCoroutine(SimulateModelVoice(3.5f));
        }

        /// <summary>The backend works on a handed-off task for a few seconds, without the live session.</summary>
        [ContextMenu("Simulate backend work")]
        public void SimulateBackendWork()
        {
            if (Application.isPlaying)
                m_SimulatedDelegationUntil = Time.unscaledTime + 5f;
        }

        /// <summary>Forgets every topic, for a new conversation.</summary>
        [ContextMenu("Clear topics")]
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
                                         $"{request.downloadHandler.text}. Prompts become separate topics.", this);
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
                                         $"{request.downloadHandler.text}. The answer's start is shown instead.", this);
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
}
