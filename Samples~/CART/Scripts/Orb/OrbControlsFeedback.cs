using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Shows the agent orb opening: the pearl sphere stretches into a pill while <see cref="OrbControlsLogic.isOpen"/>,
    /// and the toolbar appears on the pill's front once it has formed. Draws the orb with the
    /// <c>CART/PearlPill</c> shader on a cube that bounds the shape, in place of the orb's own sphere renderer.
    /// While open it holds a <see cref="LazyFollow"/> on the orb still, so the buttons stay under the pointer.
    /// </summary>
    [RequireComponent(typeof(OrbControlsLogic))]
    public class OrbControlsFeedback : MonoBehaviour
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

        private OrbControlsLogic m_Logic;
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

        private void Awake()
        {
            m_Logic = GetComponent<OrbControlsLogic>();
            m_LazyFollow = GetComponent<LazyFollow>();
            m_Collider = GetComponent<CapsuleCollider>();
            m_Block = new MaterialPropertyBlock();

            if (m_PillMaterial == null)
            {
                Debug.LogWarning("[OrbControlsFeedback] Assign the PearlPill material; the orb will not change shape.", this);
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

        private void OnEnable()
        {
            m_Logic.openChanged += OnOpenChanged;
            SetToolbarVisible(false);
        }

        private void OnDisable()
        {
            m_Logic.openChanged -= OnOpenChanged;
        }

        private void LateUpdate()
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
}
