using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Draws the room's horizontal planes while <see cref="RoomTableDebug"/> is shown: the table that
    /// <see cref="RoomTable"/> uses in green, every other plane in grey, each as an outline with a see-through fill.
    /// With no table, a red ring is drawn a metre in front of the user so it is clear the view is on.
    /// </summary>
    [RequireComponent(typeof(RoomTableDebug))]
    public class RoomTableDebugFeedback : MonoBehaviour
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
        private RoomTableDebug m_Logic;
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

        private void Awake()
        {
            m_Logic = GetComponent<RoomTableDebug>();
            if (m_Material == null)
                m_Material = new Material(Shader.Find("Sprites/Default"));
        }

        private void OnEnable()
        {
            m_Logic.visibilityChanged += OnVisibilityChanged;
            if (m_Logic.isShowing)
                Show();
        }

        private void OnDisable()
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
                    bool isTable = roomTable != null && roomTable.Table == plane;
                    DrawPlane(plane, isTable ? m_TableColor : m_OtherPlaneColor);
                }
            }

            bool hasTable = roomTable != null && roomTable.HasTable;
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
}
