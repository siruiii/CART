using UnityEngine;
using UnityEngine.InputSystem;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Toggles the <see cref="RoomTableDebug"/> view with a button: A on the right controller by default, and T on the
    /// keyboard in the Editor.
    /// </summary>
    [RequireComponent(typeof(RoomTableDebug))]
    public class RoomTableDebugInput : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Button that shows and hides the table debug view.")]
        private InputActionProperty m_ToggleAction = new InputActionProperty(CreateDefaultToggleAction());

        private RoomTableDebug m_Logic;

        /// <summary>Button that shows and hides the table debug view.</summary>
        public InputActionProperty toggleAction
        {
            get => m_ToggleAction;
            set => m_ToggleAction = value;
        }

        private void Awake()
        {
            m_Logic = GetComponent<RoomTableDebug>();
        }

        private void OnEnable()
        {
            var action = m_ToggleAction.action;
            if (action == null)
                return;
            action.performed += OnTogglePerformed;
            action.Enable();
        }

        private void OnDisable()
        {
            var action = m_ToggleAction.action;
            if (action == null)
                return;
            action.performed -= OnTogglePerformed;
            action.Disable();
        }

        private void OnTogglePerformed(InputAction.CallbackContext context)
        {
            m_Logic.Toggle();
        }

        private static InputAction CreateDefaultToggleAction()
        {
            var action = new InputAction("Toggle Table Debug", InputActionType.Button);
            action.AddBinding("<XRController>{RightHand}/primaryButton");
            action.AddBinding("<Keyboard>/t");
            return action;
        }
    }
}
