using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Opens the agent orb when a controller ray or hand hovers it: reports the orb's hover to
    /// <see cref="OrbControlsLogic"/>. Uses the orb's interactable (the grab interactable <see cref="OrbPlacement"/>
    /// adds, or any other), and adds an <see cref="XRSimpleInteractable"/> when the orb has none.
    /// </summary>
    [RequireComponent(typeof(OrbControlsLogic))]
    public class OrbControlsInput : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Interactable whose hover opens the orb. Empty = the one on this GameObject, added if missing.")]
        private XRBaseInteractable m_Interactable;

        private OrbControlsLogic m_Logic;

        /// <summary>Interactable whose hover opens the orb.</summary>
        public XRBaseInteractable interactable
        {
            get => m_Interactable;
            set => m_Interactable = value;
        }

        private void Awake()
        {
            m_Logic = GetComponent<OrbControlsLogic>();
            if (m_Interactable == null && !TryGetComponent(out m_Interactable))
                m_Interactable = gameObject.AddComponent<XRSimpleInteractable>();   // registers the orb's collider
        }

        private void OnEnable()
        {
            m_Interactable.hoverEntered.AddListener(OnHoverChanged);
            m_Interactable.hoverExited.AddListener(OnHoverChanged);
        }

        private void OnDisable()
        {
            m_Interactable.hoverEntered.RemoveListener(OnHoverChanged);
            m_Interactable.hoverExited.RemoveListener(OnHoverChanged);
            m_Logic.SetHovered(this, false);
        }

        private void OnHoverChanged(BaseInteractionEventArgs args) => m_Logic.SetHovered(this, m_Interactable.isHovered);
    }
}
