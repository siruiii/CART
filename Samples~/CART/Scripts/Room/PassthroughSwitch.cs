using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using XRC.Toolkit.Core;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Switches between VR (the camera's own background) and passthrough (the real world behind the scene).
    /// Change <see cref="Mode"/> in the Inspector, also during Play mode, or call <see cref="SetMode"/> from code.
    /// Adds the AR Foundation components it needs at runtime, so the shared rig stays unchanged, and registers
    /// with XRC Core's <see cref="PassthroughSupport"/> so the XRC settings panel shows and switches the same state.
    /// </summary>
    public class PassthroughSwitch : MonoBehaviour, IPassthroughSupport
    {
        public enum ViewMode { VR, Passthrough }

        [Tooltip("VR shows the camera's background; Passthrough shows the real world. Can be changed in Play mode.")]
        [SerializeField] private ViewMode m_Mode = ViewMode.VR;

        [Tooltip("Camera to show passthrough behind. Empty = Camera.main.")]
        [SerializeField] private Camera m_Camera;

        [Tooltip("Objects hidden in passthrough, e.g. the virtual floor or environment (drag Base Environment here).")]
        [SerializeField] private List<GameObject> m_HideInPassthrough = new List<GameObject>();

        private bool m_Initialized;
        private ViewMode m_Applied;
        private Color m_VRBackground;
        private ARCameraBackground m_ARCameraBackground;

        public ViewMode Mode
        {
            get => m_Mode;
            set => SetMode(value);
        }

        /// <inheritdoc />
        public bool passthroughEnabled
        {
            get => m_Mode == ViewMode.Passthrough;
            set => SetMode(value ? ViewMode.Passthrough : ViewMode.VR);
        }

        public void SetMode(ViewMode mode)
        {
            m_Mode = mode;
            Apply();
        }

        public void Toggle() => SetMode(m_Mode == ViewMode.VR ? ViewMode.Passthrough : ViewMode.VR);

        private void OnEnable() => PassthroughSupport.Register(this);

        private void OnDisable() => PassthroughSupport.Unregister(this);

        private void Start() => Apply();

        // Inspector edits during Play mode take effect immediately.
        private void OnValidate()
        {
            if (Application.isPlaying && m_Initialized && m_Mode != m_Applied)
                Apply();
        }

        private void Apply()
        {
            bool first = !m_Initialized;
            if (first && !Initialize())
                return;
            if (!first && m_Mode == m_Applied)
                return;

            bool passthrough = m_Mode == ViewMode.Passthrough;
            m_ARCameraBackground.enabled = passthrough;
            // Passthrough is composited behind the app wherever the camera clears to transparent black.
            m_Camera.backgroundColor = passthrough ? new Color(0f, 0f, 0f, 0f) : m_VRBackground;

            foreach (var go in m_HideInPassthrough)
                if (go != null)
                    go.SetActive(!passthrough);

            bool changed = !first && m_Applied != m_Mode;
            m_Applied = m_Mode;
            if (changed || first)
                PassthroughSupport.NotifyChanged();
        }

        private bool Initialize()
        {
            if (m_Camera == null)
                m_Camera = Camera.main;
            if (m_Camera == null)
            {
                Debug.LogWarning("[PassthroughSwitch] No camera found; assign one.", this);
                return false;
            }

            m_Initialized = true;
            m_VRBackground = m_Camera.backgroundColor;
            m_Camera.clearFlags = CameraClearFlags.SolidColor;

            if (!m_Camera.TryGetComponent<ARCameraManager>(out _))
                m_Camera.gameObject.AddComponent<ARCameraManager>();
            if (!m_Camera.TryGetComponent(out m_ARCameraBackground))
                m_ARCameraBackground = m_Camera.gameObject.AddComponent<ARCameraBackground>();
            if (FindAnyObjectByType<ARSession>() == null)
                gameObject.AddComponent<ARSession>();
            return true;
        }
    }
}
