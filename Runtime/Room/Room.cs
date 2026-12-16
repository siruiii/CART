using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.OpenXR.Features.Meta;
using XRC.Toolkit.Core;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace cart_sw2449
{
    /// <summary>
    /// The user's real room: its table, found from the headset's Space Setup, with the objects laid out on it, a debug
    /// view of the planes the headset knows, and the switch between VR and passthrough.
    /// </summary>
    public class Room : AgentPartHost
    {
        [SerializeField]
        [Tooltip("Finds the room's real table and lays the objects out on it.")]
        private RoomTable m_Table = new RoomTable();

        [SerializeField]
        [Tooltip("Whether the debug view of the room's planes is shown.")]
        private RoomTableDebug m_TableDebug = new RoomTableDebug();

        [SerializeField]
        [Tooltip("How the debug view draws the room's planes.")]
        private RoomTableDebugFeedback m_TableDebugFeedback = new RoomTableDebugFeedback();

        [SerializeField]
        [Tooltip("The button that shows and hides the debug view.")]
        private RoomTableDebugInput m_TableDebugInput = new RoomTableDebugInput();

        [SerializeField]
        [Tooltip("Switches between VR and passthrough.")]
        private PassthroughSwitch m_Passthrough = new PassthroughSwitch();

        /// <summary>Finds the room's real table and lays the objects out on it.</summary>
        public RoomTable table => m_Table;

        /// <summary>Whether the debug view of the room's planes is shown.</summary>
        public RoomTableDebug tableDebug => m_TableDebug;

        /// <summary>How the debug view draws the room's planes.</summary>
        public RoomTableDebugFeedback tableDebugFeedback => m_TableDebugFeedback;

        /// <summary>The button that shows and hides the debug view.</summary>
        public RoomTableDebugInput tableDebugInput => m_TableDebugInput;

        /// <summary>Switches between VR and passthrough.</summary>
        public PassthroughSwitch passthrough => m_Passthrough;

        /// <inheritdoc/>
        protected override AgentPart[] ListParts() =>
            new AgentPart[] { m_Table, m_TableDebug, m_TableDebugFeedback, m_TableDebugInput, m_Passthrough };
    }

    /// <summary>
    /// Finds the real table from the Quest's Space Setup (Meta room / scene model) and makes it usable in the scene:
    /// a collider on the tabletop so things can rest on it, an optional visible surface, and objects moved onto it.
    /// Asks for the headset's spatial data permission first, then adds an <see cref="ARPlaneManager"/> to the
    /// XR Origin at runtime, so the shared rig stays unchanged (like <see cref="PassthroughSwitch"/>).
    /// If the room has no table yet, it can open Space Setup on the headset so you can mark one.
    /// </summary>
    [Serializable]
    public class RoomTable : AgentPart
    {
        private const string k_ScenePermission = "com.oculus.permission.USE_SCENE";

        /// <summary>An object moved onto the table, and how far above it the object sits.</summary>
        [Serializable]
        public class Placement
        {
            [SerializeField]
            [Tooltip("Object moved onto the table.")]
            private Transform m_Target;

            [SerializeField]
            [Tooltip("Gap between the tabletop and the object's bottom, in metres. 0 = resting on the table.")]
            private float m_HeightAboveTable;

            /// <summary>Object moved onto the table.</summary>
            public Transform target
            {
                get => m_Target;
                set => m_Target = value;
            }

            /// <summary>Gap between the tabletop and the object's bottom, in metres; 0 rests it on the table.</summary>
            public float heightAboveTable
            {
                get => m_HeightAboveTable;
                set => m_HeightAboveTable = value;
            }
        }

        [SerializeField]
        [Tooltip("Objects moved onto the table once it is found, laid out side by side along it (first = left).")]
        private List<Placement> m_PlaceOnTable = new List<Placement>();

        [SerializeField]
        [Tooltip("Also place every object marked Editable Object (XRC Core) that isn't in the list above, after the " +
                 "listed ones, left to right as they stand from the user. Off = only the list.")]
        private bool m_AlsoPlaceEditable = true;

        [SerializeField]
        [Tooltip("Gap between the tabletop and the bottom of each Editable Object placed from the scene, in metres.")]
        private float m_EditableHeightAboveTable = 0.01f;

        [SerializeField]
        [Tooltip("Seconds to wait for the headset to report where the user is before laying out the objects, so the " +
                 "row faces the user. After this, they are laid out anyway.")]
        private float m_HeadTrackingTimeout = 3f;

        [SerializeField]
        [Tooltip("Space between neighbouring objects on the table, in metres.")]
        private float m_Gap = 0.1f;

        [SerializeField]
        [Tooltip("Turn placed objects to face the user.")]
        private bool m_FaceUser = true;

        [SerializeField]
        [Tooltip("Add a box collider on the tabletop so physics objects can rest on the real table.")]
        private bool m_AddCollider = true;

        [SerializeField]
        [Tooltip("Optional: draw the tabletop with this material. Empty = invisible (just the real table in passthrough).")]
        private Material m_SurfaceMaterial;

        [SerializeField]
        [Tooltip("Open Space Setup on the headset if no table is found within this many seconds. 0 = never.")]
        private float m_OpenSpaceSetupAfter = 0f;

        /// <summary>Raised once with the table plane when a table is found.</summary>
        public event Action<ARPlane> tableFound;

        /// <summary>
        /// Raised once the objects have been laid out on the table, with the direction from the user to the table
        /// (horizontal, unit length) that the layout used.
        /// </summary>
        public event Action<Vector3> objectsPlaced;

        /// <summary>Whether the objects have been laid out on the table.</summary>
        public bool hasPlacedObjects => m_Placed;

        /// <summary>The direction from the user to the table that the layout used, horizontal and unit length.</summary>
        public Vector3 layoutForward => m_LayoutForward;

        /// <summary>Whether a table has been found in the room.</summary>
        public bool hasTable => m_Table != null;

        /// <summary>The plane of the table, or null until one is found.</summary>
        public ARPlane table => m_Table;

        /// <summary>The plane manager this component added to the XR Origin, or null until plane detection starts.</summary>
        public ARPlaneManager planeManager => m_PlaneManager;

        /// <summary>Centre of the tabletop, its rotation that of the plane (up = table normal).</summary>
        public Pose tablePose => m_Table != null ? new Pose(m_Table.center, m_Table.transform.rotation) : default;

        private ARPlaneManager m_PlaneManager;
        private ARPlane m_Table;
        private Transform m_Surface;
        private bool m_Placed;
        private bool m_Placing;
        private Vector3 m_LayoutForward = Vector3.forward;

        /// <summary>
        /// Objects moved onto the table once it is found, laid out side by side along it (first = left).
        /// </summary>
        public List<Placement> placeOnTable
        {
            get => m_PlaceOnTable;
            set => m_PlaceOnTable = value;
        }

        /// <summary>
        /// Also place every object marked Editable Object (XRC Core) that isn't in the list above, after the listed
        /// ones, left to right as they stand from the user. Off = only the list.
        /// </summary>
        public bool alsoPlaceEditable
        {
            get => m_AlsoPlaceEditable;
            set => m_AlsoPlaceEditable = value;
        }

        /// <summary>
        /// Gap between the tabletop and the bottom of each Editable Object placed from the scene, in metres.
        /// </summary>
        public float editableHeightAboveTable
        {
            get => m_EditableHeightAboveTable;
            set => m_EditableHeightAboveTable = value;
        }

        /// <summary>
        /// Seconds to wait for the headset to report where the user is before laying out the objects, so the row faces
        /// the user. After this, they are laid out anyway.
        /// </summary>
        public float headTrackingTimeout
        {
            get => m_HeadTrackingTimeout;
            set => m_HeadTrackingTimeout = value;
        }

        /// <summary>Space between neighbouring objects on the table, in metres.</summary>
        public float gap
        {
            get => m_Gap;
            set => m_Gap = value;
        }

        /// <summary>Turn placed objects to face the user.</summary>
        public bool faceUser
        {
            get => m_FaceUser;
            set => m_FaceUser = value;
        }

        /// <summary>Add a box collider on the tabletop so physics objects can rest on the real table.</summary>
        public bool addCollider
        {
            get => m_AddCollider;
            set => m_AddCollider = value;
        }

        /// <summary>
        /// Optional: draw the tabletop with this material. Empty = invisible (just the real table in passthrough).
        /// </summary>
        public Material surfaceMaterial
        {
            get => m_SurfaceMaterial;
            set => m_SurfaceMaterial = value;
        }

        /// <summary>Open Space Setup on the headset if no table is found within this many seconds. 0 = never.</summary>
        public float openSpaceSetupAfter
        {
            get => m_OpenSpaceSetupAfter;
            set => m_OpenSpaceSetupAfter = value;
        }

        protected internal override void Start() => StartCoroutine(FindTable());

        private IEnumerator FindTable()
        {
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin == null)
            {
                Debug.LogWarning("[RoomTable] No XR Origin in the scene.", host);
                yield break;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(k_ScenePermission))
            {
                bool done = false;
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => done = true;
                callbacks.PermissionDenied += _ => done = true;
                Permission.RequestUserPermission(k_ScenePermission, callbacks);
                while (!done)
                    yield return null;
                if (!Permission.HasUserAuthorizedPermission(k_ScenePermission))
                {
                    Debug.LogWarning("[RoomTable] Spatial data permission denied; the room's table can't be read.", host);
                    yield break;
                }
            }
#endif

            if (FindAnyObjectByType<ARSession>() == null)
                gameObject.AddComponent<ARSession>();

            // Added only after the permission is granted: the Meta plane subsystem reads the room when it starts.
            if (!origin.TryGetComponent(out m_PlaneManager))
                m_PlaneManager = origin.gameObject.AddComponent<ARPlaneManager>();
            m_PlaneManager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            m_PlaneManager.trackablesChanged.AddListener(OnPlanesChanged);
            m_PlaneManager.enabled = true;

            // Planes already there (if the manager existed before this script).
            foreach (var plane in m_PlaneManager.trackables)
                Consider(plane);

            if (m_OpenSpaceSetupAfter > 0f)
            {
                yield return new WaitForSeconds(m_OpenSpaceSetupAfter);
                if (m_Table == null)
                    OpenSpaceSetup();
            }
        }

        protected internal override void OnDestroy()
        {
            if (m_PlaneManager != null)
                m_PlaneManager.trackablesChanged.RemoveListener(OnPlanesChanged);
        }

        /// <summary>Opens the headset's Space Setup so you can scan the room and mark a table.</summary>
        public void OpenSpaceSetup()
        {
            var session = FindAnyObjectByType<ARSession>();
            if (session != null && session.subsystem is MetaOpenXRSessionSubsystem meta && meta.TryRequestSceneCapture())
                Debug.Log("[RoomTable] Opened Space Setup. Mark a table, then restart the app.", host);
            else
                Debug.LogWarning("[RoomTable] Couldn't open Space Setup. Run it from the headset: Settings > Physical Space > Space Setup.", host);
        }

        /// <summary>
        /// Whether <paramref name="world"/> is above the table, and the point on the tabletop under it, kept at least
        /// <paramref name="margin"/> metres inside the table's edges.
        /// </summary>
        /// <param name="world">A point in world space.</param>
        /// <param name="margin">How far inside the edges the returned point is kept, in metres.</param>
        /// <param name="onTable">The point on the tabletop under <paramref name="world"/>, moved inside the margin.</param>
        /// <returns><see langword="true"/> if a table is found and the point is above it.</returns>
        public bool TryGetPointAbove(Vector3 world, float margin, out Vector3 onTable)
        {
            onTable = default;
            if (m_Table == null)
                return false;

            // Plane space: x and z on the table, y up from it.
            var plane = m_Table.transform;
            Vector3 local = plane.InverseTransformPoint(world);
            Vector2 center = m_Table.centerInPlaneSpace;
            float halfX = m_Table.size.x * 0.5f;
            float halfZ = m_Table.size.y * 0.5f;
            float dx = local.x - center.x;
            float dz = local.z - center.y;
            bool above = local.y > 0f && Mathf.Abs(dx) <= halfX && Mathf.Abs(dz) <= halfZ;

            float limitX = Mathf.Max(0f, halfX - margin);
            float limitZ = Mathf.Max(0f, halfZ - margin);
            onTable = plane.TransformPoint(new Vector3(center.x + Mathf.Clamp(dx, -limitX, limitX), 0f,
                center.y + Mathf.Clamp(dz, -limitZ, limitZ)));
            return above;
        }

        private void OnPlanesChanged(ARTrackablesChangedEventArgs<ARPlane> args)
        {
            foreach (var plane in args.added)
                Consider(plane);
            foreach (var plane in args.updated)
                Consider(plane);
            foreach (var removed in args.removed)
                if (m_Table != null && removed.Key == m_Table.trackableId)
                    m_Table = null;
        }

        private void Consider(ARPlane plane)
        {
            if ((plane.classifications & PlaneClassifications.Table) == 0)
                return;
            if (plane.alignment != PlaneAlignment.HorizontalUp && plane.alignment != PlaneAlignment.None)
                return;
            // Several tables: use the biggest.
            if (m_Table != null && m_Table != plane && Area(plane) <= Area(m_Table))
                return;

            bool first = m_Table == null;
            m_Table = plane;
            UpdateSurface();
            if (!m_Placed && !m_Placing)
                StartCoroutine(PlaceObjectsWhenTracked());
            if (first)
            {
                Debug.Log($"[RoomTable] Table found: {plane.size.x:0.00} × {plane.size.y:0.00} m at height {plane.center.y:0.00} m.", host);
                tableFound?.Invoke(plane);
            }
        }

        private static float Area(ARPlane plane) => plane.size.x * plane.size.y;

        private void UpdateSurface()
        {
            if (!m_AddCollider && m_SurfaceMaterial == null)
                return;
            if (m_Surface == null)
            {
                var go = m_SurfaceMaterial != null ? GameObject.CreatePrimitive(PrimitiveType.Cube) : new GameObject();
                go.name = "Table Surface";
                m_Surface = go.transform;
                m_Surface.SetParent(transform, false);
                if (go.TryGetComponent<Collider>(out var col))
                    col.enabled = m_AddCollider;
                else if (m_AddCollider)
                    go.AddComponent<BoxCollider>();
                if (m_SurfaceMaterial != null)
                    go.GetComponent<Renderer>().sharedMaterial = m_SurfaceMaterial;
            }

            // A thin slab whose top face is the tabletop. Plane space: x/z on the table, y = up.
            const float thickness = 0.02f;
            m_Surface.SetPositionAndRotation(m_Table.center - m_Table.normal * (thickness * 0.5f), m_Table.transform.rotation);
            m_Surface.localScale = new Vector3(m_Table.size.x, thickness, m_Table.size.y);
        }

        // At startup the table can arrive before the headset reports where the user's head is (it sits at the origin
        // until then), which would turn the row the wrong way. Wait for it, up to the timeout.
        private IEnumerator PlaceObjectsWhenTracked()
        {
            m_Placing = true;
            float deadline = Time.realtimeSinceStartup + m_HeadTrackingTimeout;
            while (!IsHeadTracked() && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return null;   // one more frame, so the head pose and the plane are both current
            m_Placing = false;
            if (m_Table != null && !m_Placed)
                PlaceObjects();
        }

        private static bool IsHeadTracked()
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            return head != null && head.localPosition.sqrMagnitude > 1e-4f;
        }

        private void PlaceObjects()
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            Vector3 center = m_Table.center;
            float tableTop = center.y;

            // Lay the objects out left to right as seen from the user (or along the table's longer side).
            Vector3 along = m_Table.size.x >= m_Table.size.y ? m_Table.transform.right : m_Table.transform.forward;
            if (head != null)
            {
                Vector3 toTable = Vector3.ProjectOnPlane(center - head.position, Vector3.up);
                if (toTable.sqrMagnitude > 1e-4f)
                    along = Vector3.Cross(Vector3.up, toTable.normalized);   // the user's right
            }
            along = Vector3.ProjectOnPlane(along, Vector3.up).normalized;
            m_LayoutForward = Vector3.Cross(along, Vector3.up);              // from the user towards the table

            var items = new List<(Placement p, float width)>();
            float total = 0f;
            foreach (var p in PlacementsWithEditable(head))
            {
                if (p == null || p.target == null)
                    continue;
                if (m_FaceUser && head != null)
                {
                    Vector3 toUser = Vector3.ProjectOnPlane(head.position - center, Vector3.up);
                    if (toUser.sqrMagnitude > 1e-4f)
                        p.target.rotation = Quaternion.LookRotation(-toUser, Vector3.up);
                }
                var b = WorldBounds(p.target, p.target.position);
                float width = Mathf.Abs(b.size.x * along.x) + Mathf.Abs(b.size.z * along.z);
                items.Add((p, width));
                total += width;
            }
            total += m_Gap * Mathf.Max(0, items.Count - 1);

            float cursor = -total * 0.5f;
            foreach (var (p, width) in items)
            {
                var t = p.target;
                Vector3 slot = center + along * (cursor + width * 0.5f);
                cursor += width + m_Gap;

                if (t.TryGetComponent<Rigidbody>(out var body) && !body.isKinematic)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }

                // Move so the object's visual centre sits over the slot and its bottom is heightAboveTable above the top.
                var bounds = WorldBounds(t, t.position);
                Vector3 pivotToCenter = bounds.center - t.position;
                float pivotToBottom = t.position.y - bounds.min.y;
                Vector3 pos = slot - new Vector3(pivotToCenter.x, 0f, pivotToCenter.z);
                pos.y = tableTop + p.heightAboveTable + pivotToBottom;
                t.position = pos;
                Physics.SyncTransforms();

                var placed = WorldBounds(t, t.position);
                Vector3 offset = placed.center - center;
                Debug.Log($"[RoomTable] Placed {t.name}: {Vector3.Dot(offset, along):+0.000;-0.000} m right of the table " +
                          $"centre, {Vector3.Dot(offset, m_LayoutForward):+0.000;-0.000} m behind it, bottom " +
                          $"{placed.min.y - tableTop:0.000} m above the top.", host);
            }
            m_Placed = true;
            objectsPlaced?.Invoke(m_LayoutForward);
        }

        // The listed placements, then every other Editable Object, left to right as seen from the user.
        private List<Placement> PlacementsWithEditable(Transform head)
        {
            var result = new List<Placement>(m_PlaceOnTable);
            if (!m_AlsoPlaceEditable)
                return result;
            var listed = new HashSet<Transform>();
            foreach (var p in m_PlaceOnTable)
                if (p != null && p.target != null)
                    listed.Add(p.target);
            var named = new List<Transform>();
            foreach (var editable in FindObjectsByType<EditableObject>(FindObjectsSortMode.None))
                if (!listed.Contains(editable.transform))
                    named.Add(editable.transform);
            if (head != null)
                named.Sort((a, b) => head.InverseTransformPoint(a.position).x.CompareTo(head.InverseTransformPoint(b.position).x));
            foreach (var t in named)
                result.Add(new Placement { target = t, heightAboveTable = m_EditableHeightAboveTable });
            return result;
        }

        // Combined bounds of the object's solid colliders, or of its renderers if it has none.
        private static Bounds WorldBounds(Transform t, Vector3 fallbackCenter)
        {
            Physics.SyncTransforms();
            bool any = false;
            var bounds = new Bounds(fallbackCenter, Vector3.zero);
            foreach (var c in t.GetComponentsInChildren<Collider>())
            {
                if (!c.enabled || c.isTrigger)
                    continue;
                if (any) bounds.Encapsulate(c.bounds);
                else { bounds = c.bounds; any = true; }
            }
            if (any)
                return bounds;
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>())
            {
                if (!r.enabled)
                    continue;
                if (any) bounds.Encapsulate(r.bounds);
                else { bounds = r.bounds; any = true; }
            }
            return bounds;
        }
    }

    /// <summary>
    /// Whether the debug view of the room's table is shown. <see cref="RoomTableDebugInput"/> toggles it and
    /// <see cref="RoomTableDebugFeedback"/> draws it.
    /// </summary>
    [Serializable]
    public class RoomTableDebug : AgentPart
    {
        [NonSerialized] private RoomTable m_RoomTable;

        [SerializeField]
        [Tooltip("Show the debug view as soon as the scene starts.")]
        private bool m_ShowOnStart;

        private bool m_IsShowing;

        /// <summary>Raised with the new state when the debug view is shown or hidden.</summary>
        public event Action<bool> visibilityChanged;

        /// <summary>The room table whose planes are shown.</summary>
        public RoomTable roomTable => m_RoomTable;

        /// <summary>Whether the debug view is shown as soon as the scene starts.</summary>
        public bool showOnStart
        {
            get => m_ShowOnStart;
            set => m_ShowOnStart = value;
        }

        /// <summary>Whether the debug view is shown.</summary>
        public bool isShowing => m_IsShowing;

        protected internal override void Awake()
        {
            m_RoomTable = ((Room)host).table;
        }

        protected internal override void Start()
        {
            if (m_ShowOnStart)
                SetShowing(true);
        }

        /// <summary>Shows the debug view if hidden, hides it if shown.</summary>
        public void Toggle()
        {
            SetShowing(!m_IsShowing);
        }

        /// <summary>Shows or hides the debug view.</summary>
        /// <param name="showing">Whether to show it.</param>
        public void SetShowing(bool showing)
        {
            if (m_IsShowing == showing)
                return;
            m_IsShowing = showing;
            if (showing)
                LogState();
            visibilityChanged?.Invoke(showing);
        }

        private void LogState()
        {
            if (m_RoomTable == null)
            {
                Debug.LogWarning("[RoomTableDebug] No RoomTable in the scene.", host);
                return;
            }
            var manager = m_RoomTable.planeManager;
            int planes = manager != null ? manager.trackables.count : 0;
            if (m_RoomTable.hasTable)
            {
                var table = m_RoomTable.table;
                Debug.Log($"[RoomTableDebug] Table {table.size.x:0.00} × {table.size.y:0.00} m at {table.center} " +
                          $"(height {table.center.y:0.00} m); {planes} horizontal planes in the room.", host);
            }
            else
            {
                Debug.LogWarning(manager == null
                    ? "[RoomTableDebug] Plane detection hasn't started (spatial data permission not granted yet?)."
                    : $"[RoomTableDebug] No table among {planes} horizontal planes. Mark one in Space Setup.", host);
            }
        }
    }

    /// <summary>
    /// Draws the room's horizontal planes while <see cref="RoomTableDebug"/> is shown: the table that
    /// <see cref="RoomTable"/> uses in green, every other plane in grey, each as an outline with a see-through fill.
    /// With no table, a red ring is drawn a metre in front of the user so it is clear the view is on.
    /// </summary>
    [Serializable]
    public class RoomTableDebugFeedback : AgentPart
    {
        [SerializeField]
        [Tooltip("Colour of the table the scene uses.")]
        private Color m_TableColor = new Color(0.2f, 1f, 0.4f, 1f);

        [SerializeField]
        [Tooltip("Colour of the other horizontal planes in the room (floor, other furniture).")]
        private Color m_OtherPlaneColor = new Color(0.7f, 0.7f, 0.7f, 1f);

        [SerializeField]
        [Tooltip("Colour of the ring shown when no table is found.")]
        private Color m_NoTableColor = new Color(1f, 0.25f, 0.2f, 1f);

        [SerializeField]
        [Range(0f, 1f)]
        [Tooltip("Opacity of the plane fills.")]
        private float m_FillOpacity = 0.25f;

        [SerializeField]
        [Tooltip("Width of the outlines, in metres.")]
        private float m_LineWidth = 0.008f;

        [SerializeField]
        [Tooltip("Material for the outlines and fills. Empty = Sprites/Default.")]
        private Material m_Material;

        private const string k_VisualName = "Table Debug Visual";
        private const int k_RingSegments = 48;

        private readonly Dictionary<ARPlane, GameObject> m_Visuals = new Dictionary<ARPlane, GameObject>();
        [NonSerialized] private RoomTableDebug m_Logic;
        private ARPlaneManager m_SubscribedManager;
        private GameObject m_NoTableRing;

        /// <summary>Colour of the table the scene uses.</summary>
        public Color tableColor
        {
            get => m_TableColor;
            set => m_TableColor = value;
        }

        /// <summary>Colour of the other horizontal planes in the room.</summary>
        public Color otherPlaneColor
        {
            get => m_OtherPlaneColor;
            set => m_OtherPlaneColor = value;
        }

        /// <summary>Colour of the ring shown when no table is found.</summary>
        public Color noTableColor
        {
            get => m_NoTableColor;
            set => m_NoTableColor = value;
        }

        /// <summary>Opacity of the plane fills, 0 to 1.</summary>
        public float fillOpacity
        {
            get => m_FillOpacity;
            set => m_FillOpacity = value;
        }

        /// <summary>Width of the outlines, in metres.</summary>
        public float lineWidth
        {
            get => m_LineWidth;
            set => m_LineWidth = value;
        }

        /// <summary>Material for the outlines and fills.</summary>
        public Material material
        {
            get => m_Material;
            set => m_Material = value;
        }

        protected internal override void Awake()
        {
            m_Logic = ((Room)host).tableDebug;
            if (m_Material == null)
                m_Material = new Material(Shader.Find("Sprites/Default"));
        }

        protected internal override void OnEnable()
        {
            m_Logic.visibilityChanged += OnVisibilityChanged;
            if (m_Logic.isShowing)
                Show();
        }

        protected internal override void OnDisable()
        {
            m_Logic.visibilityChanged -= OnVisibilityChanged;
            Hide();
        }

        private void OnVisibilityChanged(bool showing)
        {
            if (showing)
                Show();
            else
                Hide();
        }

        private void Show()
        {
            var roomTable = m_Logic.roomTable;
            var manager = roomTable != null ? roomTable.planeManager : null;
            if (manager != null && m_SubscribedManager == null)
            {
                m_SubscribedManager = manager;
                manager.trackablesChanged.AddListener(OnPlanesChanged);
            }
            Redraw();
        }

        private void Hide()
        {
            if (m_SubscribedManager != null)
            {
                m_SubscribedManager.trackablesChanged.RemoveListener(OnPlanesChanged);
                m_SubscribedManager = null;
            }
            foreach (var visual in m_Visuals.Values)
                if (visual != null)
                    Destroy(visual);
            m_Visuals.Clear();
            if (m_NoTableRing != null)
                Destroy(m_NoTableRing);
            m_NoTableRing = null;
        }

        private void OnPlanesChanged(ARTrackablesChangedEventArgs<ARPlane> args)
        {
            foreach (var removed in args.removed)
            {
                foreach (var pair in m_Visuals)
                {
                    if (pair.Key == null || pair.Key.trackableId != removed.Key)
                        continue;
                    Destroy(pair.Value);
                    m_Visuals.Remove(pair.Key);
                    break;
                }
            }
            // RoomTable handles the same event and may pick a different table, so every plane is recoloured.
            Redraw();
        }

        private void Redraw()
        {
            var roomTable = m_Logic.roomTable;
            var manager = m_SubscribedManager;
            if (manager != null)
            {
                foreach (var plane in manager.trackables)
                {
                    bool isTable = roomTable != null && roomTable.table == plane;
                    DrawPlane(plane, isTable ? m_TableColor : m_OtherPlaneColor);
                }
            }

            bool hasTable = roomTable != null && roomTable.hasTable;
            if (hasTable && m_NoTableRing != null)
            {
                Destroy(m_NoTableRing);
                m_NoTableRing = null;
            }
            else if (!hasTable && m_NoTableRing == null)
            {
                m_NoTableRing = CreateNoTableRing();
            }
        }

        private void DrawPlane(ARPlane plane, Color color)
        {
            if (!m_Visuals.TryGetValue(plane, out var visual) || visual == null)
            {
                visual = new GameObject(k_VisualName);
                visual.transform.SetParent(plane.transform, false);
                visual.AddComponent<MeshFilter>().sharedMesh = new Mesh { name = k_VisualName };
                visual.AddComponent<MeshRenderer>().sharedMaterial = m_Material;
                var outline = visual.AddComponent<LineRenderer>();
                outline.sharedMaterial = m_Material;
                outline.useWorldSpace = false;
                outline.loop = true;
                m_Visuals[plane] = visual;
            }

            NativeArray<Vector2> boundary = plane.boundary;
            var points = new Vector3[boundary.Length];
            for (int i = 0; i < boundary.Length; i++)
                points[i] = new Vector3(boundary[i].x, 0.002f, boundary[i].y);   // just above the surface

            var line = visual.GetComponent<LineRenderer>();
            line.widthMultiplier = m_LineWidth;
            line.startColor = line.endColor = color;
            line.positionCount = points.Length;
            line.SetPositions(points);

            var fill = color;
            fill.a *= m_FillOpacity;
            BuildFan(visual.GetComponent<MeshFilter>().sharedMesh, points, fill);
        }

        private GameObject CreateNoTableRing()
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null)
                return null;

            var ring = new GameObject(k_VisualName + " (No Table)");
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            ring.transform.position = head.position + forward * 1f + Vector3.down * 0.5f;

            var points = new Vector3[k_RingSegments];
            for (int i = 0; i < k_RingSegments; i++)
            {
                float angle = i * Mathf.PI * 2f / k_RingSegments;
                points[i] = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 0.15f;
            }
            var line = ring.AddComponent<LineRenderer>();
            line.sharedMaterial = m_Material;
            line.useWorldSpace = false;
            line.loop = true;
            line.widthMultiplier = m_LineWidth * 2f;
            line.startColor = line.endColor = m_NoTableColor;
            line.positionCount = points.Length;
            line.SetPositions(points);
            return ring;
        }

        // A triangle fan over the boundary; Meta's scene planes are convex.
        private static void BuildFan(Mesh mesh, Vector3[] points, Color color)
        {
            mesh.Clear();
            if (points.Length < 3)
                return;
            var colors = new Color[points.Length];
            for (int i = 0; i < colors.Length; i++)
                colors[i] = color;
            var triangles = new int[(points.Length - 2) * 6];
            for (int i = 0, t = 0; i < points.Length - 2; i++)
            {
                // Both windings, so the fill shows from above and below.
                triangles[t++] = 0; triangles[t++] = i + 1; triangles[t++] = i + 2;
                triangles[t++] = 0; triangles[t++] = i + 2; triangles[t++] = i + 1;
            }
            mesh.vertices = points;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
        }
    }

    /// <summary>
    /// Toggles the <see cref="RoomTableDebug"/> view with a button: A on the right controller by default, and T on the
    /// keyboard in the Editor.
    /// </summary>
    [Serializable]
    public class RoomTableDebugInput : AgentPart
    {
        [SerializeField]
        [Tooltip("Button that shows and hides the table debug view.")]
        private InputActionProperty m_ToggleAction = new InputActionProperty(CreateDefaultToggleAction());

        [NonSerialized] private RoomTableDebug m_Logic;

        /// <summary>Button that shows and hides the table debug view.</summary>
        public InputActionProperty toggleAction
        {
            get => m_ToggleAction;
            set => m_ToggleAction = value;
        }

        protected internal override void Awake()
        {
            m_Logic = ((Room)host).tableDebug;
        }

        protected internal override void OnEnable()
        {
            var action = m_ToggleAction.action;
            if (action == null)
                return;
            action.performed += OnTogglePerformed;
            action.Enable();
        }

        protected internal override void OnDisable()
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

    /// <summary>
    /// Switches between VR (the camera's own background) and passthrough (the real world behind the scene).
    /// Change <see cref="mode"/> in the Inspector, also during Play mode, or call <see cref="SetMode"/> from code.
    /// Adds the AR Foundation components it needs at runtime, so the shared rig stays unchanged, and registers
    /// with XRC Core's <see cref="PassthroughSupport"/> so the XRC settings panel shows and switches the same state.
    /// </summary>
    [Serializable]
    public class PassthroughSwitch : AgentPart, IPassthroughSupport
    {
        /// <summary>What is behind the scene.</summary>
        public enum ViewMode
        {
            /// <summary>The camera's own background.</summary>
            VR,

            /// <summary>The real world.</summary>
            Passthrough,
        }

        [SerializeField]
        [Tooltip("VR shows the camera's background; Passthrough shows the real world. Can be changed in Play mode.")]
        private ViewMode m_Mode = ViewMode.VR;

        [SerializeField]
        [Tooltip("Camera to show passthrough behind. Empty = Camera.main.")]
        private Camera m_Camera;

        [SerializeField]
        [Tooltip("Objects hidden in passthrough, e.g. the virtual floor or environment (drag Base Environment here).")]
        private List<GameObject> m_HideInPassthrough = new List<GameObject>();

        private bool m_Initialized;
        private ViewMode m_Applied;
        private Color m_VRBackground;
        private ARCameraBackground m_ARCameraBackground;

        /// <summary>Whether the scene shows VR or passthrough; setting it switches at once.</summary>
        public ViewMode mode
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

        /// <summary>Switches to VR or passthrough.</summary>
        /// <param name="mode">What to show behind the scene.</param>
        public void SetMode(ViewMode mode)
        {
            m_Mode = mode;
            Apply();
        }

        /// <summary>Switches from VR to passthrough, or back.</summary>
        public void Toggle() => SetMode(m_Mode == ViewMode.VR ? ViewMode.Passthrough : ViewMode.VR);

        /// <summary>Camera to show passthrough behind. Empty = Camera.main.</summary>
        public Camera camera
        {
            get => m_Camera;
            set => m_Camera = value;
        }

        /// <summary>
        /// Objects hidden in passthrough, e.g. the virtual floor or environment (drag Base Environment here).
        /// </summary>
        public List<GameObject> hideInPassthrough
        {
            get => m_HideInPassthrough;
            set => m_HideInPassthrough = value;
        }

        protected internal override void OnEnable() => PassthroughSupport.Register(this);

        protected internal override void OnDisable() => PassthroughSupport.Unregister(this);

        protected internal override void Start() => Apply();

        // Inspector edits during Play mode take effect immediately.
        protected internal override void OnValidate()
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
                Debug.LogWarning("[PassthroughSwitch] No camera found; assign one.", host);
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
