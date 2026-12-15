using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Runs the live voice session for the agent orb and keeps it in step with the orb's controls
    /// (<see cref="OrbControlsLogic"/>): mute mutes the microphone in the session; pause closes the session (billing
    /// stops) and resume opens a new one whose instructions carry a memory of the conversation so far, so the model
    /// continues where it left off. The session pauses itself after a stretch of silence, and the pause button always
    /// shows whether the session is really open.
    /// </summary>
    public class OrbSessionController : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("The live voice session. Empty = found in the scene.")]
        private GptLiveSession m_Session;

        [SerializeField]
        [Tooltip("The orb's controls (mute, pause). Empty = the one on this GameObject.")]
        private OrbControlsLogic m_Controls;

        [SerializeField]
        [Tooltip("The conversation's topics, for the memory a resumed session starts with. Empty = the one on this GameObject.")]
        private OrbTopicsLogic m_Topics;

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

        /// <summary>The live voice session.</summary>
        public GptLiveSession session
        {
            get => m_Session;
            set => m_Session = value;
        }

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

        private void Awake()
        {
            if (m_Session == null)
                m_Session = FindAnyObjectByType<GptLiveSession>();
            if (m_Controls == null)
                m_Controls = GetComponent<OrbControlsLogic>();
            if (m_Topics == null)
                m_Topics = GetComponent<OrbTopicsLogic>();
        }

        private void OnEnable()
        {
            if (m_Session == null || m_Controls == null)
            {
                Debug.LogWarning("[OrbSessionController] Needs a GptLiveSession and an OrbControlsLogic.", this);
                return;
            }
            m_Controls.onMutedChanged.AddListener(OnMutedChanged);
            m_Controls.onPausedChanged.AddListener(OnPausedChanged);
            m_Session.SessionStarted += OnSessionStarted;
            m_Session.SessionClosed += OnSessionClosed;
            m_Session.InputTranscriptDelta += OnUserText;
            m_Session.OutputTranscriptDelta += OnModelText;
        }

        private void OnDisable()
        {
            if (m_Session == null || m_Controls == null)
                return;
            m_Controls.onMutedChanged.RemoveListener(OnMutedChanged);
            m_Controls.onPausedChanged.RemoveListener(OnPausedChanged);
            m_Session.SessionStarted -= OnSessionStarted;
            m_Session.SessionClosed -= OnSessionClosed;
            m_Session.InputTranscriptDelta -= OnUserText;
            m_Session.OutputTranscriptDelta -= OnModelText;
        }

        private void Start()
        {
            if (m_Session == null || m_Controls == null)
                return;
            if (m_ConnectOnStart && !m_Controls.paused)
                Resume();
            else
                SetPausedQuietly(true);   // the button offers resume
        }

        private void Update()
        {
            if (m_Session == null || !m_Session.IsConnected)
                return;
            float now = Time.unscaledTime;
            bool busy = m_Session.OutputLevel01 > 0.1f || m_Session.MicLevel01 > 0.3f || m_Session.ActiveDelegationCount > 0;
            if (busy)
                m_LastActivity = now;
            if (m_AutoPause && now - m_LastActivity > m_AutoPauseSeconds)
            {
                Debug.Log($"[OrbSessionController] {m_AutoPauseSeconds:0} s of silence: pausing to save tokens.", this);
                m_Controls.paused = true;
            }
        }

        /// <summary>Closes the session (billing stops), keeping the conversation for <see cref="Resume"/>.</summary>
        public void Pause()
        {
            if (m_Session != null && m_Session.Status != GptLiveSession.SessionStatus.Disconnected)
                m_Session.Disconnect();
        }

        /// <summary>Opens a session whose instructions carry the memory of the conversation so far.</summary>
        public void Resume()
        {
            if (m_Session == null || m_Session.Status != GptLiveSession.SessionStatus.Disconnected)
                return;
            if (string.IsNullOrEmpty(GptLiveSession.LoadApiKey()))
            {
                Debug.LogWarning("[OrbSessionController] No OpenAI API key: set OPENAI_API_KEY or put it in " +
                                 "UserSettings/openai_api_key.txt.", this);
                SetPausedQuietly(true);
                return;
            }
            m_Session.ExtraInstructions = MemoryBlock();
            m_LastActivity = Time.unscaledTime;
            m_Session.Connect();
        }

        // ---------- controls ----------

        private void OnMutedChanged(bool muted) => m_Session.MicMuted = muted;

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
            m_Session.MicMuted = m_Controls.muted;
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
