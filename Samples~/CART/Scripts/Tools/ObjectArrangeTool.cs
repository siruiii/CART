using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// GPT-Live tool that lays several objects out together, e.g. "line them up", "put them in a row from smallest to
    /// largest", "stack them", "arrange the cubes in a circle", "put them in a grid" or "line them up sphere, cube,
    /// cylinder". The layout is centered where the objects are now and seen from the user: a row goes left to right, a
    /// column away from the user, a stack upward. Objects are turned square to the user and glide into place
    /// (<see cref="ObjectTweener"/>).
    /// </summary>
    [RequireComponent(typeof(SceneObjectSelector))]
    [RequireComponent(typeof(ObjectTweener))]
    public class ObjectArrangeTool : GptLiveTool
    {
        private const string k_Row = "row";
        private const string k_Column = "column";
        private const string k_Stack = "stack";
        private const string k_Circle = "circle";
        private const string k_Grid = "grid";

        private const string k_SortCurrent = "current";
        private const string k_SortSize = "size";
        private const string k_SortColor = "color";
        private const string k_SortShape = "shape";

        [SerializeField]
        [Tooltip("Space between neighbouring objects when the user doesn't say, in metres.")]
        private float m_DefaultSpacing = 0.05f;

        [SerializeField]
        [Tooltip("The room's table, for \"line them up on the table\". Empty = found in the scene.")]
        private RoomTable m_Table;

        private SceneObjectSelector m_Selector;
        private ObjectTweener m_Tweener;
        private readonly List<Renderer> m_Picked = new List<Renderer>();

        /// <summary>Space between neighbouring objects when the user doesn't say, in metres.</summary>
        public float defaultSpacing
        {
            get => m_DefaultSpacing;
            set => m_DefaultSpacing = Mathf.Max(0f, value);
        }

        /// <summary>The room's table, for "line them up on the table".</summary>
        public RoomTable table
        {
            get => m_Table;
            set => m_Table = value;
        }

        /// <inheritdoc/>
        public override string ToolName => "arrange_objects";

        /// <inheritdoc/>
        public override string Description =>
            "Lay several of the objects in the scene out together: in a row (left to right from the user's point of " +
            "view), a column (one behind the other, going away from the user), a stack (on top of each other), a " +
            "circle or a grid. Optionally in an order: the objects listed by name, or sorted by size, color or shape. " +
            "By default every object is arranged; give a shape or current color to arrange only those. With on_table, " +
            "the layout is put on the real table in the room (\"put them all on the table\", \"line them up on the " +
            "table\"). To move one object, use move_object instead.";

        /// <inheritdoc/>
        public override JObject Parameters => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["layout"] = new JObject
                {
                    ["type"] = "string",
                    ["enum"] = new JArray(k_Row, k_Column, k_Stack, k_Circle, k_Grid),
                    ["description"] = "row = left to right; column = one behind the other, away from the user; stack " +
                                      "= on top of each other; circle; grid.",
                },
                ["order"] = new JObject
                {
                    ["type"] = "array",
                    ["items"] = new JObject { ["type"] = "string" },
                    ["description"] = "Only when the user gives an order: the objects in that order, named as the " +
                                      "user did or as the result lists them (\"the sphere\", \"the left cube\"). First = " +
                                      "leftmost in a row, nearest in a column, bottom of a stack.",
                },
                ["sort_by"] = new JObject
                {
                    ["type"] = "string",
                    ["enum"] = new JArray(k_SortCurrent, k_SortSize, k_SortColor, k_SortShape),
                    ["description"] = "Order by: current = as they are now (default; stacks put the biggest at the " +
                                      "bottom), size = smallest first, color = by hue (red, yellow, green, blue, " +
                                      "purple), shape = by shape name.",
                },
                ["descending"] = new JObject
                {
                    ["type"] = "boolean",
                    ["description"] = "True to reverse the sorted order (\"largest first\").",
                },
                ["on_table"] = new JObject
                {
                    ["type"] = "boolean",
                    ["description"] = "True to put the layout on the real table in the room, near where the objects " +
                                      "are now. Use a row when the user just says \"put them on the table\".",
                },
                ["spacing_cm"] = new JObject
                {
                    ["type"] = "number",
                    ["description"] = $"Space between neighbouring objects in centimeters. Default {m_DefaultSpacing * 100f:0}.",
                },
                ["shape"] = new JObject
                {
                    ["type"] = "string",
                    ["description"] = "Only arrange the objects of this shape (\"cube\", \"sphere\", ...).",
                },
                ["current_color"] = new JObject
                {
                    ["type"] = "string",
                    ["description"] = "Only arrange the objects that have this color now (\"red\").",
                },
            },
            ["required"] = new JArray("layout"),
            ["additionalProperties"] = false,
        };

        private void Awake()
        {
            m_Selector = GetComponent<SceneObjectSelector>();
            if (m_Selector == null)
                m_Selector = gameObject.AddComponent<SceneObjectSelector>();
            m_Tweener = GetComponent<ObjectTweener>();
            if (m_Tweener == null)
                m_Tweener = gameObject.AddComponent<ObjectTweener>();
        }

        /// <inheritdoc/>
        public override JToken Invoke(JObject arguments)
        {
            var selection = new JObject
            {
                ["which"] = SceneObjectSelector.k_All,
                ["shape"] = arguments["shape"],
                ["current_color"] = arguments["current_color"],
            };
            if (!m_Selector.TrySelect(selection, m_Picked, out string problem))
                return Error(problem);
            var notes = new JArray();
            for (int i = m_Picked.Count - 1; i >= 0; i--)
            {
                if (!SceneObjectSelector.IsHeld(m_Picked[i]))
                    continue;
                notes.Add($"{m_Selector.Label(m_Picked[i])} is in the user's hand: left out.");
                m_Picked.RemoveAt(i);
            }
            if (m_Picked.Count == 0)
                return Error("No object to arrange.");

            string layout = ((string)arguments["layout"])?.Trim().ToLowerInvariant();
            if (layout != k_Row && layout != k_Column && layout != k_Stack && layout != k_Circle && layout != k_Grid)
                return Error($"Unknown layout \"{layout}\".");
            float spacing = (float?)arguments["spacing_cm"] is float cm && cm >= 0f ? cm / 100f : m_DefaultSpacing;

            var ordered = Order(layout, arguments, notes);
            foreach (var r in ordered)
                m_Tweener.Begin(r.transform);

            // Square to the user first, so the bounds measured below are the final ones.
            SceneObjectSelector.UserAxes(out Vector3 right, out Vector3 forward);
            var facing = Quaternion.LookRotation(forward, Vector3.up);
            Vector3 anchor = Vector3.zero;
            float floor = float.PositiveInfinity;
            foreach (var r in ordered)
            {
                anchor += r.bounds.center;
                floor = Mathf.Min(floor, r.bounds.min.y);
            }
            anchor /= ordered.Count;

            // On the table: centered on the tabletop spot nearest where the objects are, standing on it.
            if ((bool?)arguments["on_table"] ?? false)
            {
                if (m_Table == null)
                    m_Table = FindAnyObjectByType<RoomTable>();
                if (m_Table == null || !m_Table.HasTable)
                    return Error("No table has been found in the room. The user can mark one in the headset's Space " +
                                 "Setup (Settings > Physical Space > Space Setup).");
                m_Table.TryGetPointAbove(anchor, 0.1f, out Vector3 onTable);
                anchor = onTable;
                floor = onTable.y + 0.002f;
            }

            foreach (var r in ordered)
                Straighten(r, facing);

            switch (layout)
            {
                case k_Row: Line(ordered, right, anchor, floor, spacing); break;
                case k_Column: Line(ordered, forward, anchor, floor, spacing); break;
                case k_Stack: Stack(ordered, anchor, floor); break;
                case k_Circle: Circle(ordered, right, forward, anchor, floor, spacing); break;
                case k_Grid: Grid(ordered, right, forward, anchor, floor, spacing); break;
            }

            var labels = m_Selector.Labels(ordered);
            var objects = m_Selector.Describe();
            m_Tweener.Play();
            m_Selector.NotifyChanged(ToolName, ordered);

            var result = new JObject { ["layout"] = layout, ["arranged_in_order"] = labels, ["objects"] = objects };
            if (notes.Count > 0)
                result["notes"] = notes;
            return result;
        }

        // ---------- order ----------

        private List<Renderer> Order(string layout, JObject arguments, JArray notes)
        {
            var remaining = new List<Renderer>(m_Picked);
            var ordered = new List<Renderer>();

            // The objects the user listed, in that order.
            if (arguments["order"] is JArray names)
            {
                foreach (var token in names)
                {
                    string name = (string)token;
                    var r = m_Selector.Resolve(name, remaining);
                    if (r == null)
                    {
                        notes.Add($"Couldn't tell which object \"{name}\" is.");
                        continue;
                    }
                    ordered.Add(r);
                    remaining.Remove(r);
                }
            }

            // The rest, sorted.
            string sortBy = ((string)arguments["sort_by"])?.Trim().ToLowerInvariant();
            bool descending = (bool?)arguments["descending"] ?? false;
            switch (sortBy)
            {
                case k_SortSize:
                    remaining.Sort((a, b) => SceneObjectSelector.LargestSize(a).CompareTo(SceneObjectSelector.LargestSize(b)));
                    break;
                case k_SortColor:
                    remaining.Sort((a, b) => Hue(a).CompareTo(Hue(b)));
                    break;
                case k_SortShape:
                    remaining.Sort((a, b) => string.CompareOrdinal(SceneObjectSelector.Shape(a), SceneObjectSelector.Shape(b)));
                    break;
                default:
                    if (layout == k_Stack)
                    {
                        // Biggest at the bottom, so the stack stands.
                        remaining.Sort((a, b) => SceneObjectSelector.LargestSize(b).CompareTo(SceneObjectSelector.LargestSize(a)));
                    }
                    else if (layout == k_Column)
                        remaining.Sort((a, b) => SceneObjectSelector.Distance(a).CompareTo(SceneObjectSelector.Distance(b)));
                    else
                        remaining.Sort((a, b) => SceneObjectSelector.Across(a).CompareTo(SceneObjectSelector.Across(b)));
                    break;
            }
            if (descending)
                remaining.Reverse();
            ordered.AddRange(remaining);
            return ordered;
        }

        private static float Hue(Renderer r)
        {
            Color.RGBToHSV(SceneObjectSelector.CurrentColor(r), out float h, out float s, out _);
            return s < 0.15f ? 2f : h;   // grays and whites after the colors
        }

        // ---------- layouts ----------

        // One after the other along a direction (right for a row, away from the user for a column), centered on the
        // anchor, standing on the floor.
        private static void Line(List<Renderer> ordered, Vector3 along, Vector3 anchor, float floor, float spacing)
        {
            float total = spacing * (ordered.Count - 1);
            foreach (var r in ordered)
                total += 2f * SceneObjectSelector.HalfExtent(r.bounds, along);
            Vector3 cursor = anchor - along * (total / 2f);
            foreach (var r in ordered)
            {
                float half = SceneObjectSelector.HalfExtent(r.bounds, along);
                Vector3 center = cursor + along * half;
                center.y = floor + r.bounds.extents.y;
                SceneObjectSelector.PlaceCenter(r, center);
                cursor += along * (2f * half + spacing);
            }
        }

        // On top of each other, first at the bottom.
        private static void Stack(List<Renderer> ordered, Vector3 anchor, float floor)
        {
            float y = floor;
            foreach (var r in ordered)
            {
                var center = new Vector3(anchor.x, y + r.bounds.extents.y, anchor.z);
                SceneObjectSelector.PlaceCenter(r, center);
                y += r.bounds.size.y + 0.002f;
            }
        }

        // Evenly around a circle, the first on the user's left, going round the far side.
        private static void Circle(List<Renderer> ordered, Vector3 right, Vector3 forward, Vector3 anchor, float floor,
            float spacing)
        {
            int n = ordered.Count;
            float circumference = 0f;
            float widest = 0f;
            foreach (var r in ordered)
            {
                float width = 2f * Mathf.Max(r.bounds.extents.x, r.bounds.extents.z);
                circumference += width + spacing;
                widest = Mathf.Max(widest, width);
            }
            float radius = n <= 1 ? 0f : Mathf.Max(circumference / (2f * Mathf.PI), (widest + spacing) / (2f * Mathf.Sin(Mathf.PI / n)));
            for (int i = 0; i < n; i++)
            {
                float angle = Mathf.PI - i * 2f * Mathf.PI / n;
                Vector3 center = anchor + (right * Mathf.Cos(angle) + forward * Mathf.Sin(angle)) * radius;
                center.y = floor + ordered[i].bounds.extents.y;
                SceneObjectSelector.PlaceCenter(ordered[i], center);
            }
        }

        // Rows from left to right, the first row nearest the user.
        private static void Grid(List<Renderer> ordered, Vector3 right, Vector3 forward, Vector3 anchor, float floor,
            float spacing)
        {
            int n = ordered.Count;
            int columns = Mathf.CeilToInt(Mathf.Sqrt(n));
            int rows = Mathf.CeilToInt(n / (float)columns);
            float cell = 0f;
            foreach (var r in ordered)
                cell = Mathf.Max(cell, 2f * Mathf.Max(r.bounds.extents.x, r.bounds.extents.z));
            cell += spacing;
            for (int i = 0; i < n; i++)
            {
                int column = i % columns;
                int row = i / columns;
                Vector3 center = anchor
                                 + right * ((column - (columns - 1) / 2f) * cell)
                                 + forward * ((row - (rows - 1) / 2f) * cell);
                center.y = floor + ordered[i].bounds.extents.y;
                SceneObjectSelector.PlaceCenter(ordered[i], center);
            }
        }

        // Turns the object square to the user, keeping only its turn about the vertical (the nearest quarter turn).
        private static void Straighten(Renderer r, Quaternion facing)
        {
            var t = r.transform;
            Vector3 center = r.bounds.center;
            float facingYaw = facing.eulerAngles.y;
            float yaw = Mathf.Round((t.eulerAngles.y - facingYaw) / 90f) * 90f + facingYaw;
            t.rotation = Quaternion.Euler(0f, yaw, 0f);
            SceneObjectSelector.PlaceCenter(r, center);
        }

        private JObject Error(string problem)
        {
            m_Tweener.Play();   // nothing was moved
            return new JObject { ["error"] = problem, ["objects"] = m_Selector.Describe() };
        }
    }
}
