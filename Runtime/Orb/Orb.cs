using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace cart_sw2449
{
    /// <summary>
    /// The agent orb: where it is (following the user, held, or on the table), its opening into a pill with a toolbar,
    /// and its shadow. <see cref="OrbTopics"/> adds the colors inside it, and <c>OrbUI</c> its toolbar and captions.
    /// </summary>
    /// <remarks>
    /// Sits on the orb's GameObject. A <see cref="LazyFollow"/> on the same object makes it follow the user, with the
    /// head anchor's object as its target.
    /// </remarks>
    [DefaultExecutionOrder(40)]   // after LazyFollow has moved the orb, before OrbTopics draws in its shape
    public class Orb : AgentPartHost
    {
        [SerializeField]
        [Tooltip("The room, for its table. Empty = found in the scene.")]
        private Room m_Room;

        [SerializeField]
        [Tooltip("The level point at the user's head that the orb follows.")]
        private HeadLevelAnchor m_HeadAnchor = new HeadLevelAnchor();

        [SerializeField]
        [Tooltip("Where the orb is: following the user, held, or on the table.")]
        private OrbPlacement m_Placement = new OrbPlacement();

        [SerializeField]
        [Tooltip("Whether the orb is open, and its mute, pause and captions toggles.")]
        private OrbControlsLogic m_Controls = new OrbControlsLogic();

        [SerializeField]
        [Tooltip("How the orb looks as it opens into the pill with its toolbar.")]
        private OrbControlsFeedback m_ControlsFeedback = new OrbControlsFeedback();

        [SerializeField]
        [Tooltip("What opens the orb.")]
        private OrbControlsInput m_ControlsInput = new OrbControlsInput();

        [SerializeField]
        [Tooltip("The orb's soft shadow, and its glow reflected on the surface below it.")]
        private OrbShadow m_Shadow = new OrbShadow();

        /// <summary>The room, for its table.</summary>
        public Room room
        {
            get => m_Room;
            set => m_Room = value;
        }

        /// <summary>The level point at the user's head that the orb follows.</summary>
        public HeadLevelAnchor headAnchor => m_HeadAnchor;

        /// <summary>Where the orb is: following the user, held, or on the table.</summary>
        public OrbPlacement placement => m_Placement;

        /// <summary>Whether the orb is open, and its mute, pause and captions toggles.</summary>
        public OrbControlsLogic controls => m_Controls;

        /// <summary>How the orb looks as it opens into the pill with its toolbar.</summary>
        public OrbControlsFeedback controlsFeedback => m_ControlsFeedback;

        /// <summary>What opens the orb.</summary>
        public OrbControlsInput controlsInput => m_ControlsInput;

        /// <summary>The orb's soft shadow, and its glow reflected on the surface below it.</summary>
        public OrbShadow shadow => m_Shadow;

        /// <inheritdoc/>
        protected override void Awake()
        {
            if (m_Room == null)
                m_Room = FindAnyObjectByType<Room>();
            base.Awake();
        }

        /// <inheritdoc/>
        // The placement adds the grab interactable before the input looks for one.
        protected override AgentPart[] ListParts() =>
            new AgentPart[] { m_HeadAnchor, m_Placement, m_Controls, m_ControlsFeedback, m_ControlsInput, m_Shadow };
    }

    /// <summary>
    /// Keeps an object at the head's position and its turn left and right, but not its tilt up, down or sideways. Set it as a
    /// LazyFollow's target so what follows stays at the same height below the eyes and centred in front of the user,
    /// wherever they look: LazyFollow alone applies its offset in the head's full rotation, so looking down pulls the
    /// object down and looking up lifts it.
    /// </summary>
    [Serializable]
    public class HeadLevelAnchor : AgentPart
    {
        [SerializeField]
        [Tooltip("Object kept at the head, level: the orb's LazyFollow target.")]
        private Transform m_Anchor;

        [SerializeField]
        [Tooltip("The head to follow. Empty = the main camera.")]
        private Transform m_Head;

        /// <summary>The head to follow. Empty = the main camera.</summary>
        public Transform head
        {
            get => m_Head;
            set => m_Head = value;
        }

        /// <summary>Object kept at the head, level: the orb's LazyFollow target.</summary>
        public Transform anchor
        {
            get => m_Anchor;
            set => m_Anchor = value;
        }

        protected internal override void Update() => Follow();

        protected internal override void LateUpdate() => Follow();

        private void Follow()
        {
            var target = m_Head != null ? m_Head : Camera.main != null ? Camera.main.transform : null;
            if (target == null || m_Anchor == null)
                return;

            Vector3 forward = Vector3.ProjectOnPlane(target.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f)
                forward = Vector3.ProjectOnPlane(target.up, Vector3.up);   // looking straight up or down
            m_Anchor.SetPositionAndRotation(target.position, Quaternion.LookRotation(forward.normalized, Vector3.up));
        }
    }

    /// <summary>
    /// Where the agent orb is: following the user, held, or placed on the table. Grab the orb with a controller to
    /// move it. Released above the table (<see cref="RoomTable"/>), it snaps to a spot just above the tabletop and
    /// stays there; released anywhere else, it follows the user again. The orb's <see cref="LazyFollow"/> is on only
    /// while it follows. Held or on the table, the orb keeps turning to face the user.
    /// </summary>
    [Serializable]
    public class OrbPlacement : AgentPart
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

        [NonSerialized] private RoomTable m_RoomTable;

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
        [NonSerialized] private OrbControlsLogic m_Logic;
        [NonSerialized] private OrbControlsFeedback m_Shape;
        private readonly List<NearFarInteractor> m_Interactors = new List<NearFarInteractor>();
        private float m_NextInteractorSearch;
        private State m_State = State.Following;

        /// <summary>Raised when the orb starts following, is grabbed, or is placed on the table.</summary>
        public event Action<State> stateChanged;

        /// <summary>The room's table, or null if the scene has no <see cref="Room"/>.</summary>
        public RoomTable roomTable => m_RoomTable;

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

        /// <summary>
        /// UI documents on the orb whose buttons must be pressable, such as its toolbar. Their colliders are registered
        /// with the orb's grab interactable, so a ray at the UI presses it instead of grabbing the orb. Empty = the UI
        /// documents under the orb.
        /// </summary>
        public UIDocument[] uiDocuments
        {
            get => m_UIDocuments;
            set => m_UIDocuments = value;
        }

        protected internal override void Awake()
        {
            var orb = (Orb)host;
            m_RoomTable = orb.room != null ? orb.room.table : null;
            m_LazyFollow = GetComponent<LazyFollow>();
            m_Logic = orb.controls;
            m_Shape = orb.controlsFeedback;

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

        protected internal override void OnEnable()
        {
            m_Grab.selectEntered.AddListener(OnGrabbed);
            m_Grab.selectExited.AddListener(OnReleased);
            SetState(m_State, true);
        }

        protected internal override void Start()
        {
            if (!m_PlaceOnTableAtStart || m_RoomTable == null)
                return;
            if (m_RoomTable.hasPlacedObjects)
                PlaceAtStart(m_RoomTable.layoutForward);
            else
                m_RoomTable.objectsPlaced += PlaceAtStart;
        }

        protected internal override void OnDisable()
        {
            m_Grab.selectEntered.RemoveListener(OnGrabbed);
            m_Grab.selectExited.RemoveListener(OnReleased);
        }

        protected internal override void OnDestroy()
        {
            if (m_RoomTable != null)
                m_RoomTable.objectsPlaced -= PlaceAtStart;
        }

        // In front of the row of objects and a little to the user's right.
        private void PlaceAtStart(Vector3 awayFromUser)
        {
            m_RoomTable.objectsPlaced -= PlaceAtStart;
            if (m_State != State.Following || !m_RoomTable.hasTable)
                return;   // the user has already grabbed or placed it
            Vector3 right = Vector3.Cross(Vector3.up, awayFromUser);
            Vector3 spot = m_RoomTable.tablePose.position + right * m_StartOffset.x - awayFromUser * m_StartOffset.y;
            PlaceOnTableAt(spot);
            Debug.Log($"[OrbPlacement] Orb placed on the table, {m_StartOffset.x:0.00} m right of its centre and " +
                      $"{m_StartOffset.y:0.00} m towards the user, at {transform.position}.", host);
        }

        // The grip grabs the orb even where its buttons are. A ray on a UI document works only the UI: XRI does not
        // offer the orb behind it as something to grab, so the grip would do nothing there. So when a grip is pressed
        // while a ray ends on the orb's UI, the grab is started here. The trigger still presses the buttons.
        protected internal override void Update()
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

        protected internal override void LateUpdate()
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
            if (m_RoomTable == null || !m_RoomTable.hasTable)
                return false;
            m_RoomTable.TryGetPointAbove(world, m_EdgeMargin, out var onTable);
            float radius = 0.5f * transform.lossyScale.x;
            transform.position = onTable + m_RoomTable.table.normal * (m_HeightAboveTable + radius);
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
    [Serializable]
    public class OrbControlsLogic : AgentPart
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

        protected internal override void Update()
        {
            float now = Time.unscaledTime;
            // Opens once the pointer has rested on it a moment (a quick point-and-grab never opens it).
            if (!m_IsOpen && m_CanOpen && !m_NeedsFreshHover && m_Hovering.Count > 0 && now - m_HoverSince >= m_OpenDelay)
                SetOpen(true);
            if (m_IsOpen && m_Hovering.Count == 0 && now >= m_CloseAt)
                SetOpen(false);
        }

        protected internal override void OnDisable()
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

    /// <summary>
    /// Shows the agent orb opening: the pearl sphere stretches into a pill while <see cref="OrbControlsLogic.isOpen"/>,
    /// and the toolbar appears on the pill's front once it has formed. Draws the orb with the
    /// <c>CART/PearlPill</c> shader on a cube that bounds the shape, in place of the orb's own sphere renderer.
    /// While open it holds a <see cref="LazyFollow"/> on the orb still, so the buttons stay under the pointer.
    /// </summary>
    [Serializable]
    public class OrbControlsFeedback : AgentPart
    {
        [SerializeField]
        [Tooltip("Material with the CART/PearlPill shader (PearlPill). Drawn in place of the orb's sphere.")]
        private Material m_PillMaterial;

        [SerializeField]
        [Tooltip("Width of the open pill, in metres. Make it a little wider than the toolbar so the pearl frames it.")]
        private float m_OpenWidth = 0.15f;

        [SerializeField]
        [Tooltip("Height of the open pill, in metres. Make it a little taller than the toolbar.")]
        private float m_OpenHeight = 0.05f;

        [SerializeField]
        [Tooltip("Seconds the orb takes to open into the pill or close back into a sphere.")]
        private float m_MorphSeconds = 0.35f;

        [SerializeField]
        [Tooltip("The toolbar's UI document object. Placed on the pill's front, facing the user, at its natural size.")]
        private Transform m_Toolbar;

        [SerializeField]
        [Tooltip("Gap between the pill's front and the toolbar, in metres.")]
        private float m_ToolbarGap = 0.004f;

        [SerializeField]
        [Tooltip("Moves the toolbar up (positive) or down on the pill, in metres, to centre the icons by eye.")]
        private float m_ToolbarRaise = 0.002f;

        [SerializeField]
        [Tooltip("Stop a LazyFollow on the orb from moving it while it is open, so the buttons stay under the pointer.")]
        private bool m_HoldStillWhileOpen = true;

        private static readonly int k_Radius = Shader.PropertyToID("_Radius");
        private static readonly int k_HalfLength = Shader.PropertyToID("_HalfLength");

        [NonSerialized] private OrbControlsLogic m_Logic;
        private LazyFollow m_LazyFollow;
        private LazyFollow.PositionFollowMode m_FollowPosition;
        private LazyFollow.RotationFollowMode m_FollowRotation;
        private Transform m_Shell;
        private Renderer m_ShellRenderer;
        private MaterialPropertyBlock m_Block;
        private float m_Progress;
        private bool m_ToolbarVisible;
        private float m_ExtraOpenWidth;
        private CapsuleCollider m_Collider;

        /// <summary>Raised when the toolbar should appear (the pill has formed) or disappear (the orb starts closing).</summary>
        public event Action<bool> toolbarVisibleChanged;

        /// <summary>Material with the CART/PearlPill shader, drawn in place of the orb's sphere.</summary>
        public Material pillMaterial
        {
            get => m_PillMaterial;
            set => m_PillMaterial = value;
        }

        /// <summary>Width of the open pill, in metres.</summary>
        public float openWidth
        {
            get => m_OpenWidth;
            set => m_OpenWidth = value;
        }

        /// <summary>Height of the open pill, in metres.</summary>
        public float openHeight
        {
            get => m_OpenHeight;
            set => m_OpenHeight = value;
        }

        /// <summary>Seconds the orb takes to open or close.</summary>
        public float morphSeconds
        {
            get => m_MorphSeconds;
            set => m_MorphSeconds = value;
        }

        /// <summary>The toolbar's UI document object, placed on the pill's front.</summary>
        public Transform toolbar
        {
            get => m_Toolbar;
            set => m_Toolbar = value;
        }

        /// <summary>Gap between the pill's front and the toolbar, in metres.</summary>
        public float toolbarGap
        {
            get => m_ToolbarGap;
            set => m_ToolbarGap = value;
        }

        /// <summary>Moves the toolbar up (positive) or down on the pill, in metres.</summary>
        public float toolbarRaise
        {
            get => m_ToolbarRaise;
            set => m_ToolbarRaise = value;
        }

        /// <summary>Whether a LazyFollow on the orb is held still while the orb is open.</summary>
        public bool holdStillWhileOpen
        {
            get => m_HoldStillWhileOpen;
            set => m_HoldStillWhileOpen = value;
        }

        /// <summary>Whether the toolbar is shown.</summary>
        public bool toolbarVisible => m_ToolbarVisible;

        /// <summary>
        /// Extra width of the open pill for content on the buttons' left, such as the conversation's topics, in metres.
        /// The pill grows by this much and the toolbar moves right by half of it.
        /// </summary>
        public float extraOpenWidth
        {
            get => m_ExtraOpenWidth;
            set => m_ExtraOpenWidth = Mathf.Max(0f, value);
        }

        /// <summary>Full width of the open pill, in metres: the buttons' width plus <see cref="extraOpenWidth"/>.</summary>
        public float fullOpenWidth => m_OpenWidth + m_ExtraOpenWidth;

        /// <summary>How far the orb has opened into the pill, eased: 0 a sphere, 1 the full pill.</summary>
        public float openProgress { get; private set; }

        /// <summary>The orb's current radius in metres: the sphere's when closed, the pill's when open.</summary>
        public float shapeRadius { get; private set; }

        /// <summary>
        /// Half the length of the pill's straight middle in metres, along the orb's right axis; 0 while closed.
        /// </summary>
        public float shapeHalfLength { get; private set; }

        protected internal override void Awake()
        {
            m_Logic = ((Orb)host).controls;
            m_LazyFollow = GetComponent<LazyFollow>();
            m_Collider = GetComponent<CapsuleCollider>();
            m_Block = new MaterialPropertyBlock();

            if (m_PillMaterial == null)
            {
                Debug.LogWarning("[OrbControlsFeedback] Assign the PearlPill material; the orb will not change shape.", host);
                return;
            }

            // Draw the shape on a cube that bounds it, in place of the orb's own sphere.
            if (TryGetComponent<MeshRenderer>(out var sphere))
                sphere.enabled = false;
            var shell = new GameObject("Pearl Shell");
            m_Shell = shell.transform;
            m_Shell.SetParent(transform, false);
            shell.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            m_ShellRenderer = shell.AddComponent<MeshRenderer>();
            m_ShellRenderer.sharedMaterial = m_PillMaterial;
            m_ShellRenderer.shadowCastingMode = ShadowCastingMode.Off;
            m_ShellRenderer.receiveShadows = false;
        }

        protected internal override void OnEnable()
        {
            m_Logic.openChanged += OnOpenChanged;
            SetToolbarVisible(false);
        }

        protected internal override void OnDisable()
        {
            m_Logic.openChanged -= OnOpenChanged;
        }

        protected internal override void LateUpdate()
        {
            bool open = m_Logic.isOpen;
            m_Progress = Mathf.MoveTowards(m_Progress, open ? 1f : 0f, Time.unscaledDeltaTime / Mathf.Max(0.01f, m_MorphSeconds));
            float e = Mathf.SmoothStep(0f, 1f, m_Progress);

            // The orb's sphere mesh is 1 unit across, so its world diameter is the orb's scale.
            float scale = Mathf.Max(1e-4f, transform.lossyScale.x);
            float closedRadius = 0.5f * scale;
            float radius = Mathf.Lerp(closedRadius, m_OpenHeight * 0.5f, e);
            float width = Mathf.Max(2f * radius, Mathf.Lerp(2f * closedRadius, fullOpenWidth, e));
            float half = Mathf.Max(0f, width * 0.5f - radius);
            shapeRadius = radius;
            shapeHalfLength = half;
            openProgress = e;

            if (m_Collider != null)
            {
                // The orb's hit area follows its shape: in the pill it sits behind the toolbar, so rays reach the
                // buttons, and still covers the whole pill for hovering.
                m_Collider.direction = 0;   // along the orb's right axis, the pill's length
                m_Collider.radius = radius / scale;
                m_Collider.height = 2f * (half + radius) / scale;
            }

            if (m_Shell != null)
            {
                m_Shell.localScale = new Vector3(2f * (half + radius), 2f * radius, 2f * radius) * (1.01f / scale);
                m_ShellRenderer.GetPropertyBlock(m_Block);
                m_Block.SetFloat(k_Radius, radius);
                m_Block.SetFloat(k_HalfLength, half);
                m_ShellRenderer.SetPropertyBlock(m_Block);
            }

            if (m_Toolbar != null)
            {
                // The orb's forward points away from the user (LazyFollow's look-at), so the front is -Z.
                // The buttons sit at the right end; extra width for other content (topics) opens on their left.
                m_Toolbar.localPosition = new Vector3(m_ExtraOpenWidth * 0.5f, m_ToolbarRaise, -(m_OpenHeight * 0.5f + m_ToolbarGap)) / scale;
                m_Toolbar.localRotation = Quaternion.identity;
                m_Toolbar.localScale = Vector3.one / scale;
            }

            if (open && !m_ToolbarVisible && m_Progress >= 0.85f)
                SetToolbarVisible(true);
        }

        private void OnOpenChanged(bool open)
        {
            if (!open)
                SetToolbarVisible(false);
            HoldStill(open);
        }

        private void HoldStill(bool hold)
        {
            if (!m_HoldStillWhileOpen || m_LazyFollow == null)
                return;
            if (hold)
            {
                m_FollowPosition = m_LazyFollow.positionFollowMode;
                m_FollowRotation = m_LazyFollow.rotationFollowMode;
                m_LazyFollow.positionFollowMode = LazyFollow.PositionFollowMode.None;
                m_LazyFollow.rotationFollowMode = LazyFollow.RotationFollowMode.None;
            }
            else
            {
                m_LazyFollow.positionFollowMode = m_FollowPosition;
                m_LazyFollow.rotationFollowMode = m_FollowRotation;
            }
        }

        private void SetToolbarVisible(bool visible)
        {
            if (m_ToolbarVisible == visible)
                return;
            m_ToolbarVisible = visible;
            toolbarVisibleChanged?.Invoke(visible);
        }
    }

    /// <summary>
    /// Opens the agent orb when a controller ray or hand hovers it: reports the orb's hover to
    /// <see cref="OrbControlsLogic"/>. Uses the orb's interactable (the grab interactable <see cref="OrbPlacement"/>
    /// adds, or any other), and adds an <see cref="XRSimpleInteractable"/> when the orb has none.
    /// </summary>
    [Serializable]
    public class OrbControlsInput : AgentPart
    {
        [SerializeField]
        [Tooltip("Interactable whose hover opens the orb. Empty = the one on the orb, added if missing.")]
        private XRBaseInteractable m_Interactable;

        [NonSerialized] private OrbControlsLogic m_Logic;

        /// <summary>Interactable whose hover opens the orb.</summary>
        public XRBaseInteractable interactable
        {
            get => m_Interactable;
            set => m_Interactable = value;
        }

        protected internal override void Awake()
        {
            m_Logic = ((Orb)host).controls;
            if (m_Interactable == null && !TryGetComponent(out m_Interactable))
                m_Interactable = gameObject.AddComponent<XRSimpleInteractable>();   // registers the orb's collider
        }

        protected internal override void OnEnable()
        {
            m_Interactable.hoverEntered.AddListener(OnHoverChanged);
            m_Interactable.hoverExited.AddListener(OnHoverChanged);
        }

        protected internal override void OnDisable()
        {
            m_Interactable.hoverEntered.RemoveListener(OnHoverChanged);
            m_Interactable.hoverExited.RemoveListener(OnHoverChanged);
            m_Logic.SetHovered(this, false);
        }

        private void OnHoverChanged(BaseInteractionEventArgs args) => m_Logic.SetHovered(this, m_Interactable.isHovered);
    }

    /// <summary>
    /// A soft contact shadow under the agent orb, on the surface below it: the real table (through
    /// <see cref="RoomTable"/>'s tabletop collider), the virtual floor, or another collider that is not an
    /// interactable (it never falls on objects people pick up, such as the Interactable). Follows the orb's shape
    /// from <see cref="OrbControlsFeedback"/>, so it stretches into a pill when the orb opens, and grows softer, wider
    /// and fainter the higher the orb floats above the surface.
    /// </summary>
    [Serializable]
    public class OrbShadow : AgentPart
    {
        [SerializeField]
        [Tooltip("Material with the CART/SoftShadow shader (OrbShadow).")]
        private Material m_ShadowMaterial;

        [NonSerialized] private OrbControlsFeedback m_Feedback;

        [SerializeField]
        [Tooltip("Layers the shadow can fall on.")]
        private LayerMask m_SurfaceLayers = ~0;

        [SerializeField]
        [Tooltip("Height above a surface, in metres, at which the shadow has faded out.")]
        private float m_MaxHeight = 1.2f;

        [SerializeField]
        [Tooltip("Darkness of the shadow right under the orb, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_Opacity = 0.45f;

        [SerializeField]
        [Tooltip("Blur of the shadow's edge when the orb touches the surface, in metres.")]
        private float m_BaseBlur = 0.01f;

        [SerializeField]
        [Tooltip("Extra blur per metre of height.")]
        private float m_BlurPerMetre = 0.12f;

        [SerializeField]
        [Tooltip("How much wider the shadow gets per metre of height, as a fraction of the orb's size.")]
        private float m_SpreadPerMetre = 0.6f;

        [SerializeField]
        [Tooltip("Material with the CART/SoftGlow shader (OrbGlowReflection): the orb's glow reflected on the surface " +
                 "while the backend works. Empty = no reflection.")]
        private Material m_GlowMaterial;

        [NonSerialized] private OrbTopicsFeedback m_GlowSource;

        [SerializeField]
        [Tooltip("Brightness of the reflected glow, relative to the glow around the orb.")]
        private float m_GlowReflection = 0.9f;

        [SerializeField]
        [Tooltip("How much wider the reflected glow is than the shadow.")]
        private float m_GlowSpread = 1.8f;

        private static readonly int k_Color = Shader.PropertyToID("_Color");
        private static readonly int k_Size = Shader.PropertyToID("_Size");
        private static readonly int k_Radius = Shader.PropertyToID("_Radius");
        private static readonly int k_HalfLength = Shader.PropertyToID("_HalfLength");
        private static readonly int k_Blur = Shader.PropertyToID("_Blur");
        private const float k_SurfaceOffset = 0.002f;   // above the surface, so it does not flicker into it

        private readonly RaycastHit[] m_Hits = new RaycastHit[8];
        private Transform m_Shadow;
        private Renderer m_Renderer;
        private Transform m_GlowPatch;
        private Renderer m_GlowRenderer;
        private MaterialPropertyBlock m_Block;

        /// <summary>Material with the CART/SoftGlow shader: the orb's glow reflected on the surface.</summary>
        public Material glowMaterial
        {
            get => m_GlowMaterial;
            set => m_GlowMaterial = value;
        }

        /// <summary>Brightness of the reflected glow, relative to the glow around the orb.</summary>
        public float glowReflection
        {
            get => m_GlowReflection;
            set => m_GlowReflection = Mathf.Max(0f, value);
        }

        /// <summary>How much wider the reflected glow is than the shadow.</summary>
        public float glowSpread
        {
            get => m_GlowSpread;
            set => m_GlowSpread = Mathf.Max(1f, value);
        }

        /// <summary>Material with the CART/SoftShadow shader.</summary>
        public Material shadowMaterial
        {
            get => m_ShadowMaterial;
            set => m_ShadowMaterial = value;
        }

        /// <summary>Layers the shadow can fall on.</summary>
        public LayerMask surfaceLayers
        {
            get => m_SurfaceLayers;
            set => m_SurfaceLayers = value;
        }

        /// <summary>Height above a surface, in metres, at which the shadow has faded out.</summary>
        public float maxHeight
        {
            get => m_MaxHeight;
            set => m_MaxHeight = value;
        }

        /// <summary>Darkness of the shadow right under the orb, 0 to 1.</summary>
        public float opacity
        {
            get => m_Opacity;
            set => m_Opacity = Mathf.Clamp01(value);
        }

        /// <summary>Blur of the shadow's edge when the orb touches the surface, in metres.</summary>
        public float baseBlur
        {
            get => m_BaseBlur;
            set => m_BaseBlur = value;
        }

        /// <summary>Extra blur per metre of height.</summary>
        public float blurPerMetre
        {
            get => m_BlurPerMetre;
            set => m_BlurPerMetre = value;
        }

        /// <summary>How much wider the shadow gets per metre of height, as a fraction of the orb's size.</summary>
        public float spreadPerMetre
        {
            get => m_SpreadPerMetre;
            set => m_SpreadPerMetre = value;
        }

        protected internal override void Awake()
        {
            m_Feedback = ((Orb)host).controlsFeedback;
            m_Block = new MaterialPropertyBlock();
            if (m_ShadowMaterial == null)
            {
                Debug.LogWarning("[OrbShadow] Assign the OrbShadow material; the orb will cast no shadow.", host);
                return;
            }

            // Not under the orb, so the orb's scale and rotation do not affect it.
            var go = new GameObject($"{name} Shadow");
            m_Shadow = go.transform;
            go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            m_Renderer = go.AddComponent<MeshRenderer>();
            m_Renderer.sharedMaterial = m_ShadowMaterial;
            m_Renderer.shadowCastingMode = ShadowCastingMode.Off;
            m_Renderer.receiveShadows = false;
            m_Renderer.enabled = false;

            if (TryGetComponent<OrbTopics>(out var topics))
                m_GlowSource = topics.feedback;
            if (m_GlowMaterial != null)
            {
                var glow = new GameObject($"{name} Glow Reflection");
                m_GlowPatch = glow.transform;
                glow.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
                m_GlowRenderer = glow.AddComponent<MeshRenderer>();
                m_GlowRenderer.sharedMaterial = m_GlowMaterial;
                m_GlowRenderer.shadowCastingMode = ShadowCastingMode.Off;
                m_GlowRenderer.receiveShadows = false;
                m_GlowRenderer.enabled = false;
            }
        }

        protected internal override void OnDisable()
        {
            if (m_Renderer != null)
                m_Renderer.enabled = false;
            if (m_GlowRenderer != null)
                m_GlowRenderer.enabled = false;
        }

        protected internal override void OnDestroy()
        {
            if (m_Shadow != null)
                Destroy(m_Shadow.gameObject);
            if (m_GlowPatch != null)
                Destroy(m_GlowPatch.gameObject);
        }

        protected internal override void LateUpdate()
        {
            if (m_Renderer == null)
                return;
            if (!TryFindSurface(out var hit))
            {
                m_Renderer.enabled = false;
                if (m_GlowRenderer != null)
                    m_GlowRenderer.enabled = false;
                return;
            }

            float height = hit.distance;
            float fade = 1f - Mathf.Clamp01(height / Mathf.Max(0.01f, m_MaxHeight));
            float orbRadius = m_Feedback != null && m_Feedback.shapeRadius > 0f ? m_Feedback.shapeRadius : 0.5f * transform.lossyScale.x;
            float orbHalf = m_Feedback != null ? m_Feedback.shapeHalfLength : 0f;
            float spread = 1f + height * m_SpreadPerMetre;
            float radius = orbRadius * spread;
            float half = orbHalf * spread;
            float blur = m_BaseBlur + height * m_BlurPerMetre;
            var size = new Vector2(2f * (half + radius + blur), 2f * (radius + blur)) * 1.1f;

            // Lie on the surface with the shadow's length along the orb's right axis (the pill's length).
            Vector3 normal = hit.normal;
            Vector3 right = Vector3.ProjectOnPlane(transform.right, normal);
            if (right.sqrMagnitude < 1e-6f)
                right = Vector3.ProjectOnPlane(Vector3.right, normal);
            right.Normalize();
            Vector3 forward = Vector3.Cross(right, normal);
            var lying = Quaternion.LookRotation(forward, normal) * Quaternion.Euler(90f, 0f, 0f);   // the quad faces up
            m_Shadow.SetPositionAndRotation(hit.point + normal * k_SurfaceOffset, lying);
            m_Shadow.localScale = new Vector3(size.x, size.y, 1f);

            m_Renderer.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, new UnityEngine.Color(0f, 0f, 0f, m_Opacity * fade));
            m_Block.SetVector(k_Size, size);
            m_Block.SetFloat(k_Radius, radius);
            m_Block.SetFloat(k_HalfLength, half);
            m_Block.SetFloat(k_Blur, blur);
            m_Renderer.SetPropertyBlock(m_Block);
            m_Renderer.enabled = fade > 0.001f;

            UpdateGlowReflection(hit, lying, radius, half, blur, fade);
        }

        // The orb's glow (backend at work) lighting the surface: a wider, softer patch of its color over the shadow,
        // brighter the closer the orb is.
        private void UpdateGlowReflection(RaycastHit hit, Quaternion lying, float radius, float half, float blur, float fade)
        {
            if (m_GlowRenderer == null)
                return;
            float strength = m_GlowSource != null ? m_GlowSource.currentGlow * m_GlowReflection * fade : 0f;
            m_GlowRenderer.enabled = strength > 0.001f;
            if (!m_GlowRenderer.enabled)
                return;

            float glowRadius = radius * m_GlowSpread;
            float glowBlur = blur * m_GlowSpread + radius;
            var size = new Vector2(2f * (half + glowRadius + glowBlur), 2f * (glowRadius + glowBlur)) * 1.1f;
            m_GlowPatch.SetPositionAndRotation(hit.point + hit.normal * (2f * k_SurfaceOffset), lying);
            m_GlowPatch.localScale = new Vector3(size.x, size.y, 1f);

            var color = m_GlowSource.currentGlowColor;
            m_GlowRenderer.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, new UnityEngine.Color(color.r, color.g, color.b, strength));
            m_Block.SetVector(k_Size, size);
            m_Block.SetFloat(k_Radius, glowRadius);
            m_Block.SetFloat(k_HalfLength, half);
            m_Block.SetFloat(k_Blur, glowBlur);
            m_GlowRenderer.SetPropertyBlock(m_Block);
        }

        // The nearest upward-facing surface straight below the orb, ignoring the orb's own colliders.
        private bool TryFindSurface(out RaycastHit surface)
        {
            surface = default;
            int count = Physics.RaycastNonAlloc(transform.position, Vector3.down, m_Hits, m_MaxHeight,
                m_SurfaceLayers, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = m_Hits[i];
                if (hit.collider.transform.IsChildOf(transform) || hit.normal.y < 0.5f || hit.distance >= best)
                    continue;
                // Only on surfaces (the table, the floor), never on objects people pick up, such as the Interactable.
                if (hit.collider.GetComponentInParent<XRBaseInteractable>() != null)
                    continue;
                best = hit.distance;
                surface = hit;
            }
            return best < float.PositiveInfinity;
        }
    }
}
