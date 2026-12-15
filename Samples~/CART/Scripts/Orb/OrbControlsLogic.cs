using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace XRC.Projects.CART
{
    /// <summary>
    /// State of the agent orb's controls: whether the orb is open (expanded into the pill with its toolbar) and the
    /// three toggles it offers, mute, pause and captions. The toggles only hold their state and raise events; wire the
    /// UnityEvents to whatever they should control (a voice session, a caption display).
    /// </summary>
    /// <remarks>
    /// Anything that keeps the orb open (the orb's hover, the toolbar's hover) reports itself with
    /// <see cref="SetHovered"/>. The orb opens while any of them hovers and closes <see cref="closeDelay"/> seconds
    /// after the last one leaves, so moving the ray from the orb onto a button does not close it.
    /// </remarks>
    public class OrbControlsLogic : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Muted at start.")]
        private bool m_Muted;

        [SerializeField]
        [Tooltip("Paused at start.")]
        private bool m_Paused;

        [SerializeField]
        [Tooltip("Captions on at start.")]
        private bool m_CaptionsOn = true;

        [SerializeField]
        [Tooltip("Seconds the pointer must rest on the orb before it opens, so pointing at it to grab it does not open it.")]
        private float m_OpenDelay = 0.35f;

        [SerializeField]
        [Tooltip("Seconds the orb stays open after the pointer leaves it and its toolbar.")]
        private float m_CloseDelay = 0.5f;

        [SerializeField]
        [Tooltip("Raised with the new value when mute is toggled.")]
        private UnityEvent<bool> m_OnMutedChanged = new UnityEvent<bool>();

        [SerializeField]
        [Tooltip("Raised with the new value when pause is toggled.")]
        private UnityEvent<bool> m_OnPausedChanged = new UnityEvent<bool>();

        [SerializeField]
        [Tooltip("Raised with the new value when captions are turned on or off.")]
        private UnityEvent<bool> m_OnCaptionsChanged = new UnityEvent<bool>();

        private readonly HashSet<object> m_Hovering = new HashSet<object>();
        private bool m_IsOpen;
        private bool m_CanOpen = true;
        private bool m_NeedsFreshHover;
        private float m_HoverSince = float.PositiveInfinity;
        private float m_CloseAt = float.PositiveInfinity;

        /// <summary>Raised when the orb opens (true) or closes (false).</summary>
        public event Action<bool> openChanged;

        /// <summary>Raised when mute, pause or captions change.</summary>
        public event Action stateChanged;

        /// <summary>Whether the microphone is muted.</summary>
        public bool muted
        {
            get => m_Muted;
            set => Set(ref m_Muted, value, m_OnMutedChanged);
        }

        /// <summary>Whether the conversation is paused.</summary>
        public bool paused
        {
            get => m_Paused;
            set => Set(ref m_Paused, value, m_OnPausedChanged);
        }

        /// <summary>Whether captions are shown.</summary>
        public bool captionsOn
        {
            get => m_CaptionsOn;
            set => Set(ref m_CaptionsOn, value, m_OnCaptionsChanged);
        }

        /// <summary>Seconds the pointer must rest on the orb before it opens.</summary>
        public float openDelay
        {
            get => m_OpenDelay;
            set => m_OpenDelay = Mathf.Max(0f, value);
        }

        /// <summary>Seconds the orb stays open after the pointer leaves it and its toolbar.</summary>
        public float closeDelay
        {
            get => m_CloseDelay;
            set => m_CloseDelay = Mathf.Max(0f, value);
        }

        /// <summary>Raised with the new value when mute is toggled.</summary>
        public UnityEvent<bool> onMutedChanged => m_OnMutedChanged;

        /// <summary>Raised with the new value when pause is toggled.</summary>
        public UnityEvent<bool> onPausedChanged => m_OnPausedChanged;

        /// <summary>Raised with the new value when captions are turned on or off.</summary>
        public UnityEvent<bool> onCaptionsChanged => m_OnCaptionsChanged;

        /// <summary>Whether the orb is open: expanded into the pill with its toolbar.</summary>
        public bool isOpen => m_IsOpen;

        /// <summary>
        /// Whether hovering may open the orb. Set to false while the orb is being moved: it closes and stays closed.
        /// Set back to true, it opens again only once the pointer has left the orb and come back, so letting go of it
        /// does not spring it open under the pointer.
        /// </summary>
        public bool canOpen
        {
            get => m_CanOpen;
            set
            {
                m_CanOpen = value;
                if (!value)
                    SetOpen(false);
                else
                    m_NeedsFreshHover = m_Hovering.Count > 0;
            }
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            // Opens once the pointer has rested on it a moment (a quick point-and-grab never opens it).
            if (!m_IsOpen && m_CanOpen && !m_NeedsFreshHover && m_Hovering.Count > 0 && now - m_HoverSince >= m_OpenDelay)
                SetOpen(true);
            if (m_IsOpen && m_Hovering.Count == 0 && now >= m_CloseAt)
                SetOpen(false);
        }

        private void OnDisable()
        {
            m_Hovering.Clear();
            SetOpen(false);
        }

        /// <summary>
        /// Reports whether <paramref name="source"/> (the orb's hover, the toolbar's hover) is hovering. The orb opens
        /// while any source hovers.
        /// </summary>
        /// <param name="source">The object reporting, used to tell sources apart.</param>
        /// <param name="hovering">Whether it hovers now.</param>
        public void SetHovered(object source, bool hovering)
        {
            if (source == null)
                return;
            if (hovering)
            {
                if (m_Hovering.Count == 0)
                    m_HoverSince = Time.unscaledTime;
                m_Hovering.Add(source);
                m_CloseAt = float.PositiveInfinity;
            }
            else if (m_Hovering.Remove(source) && m_Hovering.Count == 0)
            {
                m_CloseAt = Time.unscaledTime + m_CloseDelay;
                m_HoverSince = float.PositiveInfinity;
                m_NeedsFreshHover = false;   // the next hover may open it again
            }
        }

        /// <summary>Mutes or unmutes the microphone.</summary>
        public void ToggleMute() => muted = !muted;

        /// <summary>Pauses or resumes the conversation.</summary>
        public void TogglePause() => paused = !paused;

        /// <summary>Turns captions on or off.</summary>
        public void ToggleCaptions() => captionsOn = !captionsOn;

        private void Set(ref bool field, bool value, UnityEvent<bool> unityEvent)
        {
            if (field == value)
                return;
            field = value;
            stateChanged?.Invoke();
            unityEvent?.Invoke(value);
        }

        private void SetOpen(bool open)
        {
            if (m_IsOpen == open)
                return;
            m_IsOpen = open;
            openChanged?.Invoke(open);
        }
    }
}
