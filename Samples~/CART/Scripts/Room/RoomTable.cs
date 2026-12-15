using System;
using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.OpenXR.Features.Meta;
using XRC.Toolkit.Core;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace XRC.Projects.CART
{
    /// <summary>
    /// Finds the real table from the Quest's Space Setup (Meta room / scene model) and makes it usable in the scene:
    /// a collider on the tabletop so things can rest on it, an optional visible surface, and objects moved onto it.
    /// Asks for the headset's spatial data permission first, then adds an <see cref="ARPlaneManager"/> to the
    /// XR Origin at runtime, so the shared rig stays unchanged (like <see cref="PassthroughSwitch"/>).
    /// If the room has no table yet, it can open Space Setup on the headset so you can mark one.
    /// </summary>
    public class RoomTable : MonoBehaviour
    {
        private const string k_ScenePermission = "com.oculus.permission.USE_SCENE";

        [Serializable]
        public class Placement
        {
            [Tooltip("Object moved onto the table.")]
            public Transform Target;
            [Tooltip("Gap between the tabletop and the object's bottom, in metres. 0 = resting on the table.")]
            public float HeightAboveTable;
        }

        [Tooltip("Objects moved onto the table once it is found, laid out side by side along it (first = left).")]
        [SerializeField] private List<Placement> m_PlaceOnTable = new List<Placement>();

        [Tooltip("Also place every object marked Editable Object (XRC Core) that isn't in the list above, after the " +
                 "listed ones, left to right as they stand from the user. Off = only the list.")]
        [SerializeField] private bool m_AlsoPlaceEditable = true;

        [Tooltip("Gap between the tabletop and the bottom of each Editable Object placed from the scene, in metres.")]
        [SerializeField] private float m_EditableHeightAboveTable = 0.01f;

        [Tooltip("Seconds to wait for the headset to report where the user is before laying out the objects, so the " +
                 "row faces the user. After this, they are laid out anyway.")]
        [SerializeField] private float m_HeadTrackingTimeout = 3f;

        [Tooltip("Space between neighbouring objects on the table, in metres.")]
        [SerializeField] private float m_Gap = 0.1f;

        [Tooltip("Turn placed objects to face the user.")]
        [SerializeField] private bool m_FaceUser = true;

        [Tooltip("Add a box collider on the tabletop so physics objects can rest on the real table.")]
        [SerializeField] private bool m_AddCollider = true;

        [Tooltip("Optional: draw the tabletop with this material. Empty = invisible (just the real table in passthrough).")]
        [SerializeField] private Material m_SurfaceMaterial;

        [Tooltip("Open Space Setup on the headset if no table is found within this many seconds. 0 = never.")]
        [SerializeField] private float m_OpenSpaceSetupAfter = 0f;

        /// <summary>Raised once with the table plane when a table is found.</summary>
        public event Action<ARPlane> TableFound;

        /// <summary>
        /// Raised once the objects have been laid out on the table, with the direction from the user to the table
        /// (horizontal, unit length) that the layout used.
        /// </summary>
        public event Action<Vector3> objectsPlaced;

        /// <summary>Whether the objects have been laid out on the table.</summary>
        public bool hasPlacedObjects => m_Placed;

        /// <summary>The direction from the user to the table that the layout used, horizontal and unit length.</summary>
        public Vector3 layoutForward => m_LayoutForward;

        public bool HasTable => m_Table != null;
        public ARPlane Table => m_Table;
        /// <summary>Centre of the tabletop, its rotation that of the plane (up = table normal).</summary>
        /// <summary>The plane manager this component added to the XR Origin, or null until plane detection starts.</summary>
        public ARPlaneManager planeManager => m_PlaneManager;
        public Pose TablePose =>m_Table != null ? new Pose(m_Table.center, m_Table.transform.rotation) : default;

        private ARPlaneManager m_PlaneManager;
        private ARPlane m_Table;
        private Transform m_Surface;
        private bool m_Placed;
        private bool m_Placing;
        private Vector3 m_LayoutForward = Vector3.forward;

        private IEnumerator Start()
        {
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin == null)
            {
                Debug.LogWarning("[RoomTable] No XR Origin in the scene.", this);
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
                    Debug.LogWarning("[RoomTable] Spatial data permission denied; the room's table can't be read.", this);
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

        private void OnDestroy()
        {
            if (m_PlaneManager != null)
                m_PlaneManager.trackablesChanged.RemoveListener(OnPlanesChanged);
        }

        /// <summary>Opens the headset's Space Setup so you can scan the room and mark a table.</summary>
        public void OpenSpaceSetup()
        {
            var session = FindAnyObjectByType<ARSession>();
            if (session != null && session.subsystem is MetaOpenXRSessionSubsystem meta && meta.TryRequestSceneCapture())
                Debug.Log("[RoomTable] Opened Space Setup. Mark a table, then restart the app.", this);
            else
                Debug.LogWarning("[RoomTable] Couldn't open Space Setup. Run it from the headset: Settings > Physical Space > Space Setup.", this);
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
                Debug.Log($"[RoomTable] Table found: {plane.size.x:0.00} × {plane.size.y:0.00} m at height {plane.center.y:0.00} m.", this);
                TableFound?.Invoke(plane);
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
                if (p == null || p.Target == null)
                    continue;
                if (m_FaceUser && head != null)
                {
                    Vector3 toUser = Vector3.ProjectOnPlane(head.position - center, Vector3.up);
                    if (toUser.sqrMagnitude > 1e-4f)
                        p.Target.rotation = Quaternion.LookRotation(-toUser, Vector3.up);
                }
                var b = WorldBounds(p.Target, p.Target.position);
                float width = Mathf.Abs(b.size.x * along.x) + Mathf.Abs(b.size.z * along.z);
                items.Add((p, width));
                total += width;
            }
            total += m_Gap * Mathf.Max(0, items.Count - 1);

            float cursor = -total * 0.5f;
            foreach (var (p, width) in items)
            {
                var t = p.Target;
                Vector3 slot = center + along * (cursor + width * 0.5f);
                cursor += width + m_Gap;

                if (t.TryGetComponent<Rigidbody>(out var body) && !body.isKinematic)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }

                // Move so the object's visual centre sits over the slot and its bottom is HeightAboveTable above the top.
                var bounds = WorldBounds(t, t.position);
                Vector3 pivotToCenter = bounds.center - t.position;
                float pivotToBottom = t.position.y - bounds.min.y;
                Vector3 pos = slot - new Vector3(pivotToCenter.x, 0f, pivotToCenter.z);
                pos.y = tableTop + p.HeightAboveTable + pivotToBottom;
                t.position = pos;
                Physics.SyncTransforms();

                var placed = WorldBounds(t, t.position);
                Vector3 offset = placed.center - center;
                Debug.Log($"[RoomTable] Placed {t.name}: {Vector3.Dot(offset, along):+0.000;-0.000} m right of the table " +
                          $"centre, {Vector3.Dot(offset, m_LayoutForward):+0.000;-0.000} m behind it, bottom " +
                          $"{placed.min.y - tableTop:0.000} m above the top.", this);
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
                if (p != null && p.Target != null)
                    listed.Add(p.Target);
            var named = new List<Transform>();
            foreach (var editable in FindObjectsByType<EditableObject>(FindObjectsSortMode.None))
                if (!listed.Contains(editable.transform))
                    named.Add(editable.transform);
            if (head != null)
                named.Sort((a, b) => head.InverseTransformPoint(a.position).x.CompareTo(head.InverseTransformPoint(b.position).x));
            foreach (var t in named)
                result.Add(new Placement { Target = t, HeightAboveTable = m_EditableHeightAboveTable });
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
}
