using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Follows the head's position and its turn left and right, but not its tilt up, down or sideways. Set it as a
    /// LazyFollow's target so what follows stays at the same height below the eyes and centred in front of the user,
    /// wherever they look: LazyFollow alone applies its offset in the head's full rotation, so looking down pulls the
    /// object down and looking up lifts it.
    /// </summary>
    [DefaultExecutionOrder(-100)]   // before LazyFollow reads it
    public class HeadLevelAnchor : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("The head to follow. Empty = the main camera.")]
        private Transform m_Head;

        /// <summary>The head to follow. Empty = the main camera.</summary>
        public Transform head
        {
            get => m_Head;
            set => m_Head = value;
        }

        private void Update() => Follow();

        private void LateUpdate() => Follow();

        private void Follow()
        {
            var target = m_Head != null ? m_Head : Camera.main != null ? Camera.main.transform : null;
            if (target == null)
                return;

            Vector3 forward = Vector3.ProjectOnPlane(target.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f)
                forward = Vector3.ProjectOnPlane(target.up, Vector3.up);   // looking straight up or down
            transform.SetPositionAndRotation(target.position, Quaternion.LookRotation(forward.normalized, Vector3.up));
        }
    }
}
