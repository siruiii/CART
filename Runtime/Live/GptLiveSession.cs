using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace cart_sw2449
{
    /// <summary>
    /// A part of one of the agent's components, such as the orb's placement or one of the object tools. It is a section
    /// of its component in the Inspector and gets the component's Unity messages from <see cref="AgentPartHost"/>.
    /// </summary>
    [Serializable]
    public abstract class AgentPart
    {
        [NonSerialized] private AgentPartHost m_Host;

        /// <summary>The component this is a part of.</summary>
        protected internal AgentPartHost host
        {
            get => m_Host;
            internal set => m_Host = value;
        }

        /// <summary>The component's GameObject.</summary>
        protected internal GameObject gameObject => m_Host.gameObject;

        /// <summary>The component's transform.</summary>
        protected internal Transform transform => m_Host.transform;

        /// <summary>The name of the component's GameObject.</summary>
        protected internal string name => m_Host.name;

        /// <summary>Whether the component is active and enabled.</summary>
        protected internal bool isActiveAndEnabled => m_Host != null && m_Host.isActiveAndEnabled;

        /// <summary>Called when the component awakes.</summary>
        protected internal virtual void Awake() { }

        /// <summary>Called when the component is enabled.</summary>
        protected internal virtual void OnEnable() { }

        /// <summary>Called before the component's first update.</summary>
        protected internal virtual void Start() { }

        /// <summary>Called every frame.</summary>
        protected internal virtual void Update() { }

        /// <summary>Called every frame, after every Update.</summary>
        protected internal virtual void LateUpdate() { }

        /// <summary>Called when the component is disabled.</summary>
        protected internal virtual void OnDisable() { }

        /// <summary>Called when the component is destroyed.</summary>
        protected internal virtual void OnDestroy() { }

        /// <summary>Called when a value changes in the Inspector.</summary>
        protected internal virtual void OnValidate() { }

        // What a component has at hand, for the parts.
        private protected T GetComponent<T>() => m_Host.GetComponent<T>();

        private protected bool TryGetComponent<T>(out T component) => m_Host.TryGetComponent(out component);

        private protected T[] GetComponentsInChildren<T>(bool includeInactive) =>
            m_Host.GetComponentsInChildren<T>(includeInactive);

        private protected Coroutine StartCoroutine(IEnumerator routine) => m_Host.StartCoroutine(routine);

        private protected static void Destroy(UnityEngine.Object target) => UnityEngine.Object.Destroy(target);

        private protected static T Instantiate<T>(T original, Transform parent, bool worldPositionStays)
            where T : UnityEngine.Object => UnityEngine.Object.Instantiate(original, parent, worldPositionStays);

        private protected static T FindAnyObjectByType<T>() where T : UnityEngine.Object =>
            UnityEngine.Object.FindAnyObjectByType<T>();

        private protected static T[] FindObjectsByType<T>(FindObjectsSortMode sortMode) where T : UnityEngine.Object =>
            UnityEngine.Object.FindObjectsByType<T>(sortMode);
    }

    /// <summary>
    /// Base of the agent's components that are made of parts (<see cref="AgentPart"/>): passes Unity's messages on to
    /// each part, in the order the component lists them. An error in one part does not stop the others.
    /// </summary>
    public abstract class AgentPartHost : MonoBehaviour
    {
        [NonSerialized] private AgentPart[] m_Parts;

        /// <summary>The component's parts, in the order they get Unity's messages.</summary>
        internal AgentPart[] parts
        {
            get
            {
                if (m_Parts == null)
                {
                    m_Parts = ListParts();
                    foreach (var part in m_Parts)
                        part.host = this;
                }
                return m_Parts;
            }
        }

        /// <summary>Lists the component's parts, in the order they get Unity's messages.</summary>
        /// <returns>The parts.</returns>
        protected abstract AgentPart[] ListParts();

        /// <summary>Passes Awake on to the parts.</summary>
        protected virtual void Awake() => Run(part => part.Awake());

        /// <summary>Passes OnEnable on to the parts.</summary>
        protected virtual void OnEnable() => Run(part => part.OnEnable());

        /// <summary>Passes Start on to the parts.</summary>
        protected virtual void Start() => Run(part => part.Start());

        /// <summary>Passes Update on to the parts.</summary>
        protected virtual void Update() => Run(part => part.Update());

        /// <summary>Passes LateUpdate on to the parts.</summary>
        protected virtual void LateUpdate() => Run(part => part.LateUpdate());

        /// <summary>Passes OnDisable on to the parts.</summary>
        protected virtual void OnDisable() => Run(part => part.OnDisable());

        /// <summary>Passes OnDestroy on to the parts.</summary>
        protected virtual void OnDestroy() => Run(part => part.OnDestroy());

        /// <summary>Passes OnValidate on to the parts.</summary>
        protected virtual void OnValidate() => Run(part => part.OnValidate());

        private void Run(Action<AgentPart> message)
        {
            foreach (var part in parts)
            {
                try
                {
                    message(part);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, this);
                }
            }
        }
    }

    /// <summary>
    /// Voice session with OpenAI GPT-Live over WebRTC.
    /// gpt-live-1 listens and speaks; work is delegated to a Responses API model with web search and
    /// function calls, which are served by every offered <see cref="GptLiveTool"/> in the scene.
    /// Local development only: the API key is read from OPENAI_API_KEY or UserSettings/openai_api_key.txt.
    /// </summary>
    public class GptLiveSession : AgentPartHost
    {
        /// <summary>Where the session is in its life.</summary>
        public enum SessionStatus
        {
            /// <summary>No session.</summary>
            Disconnected,

            /// <summary>Being opened.</summary>
            Connecting,

            /// <summary>Open: the model listens and speaks.</summary>
            Connected,

            /// <summary>Being closed.</summary>
            Closing,
        }

        private const string k_SessionsUrl = "https://api.openai.com/v1/live/sessions";
        private const float k_IceGatherTimeout = 3f;
        private const float k_SessionStartTimeout = 15f;
        private const float k_CloseTimeout = 15f;
        private const long k_TurnGapMs = 1500;

        /// <summary>Resources name of the key that the build bundles into player builds.</summary>
        public const string BundledKeyResource = "openai_api_key";

        [Header("Front end")]
        [SerializeField]
        [Tooltip("Model that listens and speaks.")]
        private string m_Model = "gpt-live-1";

        [SerializeField]
        [TextArea(2, 6)]
        [Tooltip("What the voice model is told about its role. What it can delegate is added by itself.")]
        private string m_Instructions = "You are a friendly assistant. Be concise.";

        [SerializeField]
        [Tooltip("Empty = system default. Full name or part of it, e.g. \"Realtek\".")]
        private string m_MicrophoneDevice = "";

        [Header("Delegation")]
        [SerializeField]
        [Tooltip("Let the backend search the web when current facts are needed.")]
        private bool m_WebSearchDelegation = true;

        [SerializeField]
        [Tooltip("Model that does the delegated work: web searches and tool calls.")]
        private string m_DelegateModel = "gpt-5.6-terra";

        [SerializeField]
        [TextArea(2, 6)]
        [Tooltip("What the backend model is told about its role.")]
        private string m_DelegateInstructions =
            "You act for a voice assistant inside a Unity app. Use the provided functions to change things in the scene when asked, " +
            "and web search when current facts are needed. Return short results suitable for speaking aloud.";

        [SerializeField]
        [Tooltip("Seconds without backend activity before a delegation is treated as lost.")]
        private float m_DelegationTimeout = 90f;

        [Header("Connection")]
        [SerializeField]
        [Tooltip("Plays the model's voice. Added automatically if empty.")]
        private AudioSource m_OutputSource;

        [SerializeField]
        [Tooltip("The agent orb, whose mute and pause buttons control the session. Empty = found in the scene.")]
        private Orb m_Orb;

        [SerializeField]
        [Tooltip("The conversation's topics, for the memory a resumed session starts with. Empty = found in the scene.")]
        private OrbTopics m_Topics;

        [SerializeField]
        [Tooltip("Opens, pauses and resumes the session with the orb's buttons.")]
        private OrbSessionController m_Control = new OrbSessionController();

        [Header("Debug")]
        [SerializeField]
        [Tooltip("Log every event to and from the server to the Console. They always go to gptlive-session.log.")]
        private bool m_LogEventsToConsole;

        // ---------- events (always raised on the main thread) ----------
        /// <summary>Raised when the session is open.</summary>
        public event Action sessionStarted;

        /// <summary>Raised when the server has closed the session, with the reason.</summary>
        public event Action<string> sessionClosed;

        /// <summary>Raised with the message of an error, from the server or while connecting.</summary>
        public event Action<string> errorReceived;

        /// <summary>Raised with new words of what the user says, and whether they start a new turn.</summary>
        public event Action<string, bool> inputTranscriptDelta;

        /// <summary>Raised with new words of what the model says, and whether they start a new turn.</summary>
        public event Action<string, bool> outputTranscriptDelta;

        /// <summary>Raised with the id of a task the model hands to the backend.</summary>
        public event Action<string> delegationStarted;

        /// <summary>Raised when a delegated task ends: its id, and whether it succeeded.</summary>
        public event Action<string, bool> delegationFinished;

        /// <summary>Raised with new text from the backend: the task's id and the text.</summary>
        public event Action<string, string> delegateTextDelta;

        /// <summary>Raised when the backend searches the web: the task's id and the query.</summary>
        public event Action<string, string> webSearchCalled;

        /// <summary>Raised when the backend has called a tool: the task's id, the tool's name, its arguments and its result.</summary>
        public event Action<string, string, string, string> toolCalled;

        /// <summary>Raised with the billed seconds and the share of the context window in use.</summary>
        public event Action<float, float> usageUpdated;

        /// <summary>Every server event, raw (type, parsed JSON).</summary>
        public event Action<string, JObject> serverEvent;

        /// <summary>Where the session is in its life.</summary>
        public SessionStatus status { get; private set; }

        /// <summary>Whether the session is open.</summary>
        public bool isConnected => status == SessionStatus.Connected;

        /// <summary>The server's id of the session, or of the last one.</summary>
        public string sessionId { get; private set; }

        /// <summary>How many tasks the backend is working on.</summary>
        public int activeDelegationCount => m_Delegations.Count;

        /// <summary>Microphone level, normalised from dBFS to 0..1 ((dB + 50) / 40).</summary>
        public float micLevel01 { get; private set; }

        /// <summary>Level of the model's voice as played back, 0..1.</summary>
        public float outputLevel01 { get; private set; }

        /// <summary>Appended to the instructions of the next session, e.g. a memory block when resuming a paused conversation.</summary>
        public string extraInstructions { get; set; }

        /// <summary>Whether the microphone is muted; the session stays open.</summary>
        public bool micMuted
        {
            get => m_MicMuted;
            set
            {
                m_MicMuted = value;
                if (m_MicTrack != null)
                    m_MicTrack.Enabled = !value;
            }
        }

        /// <inheritdoc/>
        protected override AgentPart[] ListParts() => new AgentPart[] { m_Control };

        private readonly ConcurrentQueue<string> m_Inbox = new ConcurrentQueue<string>();
        private readonly Dictionary<string, float> m_Delegations = new Dictionary<string, float>(); // id -> last activity
        private readonly Dictionary<string, List<string>> m_PendingOutputs = new Dictionary<string, List<string>>(); // id -> tool results to send
        private readonly Dictionary<string, GptLiveTool> m_Tools = new Dictionary<string, GptLiveTool>();
        private int m_ContinueCount;
        private readonly float[] m_LevelSamples = new float[1024];

        private RTCPeerConnection m_Peer;
        private RTCDataChannel m_Channel;
        private AudioStreamTrack m_MicTrack;
        private AudioSource m_MicSource;
        private AudioClip m_MicClip;
        private string m_MicDeviceInUse;
        private bool m_MicMuted;
        private long m_LastInputEndMs = -1;
        private long m_LastOutputEndMs = -1;
        private float m_NextAudioStatsTime;
        private int m_SilentMicSeconds;
        private StreamWriter m_Log;

        /// <summary>Model that listens and speaks.</summary>
        public string model
        {
            get => m_Model;
            set => m_Model = value;
        }

        /// <summary>What the voice model is told about its role. What it can delegate is added by itself.</summary>
        public string instructions
        {
            get => m_Instructions;
            set => m_Instructions = value;
        }

        /// <summary>Empty = system default. Full name or part of it, e.g. "Realtek".</summary>
        public string microphoneDevice
        {
            get => m_MicrophoneDevice;
            set => m_MicrophoneDevice = value;
        }

        /// <summary>Let the backend search the web when current facts are needed.</summary>
        public bool webSearchDelegation
        {
            get => m_WebSearchDelegation;
            set => m_WebSearchDelegation = value;
        }

        /// <summary>Model that does the delegated work: web searches and tool calls.</summary>
        public string delegateModel
        {
            get => m_DelegateModel;
            set => m_DelegateModel = value;
        }

        /// <summary>What the backend model is told about its role.</summary>
        public string delegateInstructions
        {
            get => m_DelegateInstructions;
            set => m_DelegateInstructions = value;
        }

        /// <summary>Seconds without backend activity before a delegation is treated as lost.</summary>
        public float delegationTimeout
        {
            get => m_DelegationTimeout;
            set => m_DelegationTimeout = value;
        }

        /// <summary>Plays the model's voice. Added automatically if empty.</summary>
        public AudioSource outputSource
        {
            get => m_OutputSource;
            set => m_OutputSource = value;
        }

        /// <summary>
        /// The agent orb, whose mute and pause buttons control the session. Empty = found in the scene.
        /// </summary>
        public Orb orb
        {
            get => m_Orb;
            set => m_Orb = value;
        }

        /// <summary>
        /// The conversation's topics, for the memory a resumed session starts with. Empty = found in the scene.
        /// </summary>
        public OrbTopics topics
        {
            get => m_Topics;
            set => m_Topics = value;
        }

        /// <summary>Opens, pauses and resumes the session with the orb's buttons.</summary>
        public OrbSessionController control => m_Control;

        /// <summary>
        /// Log every event to and from the server to the Console. They always go to gptlive-session.log.
        /// </summary>
        public bool logEventsToConsole
        {
            get => m_LogEventsToConsole;
            set => m_LogEventsToConsole = value;
        }

        /// <inheritdoc/>
        protected override void Awake()
        {
            if (m_Orb == null)
                m_Orb = FindAnyObjectByType<Orb>();
            if (m_Topics == null)
                m_Topics = FindAnyObjectByType<OrbTopics>();
            if (m_OutputSource == null && !TryGetComponent(out m_OutputSource))
                m_OutputSource = gameObject.AddComponent<AudioSource>();
            m_OutputSource.playOnAwake = false;
            m_OutputSource.spatialBlend = 0f;
            base.Awake();
        }

        /// <inheritdoc/>
        protected override void Update()
        {
            base.Update();
            while (m_Inbox.TryDequeue(out string json))
                HandleServerEvent(json);

            UpdateLevels();
            ExpireDelegations();

            if (status == SessionStatus.Connected && Time.unscaledTime >= m_NextAudioStatsTime)
            {
                m_NextAudioStatsTime = Time.unscaledTime + 1f;
                LogLine($"audio mic={micLevel01:0.00} out={outputLevel01:0.00} muted={m_MicMuted}");

                m_SilentMicSeconds = micLevel01 > 0f || m_MicMuted ? 0 : m_SilentMicSeconds + 1;
                if (m_SilentMicSeconds == 8)
                    Debug.LogWarning($"[GptLive] Microphone \"{m_MicDeviceInUse ?? "system default"}\" has been silent for 8 s. " +
                                     $"Set Microphone Device on {name} to a real mic. Available: {string.Join(", ", Microphone.devices)}", this);
            }
        }

        /// <inheritdoc/>
        protected override void OnDestroy()
        {
            base.OnDestroy();
            if (status == SessionStatus.Connected)
                Send("{\"type\":\"session.close\"}");
            Teardown();
        }

        /// <summary>Opens the session, if there is none.</summary>
        public void Connect()
        {
            if (status != SessionStatus.Disconnected)
                return;
            StartCoroutine(ConnectRoutine());
        }

        /// <summary>Closes the session, which stops the billing.</summary>
        public void Disconnect()
        {
            if (status == SessionStatus.Disconnected)
                return;
            StartCoroutine(CloseRoutine());
        }

        // ---------- connection ----------

        private IEnumerator ConnectRoutine()
        {
            status = SessionStatus.Connecting;
            OpenLog();

            string apiKey = LoadApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                string keyPath = Application.isEditor ? ApiKeyPaths()[0] : ApiKeyPaths()[1];
                string found = File.Exists(keyPath) ? $"found but empty ({new FileInfo(keyPath).Length} bytes); save the key into it" : "not found";
                Fail($"No OpenAI API key. Set OPENAI_API_KEY or put the key in {keyPath} ({found}).");
                yield break;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                Permission.RequestUserPermission(Permission.Microphone);
                float permissionDeadline = Time.realtimeSinceStartup + 15f;
                while (!Permission.HasUserAuthorizedPermission(Permission.Microphone) && Time.realtimeSinceStartup < permissionDeadline)
                    yield return null;
            }
#endif

            CollectTools();

            // No ICE servers: OpenAI's endpoint is public, and an unreachable STUN server can stall gathering.
            var config = new RTCConfiguration { iceServers = Array.Empty<RTCIceServer>() };
            m_Peer = new RTCPeerConnection(ref config);
            m_Peer.OnTrack = OnTrack;
            m_Peer.OnConnectionStateChange = state => LogLine($"peer connection {state}");

            yield return StartMicrophone();
            if (m_MicSource == null)
            {
                Fail("No microphone available.");
                yield break;
            }
            m_MicTrack = new AudioStreamTrack(m_MicSource) { Loopback = false };
            m_MicTrack.Enabled = !m_MicMuted;
            m_Peer.AddTrack(m_MicTrack);

            // The handler must be attached before the offer is created.
            m_Channel = m_Peer.CreateDataChannel("oai-events");
            m_Channel.OnMessage = bytes => m_Inbox.Enqueue(Encoding.UTF8.GetString(bytes));

            var offerOp = m_Peer.CreateOffer();
            yield return offerOp;
            if (offerOp.IsError)
            {
                Fail($"CreateOffer failed: {offerOp.Error.message}");
                yield break;
            }
            var offer = offerOp.Desc;
            var setLocalOp = m_Peer.SetLocalDescription(ref offer);
            yield return setLocalOp;
            if (setLocalOp.IsError)
            {
                Fail($"SetLocalDescription failed: {setLocalOp.Error.message}");
                yield break;
            }

            // Some interfaces never report Complete, so gathering is capped.
            float iceDeadline = Time.realtimeSinceStartup + k_IceGatherTimeout;
            while (m_Peer.GatheringState != RTCIceGatheringState.Complete && Time.realtimeSinceStartup < iceDeadline)
                yield return null;
            string localSdp = m_Peer.LocalDescription.sdp;
            if (string.IsNullOrEmpty(localSdp) || !localSdp.Contains("a=candidate"))
            {
                Fail("ICE gathering produced no candidates.");
                yield break;
            }

            string body = BuildSessionBody(localSdp);
            LogLine("→ POST " + k_SessionsUrl + " " + body);
            using (var request = new UnityWebRequest(k_SessionsUrl, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Authorization", "Bearer " + apiKey);
                request.SetRequestHeader("Content-Type", "application/json");
                yield return request.SendWebRequest();

                if (status != SessionStatus.Connecting)
                    yield break;
                string responseText = request.downloadHandler.text;
                LogLine($"← {request.responseCode} {responseText}");
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Fail($"Session create failed ({request.responseCode}): {responseText}");
                    yield break;
                }
                if (!TryParseSessionResponse(responseText, out string sessionId, out string answerSdp))
                {
                    Fail("Session create response had no transport.sdp.");
                    yield break;
                }
                this.sessionId = sessionId;

                var answer = new RTCSessionDescription { type = RTCSdpType.Answer, sdp = answerSdp };
                var setRemoteOp = m_Peer.SetRemoteDescription(ref answer);
                yield return setRemoteOp;
                if (setRemoteOp.IsError)
                {
                    Fail($"SetRemoteDescription failed: {setRemoteOp.Error.message}");
                    yield break;
                }
            }

            // Live only once session.started arrives on the data channel.
            float startDeadline = Time.realtimeSinceStartup + k_SessionStartTimeout;
            while (status == SessionStatus.Connecting && Time.realtimeSinceStartup < startDeadline)
                yield return null;
            if (status == SessionStatus.Connecting)
                Fail("Timed out waiting for session.started.");
        }

        private IEnumerator CloseRoutine()
        {
            if (status == SessionStatus.Connected && Send("{\"type\":\"session.close\"}"))
            {
                status = SessionStatus.Closing;
                float deadline = Time.realtimeSinceStartup + k_CloseTimeout;
                while (status == SessionStatus.Closing && Time.realtimeSinceStartup < deadline)
                    yield return null;
            }
            if (status != SessionStatus.Disconnected)
                Teardown();
        }

        private IEnumerator StartMicrophone()
        {
            if (Microphone.devices.Length == 0)
                yield break;

            string device = ResolveMicrophone(m_MicrophoneDevice);
            string message = $"[GptLive] Microphone: {device ?? "system default"}. Available: {string.Join(", ", Microphone.devices)}";
            Debug.Log(message);
            LogLine(message);
            Microphone.GetDeviceCaps(device, out int minFreq, out int maxFreq);
            int rate = maxFreq == 0 ? 48000 : Mathf.Clamp(48000, minFreq, maxFreq);
            var clip = Microphone.Start(device, true, 1, rate);
            if (clip == null)
                yield break;

            float deadline = Time.realtimeSinceStartup + 2f;
            while (Microphone.GetPosition(device) <= 0 && Time.realtimeSinceStartup < deadline)
                yield return null;

            var micObject = new GameObject("GPT-Live Microphone");
            micObject.transform.SetParent(transform, false);
            m_MicSource = micObject.AddComponent<AudioSource>();
            m_MicSource.clip = clip;
            m_MicSource.loop = true;
            m_MicSource.spatialBlend = 0f;
            m_MicSource.Play();
            m_MicClip = clip;
            m_MicDeviceInUse = device;
        }

        // Exact name, else the first device whose name contains the text (e.g. "Realtek"); empty = system default.
        private static string ResolveMicrophone(string wanted)
        {
            if (string.IsNullOrWhiteSpace(wanted))
                return null;
            foreach (string name in Microphone.devices)
                if (name == wanted)
                    return name;
            foreach (string name in Microphone.devices)
                if (name.IndexOf(wanted.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                    return name;
            Debug.LogWarning($"[GptLive] No microphone matches \"{wanted}\"; using the system default.");
            return null;
        }

        private void OnTrack(RTCTrackEvent e)
        {
            if (e.Track is AudioStreamTrack audioTrack)
            {
                m_OutputSource.SetTrack(audioTrack);
                m_OutputSource.loop = true;
                m_OutputSource.Play();
            }
        }

        private void Fail(string message)
        {
            Debug.LogError("[GptLive] " + message);
            LogLine("error " + message);
            errorReceived?.Invoke(message);
            Teardown();
        }

        private void Teardown()
        {
            if (m_Channel != null)
            {
                m_Channel.OnMessage = null;
                m_Channel.Close();
                m_Channel.Dispose();
                m_Channel = null;
            }
            if (m_OutputSource != null)
                m_OutputSource.Stop();
            if (m_MicTrack != null)
            {
                m_MicTrack.Dispose();
                m_MicTrack = null;
            }
            if (m_Peer != null)
            {
                m_Peer.Close();
                m_Peer.Dispose();
                m_Peer = null;
            }
            if (m_MicClip != null)
            {
                Microphone.End(m_MicDeviceInUse);
                m_MicClip = null;
            }
            if (m_MicSource != null)
            {
                Destroy(m_MicSource.gameObject);
                m_MicSource = null;
            }

            foreach (string id in new List<string>(m_Delegations.Keys))
                FinishDelegation(id, false);
            m_PendingOutputs.Clear();

            micLevel01 = outputLevel01 = 0f;
            m_LastInputEndMs = m_LastOutputEndMs = -1;
            status = SessionStatus.Disconnected;
            m_Log?.Dispose();
            m_Log = null;
        }

        // ---------- request body ----------

        private void CollectTools()
        {
            // Collected at connect time: tools enabled later only appear in the next session.
            m_Tools.Clear();
            foreach (var component in FindObjectsByType<AgentPartHost>(FindObjectsSortMode.None))
            {
                if (!component.isActiveAndEnabled)
                    continue;
                foreach (var part in component.parts)
                {
                    if (!(part is GptLiveTool tool) || !tool.offered || string.IsNullOrWhiteSpace(tool.toolName))
                        continue;
                    if (!m_Tools.TryAdd(tool.toolName, tool))
                        Debug.LogWarning($"[GptLive] Duplicate tool name {tool.toolName} on {component.name}; ignored.", component);
                }
            }
        }

        private bool HasDelegation => m_WebSearchDelegation || m_Tools.Count > 0;

        private string BuildInstructions()
        {
            var abilities = new List<string>();
            if (m_WebSearchDelegation)
                abilities.Add("Search the web. Delegate whenever the user asks about news, weather, prices, scores, or anything recent or " +
                              "time-sensitive, or asks you to look something up. Don't guess current facts.");
            foreach (var tool in m_Tools.Values)
                abilities.Add(string.IsNullOrWhiteSpace(tool.description) ? tool.toolName : tool.description);

            var sb = new StringBuilder(m_Instructions?.Trim());
            if (abilities.Count > 0)
            {
                sb.Append("\n\nYou can delegate to a backend that can:\n");
                foreach (string ability in abilities)
                    sb.Append("- ").Append(ability).Append('\n');
                sb.Append("When a request needs one of these, delegate rather than answering yourself.");
            }
            if (!string.IsNullOrWhiteSpace(extraInstructions))
                sb.Append("\n\n").Append(extraInstructions.Trim());
            return sb.ToString();
        }

        private string BuildSessionBody(string offerSdp)
        {
            var session = new JObject
            {
                ["model"] = m_Model,
                ["instructions"] = BuildInstructions(),
            };
            if (HasDelegation)
            {
                // Tools belong to the delegate: gpt-live-1 never calls them itself.
                var tools = new JArray();
                if (m_WebSearchDelegation)
                    tools.Add(new JObject { ["type"] = "web_search" });
                foreach (var tool in m_Tools.Values)
                {
                    tools.Add(new JObject
                    {
                        ["type"] = "function",
                        ["name"] = tool.toolName,
                        ["description"] = tool.description ?? "",
                        ["parameters"] = tool.parameters ?? new JObject { ["type"] = "object", ["properties"] = new JObject() },
                    });
                }
                session["delegation"] = new JObject
                {
                    ["type"] = "responses",
                    ["responses"] = new JObject
                    {
                        ["model"] = m_DelegateModel,
                        ["instructions"] = m_DelegateInstructions,
                        ["tools"] = tools,
                        ["tool_choice"] = "auto",
                    },
                };
            }
            var body = new JObject
            {
                ["session"] = session,
                ["transport"] = new JObject { ["type"] = "webrtc", ["sdp"] = offerSdp },
            };
            return body.ToString(Formatting.None);
        }

        private static bool TryParseSessionResponse(string json, out string sessionId, out string answerSdp)
        {
            sessionId = answerSdp = null;
            try
            {
                var root = JObject.Parse(json);
                sessionId = Str(Prop(root, "session"), "id");
                answerSdp = Str(Prop(root, "transport"), "sdp");
            }
            catch (JsonException) { }
            return !string.IsNullOrEmpty(answerSdp);
        }

        // ---------- server events ----------

        private void HandleServerEvent(string json)
        {
            JObject root;
            try { root = JObject.Parse(json); }
            catch (JsonException)
            {
                LogLine("← (unparsable) " + json);
                return;
            }

            string type = Str(root, "type") ?? "";
            string innerType = type == "response.event" ? Str(Prop(root, "event"), "type") : null;
            if (!type.EndsWith(".delta") && innerType?.EndsWith(".delta") != true)
                LogLine("← " + json);
            if (m_LogEventsToConsole)
                Debug.Log("[GptLive] ← " + json);

            switch (type)
            {
                case "session.started":
                    sessionId = Str(Prop(root, "session"), "id") ?? sessionId;
                    status = SessionStatus.Connected;
                    sessionStarted?.Invoke();
                    break;
                case "session.input_transcript.delta":
                    OnTranscriptDelta(root, ref m_LastInputEndMs, inputTranscriptDelta);
                    break;
                case "session.output_transcript.delta":
                    OnTranscriptDelta(root, ref m_LastOutputEndMs, outputTranscriptDelta);
                    break;
                case "session.usage.updated":
                    usageUpdated?.Invoke((float)Num(Prop(root, "usage"), "seconds", 0),
                        (float)Num(Prop(root, "context_window"), "usage_ratio", 0));
                    break;
                case "session.delegation.created":
                    TouchDelegation(Str(Prop(root, "delegation"), "id"));
                    break;
                case "response.event":
                    OnResponseEvent(root);
                    break;
                case "session.closed":
                    LogLine($"closed reason={Str(root, "reason")} seconds={Num(Prop(root, "usage"), "seconds", 0)}");
                    break;
                default:
                    if (type.Contains("error"))
                    {
                        string message = Str(Prop(root, "error"), "message") ?? Str(root, "message") ?? json;
                        Debug.LogWarning("[GptLive] " + message);
                        errorReceived?.Invoke(message);
                    }
                    break;
            }

            try { serverEvent?.Invoke(type, root); }
            catch (Exception ex) { Debug.LogException(ex); }

            if (type == "session.closed")
            {
                string reason = Str(root, "reason");
                Teardown();
                sessionClosed?.Invoke(reason);
            }
        }

        private static void OnTranscriptDelta(JObject root, ref long lastEndMs, Action<string, bool> handler)
        {
            long start = (long)Num(root, "start_ms", -1);
            long end = (long)Num(root, "end_ms", start);
            bool newTurn = lastEndMs < 0 || (start >= 0 && start - lastEndMs > k_TurnGapMs);
            if (end >= 0)
                lastEndMs = end;
            handler?.Invoke(Str(root, "delta") ?? "", newTurn);
        }

        private void OnResponseEvent(JObject root)
        {
            string id = Str(root, "delegation_id") ?? "default";
            var ev = Prop(root, "event");
            string type = Str(ev, "type");

            switch (type)
            {
                case "response.completed":
                    // Completed with queued tool results means the backend stopped to wait for them.
                    if (m_PendingOutputs.TryGetValue(id, out var outputs) && outputs.Count > 0)
                    {
                        TouchDelegation(id);
                        FlushToolOutputs(outputs);
                    }
                    else if (m_Delegations.ContainsKey(id))
                    {
                        FinishDelegation(id, true);
                    }
                    return;
                case "response.failed":
                case "response.incomplete":
                    if (m_Delegations.ContainsKey(id))
                        FinishDelegation(id, false);
                    return;
            }

            TouchDelegation(id);
            switch (type)
            {
                case "response.created":
                    LogLine($"delegate {id} model={Str(Prop(ev, "response"), "model")}");
                    break;
                case "response.output_text.delta":
                    delegateTextDelta?.Invoke(id, Str(ev, "delta") ?? "");
                    break;
                case "response.output_item.done":
                    var item = Prop(ev, "item");
                    switch (Str(item, "type"))
                    {
                        case "function_call":
                            RunTool(id, Str(item, "call_id"), Str(item, "name"), Str(item, "arguments"));
                            break;
                        case "web_search_call":
                            webSearchCalled?.Invoke(id, DescribeSearch(Prop(item, "action")));
                            break;
                    }
                    break;
            }
        }

        // ---------- tools ----------

        private void RunTool(string delegationId, string callId, string name, string argumentsJson)
        {
            JObject result;
            if (name == null || !m_Tools.TryGetValue(name, out var tool) || tool == null)
            {
                result = new JObject { ["ok"] = false, ["message"] = $"Unknown function {name}" };
            }
            else
            {
                try
                {
                    var arguments = string.IsNullOrWhiteSpace(argumentsJson) ? new JObject() : JObject.Parse(argumentsJson);
                    JToken value = tool.Invoke(arguments);
                    result = new JObject { ["ok"] = true, ["message"] = "Done." };
                    if (value != null && value.Type != JTokenType.Null)
                        result["result"] = value;
                }
                catch (Exception ex)
                {
                    // Never surface exceptions to the model; report them as output instead.
                    Debug.LogException(ex, tool.host);
                    result = new JObject { ["ok"] = false, ["message"] = "The function threw an error: " + ex.Message };
                }
            }

            string output = result.ToString(Formatting.None);
            toolCalled?.Invoke(delegationId, name, argumentsJson, output);

            if (!m_PendingOutputs.TryGetValue(delegationId, out var outputs))
                m_PendingOutputs[delegationId] = outputs = new List<string>();
            outputs.Add(new JObject
            {
                ["type"] = "response.item.create",
                ["event_id"] = "tool_" + callId,
                ["item"] = new JObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = callId,
                    ["output"] = output,
                },
            }.ToString(Formatting.None));
        }

        private void FlushToolOutputs(List<string> outputs)
        {
            foreach (string message in outputs)
                Send(message);
            outputs.Clear();
            Send($"{{\"type\":\"response.create\",\"event_id\":\"continue_{++m_ContinueCount}\"}}");
        }

        // ---------- delegations ----------

        private void TouchDelegation(string id)
        {
            id ??= "default";
            bool isNew = !m_Delegations.ContainsKey(id);
            m_Delegations[id] = Time.unscaledTime;
            if (isNew)
                delegationStarted?.Invoke(id);
        }

        private void FinishDelegation(string id, bool succeeded)
        {
            m_PendingOutputs.Remove(id);
            if (m_Delegations.Remove(id))
                delegationFinished?.Invoke(id, succeeded);
        }

        private void ExpireDelegations()
        {
            if (m_Delegations.Count == 0)
                return;
            foreach (var pair in new List<KeyValuePair<string, float>>(m_Delegations))
            {
                if (Time.unscaledTime - pair.Value > m_DelegationTimeout)
                {
                    LogLine($"delegation {pair.Key} timed out");
                    FinishDelegation(pair.Key, false);
                }
            }
        }

        private static string DescribeSearch(JObject action)
        {
            string query = Str(action, "query");
            if (!string.IsNullOrEmpty(query))
                return query;
            if (!(action?["queries"] is JArray queries))
                return "";
            var parts = new List<string>();
            foreach (var q in queries)
                if (q.Type == JTokenType.String)
                    parts.Add((string)q);
            return string.Join("; ", parts);
        }

        // ---------- audio levels ----------

        private void UpdateLevels()
        {
            micLevel01 = m_MicClip != null && !m_MicMuted ? ToLevel01(MicRms()) : 0f;
            outputLevel01 = m_OutputSource != null && m_OutputSource.isPlaying ? ToLevel01(OutputRms()) : 0f;
        }

        private float MicRms()
        {
            int start = Microphone.GetPosition(m_MicDeviceInUse) - m_LevelSamples.Length;
            if (start < 0)
                start += m_MicClip.samples;
            m_MicClip.GetData(m_LevelSamples, start);
            return Rms(m_LevelSamples);
        }

        private float OutputRms()
        {
            m_OutputSource.GetOutputData(m_LevelSamples, 0);
            return Rms(m_LevelSamples);
        }

        private static float Rms(float[] samples)
        {
            double sum = 0;
            foreach (float s in samples)
                sum += s * s;
            return (float)Math.Sqrt(sum / samples.Length);
        }

        private static float ToLevel01(float rms)
        {
            float db = 20f * Mathf.Log10(Mathf.Max(rms, 1e-6f));
            return Mathf.Clamp01((db + 50f) / 40f);
        }

        // ---------- helpers ----------

        private bool Send(string json)
        {
            if (m_Channel == null || m_Channel.ReadyState != RTCDataChannelState.Open)
                return false;
            m_Channel.Send(json);
            LogLine("→ " + json);
            if (m_LogEventsToConsole)
                Debug.Log("[GptLive] → " + json);
            return true;
        }

        /// <summary>
        /// The OpenAI key from OPENAI_API_KEY, UserSettings/openai_api_key.txt (Editor) or
        /// persistentDataPath/openai_api_key.txt (player builds, pushed with adb), or null.
        /// </summary>
        /// <returns>The key, or null.</returns>
        public static string LoadApiKey()
        {
            string raw = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
            foreach (string path in ApiKeyPaths())
            {
                if (!string.IsNullOrWhiteSpace(raw))
                    break;
                if (File.Exists(path))
                    raw = File.ReadAllText(path);
            }
            if (string.IsNullOrWhiteSpace(raw) && !Application.isEditor)
            {
                // Written into the build by GptLiveKeyBuildStep, which removes it from Assets afterwards.
                var bundled = Resources.Load<TextAsset>(BundledKeyResource);
                if (bundled != null)
                    raw = bundled.text;
            }
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            // Accepts "sk-...", "OPENAI_API_KEY=sk-..." (any NAME= prefix) or a quoted value.
            foreach (string line in raw.Split('\n'))
            {
                string value = line.Trim();
                if (value.Length == 0 || value.StartsWith("#"))
                    continue;
                int eq = value.IndexOf('=');
                if (eq >= 0)
                    value = value.Substring(eq + 1).Trim();
                value = value.Trim('"', '\'');
                if (value.Length > 0)
                    return value;
            }
            return null;
        }

        private static string[] ApiKeyPaths() => new[]
        {
            Path.Combine(ProjectRoot(), "UserSettings", "openai_api_key.txt"),
            Path.Combine(Application.persistentDataPath, "openai_api_key.txt"),
        };

        private static string ProjectRoot() =>Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;

        private void OpenLog()
        {
            try
            {
                string dir = Application.isEditor ? Path.Combine(ProjectRoot(), "Logs") : Application.persistentDataPath;
                Directory.CreateDirectory(dir);
                m_Log?.Dispose();
                m_Log = new StreamWriter(Path.Combine(dir, "gptlive-session.log"), false) { AutoFlush = true };
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[GptLive] Could not open session log: " + ex.Message);
            }
        }

        private void LogLine(string line)
        {
            try { m_Log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}"); }
            catch (IOException) { }
        }

        private static JObject Prop(JObject e, string name) => e?[name] as JObject;

        private static string Str(JObject e, string name)
        {
            var value = e?[name];
            return value != null && value.Type == JTokenType.String ? (string)value : null;
        }

        private static double Num(JObject e, string name, double fallback)
        {
            var value = e?[name];
            return value != null && (value.Type == JTokenType.Integer || value.Type == JTokenType.Float) ? (double)value : fallback;
        }
    }

    /// <summary>
    /// Base class for a function that GPT-Live's backend model can call.
    /// Tools are parts of a component such as <see cref="ObjectTools"/>; <see cref="GptLiveSession"/> picks up every
    /// <see cref="offered"/> one when it connects.
    /// </summary>
    [Serializable]
    public abstract class GptLiveTool : AgentPart
    {
        [SerializeField]
        [Tooltip("Offer this tool to the model. Read when the session connects.")]
        private bool m_Offered = true;

        /// <summary>Whether the model is offered this tool, read when the session connects.</summary>
        public bool offered
        {
            get => m_Offered;
            set => m_Offered = value;
        }

        /// <summary>Function name the model calls, e.g. "set_cube_color". Letters, digits, _ and - only.</summary>
        public abstract string toolName { get; }

        /// <summary>What the function does and when to use it. The model reads this to decide when to call it.</summary>
        public abstract string description { get; }

        /// <summary>JSON Schema of the arguments object. Null = no arguments.</summary>
        public virtual JObject parameters => null;

        /// <summary>Runs the function on the main thread. The return value (any JSON, or null) is sent back to the model.</summary>
        /// <param name="arguments">The arguments the model gave, as <see cref="parameters"/> describes them.</param>
        /// <returns>The result for the model, or null.</returns>
        public abstract JToken Invoke(JObject arguments);
    }

    /// <summary>
    /// Runs the live voice session for the agent orb and keeps it in step with the orb's controls
    /// (<see cref="OrbControlsLogic"/>): mute mutes the microphone in the session; pause closes the session (billing
    /// stops) and resume opens a new one whose instructions carry a memory of the conversation so far, so the model
    /// continues where it left off. The session pauses itself after a stretch of silence, and the pause button always
    /// shows whether the session is really open.
    /// </summary>
    [Serializable]
    public class OrbSessionController : AgentPart
    {
        [NonSerialized] private GptLiveSession m_Session;

        [NonSerialized] private OrbControlsLogic m_Controls;

        [NonSerialized] private OrbTopicsLogic m_Topics;

        [SerializeField]
        [Tooltip("Open the session when the scene starts. Off: it starts paused; press resume to open it.")]
        private bool m_ConnectOnStart = true;

        [SerializeField]
        [Tooltip("Pause after this much silence from both you and the model, to save tokens. Never during a reply or backend work.")]
        private bool m_AutoPause = true;

        [SerializeField]
        [Tooltip("Seconds of silence before pausing.")]
        private float m_AutoPauseSeconds = 20f;

        [SerializeField]
        [Tooltip("Most characters of recent conversation a resumed session is reminded of.")]
        private int m_MemoryCharacters = 5500;

        private readonly List<string> m_Turns = new List<string>();
        private readonly StringBuilder m_UserTurn = new StringBuilder();
        private readonly StringBuilder m_ModelTurn = new StringBuilder();
        private float m_LastActivity;
        private bool m_Syncing;

        /// <summary>Whether the session opens when the scene starts.</summary>
        public bool connectOnStart
        {
            get => m_ConnectOnStart;
            set => m_ConnectOnStart = value;
        }

        /// <summary>Whether the session pauses itself after a stretch of silence.</summary>
        public bool autoPause
        {
            get => m_AutoPause;
            set => m_AutoPause = value;
        }

        /// <summary>Seconds of silence before pausing.</summary>
        public float autoPauseSeconds
        {
            get => m_AutoPauseSeconds;
            set => m_AutoPauseSeconds = Mathf.Max(1f, value);
        }

        /// <summary>Most characters of recent conversation a resumed session is reminded of.</summary>
        public int memoryCharacters
        {
            get => m_MemoryCharacters;
            set => m_MemoryCharacters = value;
        }

        protected internal override void Awake()
        {
            m_Session = (GptLiveSession)host;
            m_Controls = m_Session.orb != null ? m_Session.orb.controls : null;
            m_Topics = m_Session.topics != null ? m_Session.topics.logic : null;
        }

        protected internal override void OnEnable()
        {
            if (m_Session == null || m_Controls == null)
            {
                Debug.LogWarning("[OrbSessionController] No Orb in the scene, so nothing mutes or pauses the session.", host);
                return;
            }
            m_Controls.onMutedChanged.AddListener(OnMutedChanged);
            m_Controls.onPausedChanged.AddListener(OnPausedChanged);
            m_Session.sessionStarted += OnSessionStarted;
            m_Session.sessionClosed += OnSessionClosed;
            m_Session.inputTranscriptDelta += OnUserText;
            m_Session.outputTranscriptDelta += OnModelText;
        }

        protected internal override void OnDisable()
        {
            if (m_Session == null || m_Controls == null)
                return;
            m_Controls.onMutedChanged.RemoveListener(OnMutedChanged);
            m_Controls.onPausedChanged.RemoveListener(OnPausedChanged);
            m_Session.sessionStarted -= OnSessionStarted;
            m_Session.sessionClosed -= OnSessionClosed;
            m_Session.inputTranscriptDelta -= OnUserText;
            m_Session.outputTranscriptDelta -= OnModelText;
        }

        protected internal override void Start()
        {
            if (m_Controls == null)
            {
                if (m_ConnectOnStart)
                    m_Session.Connect();
                return;
            }
            if (m_ConnectOnStart && !m_Controls.paused)
                Resume();
            else
                SetPausedQuietly(true);   // the button offers resume
        }

        protected internal override void Update()
        {
            if (m_Controls == null || !m_Session.isConnected)
                return;
            float now = Time.unscaledTime;
            bool busy = m_Session.outputLevel01 > 0.1f || m_Session.micLevel01 > 0.3f || m_Session.activeDelegationCount > 0;
            if (busy)
                m_LastActivity = now;
            if (m_AutoPause && now - m_LastActivity > m_AutoPauseSeconds)
            {
                Debug.Log($"[OrbSessionController] {m_AutoPauseSeconds:0} s of silence: pausing to save tokens.", host);
                m_Controls.paused = true;
            }
        }

        /// <summary>Closes the session (billing stops), keeping the conversation for <see cref="Resume"/>.</summary>
        public void Pause()
        {
            if (m_Session != null && m_Session.status != GptLiveSession.SessionStatus.Disconnected)
                m_Session.Disconnect();
        }

        /// <summary>Opens a session whose instructions carry the memory of the conversation so far.</summary>
        public void Resume()
        {
            if (m_Session == null || m_Session.status != GptLiveSession.SessionStatus.Disconnected)
                return;
            if (string.IsNullOrEmpty(GptLiveSession.LoadApiKey()))
            {
                Debug.LogWarning("[OrbSessionController] No OpenAI API key: set OPENAI_API_KEY or put it in " +
                                 "UserSettings/openai_api_key.txt.", host);
                SetPausedQuietly(true);
                return;
            }
            m_Session.extraInstructions = MemoryBlock();
            m_LastActivity = Time.unscaledTime;
            m_Session.Connect();
        }

        // ---------- controls ----------

        private void OnMutedChanged(bool muted) => m_Session.micMuted = muted;

        private void OnPausedChanged(bool paused)
        {
            if (m_Syncing)
                return;
            if (paused)
                Pause();
            else
                Resume();
        }

        private void SetPausedQuietly(bool paused)
        {
            m_Syncing = true;
            m_Controls.paused = paused;
            m_Syncing = false;
        }

        // ---------- session ----------

        private void OnSessionStarted()
        {
            m_Session.micMuted = m_Controls.muted;
            m_LastActivity = Time.unscaledTime;
            SetPausedQuietly(false);
        }

        // Paused, dropped or ended: the button offers resume.
        private void OnSessionClosed(string reason)
        {
            CommitTurns();
            SetPausedQuietly(true);
        }

        private void OnUserText(string delta, bool newTurn)
        {
            if (newTurn)
                CommitTurns();
            m_UserTurn.Append(delta);
            m_LastActivity = Time.unscaledTime;
        }

        private void OnModelText(string delta, bool newTurn)
        {
            if (newTurn || m_UserTurn.Length > 0)
                CommitTurns();
            m_ModelTurn.Append(delta);
            m_LastActivity = Time.unscaledTime;
        }

        private void CommitTurns()
        {
            if (m_UserTurn.Length > 0)
                m_Turns.Add("User: " + m_UserTurn.ToString().Trim());
            if (m_ModelTurn.Length > 0)
                m_Turns.Add("Assistant: " + m_ModelTurn.ToString().Trim());
            m_UserTurn.Clear();
            m_ModelTurn.Clear();
        }

        // What a resumed session is told about the conversation so far.
        private string MemoryBlock()
        {
            CommitTurns();
            var recent = new StringBuilder();
            int length = 0;
            int first = m_Turns.Count;
            while (first > 0 && length + m_Turns[first - 1].Length + 1 <= m_MemoryCharacters)
            {
                first--;
                length += m_Turns[first].Length + 1;
            }
            for (int i = first; i < m_Turns.Count; i++)
                recent.Append(m_Turns[i]).Append('\n');

            var topics = new StringBuilder();
            if (m_Topics != null)
                foreach (var t in m_Topics.topics)
                    topics.Append("- ").Append(t.title).Append('\n');

            if (recent.Length == 0 && topics.Length == 0)
                return "";
            return "MEMORY: this conversation was paused and has just been resumed. Continue naturally from where it left " +
                   "off; don't greet the user again or repeat earlier answers unless asked.\n" +
                   (topics.Length > 0 ? "Topics so far:\n" + topics : "") +
                   (recent.Length > 0 ? "Recent conversation:\n" + recent : "");
        }
    }
}
