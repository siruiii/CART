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

namespace XRC.Projects.CART
{
    /// <summary>
    /// Voice session with OpenAI GPT-Live over WebRTC.
    /// gpt-live-1 listens and speaks; work is delegated to a Responses API model with web search and
    /// function calls, which are served by every enabled <see cref="GptLiveTool"/> in the scene.
    /// Local development only: the API key is read from OPENAI_API_KEY or UserSettings/openai_api_key.txt.
    /// </summary>
    public class GptLiveSession : MonoBehaviour
    {
        public enum SessionStatus { Disconnected, Connecting, Connected, Closing }

        private const string SessionsUrl = "https://api.openai.com/v1/live/sessions";
        private const float IceGatherTimeout = 3f;
        private const float SessionStartTimeout = 15f;
        private const float CloseTimeout = 15f;
        private const long TurnGapMs = 1500;
        /// <summary>Resources name of the key that the build bundles into player builds.</summary>
        public const string BundledKeyResource = "openai_api_key";

        [Header("Front end")]
        [SerializeField] private string m_Model = "gpt-live-1";
        [SerializeField, TextArea(2, 6)] private string m_Instructions = "You are a friendly assistant. Be concise.";
        [Tooltip("Empty = system default. Full name or part of it, e.g. \"Realtek\".")]
        [SerializeField] private string m_MicrophoneDevice = "";

        [Header("Delegation")]
        [SerializeField] private bool m_WebSearchDelegation = true;
        [SerializeField] private string m_DelegateModel = "gpt-5.6-terra";
        [SerializeField, TextArea(2, 6)] private string m_DelegateInstructions =
            "You act for a voice assistant inside a Unity app. Use the provided functions to change things in the scene when asked, " +
            "and web search when current facts are needed. Return short results suitable for speaking aloud.";
        [Tooltip("Seconds without backend activity before a delegation is treated as lost.")]
        [SerializeField] private float m_DelegationTimeout = 90f;

        [Header("Connection")]
        [SerializeField] private bool m_ConnectOnStart = true;
        [Tooltip("Plays the model's voice. Added automatically if empty.")]
        [SerializeField] private AudioSource m_OutputSource;

        [Header("Debug")]
        [SerializeField] private bool m_LogEventsToConsole;

        // ---------- events (always raised on the main thread) ----------
        public event Action SessionStarted;
        public event Action<string> SessionClosed;                        // reason
        public event Action<string> ErrorReceived;                        // message
        public event Action<string, bool> InputTranscriptDelta;           // delta, starts a new user turn
        public event Action<string, bool> OutputTranscriptDelta;          // delta, starts a new assistant turn
        public event Action<string> DelegationStarted;                    // delegation id
        public event Action<string, bool> DelegationFinished;             // delegation id, succeeded
        public event Action<string, string> DelegateTextDelta;            // delegation id, backend text
        public event Action<string, string> WebSearchCalled;              // delegation id, query
        public event Action<string, string, string, string> ToolCalled;   // delegation id, name, arguments, result
        public event Action<float, float> UsageUpdated;                   // billed seconds, context usage ratio
        /// <summary>Every server event, raw (type, parsed JSON).</summary>
        public event Action<string, JObject> ServerEvent;

        public SessionStatus Status { get; private set; }
        public bool IsConnected => Status == SessionStatus.Connected;
        public string SessionId { get; private set; }
        public int ActiveDelegationCount => m_Delegations.Count;
        /// <summary>Microphone level, normalised from dBFS to 0..1 ((dB + 50) / 40).</summary>
        public float MicLevel01 { get; private set; }
        /// <summary>Level of the model's voice as played back, 0..1.</summary>
        public float OutputLevel01 { get; private set; }
        /// <summary>Appended to the instructions of the next session, e.g. a memory block when resuming a paused conversation.</summary>
        public string ExtraInstructions { get; set; }

        public bool MicMuted
        {
            get => m_MicMuted;
            set
            {
                m_MicMuted = value;
                if (m_MicTrack != null)
                    m_MicTrack.Enabled = !value;
            }
        }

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

        private void Awake()
        {
            if (m_OutputSource == null && !TryGetComponent(out m_OutputSource))
                m_OutputSource = gameObject.AddComponent<AudioSource>();
            m_OutputSource.playOnAwake = false;
            m_OutputSource.spatialBlend = 0f;
        }

        private void Start()
        {
            if (m_ConnectOnStart)
                Connect();
        }

        private void Update()
        {
            while (m_Inbox.TryDequeue(out string json))
                HandleServerEvent(json);

            UpdateLevels();
            ExpireDelegations();

            if (Status == SessionStatus.Connected && Time.unscaledTime >= m_NextAudioStatsTime)
            {
                m_NextAudioStatsTime = Time.unscaledTime + 1f;
                LogLine($"audio mic={MicLevel01:0.00} out={OutputLevel01:0.00} muted={m_MicMuted}");

                m_SilentMicSeconds = MicLevel01 > 0f || m_MicMuted ? 0 : m_SilentMicSeconds + 1;
                if (m_SilentMicSeconds == 8)
                    Debug.LogWarning($"[GptLive] Microphone \"{m_MicDeviceInUse ?? "system default"}\" has been silent for 8 s. " +
                                     $"Set Microphone Device on {name} to a real mic. Available: {string.Join(", ", Microphone.devices)}", this);
            }
        }

        private void OnDestroy()
        {
            if (Status == SessionStatus.Connected)
                Send("{\"type\":\"session.close\"}");
            Teardown();
        }

        public void Connect()
        {
            if (Status != SessionStatus.Disconnected)
                return;
            StartCoroutine(ConnectRoutine());
        }

        public void Disconnect()
        {
            if (Status == SessionStatus.Disconnected)
                return;
            StartCoroutine(CloseRoutine());
        }

        // ---------- connection ----------

        private IEnumerator ConnectRoutine()
        {
            Status = SessionStatus.Connecting;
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
            float iceDeadline = Time.realtimeSinceStartup + IceGatherTimeout;
            while (m_Peer.GatheringState != RTCIceGatheringState.Complete && Time.realtimeSinceStartup < iceDeadline)
                yield return null;
            string localSdp = m_Peer.LocalDescription.sdp;
            if (string.IsNullOrEmpty(localSdp) || !localSdp.Contains("a=candidate"))
            {
                Fail("ICE gathering produced no candidates.");
                yield break;
            }

            string body = BuildSessionBody(localSdp);
            LogLine("→ POST " + SessionsUrl + " " + body);
            using (var request = new UnityWebRequest(SessionsUrl, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Authorization", "Bearer " + apiKey);
                request.SetRequestHeader("Content-Type", "application/json");
                yield return request.SendWebRequest();

                if (Status != SessionStatus.Connecting)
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
                SessionId = sessionId;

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
            float startDeadline = Time.realtimeSinceStartup + SessionStartTimeout;
            while (Status == SessionStatus.Connecting && Time.realtimeSinceStartup < startDeadline)
                yield return null;
            if (Status == SessionStatus.Connecting)
                Fail("Timed out waiting for session.started.");
        }

        private IEnumerator CloseRoutine()
        {
            if (Status == SessionStatus.Connected && Send("{\"type\":\"session.close\"}"))
            {
                Status = SessionStatus.Closing;
                float deadline = Time.realtimeSinceStartup + CloseTimeout;
                while (Status == SessionStatus.Closing && Time.realtimeSinceStartup < deadline)
                    yield return null;
            }
            if (Status != SessionStatus.Disconnected)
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
            ErrorReceived?.Invoke(message);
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

            MicLevel01 = OutputLevel01 = 0f;
            m_LastInputEndMs = m_LastOutputEndMs = -1;
            Status = SessionStatus.Disconnected;
            m_Log?.Dispose();
            m_Log = null;
        }

        // ---------- request body ----------

        private void CollectTools()
        {
            // Collected at connect time: tools enabled later only appear in the next session.
            m_Tools.Clear();
            foreach (var tool in FindObjectsByType<GptLiveTool>(FindObjectsSortMode.None))
            {
                if (!tool.isActiveAndEnabled || string.IsNullOrWhiteSpace(tool.ToolName))
                    continue;
                if (!m_Tools.TryAdd(tool.ToolName, tool))
                    Debug.LogWarning($"[GptLive] Duplicate tool name {tool.ToolName} on {tool.name}; ignored.", tool);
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
                abilities.Add(string.IsNullOrWhiteSpace(tool.Description) ? tool.ToolName : tool.Description);

            var sb = new StringBuilder(m_Instructions?.Trim());
            if (abilities.Count > 0)
            {
                sb.Append("\n\nYou can delegate to a backend that can:\n");
                foreach (string ability in abilities)
                    sb.Append("- ").Append(ability).Append('\n');
                sb.Append("When a request needs one of these, delegate rather than answering yourself.");
            }
            if (!string.IsNullOrWhiteSpace(ExtraInstructions))
                sb.Append("\n\n").Append(ExtraInstructions.Trim());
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
                        ["name"] = tool.ToolName,
                        ["description"] = tool.Description ?? "",
                        ["parameters"] = tool.Parameters ?? new JObject { ["type"] = "object", ["properties"] = new JObject() },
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
                    SessionId = Str(Prop(root, "session"), "id") ?? SessionId;
                    Status = SessionStatus.Connected;
                    SessionStarted?.Invoke();
                    break;
                case "session.input_transcript.delta":
                    OnTranscriptDelta(root, ref m_LastInputEndMs, InputTranscriptDelta);
                    break;
                case "session.output_transcript.delta":
                    OnTranscriptDelta(root, ref m_LastOutputEndMs, OutputTranscriptDelta);
                    break;
                case "session.usage.updated":
                    UsageUpdated?.Invoke((float)Num(Prop(root, "usage"), "seconds", 0),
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
                        ErrorReceived?.Invoke(message);
                    }
                    break;
            }

            try { ServerEvent?.Invoke(type, root); }
            catch (Exception ex) { Debug.LogException(ex); }

            if (type == "session.closed")
            {
                string reason = Str(root, "reason");
                Teardown();
                SessionClosed?.Invoke(reason);
            }
        }

        private static void OnTranscriptDelta(JObject root, ref long lastEndMs, Action<string, bool> handler)
        {
            long start = (long)Num(root, "start_ms", -1);
            long end = (long)Num(root, "end_ms", start);
            bool newTurn = lastEndMs < 0 || (start >= 0 && start - lastEndMs > TurnGapMs);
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
                    DelegateTextDelta?.Invoke(id, Str(ev, "delta") ?? "");
                    break;
                case "response.output_item.done":
                    var item = Prop(ev, "item");
                    switch (Str(item, "type"))
                    {
                        case "function_call":
                            RunTool(id, Str(item, "call_id"), Str(item, "name"), Str(item, "arguments"));
                            break;
                        case "web_search_call":
                            WebSearchCalled?.Invoke(id, DescribeSearch(Prop(item, "action")));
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
                    Debug.LogException(ex, tool);
                    result = new JObject { ["ok"] = false, ["message"] = "The function threw an error: " + ex.Message };
                }
            }

            string output = result.ToString(Formatting.None);
            ToolCalled?.Invoke(delegationId, name, argumentsJson, output);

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
                DelegationStarted?.Invoke(id);
        }

        private void FinishDelegation(string id, bool succeeded)
        {
            m_PendingOutputs.Remove(id);
            if (m_Delegations.Remove(id))
                DelegationFinished?.Invoke(id, succeeded);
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
            MicLevel01 = m_MicClip != null && !m_MicMuted ? ToLevel01(MicRms()) : 0f;
            OutputLevel01 = m_OutputSource != null && m_OutputSource.isPlaying ? ToLevel01(OutputRms()) : 0f;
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
}
