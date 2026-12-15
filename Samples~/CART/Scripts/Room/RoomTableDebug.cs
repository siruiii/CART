using System;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Whether the debug view of the room's table is shown. <see cref="RoomTableDebugInput"/> toggles it and
    /// <see cref="RoomTableDebugFeedback"/> draws it.
    /// </summary>
    public class RoomTableDebug : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("The room table to show. Found in the scene if empty.")]
        private RoomTable m_RoomTable;

        [SerializeField]
        [Tooltip("Show the debug view as soon as the scene starts.")]
        private bool m_ShowOnStart;

        private bool m_IsShowing;

        /// <summary>Raised with the new state when the debug view is shown or hidden.</summary>
        public event Action<bool> visibilityChanged;

        /// <summary>The room table whose planes are shown.</summary>
        public RoomTable roomTable
        {
            get => m_RoomTable;
            set => m_RoomTable = value;
        }

        /// <summary>Whether the debug view is shown as soon as the scene starts.</summary>
        public bool showOnStart
        {
            get => m_ShowOnStart;
            set => m_ShowOnStart = value;
        }

        /// <summary>Whether the debug view is shown.</summary>
        public bool isShowing => m_IsShowing;

        private void Awake()
        {
            if (m_RoomTable == null)
                m_RoomTable = FindAnyObjectByType<RoomTable>();
        }

        private void Start()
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
                Debug.LogWarning("[RoomTableDebug] No RoomTable in the scene.", this);
                return;
            }
            var manager = m_RoomTable.planeManager;
            int planes = manager != null ? manager.trackables.count : 0;
            if (m_RoomTable.HasTable)
            {
                var table = m_RoomTable.Table;
                Debug.Log($"[RoomTableDebug] Table {table.size.x:0.00} × {table.size.y:0.00} m at {table.center} " +
                          $"(height {table.center.y:0.00} m); {planes} horizontal planes in the room.", this);
            }
            else
            {
                Debug.LogWarning(manager == null
                    ? "[RoomTableDebug] Plane detection hasn't started (spatial data permission not granted yet?)."
                    : $"[RoomTableDebug] No table among {planes} horizontal planes. Mark one in Space Setup.", this);
            }
        }
    }
}
