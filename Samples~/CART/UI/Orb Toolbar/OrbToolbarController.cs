using System.Collections;
using UnityEngine;
using UnityEngine.UIElements;

namespace XRC.Projects.CART.UI
{
    /// <summary>
    /// The agent orb's toolbar: binds <c>OrbToolbar.uxml</c>'s mute, pause and captions buttons to
    /// <see cref="OrbControlsLogic"/>, swaps each button's icon and tooltip with its state, shows the toolbar when
    /// <see cref="OrbControlsFeedback"/> says the pill has formed, and keeps the orb open while the pointer is on it.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class OrbToolbarController : MonoBehaviour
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

        [SerializeField]
        [Tooltip("The orb's controls. Empty = found on a parent.")]
        private OrbControlsLogic m_Logic;

        [SerializeField]
        [Tooltip("The orb's feedback, which says when the toolbar is shown. Empty = found on a parent.")]
        private OrbControlsFeedback m_Feedback;

        private UIDocument m_Document;
        private VisualElement m_Root;
        private Button m_MuteButton, m_PauseButton, m_CaptionsButton;
        private VisualElement m_MuteIcon, m_PauseIcon, m_CaptionsIcon;

        /// <summary>The orb's controls the buttons toggle.</summary>
        public OrbControlsLogic logic
        {
            get => m_Logic;
            set => m_Logic = value;
        }

        /// <summary>The orb's feedback, which says when the toolbar is shown.</summary>
        public OrbControlsFeedback feedback
        {
            get => m_Feedback;
            set => m_Feedback = value;
        }

        private void OnEnable()
        {
            m_Document = GetComponent<UIDocument>();
            if (m_Logic == null)
                m_Logic = GetComponentInParent<OrbControlsLogic>();
            if (m_Feedback == null)
                m_Feedback = GetComponentInParent<OrbControlsFeedback>();
            if (m_Logic != null)
                m_Logic.stateChanged += Refresh;
            if (m_Feedback != null)
                m_Feedback.toolbarVisibleChanged += OnToolbarVisibleChanged;
            if (!TryBind())
                StartCoroutine(BindWhenReady());
        }

        private void OnDisable()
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
