using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Where the agent orb is: following the user, held, or placed on the table. Grab the orb with a controller to
    /// move it. Released above the table (<see cref="RoomTable"/>), it snaps to a spot just above the tabletop and
    /// stays there; released anywhere else, it follows the user again. The orb's <see cref="LazyFollow"/> is on only
    /// while it follows. Held or on the table, the orb keeps turning to face the user.
    /// </summary>
    [DefaultExecutionOrder(-50)]   // adds the grab interactable before OrbControlsInput looks for one
    public class OrbPlacement : MonoBehaviour
    {
        /// <summary>Where the orb is.</summary>
        public enum State
        {
            /// <summary>Following the user with its LazyFollow.</summary>
            Following,

            /// <summary>Held by a controller or hand.</summary>
            Held,

            /// <summary>Placed on the table.</summary>
            OnTable,
        }

        [SerializeField]
        [Tooltip("The room's table. Empty = found in the scene.")]
        private RoomTable m_RoomTable;

        [SerializeField]
        [Tooltip("Gap between the tabletop and the bottom of the orb when it is placed on the table, in metres.")]
        private float m_HeightAboveTable = 0.06f;

        [SerializeField]
        [Tooltip("How far inside the table's edges the orb is placed, in metres.")]
        private float m_EdgeMargin = 0.08f;

        [SerializeField]
        [Tooltip("Put the orb on the table when the scene starts, once the room table has laid out its objects.")]
        private bool m_PlaceOnTableAtStart = true;

        [SerializeField]
        [Tooltip("At start, where the orb is placed relative to the table's centre, in metres, as seen from the user: " +
                 "x to the right, y towards the user (in front of the row of objects). Kept inside the table's edges.")]
        private Vector2 m_StartOffset = new Vector2(0.15f, 0.18f);

        [SerializeField]
        [Tooltip("Turn the orb to face the user while it is held or on the table.")]
        private bool m_FaceUser = true;

        [SerializeField]
        [Tooltip("UI documents on the orb whose buttons must be pressable, such as its toolbar. Their colliders are " +
                 "registered with the orb's grab interactable, so a ray at the UI presses it instead of grabbing the orb. " +
                 "Empty = the UI documents under the orb.")]
        private UIDocument[] m_UIDocuments;

        private XRGrabInteractable m_Grab;
        private LazyFollow m_LazyFollow;
        private OrbControlsLogic m_Logic;
        private OrbControlsFeedback m_Shape;
        private readonly List<NearFarInteractor> m_Interactors = new List<NearFarInteractor>();
        private float m_NextInteractorSearch;
        private State m_State = State.Following;

        /// <summary>Raised when the orb starts following, is grabbed, or is placed on the table.</summary>
        public event Action<State> stateChanged;

        /// <summary>The room's table.</summary>
        public RoomTable roomTable
        {
            get => m_RoomTable;
            set => m_RoomTable = value;
        }

        /// <summary>Gap between the tabletop and the bottom of the orb when it is on the table, in metres.</summary>
        public float heightAboveTable
        {
            get => m_HeightAboveTable;
            set => m_HeightAboveTable = value;
        }

        /// <summary>How far inside the table's edges the orb is placed, in metres.</summary>
        public float edgeMargin
        {
            get => m_EdgeMargin;
            set => m_EdgeMargin = value;
        }

        /// <summary>Whether the orb is put on the table when the scene starts.</summary>
        public bool placeOnTableAtStart
        {
            get => m_PlaceOnTableAtStart;
            set => m_PlaceOnTableAtStart = value;
        }

        /// <summary>
        /// At start, where the orb is placed relative to the table's centre, in metres, as seen from the user:
        /// x to the right, y towards the user.
        /// </summary>
        public Vector2 startOffset
        {
            get => m_StartOffset;
            set => m_StartOffset = value;
        }

        /// <summary>Whether the orb turns to face the user while held or on the table.</summary>
        public bool faceUser
        {
            get => m_FaceUser;
            set => m_FaceUser = value;
        }

        /// <summary>Where the orb is.</summary>
        public State state => m_State;

        private void Awake()
        {
            if (m_RoomTable == null)
                m_RoomTable = FindAnyObjectByType<RoomTable>();
            m_LazyFollow = GetComponent<LazyFollow>();
            m_Logic = GetComponent<OrbControlsLogic>();
            m_Shape = GetComponent<OrbControlsFeedback>();

            if (!TryGetComponent(out m_Grab))
            {
                m_Grab = gameObject.AddComponent<XRGrabInteractable>();   // adds a Rigidbody
                m_Grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
                m_Grab.trackRotation = false;      // the orb keeps facing the user
                m_Grab.throwOnDetach = false;
                m_Grab.useDynamicAttach = true;    // moves from where it was grabbed, without jumping to the hand

                // Grab by the orb itself; the UI documents' colliders are added once Unity has made them (LateUpdate).
                if (TryGetComponent<Collider>(out var own))
                {
                    m_Grab.colliders.Clear();
                    m_Grab.colliders.Add(own);
                    m_Grab.enabled = false;        // registers again with only the orb's collider
                    m_Grab.enabled = true;
                }
            }
            if (TryGetComponent<Rigidbody>(out var body))
            {
                body.isKinematic = true;
                body.useGravity = false;
            }
            if (m_UIDocuments == null || m_UIDocuments.Length == 0)
                m_UIDocuments = GetComponentsInChildren<UIDocument>(true);
        }

        private void OnEnable()
        {
            m_Grab.selectEntered.AddListener(OnGrabbed);
            m_Grab.selectExited.AddListener(OnReleased);
            SetState(m_State, true);
        }

        private void Start()
        {
            if (!m_PlaceOnTableAtStart || m_RoomTable == null)
                return;
            if (m_RoomTable.hasPlacedObjects)
                PlaceAtStart(m_RoomTable.layoutForward);
            else
                m_RoomTable.objectsPlaced += PlaceAtStart;
        }

        private void OnDisable()
        {
            m_Grab.selectEntered.RemoveListener(OnGrabbed);
            m_Grab.selectExited.RemoveListener(OnReleased);
        }

        private void OnDestroy()
        {
            if (m_RoomTable != null)
                m_RoomTable.objectsPlaced -= PlaceAtStart;
        }

        // In front of the row of objects and a little to the user's right.
        private void PlaceAtStart(Vector3 awayFromUser)
        {
            m_RoomTable.objectsPlaced -= PlaceAtStart;
            if (m_State != State.Following || !m_RoomTable.HasTable)
                return;   // the user has already grabbed or placed it
            Vector3 right = Vector3.Cross(Vector3.up, awayFromUser);
            Vector3 spot = m_RoomTable.TablePose.position + right * m_StartOffset.x - awayFromUser * m_StartOffset.y;
            PlaceOnTableAt(spot);
            Debug.Log($"[OrbPlacement] Orb placed on the table, {m_StartOffset.x:0.00} m right of its centre and " +
                      $"{m_StartOffset.y:0.00} m towards the user, at {transform.position}.", this);
        }

        // The grip grabs the orb even where its buttons are. A ray on a UI document works only the UI: XRI does not
        // offer the orb behind it as something to grab, so the grip would do nothing there. So when a grip is pressed
        // while a ray ends on the orb's UI, the grab is started here. The trigger still presses the buttons.
        private void Update()
        {
            if (m_Grab == null || m_Grab.isSelected || m_Grab.interactionManager == null)
                return;
            if (Time.unscaledTime >= m_NextInteractorSearch)
            {
                m_NextInteractorSearch = Time.unscaledTime + 2f;   // hands and controllers can come and go
                m_Interactors.Clear();
                m_Interactors.AddRange(FindObjectsByType<NearFarInteractor>(FindObjectsSortMode.None));
            }
            foreach (var interactor in m_Interactors)
            {
                if (interactor == null || !interactor.isActiveAndEnabled || interactor.hasSelection)
                    continue;
                if (!interactor.selectInput.ReadWasPerformedThisFrame())
                    continue;
                if (interactor.TryGetCurveEndPoint(out var point) != EndPointType.UI || !IsOnOrb(point))
                    continue;
                m_Grab.interactionManager.SelectEnter((IXRSelectInteractor)interactor, (IXRSelectInteractable)m_Grab);
                return;
            }
        }

        // Whether a point is on the orb or its pill (or just in front of it, where the toolbar is).
        private bool IsOnOrb(Vector3 point)
        {
            float radius = m_Shape != null && m_Shape.shapeRadius > 0f ? m_Shape.shapeRadius : 0.5f * transform.lossyScale.x;
            float half = m_Shape != null ? m_Shape.shapeHalfLength : 0f;
            Vector3 rel = point - transform.position;
            float along = Mathf.Clamp(Vector3.Dot(rel, transform.right), -half, half);
            return (rel - transform.right * along).magnitude <= radius + 0.03f;
        }

        private void LateUpdate()
        {
            RegisterUIColliders();
            if (!m_FaceUser || m_State == State.Following)
                return;
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null)
                return;
            // Face the eyes as LazyFollow's Look At does: forward points away from the user.
            Vector3 away = transform.position - head.position;
            if (away.sqrMagnitude > 1e-6f)
                transform.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);
        }

        /// <summary>Puts the orb back to following the user.</summary>
        public void Follow() => SetState(State.Following);

        // A ray at a UI document on the orb would otherwise target the orb's grab interactable behind it and never
        // press the UI: XRI hands a hit to UI Toolkit only when the nearest collider of the targeted interactable
        // carries a UI document. So each document's collider (which Unity makes, and may make anew) joins the grab
        // interactable's colliders, as XRC's PanelContainer does for its panels. A changed list takes effect when
        // the interactable registers again.
        private void RegisterUIColliders()
        {
            if (m_Grab == null || m_UIDocuments == null)
                return;
            bool changed = m_Grab.colliders.RemoveAll(c => c == null) > 0;
            foreach (var document in m_UIDocuments)
            {
                if (document == null || !document.TryGetComponent<Collider>(out var collider))
                    continue;
                if (m_Grab.colliders.Contains(collider))
                    continue;
                m_Grab.colliders.Add(collider);
                changed = true;
            }
            if (!changed)
                return;
            var manager = m_Grab.interactionManager;
            if (manager == null || !manager.IsRegistered((IXRInteractable)m_Grab))
                return;
            manager.UnregisterInteractable((IXRInteractable)m_Grab);
            manager.RegisterInteractable((IXRInteractable)m_Grab);
        }

        /// <summary>Places the orb on the table above the nearest point to where it is, if there is a table.</summary>
        /// <returns><see langword="true"/> if it was placed.</returns>
        public bool PlaceOnTable() => PlaceOnTableAt(transform.position);

        /// <summary>Places the orb on the table above the nearest point to <paramref name="world"/>, if there is a table.</summary>
        /// <param name="world">A point in world space; the orb goes to the tabletop under it, kept inside the edges.</param>
        /// <returns><see langword="true"/> if it was placed.</returns>
        public bool PlaceOnTableAt(Vector3 world)
        {
            if (m_RoomTable == null || !m_RoomTable.HasTable)
                return false;
            m_RoomTable.TryGetPointAbove(world, m_EdgeMargin, out var onTable);
            float radius = 0.5f * transform.lossyScale.x;
            transform.position = onTable + m_RoomTable.Table.normal * (m_HeightAboveTable + radius);
            SetState(State.OnTable);
            return true;
        }

        private void OnGrabbed(SelectEnterEventArgs args) => SetState(State.Held);

        private void OnReleased(SelectExitEventArgs args)
        {
            if (m_Grab.isSelected)
                return;   // still held by the other hand
            bool aboveTable = m_RoomTable != null && m_RoomTable.TryGetPointAbove(transform.position, m_EdgeMargin, out _);
            if (!aboveTable || !PlaceOnTable())
                SetState(State.Following);
        }

        private void SetState(State next, bool force = false)
        {
            if (m_State == next && !force)
                return;
            m_State = next;
            if (m_LazyFollow != null)
            {
                // Snap into place only at start; coming back from the table or the hand, glide.
                if (!force)
                    m_LazyFollow.snapOnEnable = false;
                m_LazyFollow.enabled = next == State.Following;
            }
            if (m_Logic != null)
                m_Logic.canOpen = next != State.Held;   // no menu while it is being moved
            stateChanged?.Invoke(next);
        }
    }
}
