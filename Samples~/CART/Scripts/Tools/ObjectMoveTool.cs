using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// GPT-Live tool that moves objects in the scene, e.g. "move the cube to the left", "move the sphere 20
    /// centimeters closer", "lift the cylinder up a bit", "put the sphere on top of the cube", "put the cube next to
    /// the cylinder" or "bring the sphere in front of me". Directions are from the user's point of view. Which object is
    /// said as for the color (<see cref="SceneObjectSelector"/>); several objects move together, keeping their places
    /// relative to each other. Objects glide to their new place (<see cref="ObjectTweener"/>).
    /// </summary>
    [RequireComponent(typeof(SceneObjectSelector))]
    [RequireComponent(typeof(ObjectTweener))]
    public class ObjectMoveTool : GptLiveTool
    {
        private const string k_LeftOf = "left_of";
        private const string k_RightOf = "right_of";
        private const string k_InFrontOf = "in_front_of";
        private const string k_Behind = "behind";
        private const string k_OnTopOf = "on_top_of";
        private const string k_NextTo = "next_to";
        private const string k_InFrontOfMe = "in_front_of_me";
        private const string k_OnTable = "on_table";

        [SerializeField]
        [Tooltip("Distance an object moves when the user doesn't say how far, in metres.")]
        private float m_DefaultDistance = 0.1f;

        [SerializeField]
        [Tooltip("Gap left between an object and the one it is put next to, in metres.")]
        private float m_Gap = 0.03f;

        [SerializeField]
        [Tooltip("For \"in front of me\": how far ahead of the user's head, and how far below it, in metres.")]
        private Vector2 m_InFrontOfMe = new Vector2(0.45f, 0.3f);

        [SerializeField]
        [Tooltip("The room's table, for \"put it on the table\". Empty = found in the scene.")]
        private RoomTable m_Table;

        private SceneObjectSelector m_Selector;
        private ObjectTweener m_Tweener;
        private readonly List<Renderer> m_Picked = new List<Renderer>();

        /// <summary>Distance an object moves when the user doesn't say how far, in metres.</summary>
        public float defaultDistance
        {
            get => m_DefaultDistance;
            set => m_DefaultDistance = Mathf.Max(0f, value);
        }

        /// <summary>Gap left between an object and the one it is put next to, in metres.</summary>
        public float gap
        {
            get => m_Gap;
            set => m_Gap = Mathf.Max(0f, value);
        }

        /// <summary>For "in front of me": how far ahead of the user's head (x) and how far below it (y), in metres.</summary>
        public Vector2 inFrontOfMe
        {
            get => m_InFrontOfMe;
            set => m_InFrontOfMe = value;
        }

        /// <summary>The room's table, for "put it on the table".</summary>
        public RoomTable table
        {
            get => m_Table;
            set => m_Table = value;
        }

        /// <inheritdoc/>
        public override string ToolName => "move_object";

        /// <inheritdoc/>
        public override string Description =>
            "Move one or more of the objects in the scene: in a direction from the user's point of view (left, right, " +
            "closer to the user, away, up, down) by some centimeters, and/or to a place next to another object (left " +
            "of, right of, in front of = between it and the user, behind, on top of, next to), in front of the user, " +
            "or onto the real table in the room (\"put it on the table\", a free spot on the tabletop). Several " +
            "objects move together. Say which object the way the user did, as for the color. To lay out several " +
            "objects in a row, stack, circle or grid, use arrange_objects instead.";

        /// <inheritdoc/>
        public override JObject Parameters
        {
            get
            {
                var properties = new JObject
                {
                    ["direction"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("left", "right", "closer", "away", "up", "down"),
                        ["description"] = "Move this way, from the user's point of view (closer = toward the user).",
                    },
                    ["distance_cm"] = new JObject
                    {
                        ["type"] = "number",
                        ["description"] = $"How far to move in the direction, in centimeters. Default " +
                                          $"{m_DefaultDistance * 100f:0}; \"a bit\" = 5, \"a lot\" = 30.",
                    },
                    ["relation"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray(k_LeftOf, k_RightOf, k_InFrontOf, k_Behind, k_OnTopOf, k_NextTo,
                            k_InFrontOfMe, k_OnTable),
                        ["description"] = "Put the object at this place relative to the reference object, from the " +
                                          "user's point of view (in_front_of = between it and the user). Needing no " +
                                          "reference: in_front_of_me = in front of the user; on_table = on the real " +
                                          "table in the room, at a free spot near where it is (with a direction, " +
                                          "then moved that way along the table).",
                    },
                    ["reference"] = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "The other object for the relation, named as the user did or as the result " +
                                          "lists it (\"the sphere\", \"the left cube\", \"the red one\").",
                    },
                };
                SceneObjectSelector.AddSelectionProperties(properties);
                return new JObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["additionalProperties"] = false,
                };
            }
        }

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
            if (!m_Selector.TrySelect(arguments, m_Picked, out string problem))
                return Error(problem);
            var notes = new JArray();
            for (int i = m_Picked.Count - 1; i >= 0; i--)
            {
                if (!SceneObjectSelector.IsHeld(m_Picked[i]))
                    continue;
                notes.Add($"{m_Selector.Label(m_Picked[i])} is in the user's hand: left as it is.");
                m_Picked.RemoveAt(i);
            }
            if (m_Picked.Count == 0)
                return Error("The object is in the user's hand.");

            string direction = ((string)arguments["direction"])?.Trim().ToLowerInvariant();
            string relation = ((string)arguments["relation"])?.Trim().ToLowerInvariant();
            string referenceName = (string)arguments["reference"];
            if (string.IsNullOrEmpty(direction) && string.IsNullOrEmpty(relation))
                return Error("Say where to: a direction, or a relation to another object.");

            foreach (var r in m_Picked)
                m_Tweener.Begin(r.transform);
            var labels = m_Selector.Labels(m_Picked);   // before moving: "the left cube" may become "the right cube"
            SceneObjectSelector.UserAxes(out Vector3 right, out Vector3 forward);
            Bounds group = GroupBounds(m_Picked);
            Vector3 goal = group.center;

            // To a place relative to another object (or to the user).
            if (!string.IsNullOrEmpty(relation))
            {
                if (relation == k_OnTable)
                {
                    if (!TryPlaceOnTable(group, right, forward, out goal, out string tableProblem))
                        return Error(tableProblem);
                }
                else if (relation == k_InFrontOfMe)
                {
                    var head = SceneObjectSelector.Head();
                    if (head == null)
                        return Error("Can't tell where the user is.");
                    goal = head.position + forward * m_InFrontOfMe.x + Vector3.down * m_InFrontOfMe.y;
                }
                else
                {
                    var others = new List<Renderer>(m_Selector.objects);
                    others.RemoveAll(r => m_Picked.Contains(r));
                    var reference = m_Selector.Resolve(referenceName, others);
                    if (reference == null)
                        return Error(string.IsNullOrWhiteSpace(referenceName)
                            ? $"{relation} needs a reference object."
                            : $"Couldn't tell which object \"{referenceName}\" is.");
                    if (!TryPlaceBy(relation, reference.bounds, group, right, forward, out goal))
                        return Error($"Unknown relation \"{relation}\".");
                }
            }

            // In a direction, by some distance.
            if (!string.IsNullOrEmpty(direction))
            {
                float distance = (float?)arguments["distance_cm"] is float cm && cm > 0f ? cm / 100f : m_DefaultDistance;
                switch (direction)
                {
                    case "left": goal -= right * distance; break;
                    case "right": goal += right * distance; break;
                    case "closer": goal -= forward * distance; break;
                    case "away": goal += forward * distance; break;
                    case "up": goal += Vector3.up * distance; break;
                    case "down": goal += Vector3.down * distance; break;
                    default: return Error($"Unknown direction \"{direction}\".");
                }
            }

            Vector3 delta = goal - group.center;
            foreach (var r in m_Picked)
                r.transform.position += delta;
            var objects = m_Selector.Describe();
            m_Tweener.Play();
            m_Selector.NotifyChanged(ToolName, m_Picked);

            var result = new JObject
            {
                ["moved"] = labels,
                ["moved_cm"] = Mathf.Round(delta.magnitude * 1000f) / 10f,
                ["objects"] = objects,
            };
            if (notes.Count > 0)
                result["notes"] = notes;
            return result;
        }

        // Where the group's center goes to be at the place given by the relation to the reference.
        private bool TryPlaceBy(string relation, Bounds reference, Bounds group, Vector3 right, Vector3 forward,
            out Vector3 goal)
        {
            goal = reference.center;
            float sideBySide = SceneObjectSelector.HalfExtent(reference, right) + SceneObjectSelector.HalfExtent(group, right) + m_Gap;
            float frontToBack = SceneObjectSelector.HalfExtent(reference, forward) + SceneObjectSelector.HalfExtent(group, forward) + m_Gap;
            switch (relation)
            {
                case k_LeftOf:
                    goal -= right * sideBySide;
                    break;
                case k_RightOf:
                case k_NextTo:
                    goal += right * sideBySide;
                    break;
                case k_InFrontOf:
                    goal -= forward * frontToBack;
                    break;
                case k_Behind:
                    goal += forward * frontToBack;
                    break;
                case k_OnTopOf:
                    goal.y = reference.max.y + group.extents.y + 0.002f;
                    return true;
                default:
                    return false;
            }
            goal.y = reference.min.y + group.extents.y;   // side by side: standing on the same level
            return true;
        }

        // A free spot on the room's table for the group: under where it is (kept inside the edges), or the nearest spot
        // beside it that no other object takes.
        private bool TryPlaceOnTable(Bounds group, Vector3 right, Vector3 forward, out Vector3 goal, out string problem)
        {
            goal = group.center;
            problem = null;
            if (m_Table == null)
                m_Table = FindAnyObjectByType<RoomTable>();
            if (m_Table == null || !m_Table.HasTable)
            {
                problem = "No table has been found in the room. The user can mark one in the headset's Space Setup " +
                          "(Settings > Physical Space > Space Setup).";
                return false;
            }

            float margin = Mathf.Max(group.extents.x, group.extents.z) + 0.01f;
            m_Table.TryGetPointAbove(group.center, margin, out Vector3 spot);
            var others = new List<Renderer>(m_Selector.objects);
            others.RemoveAll(r => m_Picked.Contains(r));
            float step = Mathf.Max(group.size.x, group.size.z) + m_Gap;
            Vector3[] directions = { right, -right, -forward, forward };
            for (int ring = 0; ring <= 6; ring++)
            {
                for (int d = 0; d < (ring == 0 ? 1 : directions.Length); d++)
                {
                    Vector3 wanted = spot + (ring == 0 ? Vector3.zero : directions[d] * (step * ring));
                    m_Table.TryGetPointAbove(wanted, margin, out Vector3 onTable);
                    if (ring > 0 && (onTable - wanted).sqrMagnitude > 1e-4f)
                        continue;   // off the edge
                    var place = new Bounds(onTable + Vector3.up * (group.extents.y + 0.002f), group.size);
                    if (IsFree(place, others))
                    {
                        goal = place.center;
                        return true;
                    }
                }
            }
            goal = spot + Vector3.up * (group.extents.y + 0.002f);   // crowded: under where it is
            return true;
        }

        private bool IsFree(Bounds place, List<Renderer> others)
        {
            place.Expand(m_Gap);
            foreach (var r in others)
                if (r != null && place.Intersects(r.bounds))
                    return false;
            return true;
        }

        private static Bounds GroupBounds(List<Renderer> renderers)
        {
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Count; i++)
                bounds.Encapsulate(renderers[i].bounds);
            return bounds;
        }

        private JObject Error(string problem)
        {
            m_Tweener.Play();   // nothing was moved: the objects stay where they are
            return new JObject { ["error"] = problem, ["objects"] = m_Selector.Describe() };
        }
    }
}
