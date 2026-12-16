using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRC.Toolkit.Core;

namespace cart_sw2449
{
    /// <summary>
    /// The objects the agent works on and what it can do with them: GPT-Live tools that color, scale, move and arrange
    /// them, how a request says which object it means, how objects change over to their new place, and their shadows.
    /// </summary>
    /// <remarks>
    /// Add one to the scene; <see cref="GptLiveSession"/> offers its tools to the model when it connects. Works on every
    /// object marked Editable Object (XRC Core), or on the ones listed in <see cref="selector"/>.
    /// </remarks>
    [DefaultExecutionOrder(100)]   // the shadows are drawn after the objects have moved this frame
    public class ObjectTools : AgentPartHost
    {
        [SerializeField]
        [Tooltip("The room, for \"put it on the table\" and the objects' shadows. Empty = found in the scene.")]
        private Room m_Room;

        [SerializeField]
        [Tooltip("The orb's topics, for the shadows' topic colors. Empty = found in the scene.")]
        private OrbTopics m_Topics;

        [SerializeField]
        [Tooltip("Which objects the tools work on, and which of them a request means.")]
        private SceneObjectSelector m_Selector = new SceneObjectSelector();

        [SerializeField]
        [Tooltip("How an object changes over to its new place and size.")]
        private ObjectTweener m_Tweener = new ObjectTweener();

        [SerializeField]
        [Tooltip("The tool that changes the objects' color.")]
        private CubeColorTool m_ColorTool = new CubeColorTool();

        [SerializeField]
        [Tooltip("The tool that makes the objects bigger or smaller.")]
        private ObjectScaleTool m_ScaleTool = new ObjectScaleTool();

        [SerializeField]
        [Tooltip("The tool that moves the objects.")]
        private ObjectMoveTool m_MoveTool = new ObjectMoveTool();

        [SerializeField]
        [Tooltip("The tool that lays several objects out together.")]
        private ObjectArrangeTool m_ArrangeTool = new ObjectArrangeTool();

        [SerializeField]
        [Tooltip("The objects' soft shadows on the room's table.")]
        private ObjectShadows m_Shadows = new ObjectShadows();

        /// <summary>The room, for "put it on the table" and the objects' shadows.</summary>
        public Room room
        {
            get => m_Room;
            set => m_Room = value;
        }

        /// <summary>The orb's topics, for the shadows' topic colors.</summary>
        public OrbTopics topics
        {
            get => m_Topics;
            set => m_Topics = value;
        }

        /// <summary>Which objects the tools work on, and which of them a request means.</summary>
        public SceneObjectSelector selector => m_Selector;

        /// <summary>How an object changes over to its new place and size.</summary>
        public ObjectTweener tweener => m_Tweener;

        /// <summary>The tool that changes the objects' color.</summary>
        public CubeColorTool colorTool => m_ColorTool;

        /// <summary>The tool that makes the objects bigger or smaller.</summary>
        public ObjectScaleTool scaleTool => m_ScaleTool;

        /// <summary>The tool that moves the objects.</summary>
        public ObjectMoveTool moveTool => m_MoveTool;

        /// <summary>The tool that lays several objects out together.</summary>
        public ObjectArrangeTool arrangeTool => m_ArrangeTool;

        /// <summary>The objects' soft shadows on the room's table.</summary>
        public ObjectShadows shadows => m_Shadows;

        /// <inheritdoc/>
        protected override void Awake()
        {
            if (m_Room == null)
                m_Room = FindAnyObjectByType<Room>();
            if (m_Topics == null)
                m_Topics = FindAnyObjectByType<OrbTopics>();
            base.Awake();
        }

        /// <inheritdoc/>
        protected override AgentPart[] ListParts() =>
            new AgentPart[] { m_Selector, m_Tweener, m_ColorTool, m_ScaleTool, m_MoveTool, m_ArrangeTool, m_Shadows };
    }

    /// <summary>
    /// The objects the GPT-Live object tools work on (<see cref="CubeColorTool"/>, <see cref="ObjectScaleTool"/>,
    /// <see cref="ObjectMoveTool"/>, <see cref="ObjectArrangeTool"/>), and how a request says which of them it means:
    /// by shape ("the sphere"), by place from the user's point of view (left, middle, right, nearest, farthest), by
    /// current color ("the red one"), the one the user is looking at, the one changed last, or all of them. The tools
    /// share one selector, so "it" means the object any of them changed last.
    /// </summary>
    [Serializable]
    public class SceneObjectSelector : AgentPart
    {
        /// <summary>Which object: the one the user is looking at.</summary>
        public const string k_LookedAt = "looked_at";
        /// <summary>Which object: the leftmost, from the user's point of view.</summary>
        public const string k_Left = "left";
        /// <summary>Which object: the middle one, from the user's point of view.</summary>
        public const string k_Middle = "middle";
        /// <summary>Which object: the rightmost, from the user's point of view.</summary>
        public const string k_Right = "right";
        /// <summary>Which object: the one nearest the user.</summary>
        public const string k_Nearest = "nearest";
        /// <summary>Which object: the one farthest from the user.</summary>
        public const string k_Farthest = "farthest";
        /// <summary>Which object: every one.</summary>
        public const string k_All = "all";
        /// <summary>Which object: the one(s) changed last.</summary>
        public const string k_Last = "last";

        private static readonly int k_BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int k_Color = Shader.PropertyToID("_Color");

        // Shape names, from a mesh's name; the first word is the one the model is told.
        private static readonly string[][] k_Shapes =
        {
            // Not "orb" (the agent), "can" ("can you ...") or "pill" (the orb's open shape): they'd match other talk.
            new[] { "cube", "box", "block" },
            new[] { "sphere", "ball" },
            new[] { "capsule" },
            new[] { "cylinder", "tube" },
            new[] { "plane" },
            new[] { "quad" },
        };

        [SerializeField]
        [Tooltip("Renderers of the objects. If empty, every object marked Editable Object (XRC Core) in the scene is used.")]
        private List<Renderer> m_Targets = new List<Renderer>();

        [SerializeField]
        [Tooltip("Degrees from the center of your view within which an object counts as the one you are looking at.")]
        private float m_GazeAngle = 15f;

        [SerializeField]
        [Tooltip("Seconds an object you looked at stays \"the one you are looking at\" after you look away (you often " +
                 "look at it while speaking, and away before the backend acts).")]
        private float m_GazeMemory = 8f;

        private readonly List<Renderer> m_Found = new List<Renderer>();
        private readonly List<Renderer> m_Picked = new List<Renderer>();
        private readonly List<Renderer> m_LastChanged = new List<Renderer>();
        private Renderer m_LastLookedAt;
        private float m_LastLookedAtTime = float.NegativeInfinity;

        /// <summary>
        /// Raised when a tool has changed objects: the tool's name and the objects. The objects are the tool's own
        /// list, read them in the handler.
        /// </summary>
        public event Action<string, IReadOnlyList<Renderer>> objectsChanged;

        /// <summary>The objects the tools work on.</summary>
        public IReadOnlyList<Renderer> objects => Objects();

        /// <summary>
        /// The object a request is most likely about when its words don't say: the one you are looking at (or looked
        /// at last), else the one changed last, else the first. Null if there are none.
        /// </summary>
        public Renderer target
        {
            get
            {
                var all = Objects();
                if (all.Count == 0)
                    return null;
                if (all.Count == 1)
                    return all[0];
                var last = m_LastChanged.Count > 0 ? m_LastChanged[m_LastChanged.Count - 1] : null;
                return LookedAt(all, false) ?? (last != null ? last : all[0]);
            }
        }

        /// <summary>Degrees from the center of your view within which an object counts as looked at.</summary>
        public float gazeAngle
        {
            get => m_GazeAngle;
            set => m_GazeAngle = Mathf.Max(0f, value);
        }

        /// <summary>Seconds an object you looked at stays the one you are looking at after you look away.</summary>
        public float gazeMemory
        {
            get => m_GazeMemory;
            set => m_GazeMemory = Mathf.Max(0f, value);
        }

        /// <summary>
        /// Renderers of the objects. If empty, every object marked Editable Object (XRC Core) in the scene is used.
        /// </summary>
        public List<Renderer> targets
        {
            get => m_Targets;
            set => m_Targets = value;
        }

        protected internal override void Update()
        {
            // Remember the object you look at, so "this one" still means it a few seconds later.
            var all = Objects();
            if (all.Count < 2)
                return;
            var looked = LookedAt(all, true);
            if (looked != null)
            {
                m_LastLookedAt = looked;
                m_LastLookedAtTime = Time.unscaledTime;
            }
        }

        // ---------- the tools' arguments ----------

        /// <summary>
        /// Adds the arguments that say which object (shape, which, current_color) to a tool's JSON Schema properties.
        /// </summary>
        /// <param name="properties">The tool's JSON Schema properties, which get the arguments.</param>
        public static void AddSelectionProperties(JObject properties)
        {
            properties["shape"] = new JObject
            {
                ["type"] = "string",
                ["description"] = "Only when the user names the object by its shape: \"cube\", \"sphere\", " +
                                  "\"capsule\", \"cylinder\" (\"the ball\" = sphere, \"the box\" = cube).",
            };
            properties["which"] = new JObject
            {
                ["type"] = "string",
                ["enum"] = new JArray(k_LookedAt, k_Left, k_Middle, k_Right, k_Nearest, k_Farthest, k_All, k_Last),
                ["description"] = "Which object, as the user described it, among those of the shape and current " +
                                  "color given (if any). Positions are from the user's point of view. looked_at = " +
                                  "the one the user is looking at (\"this one\", \"that\", or when the user doesn't " +
                                  "say). last = the one changed last (\"it\", \"again\"). all = every one (\"the " +
                                  "cubes\", \"everything\").",
            };
            properties["current_color"] = new JObject
            {
                ["type"] = "string",
                ["description"] = "Only when the user names the object by the color it has now, e.g. \"the red " +
                                  "one\": that color (\"red\").",
            };
        }

        /// <summary>
        /// The objects a tool call means, from its shape, which and current_color arguments. False, with the reason,
        /// when none fits.
        /// </summary>
        /// <param name="arguments">The tool call's arguments.</param>
        /// <param name="results">Gets the objects.</param>
        /// <param name="problem">Why no object fits, for the model; null if some do.</param>
        /// <returns>True if at least one object fits.</returns>
        public bool TrySelect(JObject arguments, List<Renderer> results, out string problem)
        {
            results.Clear();
            var all = Objects();
            if (all.Count == 0)
            {
                problem = "There are no objects (looked for objects marked Editable Object).";
                return false;
            }
            string which = ((string)(arguments["which"] ?? arguments["cube"]))?.Trim().ToLowerInvariant();
            if (!Pick(all, which, (string)arguments["shape"], (string)arguments["current_color"], out problem))
                return false;
            results.AddRange(m_Picked);
            return true;
        }

        /// <summary>
        /// One object as a user or the model names it ("the sphere", "the left cube", "the red one", "this one"),
        /// among <paramref name="among"/> (all the objects if null). Null if the words name none.
        /// </summary>
        /// <param name="description">The object, as the user or the model names it.</param>
        /// <param name="among">The objects to choose from; null = all of them.</param>
        /// <returns>The object, or null.</returns>
        public Renderer Resolve(string description, IList<Renderer> among = null)
        {
            if (string.IsNullOrWhiteSpace(description))
                return null;
            var candidates = new List<Renderer>(among ?? Objects());
            candidates.RemoveAll(r => r == null);
            if (candidates.Count == 0)
                return null;

            // Exactly one of the labels the tools give back ("the left cube").
            string wanted = description.Trim();
            foreach (var candidate in candidates)
            {
                string label = Label(candidate);
                if (string.Equals(label, wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(label, "the " + wanted, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            string shape = MentionedShape(description, candidates);
            string which = MentionedWhich(description);
            string color = MentionedColor(description);
            bool lookedAt = WordIndex(description, "this") >= 0 || WordIndex(description, "that") >= 0;
            if (shape == null && which == null && color == null && !lookedAt)
                return null;
            if (!Pick(candidates, which == k_All ? null : which, shape, color, out _))
                return null;
            return m_Picked.Count > 0 ? m_Picked[0] : null;
        }

        /// <summary>
        /// The objects a request is most likely about before a tool is called, read from what the user said the way the
        /// model reads it: a shape ("the cylinder"), a place ("the left one", "the nearest"), or all of them. When the
        /// words name neither, the object you are looking at (see <see cref="target"/>).
        /// </summary>
        /// <param name="text">What the user said.</param>
        /// <param name="results">Gets the objects.</param>
        public void GuessTargets(string text, List<Renderer> results)
        {
            results.Clear();
            var all = Objects();
            if (all.Count == 0)
                return;
            string shape = MentionedShape(text, all);
            string which = MentionedWhich(text);
            if ((shape != null || which != null) && Pick(all, which, shape, null, out _))
            {
                results.AddRange(m_Picked);
                return;
            }
            var guess = target;
            if (guess != null)
                results.Add(guess);
        }

        /// <summary>Whether <paramref name="text"/> mentions one of the objects: its shape, or a word for any object.</summary>
        /// <param name="text">What the user said.</param>
        /// <returns>True if the text mentions one of the objects.</returns>
        public bool IsMentioned(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;
            foreach (var r in Objects())
            {
                string[] words = ShapeWords(r);
                if (words == null)
                    continue;
                foreach (string word in words)
                    if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
            }
            return text.IndexOf("object", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// A tool has changed <paramref name="changed"/>: they become the ones changed last ("it", "again"), and
        /// <see cref="objectsChanged"/> is raised.
        /// </summary>
        public void NotifyChanged(string toolName, IReadOnlyList<Renderer> changed)
        {
            if (changed == null || changed.Count == 0)
                return;
            m_LastChanged.Clear();
            foreach (var r in changed)
                if (r != null)
                    m_LastChanged.Add(r);
            objectsChanged?.Invoke(toolName, changed);
        }

        // ---------- what the model is told ----------

        /// <summary>Every object's name, shape, place, color and size, so the model can say which one it changed.</summary>
        /// <returns>One entry per object, for a tool's result.</returns>
        public JArray Describe()
        {
            var all = Objects();
            var list = new JArray();
            foreach (var r in all)
                list.Add(new JObject
                {
                    ["object"] = Label(r),
                    ["shape"] = Shape(r),
                    ["position"] = Position(r, all),
                    ["color"] = "#" + ColorUtility.ToHtmlStringRGB(CurrentColor(r)),
                    ["size_cm"] = Mathf.Round(LargestSize(r) * 1000f) / 10f,
                });
            return list;
        }

        /// <summary>"the sphere" when it is the only one of its shape, else "the left cube", "the middle cube", ...</summary>
        /// <param name="r">The object.</param>
        /// <returns>Its name among the objects.</returns>
        public string Label(Renderer r)
        {
            var all = Objects();
            string shape = Shape(r);
            int same = 0;
            foreach (var other in all)
                if (Shape(other) == shape)
                    same++;
            return same <= 1 ? $"the {shape}" : $"the {Position(r, all)} {shape}";
        }

        /// <summary>Labels of <paramref name="objects"/>, for a tool's result.</summary>
        /// <param name="objects">The objects.</param>
        /// <returns>Their names.</returns>
        public JArray Labels(IEnumerable<Renderer> objects)
        {
            var list = new JArray();
            foreach (var r in objects)
                list.Add(Label(r));
            return list;
        }

        // ---------- shared helpers ----------

        /// <summary>An object's shape ("cube", "sphere", ...), from its mesh or its collider; "object" if unknown.</summary>
        /// <param name="r">The object.</param>
        /// <returns>The shape's name.</returns>
        public static string Shape(Renderer r)
        {
            string[] words = ShapeWords(r);
            return words != null ? words[0] : "object";
        }

        /// <summary>Whether a hand is holding the object (tools leave it where the hand puts it).</summary>
        /// <param name="r">The object.</param>
        /// <returns>True while a hand holds it.</returns>
        public static bool IsHeld(Renderer r) =>
            r != null && r.TryGetComponent<XRGrabInteractable>(out var grab) && grab.isSelected;

        /// <summary>The object's size along its own axes, in metres (its mesh's size times its scale).</summary>
        /// <param name="r">The object.</param>
        /// <returns>Its width, height and depth, in metres.</returns>
        public static Vector3 Size(Renderer r)
        {
            if (r == null)
                return Vector3.zero;
            if (r.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null)
                return Vector3.Scale(filter.sharedMesh.bounds.size, r.transform.lossyScale);
            return r.bounds.size;
        }

        /// <summary>The object's largest side, in metres.</summary>
        /// <param name="r">The object.</param>
        /// <returns>The largest side, in metres.</returns>
        public static float LargestSize(Renderer r)
        {
            Vector3 size = Size(r);
            return Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        }

        /// <summary>Moves the object so the center of its bounds is at <paramref name="center"/>.</summary>
        public static void PlaceCenter(Renderer r, Vector3 center) =>
            r.transform.position += center - r.bounds.center;

        /// <summary>Half the width of <paramref name="bounds"/> along a direction.</summary>
        /// <param name="bounds">The box to measure.</param>
        /// <param name="direction">The direction to measure along, with a length of 1.</param>
        /// <returns>Half the width, in metres.</returns>
        public static float HalfExtent(Bounds bounds, Vector3 direction) =>
            Mathf.Abs(direction.x) * bounds.extents.x + Mathf.Abs(direction.y) * bounds.extents.y
            + Mathf.Abs(direction.z) * bounds.extents.z;

        /// <summary>The user's head (the main camera), or null.</summary>
        /// <returns>The main camera's transform, or null.</returns>
        public static Transform Head()
        {
            var camera = Camera.main;
            return camera != null ? camera.transform : null;
        }

        /// <summary>The user's right and forward directions, level with the floor.</summary>
        /// <param name="right">The user's right.</param>
        /// <param name="forward">Where the user faces.</param>
        public static void UserAxes(out Vector3 right, out Vector3 forward)
        {
            var head = Head();
            forward = head != null ? Vector3.ProjectOnPlane(head.forward, Vector3.up) : Vector3.forward;
            if (forward.sqrMagnitude < 1e-6f && head != null)
                forward = Vector3.ProjectOnPlane(head.up, Vector3.up);   // looking straight down
            forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            right = Vector3.Cross(Vector3.up, forward);
        }

        /// <summary>How far right of the center of your view the object is (negative = left).</summary>
        /// <param name="r">The object.</param>
        /// <returns>The distance to the right, in metres; negative = to the left.</returns>
        public static float Across(Renderer r)
        {
            var head = Head();
            return head != null ? head.InverseTransformPoint(r.bounds.center).x : r.bounds.center.x;
        }

        /// <summary>How far the object is from your head.</summary>
        /// <param name="r">The object.</param>
        /// <returns>The distance, in metres.</returns>
        public static float Distance(Renderer r)
        {
            var head = Head();
            return head != null ? (r.bounds.center - head.position).magnitude : r.bounds.center.magnitude;
        }

        /// <summary>Colors the object's own material (a per-object copy; the asset is not changed).</summary>
        /// <param name="r">The object.</param>
        /// <param name="color">The new color.</param>
        public static void ApplyColor(Renderer r, Color color)
        {
            if (r == null)
                return;
            Material material = r.material;
            if (material.HasProperty(k_BaseColor)) material.SetColor(k_BaseColor, color);
            if (material.HasProperty(k_Color)) material.SetColor(k_Color, color);
        }

        /// <summary>An object's current color.</summary>
        /// <param name="r">The object.</param>
        /// <returns>The color of its material.</returns>
        public static Color CurrentColor(Renderer r)
        {
            if (r == null)
                return Color.clear;
            Material material = r.sharedMaterial;
            if (material == null)
                return Color.clear;
            if (material.HasProperty(k_BaseColor)) return material.GetColor(k_BaseColor);
            if (material.HasProperty(k_Color)) return material.GetColor(k_Color);
            return Color.white;
        }

        /// <summary>A color from a name ("red", "light gray") or a hex code ("#FF8800", "ff8800").</summary>
        /// <param name="text">The name or code.</param>
        /// <param name="color">The color, if the text names one.</param>
        /// <returns>True if the text names a color.</returns>
        public static bool TryParseColor(string text, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string value = text.Trim().ToLowerInvariant().Replace(" ", "").Replace("-", "");
            switch (value)
            {
                // Names Unity's parser doesn't know.
                case "pink": color = new Color(1f, 0.41f, 0.71f); return true;
                case "gray":
                case "grey": color = Color.gray; return true;
                case "lightgray":
                case "lightgrey": color = new Color(0.83f, 0.83f, 0.83f); return true;
                case "darkgray":
                case "darkgrey": color = new Color(0.33f, 0.33f, 0.33f); return true;
                case "violet": color = new Color(0.56f, 0f, 1f); return true;
                case "gold": color = new Color(1f, 0.84f, 0f); return true;
                case "turquoise": color = new Color(0.25f, 0.88f, 0.82f); return true;
                case "lavender": color = new Color(0.71f, 0.49f, 0.86f); return true;
                case "beige": color = new Color(0.96f, 0.96f, 0.86f); return true;
            }

            // Hex without "#", e.g. "ff8800".
            if (value.Length == 6 || value.Length == 8)
            {
                bool isHex = true;
                foreach (char c in value)
                    isHex &= Uri.IsHexDigit(c);
                if (isHex)
                    value = "#" + value;
            }

            // Handles #RGB, #RRGGBB, #RRGGBBAA and names like red, cyan, blue, green, yellow, orange, purple, brown, navy, teal...
            return ColorUtility.TryParseHtmlString(value, out color);
        }

        // ---------- which object ----------

        private bool Pick(List<Renderer> all, string which, string shape, string currentColor, out string problem)
        {
            problem = null;
            m_Picked.Clear();
            var candidates = all;

            // "The sphere", "the ball": the objects of that shape.
            if (!string.IsNullOrWhiteSpace(shape))
            {
                string wanted = CanonicalShape(shape);
                var ofShape = new List<Renderer>();
                foreach (var r in candidates)
                    if (Shape(r) == wanted)
                        ofShape.Add(r);
                if (ofShape.Count == 0)
                {
                    problem = $"There is no {shape}.";
                    return false;
                }
                candidates = ofShape;
            }

            // "The red one": the objects whose color is close to the one named (and as close as the best match).
            if (!string.IsNullOrWhiteSpace(currentColor))
            {
                if (!TryParseColor(currentColor, out Color wanted))
                {
                    problem = $"Unknown current color \"{currentColor}\".";
                    return false;
                }
                float best = float.PositiveInfinity;
                foreach (var r in candidates)
                    best = Mathf.Min(best, ColorDistance(CurrentColor(r), wanted));
                if (best > 0.45f)
                {
                    problem = $"No {(string.IsNullOrWhiteSpace(shape) ? "object" : shape)} is {currentColor}.";
                    return false;
                }
                var ofColor = new List<Renderer>();
                foreach (var r in candidates)
                    if (ColorDistance(CurrentColor(r), wanted) <= best + 0.1f)
                        ofColor.Add(r);
                candidates = ofColor;
            }

            if (candidates.Count == 1 && which != k_All)
            {
                m_Picked.Add(candidates[0]);
                return true;
            }

            switch (which)
            {
                case k_All:
                    m_Picked.AddRange(candidates);
                    break;
                case k_Left:
                case k_Middle:
                case k_Right:
                {
                    var sorted = new List<Renderer>(candidates);
                    sorted.Sort((a, b) => Across(a).CompareTo(Across(b)));   // left to right
                    m_Picked.Add(which == k_Left ? sorted[0] : which == k_Right ? sorted[sorted.Count - 1] : sorted[sorted.Count / 2]);
                    break;
                }
                case k_Nearest:
                case k_Farthest:
                {
                    var sorted = new List<Renderer>(candidates);
                    sorted.Sort((a, b) => Distance(a).CompareTo(Distance(b)));
                    m_Picked.Add(which == k_Nearest ? sorted[0] : sorted[sorted.Count - 1]);
                    break;
                }
                case k_Last:
                    foreach (var r in m_LastChanged)
                        if (r != null && candidates.Contains(r))
                            m_Picked.Add(r);
                    if (m_Picked.Count == 0)
                        m_Picked.Add(LookedAt(candidates, false));
                    break;
                default:   // looked_at, or not said
                    m_Picked.Add(LookedAt(candidates, false));
                    break;
            }
            m_Picked.RemoveAll(r => r == null);
            if (m_Picked.Count == 0)
                m_Picked.Add(candidates[0]);
            return true;
        }

        private static string[] ShapeWords(Renderer r)
        {
            if (r == null)
                return null;
            if (r.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null)
            {
                string mesh = filter.sharedMesh.name;
                foreach (var words in k_Shapes)
                    if (mesh.IndexOf(words[0], StringComparison.OrdinalIgnoreCase) >= 0)
                        return words;
            }
            if (r.TryGetComponent<SphereCollider>(out _)) return k_Shapes[1];
            if (r.TryGetComponent<CapsuleCollider>(out _)) return k_Shapes[2];
            if (r.TryGetComponent<BoxCollider>(out _)) return k_Shapes[0];
            return null;
        }

        private static string CanonicalShape(string shape)
        {
            string value = shape.Trim().ToLowerInvariant();
            foreach (var words in k_Shapes)
                foreach (string word in words)
                    if (value.Contains(word))
                        return words[0];
            return value;
        }

        // The shape named first in the text, among the shapes in the scene ("make the cube like the sphere" = cube).
        private static string MentionedShape(string text, List<Renderer> among)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            string first = null;
            int firstAt = int.MaxValue;
            foreach (var words in k_Shapes)
            {
                bool present = false;
                foreach (var r in among)
                    present |= Shape(r) == words[0];
                if (!present)
                    continue;
                foreach (string word in words)
                {
                    int at = WordIndex(text, word);
                    if (at >= 0 && at < firstAt)
                    {
                        firstAt = at;
                        first = words[0];
                    }
                }
            }
            return first;
        }

        // Which object by its place, or all of them, as the text says; null if it says neither.
        private static string MentionedWhich(string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            if (WordIndex(text, "all") >= 0 || WordIndex(text, "every") >= 0 || WordIndex(text, "both") >= 0
                || WordIndex(text, "everything") >= 0)
                return k_All;
            if (WordIndex(text, "left") >= 0) return k_Left;
            if (WordIndex(text, "right") >= 0) return k_Right;
            if (WordIndex(text, "middle") >= 0 || WordIndex(text, "center") >= 0 || WordIndex(text, "centre") >= 0)
                return k_Middle;
            if (WordIndex(text, "nearest") >= 0 || WordIndex(text, "closest") >= 0) return k_Nearest;
            if (WordIndex(text, "farthest") >= 0 || WordIndex(text, "furthest") >= 0) return k_Farthest;
            return null;
        }

        // A color named in the text ("the red one" = red), or null.
        private static string MentionedColor(string text)
        {
            foreach (string word in text.Split(new[] { ' ', ',', '.', '!', '?', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.Length < 3)
                    continue;
                if (word[0] != '#' && word.Length == 6 && IsHexWord(word))
                    continue;   // "facade", "accede": words that happen to be hex
                if (TryParseColor(word, out _))
                    return word;
            }
            return null;
        }

        private static bool IsHexWord(string word)
        {
            foreach (char c in word)
                if (!Uri.IsHexDigit(c))
                    return false;
            return true;
        }

        // Where a whole word (or its plural) starts in the text, or -1: "right" is not found in "bright".
        private static int WordIndex(string text, string word)
        {
            int from = 0;
            while (from < text.Length)
            {
                int at = text.IndexOf(word, from, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                    return -1;
                int end = at + word.Length;
                if (end < text.Length && (text[end] == 's' || text[end] == 'S'))
                    end++;
                bool startOk = at == 0 || !char.IsLetter(text[at - 1]);
                bool endOk = end >= text.Length || !char.IsLetter(text[end]);
                if (startOk && endOk)
                    return at;
                from = at + 1;
            }
            return -1;
        }

        // The object you are looking at. Strict: only one within the gaze angle now. Otherwise also the one you looked
        // at a moment ago, or, failing that, the one nearest the center of your view.
        private Renderer LookedAt(List<Renderer> among, bool strict)
        {
            var head = Head();
            Renderer best = null;
            float bestAngle = float.PositiveInfinity;
            foreach (var r in among)
            {
                if (r == null)
                    continue;
                float angle = head != null ? Vector3.Angle(head.forward, r.bounds.center - head.position) : 0f;
                if (angle < bestAngle)
                {
                    bestAngle = angle;
                    best = r;
                }
            }
            if (bestAngle <= m_GazeAngle || head == null)
                return best;
            if (strict)
                return null;
            if (m_LastLookedAt != null && among.Contains(m_LastLookedAt)
                && Time.unscaledTime - m_LastLookedAtTime <= m_GazeMemory)
                return m_LastLookedAt;
            return best;
        }

        private static float ColorDistance(Color a, Color b) =>
            new Vector3(a.r - b.r, a.g - b.g, a.b - b.b).magnitude;

        // Where an object is among all of them, left to right from the user's point of view.
        private static string Position(Renderer r, List<Renderer> all)
        {
            if (all.Count == 1)
                return "only";
            var sorted = new List<Renderer>(all);
            sorted.Sort((a, b) => Across(a).CompareTo(Across(b)));
            int index = sorted.IndexOf(r);
            if (index == 0)
                return "left";
            if (index == sorted.Count - 1)
                return "right";
            return sorted.Count == 3 ? "middle" : $"{index + 1} from the left";
        }

        // The objects: the listed ones, or every object marked Editable Object in the scene.
        private List<Renderer> Objects()
        {
            if (m_Targets.Count > 0)
            {
                m_Found.Clear();
                foreach (var r in m_Targets)
                    if (r != null)
                        m_Found.Add(r);
                return m_Found;
            }
            bool stale = m_Found.Count == 0;
            foreach (var found in m_Found)
                stale |= found == null;
            if (stale)
            {
                m_Found.Clear();
                foreach (var editable in FindObjectsByType<EditableObject>(FindObjectsSortMode.None))
                {
                    if (!editable.TryGetComponent<Renderer>(out var r))
                        r = editable.GetComponentInChildren<Renderer>();
                    if (r != null && !m_Found.Contains(r))
                        m_Found.Add(r);
                }
            }
            return m_Found;
        }
    }

    /// <summary>
    /// Takes objects to where the object tools put them. A tool calls <see cref="Begin"/> for each object it is about
    /// to change, sets the object's final position, rotation and scale (so everything it measures afterwards, such as
    /// bounds, is already final), then calls <see cref="Play"/>: each object goes back to where it was and changes over.
    /// <para>With <see cref="TransitionStyle.Fade"/> (default), the object first stays where it is for the preview time
    /// (while <see cref="OrbObjectHighlighter"/> outlines where it will be). Then it crossfades: a copy of it thins away
    /// where it was, from the top down like lifting mist, while the object itself gathers at its new place and size from
    /// the bottom up. With <see cref="TransitionStyle.Glide"/>, it slides there.</para>
    /// An object a hand grabs stops changing at once.
    /// </summary>
    [Serializable]
    public class ObjectTweener : AgentPart
    {
        /// <summary>How an object changes over to its new place and size.</summary>
        public enum TransitionStyle
        {
            /// <summary>Crossfades: thins away where it is, and gathers at its new place and size.</summary>
            Fade,
            /// <summary>Slides and grows or shrinks to its new place and size.</summary>
            Glide,
        }

        private static readonly int k_BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int k_Metallic = Shader.PropertyToID("_Metallic");
        private static readonly int k_Smoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int k_Fade = Shader.PropertyToID("_Fade");
        private static readonly int k_EdgeColor = Shader.PropertyToID("_EdgeColor");
        private static readonly int k_NoiseScale = Shader.PropertyToID("_NoiseScale");
        private static readonly int k_HeightRange = Shader.PropertyToID("_HeightRange");

        [SerializeField]
        [Tooltip("Fade: the object crossfades to its new place and size. Glide: it slides there.")]
        private TransitionStyle m_Style = TransitionStyle.Fade;

        [SerializeField]
        [Tooltip("Fade: seconds the object stays where it is before fading, while its new place is outlined.")]
        private float m_PreviewTime = 1f;

        [SerializeField]
        [Tooltip("Fade: seconds the old copy takes to thin away, and the object to gather at its new place.")]
        private float m_FadeTime = 0.8f;

        [SerializeField]
        [Tooltip("Fade: how much the two overlap, 0 to 1 (0 = gone before it starts to gather, 1 = at the same time).")]
        [Range(0f, 1f)]
        private float m_Overlap = 0.55f;

        [SerializeField]
        [Tooltip("Fade: how much the old copy swells as it thins away (0.04 = 4%).")]
        private float m_DriftScale = 0.04f;

        [SerializeField]
        [Tooltip("Fade: how far the old copy rises as it thins away, in metres.")]
        private float m_DriftRise = 0.015f;

        [SerializeField]
        [Tooltip("Glide: seconds to slide to the new place, rotation and size.")]
        private float m_GlideTime = 0.7f;

        [SerializeField]
        [Tooltip("Shader objects are drawn with while they fade (CART/ObjectFade). Set here so builds include it.")]
        private Shader m_FadeShader;

        [SerializeField]
        [Tooltip("Color of the faint glow along the front while an object fades.")]
        private Color m_EdgeColor = new Color(0.7f, 0.7f, 0.72f, 1f);

        private sealed class Tween
        {
            public Transform Target;
            public Renderer Renderer;
            public Vector3 FromPosition, ToPosition;
            public Quaternion FromRotation, ToRotation;
            public Vector3 FromScale, ToScale;
            public float Start;
            public bool Fades;                 // crossfades (else glides), decided when it starts
            public bool Arrived;               // Fade: at its new place, gathering
            public Material[] OwnMaterials;    // Fade: the object's materials, put back after
            public Material FadeMaterial;      // Fade: the object while it gathers
            public float CurrentFade;          // Fade: how far gone the object is now, 0 to 1
            public GameObject Ghost;           // Fade: the copy thinning away where it was
            public Material GhostMaterial;
            public Vector3 GhostScale;
            public Vector3 GhostPosition;
        }

        private readonly List<Tween> m_Tweens = new List<Tween>();
        private readonly List<Tween> m_Begun = new List<Tween>();

        /// <summary>How an object changes over to its new place and size.</summary>
        public TransitionStyle style
        {
            get => m_Style;
            set => m_Style = value;
        }

        /// <summary>Fade: seconds the object stays where it is before fading, while its new place is outlined.</summary>
        public float previewTime
        {
            get => m_PreviewTime;
            set => m_PreviewTime = Mathf.Max(0f, value);
        }

        /// <summary>Fade: seconds the old copy takes to thin away, and the object to gather at its new place.</summary>
        public float fadeTime
        {
            get => m_FadeTime;
            set => m_FadeTime = Mathf.Max(0.01f, value);
        }

        /// <summary>Fade: how much thinning away and gathering overlap, 0 to 1.</summary>
        public float overlap
        {
            get => m_Overlap;
            set => m_Overlap = Mathf.Clamp01(value);
        }

        /// <summary>Fade: how much the old copy swells as it thins away (0.04 = 4%).</summary>
        public float driftScale
        {
            get => m_DriftScale;
            set => m_DriftScale = value;
        }

        /// <summary>Fade: how far the old copy rises as it thins away, in metres.</summary>
        public float driftRise
        {
            get => m_DriftRise;
            set => m_DriftRise = value;
        }

        /// <summary>Glide: seconds to slide to the new place, rotation and size.</summary>
        public float glideTime
        {
            get => m_GlideTime;
            set => m_GlideTime = Mathf.Max(0f, value);
        }

        /// <summary>Shader objects are drawn with while they fade (CART/ObjectFade).</summary>
        public Shader fadeShader
        {
            get => m_FadeShader;
            set => m_FadeShader = value;
        }

        /// <summary>Color of the faint glow along the front while an object fades.</summary>
        public Color edgeColor
        {
            get => m_EdgeColor;
            set => m_EdgeColor = value;
        }

        /// <summary>Seconds from <see cref="Play"/> until an object is at its new place, solid again.</summary>
        public float totalTime => m_Style == TransitionStyle.Fade
            ? m_PreviewTime + m_FadeTime * (2f - m_Overlap)
            : m_GlideTime;

        protected internal override void Awake()
        {
            if (m_FadeShader == null)
                m_FadeShader = Shader.Find("CART/ObjectFade");
        }

        protected internal override void Update()
        {
            float now = Time.unscaledTime;
            for (int i = m_Tweens.Count - 1; i >= 0; i--)
            {
                var tween = m_Tweens[i];
                if (tween.Target == null || IsHeld(tween.Target))
                {
                    EndFade(tween);   // the hand has it now: solid, where the hand holds it
                    m_Tweens.RemoveAt(i);
                    continue;
                }
                if (tween.Fades ? UpdateFade(tween, now) : UpdateGlide(tween, now))
                    m_Tweens.RemoveAt(i);
            }
        }

        protected internal override void OnDisable()
        {
            foreach (var tween in m_Tweens)
                End(tween);   // never leave an object halfway
            m_Tweens.Clear();
            m_Begun.Clear();
        }

        /// <summary>
        /// Remembers where <paramref name="target"/> is now, before a tool changes it. An object still changing from
        /// an earlier call is put at its final place first.
        /// </summary>
        public void Begin(Transform target)
        {
            if (target == null)
                return;
            Finish(target);
            foreach (var begun in m_Begun)
                if (begun.Target == target)
                    return;
            m_Begun.Add(new Tween
            {
                Target = target,
                Renderer = target.GetComponent<Renderer>(),
                FromPosition = target.position,
                FromRotation = target.rotation,
                FromScale = target.localScale,
            });
        }

        /// <summary>
        /// Every object given to <see cref="Begin"/> since the last call goes back to where it was and changes over to
        /// where it is now.
        /// </summary>
        public void Play()
        {
            float now = Time.unscaledTime;
            foreach (var tween in m_Begun)
            {
                if (tween.Target == null)
                    continue;
                tween.ToPosition = tween.Target.position;
                tween.ToRotation = tween.Target.rotation;
                tween.ToScale = tween.Target.localScale;
                tween.Start = now;
                tween.Fades = m_Style == TransitionStyle.Fade && m_FadeShader != null
                              && tween.Renderer != null && tween.Target.TryGetComponent<MeshFilter>(out _);
                if (tween.FromPosition == tween.ToPosition && tween.FromRotation == tween.ToRotation
                    && tween.FromScale == tween.ToScale)
                    continue;   // not changed
                SetPose(tween, 0f);
                m_Tweens.Add(tween);
            }
            m_Begun.Clear();
        }

        /// <summary>Puts <paramref name="target"/> at its final place, solid, at once, if it is changing.</summary>
        public void Finish(Transform target)
        {
            for (int i = m_Tweens.Count - 1; i >= 0; i--)
            {
                if (m_Tweens[i].Target != target)
                    continue;
                End(m_Tweens[i]);
                m_Tweens.RemoveAt(i);
            }
        }

        /// <summary>
        /// Where <paramref name="target"/> is going, while it is changing: its final position, rotation and world
        /// scale. False if it is not changing.
        /// </summary>
        /// <param name="target">The object.</param>
        /// <param name="position">Its final position, in world space.</param>
        /// <param name="rotation">Its final rotation, in world space.</param>
        /// <param name="worldScale">Its final scale, in world space.</param>
        /// <returns>True while the object is changing.</returns>
        public bool TryGetGoal(Transform target, out Vector3 position, out Quaternion rotation, out Vector3 worldScale)
        {
            foreach (var tween in m_Tweens)
            {
                if (tween.Target != target)
                    continue;
                position = tween.ToPosition;
                rotation = tween.ToRotation;
                worldScale = WorldScale(target, tween.ToScale);
                return true;
            }
            position = default;
            rotation = default;
            worldScale = default;
            return false;
        }

        /// <summary>
        /// How much of <paramref name="target"/> is visible now: 1 normally, less while it gathers at its new place after
        /// a fade (for things that go with it, such as its shadow).
        /// </summary>
        /// <param name="target">The object.</param>
        /// <returns>0 = not visible, 1 = fully visible.</returns>
        public float Visibility(Transform target)
        {
            foreach (var tween in m_Tweens)
                if (tween.Target == target && tween.FadeMaterial != null)
                    return 1f - tween.CurrentFade;
            return 1f;
        }

        // ---------- glide ----------

        private bool UpdateGlide(Tween tween, float now)
        {
            float t = m_GlideTime <= 0f ? 1f : Mathf.Clamp01((now - tween.Start) / m_GlideTime);
            SetPose(tween, Ease(t));
            return t >= 1f;
        }

        // ---------- fade ----------

        // Stays for the preview, then crossfades: the copy thins away where it was while the object gathers at its new
        // place. True when it is done.
        private bool UpdateFade(Tween tween, float now)
        {
            float elapsed = now - tween.Start - m_PreviewTime;
            if (elapsed < 0f)
                return false;   // its new place is being outlined
            if (!tween.Arrived)
                StartCrossfade(tween);

            float outT = Mathf.Clamp01(elapsed / m_FadeTime);
            float inT = Mathf.Clamp01((elapsed - m_FadeTime * (1f - m_Overlap)) / m_FadeTime);

            // The old copy: thins away, swelling a little and rising, like mist lifting off.
            if (tween.Ghost != null)
            {
                float gone = Ease(outT);
                tween.GhostMaterial.SetFloat(k_Fade, gone);
                tween.Ghost.transform.localScale = tween.GhostScale * (1f + m_DriftScale * gone);
                tween.Ghost.transform.position = tween.GhostPosition + Vector3.up * (m_DriftRise * gone);
                if (outT >= 1f)
                    DestroyGhost(tween);
            }

            // The object: gathers at its new place.
            float fade = 1f - Ease(inT);
            tween.CurrentFade = fade;
            tween.FadeMaterial.SetFloat(k_Fade, fade);
            // A color set meanwhile goes to a copy Renderer.material made of the fade material: fade that too.
            var current = tween.Renderer.sharedMaterial;
            if (current != null && current != tween.FadeMaterial && current.shader == m_FadeShader)
                current.SetFloat(k_Fade, fade);

            if (inT < 1f)
                return false;
            EndFade(tween);
            return true;
        }

        // A copy of the object is left where it was, to thin away; the object goes to its new place, unseen, to gather.
        private void StartCrossfade(Tween tween)
        {
            var r = tween.Renderer;
            var own = r.sharedMaterial;
            Color color = SceneObjectSelector.CurrentColor(r);
            float metallic = own != null && own.HasProperty(k_Metallic) ? own.GetFloat(k_Metallic) : 0f;
            float smoothness = own != null && own.HasProperty(k_Smoothness) ? own.GetFloat(k_Smoothness) : 0.5f;

            // The copy, where the object is now.
            Bounds before = r.bounds;
            tween.GhostMaterial = MakeFadeMaterial(color, metallic, smoothness, before, 0f);
            var ghost = new GameObject($"{tween.Target.name} (fading)");
            ghost.transform.SetPositionAndRotation(tween.Target.position, tween.Target.rotation);
            ghost.transform.localScale = tween.GhostScale = tween.Target.lossyScale;
            tween.GhostPosition = tween.Target.position;
            ghost.AddComponent<MeshFilter>().sharedMesh = tween.Target.GetComponent<MeshFilter>().sharedMesh;
            var ghostRenderer = ghost.AddComponent<MeshRenderer>();
            ghostRenderer.sharedMaterial = tween.GhostMaterial;
            ghostRenderer.shadowCastingMode = ShadowCastingMode.Off;
            tween.Ghost = ghost;

            // The object, at its new place and size, not yet there.
            SetPose(tween, 1f);
            tween.Arrived = true;
            tween.OwnMaterials = r.sharedMaterials;
            tween.FadeMaterial = MakeFadeMaterial(color, metallic, smoothness, r.bounds, 1f);
            var materials = new Material[tween.OwnMaterials.Length];
            for (int i = 0; i < materials.Length; i++)
                materials[i] = tween.FadeMaterial;
            r.sharedMaterials = materials;
        }

        private Material MakeFadeMaterial(Color color, float metallic, float smoothness, Bounds bounds, float fade)
        {
            var material = new Material(m_FadeShader) { name = "Object Fade (Instance)" };
            material.SetColor(k_BaseColor, color);
            material.SetFloat(k_Metallic, metallic);
            material.SetFloat(k_Smoothness, smoothness);
            material.SetColor(k_EdgeColor, m_EdgeColor);
            material.SetFloat(k_Fade, fade);
            // Wisps sized to the object (a few across it), and the height it fades over.
            float size = Mathf.Max(0.01f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)));
            material.SetFloat(k_NoiseScale, Mathf.Clamp(3.5f / size, 8f, 80f));
            material.SetVector(k_HeightRange, new Vector4(bounds.min.y, bounds.max.y, 0f, 0f));
            return material;
        }

        // Its own materials back, in the color it has now (a color may have been set while it faded).
        private void EndFade(Tween tween)
        {
            DestroyGhost(tween);
            if (tween.FadeMaterial == null)
                return;
            var r = tween.Renderer;
            if (r != null)
            {
                Color color = CurrentFadeColor(r, tween.FadeMaterial);
                r.sharedMaterials = tween.OwnMaterials;
                if (SceneObjectSelector.CurrentColor(r) != color)
                    SceneObjectSelector.ApplyColor(r, color);
            }
            Destroy(tween.FadeMaterial);
            tween.FadeMaterial = null;
            tween.OwnMaterials = null;
        }

        private static void DestroyGhost(Tween tween)
        {
            if (tween.Ghost != null)
                Destroy(tween.Ghost);
            if (tween.GhostMaterial != null)
                Destroy(tween.GhostMaterial);
            tween.Ghost = null;
            tween.GhostMaterial = null;
        }

        // The fading object's color now: a color tool may have changed it, on the fade material or on a copy of it.
        private static Color CurrentFadeColor(Renderer r, Material fade)
        {
            var current = r.sharedMaterial;
            if (current != null && current != fade && current.HasProperty(k_BaseColor))
            {
                Color color = current.GetColor(k_BaseColor);
                if (current.shader == fade.shader)
                    Destroy(current);   // the copy Renderer.material made of the fade material
                return color;
            }
            return fade.GetColor(k_BaseColor);
        }

        // ---------- both ----------

        private void End(Tween tween)
        {
            if (tween.Target == null)
            {
                DestroyGhost(tween);
                return;
            }
            SetPose(tween, 1f);
            EndFade(tween);
        }

        private static void SetPose(Tween tween, float t)
        {
            var target = tween.Target;
            target.SetPositionAndRotation(
                Vector3.LerpUnclamped(tween.FromPosition, tween.ToPosition, t),
                Quaternion.SlerpUnclamped(tween.FromRotation, tween.ToRotation, t));
            target.localScale = Vector3.LerpUnclamped(tween.FromScale, tween.ToScale, t);
        }

        private static Vector3 WorldScale(Transform target, Vector3 localScale)
        {
            var parent = target.parent;
            return parent != null ? Vector3.Scale(parent.lossyScale, localScale) : localScale;
        }

        // Eases in and out like a breath: gentle at both ends, no sudden start or stop.
        private static float Ease(float t) => 0.5f - 0.5f * Mathf.Cos(Mathf.PI * Mathf.Clamp01(t));

        private static bool IsHeld(Transform target) =>
            target.TryGetComponent<XRGrabInteractable>(out var grab) && grab.isSelected;
    }

    /// <summary>
    /// GPT-Live tool that changes the color of the objects in the scene (cubes, a sphere, ...), e.g. "make the cube
    /// red", "turn the sphere teal", "make the left one blue", "make the red cube green" or "make this one pink" (the
    /// one you look at). Which object is said the way the user did, as <see cref="SceneObjectSelector"/> reads it: by
    /// its shape, by where it is from your point of view, by its current color, the one you are looking at, the one
    /// changed last, or all of them.
    /// </summary>
    [Serializable]
    public class CubeColorTool : GptLiveTool
    {
        [NonSerialized] private SceneObjectSelector m_Selector;
        private readonly List<Renderer> m_Picked = new List<Renderer>();

        /// <summary>The objects' selector, shared by the object tools.</summary>
        public SceneObjectSelector selector => m_Selector;

        /// <summary>
        /// The object a call is most likely about before it arrives: the one you are looking at (or looked at last),
        /// else the one changed last, else the first. Null if there are none.
        /// </summary>
        public Renderer target => m_Selector.target;

        /// <summary>
        /// When true and something listens to <see cref="colorRequested"/>, a call does not color the objects itself:
        /// it raises the event once per object, and the listener applies the color with <see cref="ApplyColor"/> when it
        /// is ready (for example once an effect has reached the object). The model is answered at once either way.
        /// </summary>
        public bool deferColor { get; set; }

        /// <summary>Raised with an object and its requested color when <see cref="deferColor"/> is on, once per object.</summary>
        public event Action<Renderer, Color> colorRequested;

        /// <inheritdoc/>
        public override string toolName => "set_object_color";

        /// <inheritdoc/>
        public override string description =>
            "Change the color of one or more of the objects in the scene (cubes, a sphere, ...). Say which object the " +
            "way the user did: by its shape (\"the sphere\", \"the cubes\"), its position from the user's point of view " +
            "(left, middle, right, nearest, farthest), its current color (\"the red one\"), the one the user is " +
            "looking at (\"this one\", \"that\"), the one changed last (\"it\", \"again\"), or all of them. Never call a " +
            "sphere a cube: the result lists every object with its shape. Takes a color name (red, orange, yellow, " +
            "green, cyan, blue, purple, magenta, pink, white, gray, black, brown, ...) or a hex code like #FF8800.";

        /// <inheritdoc/>
        public override JObject parameters
        {
            get
            {
                var properties = new JObject
                {
                    ["color"] = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "The new color: a name such as \"red\" or a hex code such as \"#FF8800\". " +
                                          "For colors without a common name, pick the closest hex code.",
                    },
                };
                SceneObjectSelector.AddSelectionProperties(properties);
                return new JObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = new JArray("color"),
                    ["additionalProperties"] = false,
                };
            }
        }

        protected internal override void Awake() => m_Selector = ((ObjectTools)host).selector;

        /// <inheritdoc/>
        public override JToken Invoke(JObject arguments)
        {
            string requested = (string)arguments["color"];
            if (!SceneObjectSelector.TryParseColor(requested, out Color color))
                return new JObject { ["error"] = $"Unknown color \"{requested}\". Use a common color name or a hex code like #FF8800." };
            if (!m_Selector.TrySelect(arguments, m_Picked, out string problem))
                return new JObject { ["error"] = problem, ["objects"] = m_Selector.Describe() };

            var colored = new JArray();
            foreach (var target in m_Picked)
            {
                if (deferColor && colorRequested != null)
                    colorRequested.Invoke(target, color);   // the listener colors it when its effect arrives
                else
                    ApplyColor(target, color);
                colored.Add(m_Selector.Label(target));
            }
            m_Selector.NotifyChanged(toolName, m_Picked);
            return new JObject
            {
                ["colored"] = colored,
                ["color"] = "#" + ColorUtility.ToHtmlStringRGB(color),
                ["objects"] = m_Selector.Describe(),
            };
        }

        /// <summary>
        /// The objects a call is most likely about before it arrives, read from what the user said (see
        /// <see cref="SceneObjectSelector.GuessTargets"/>).
        /// </summary>
        /// <param name="text">What the user said.</param>
        /// <param name="results">Gets the objects.</param>
        public void GuessTargets(string text, List<Renderer> results) => m_Selector.GuessTargets(text, results);

        /// <summary>Whether <paramref name="text"/> mentions one of the objects: its shape, or a word for any object.</summary>
        /// <param name="text">What the user said.</param>
        /// <returns>True if the text mentions one of the objects.</returns>
        public bool IsMentioned(string text) => m_Selector.IsMentioned(text);

        /// <summary>Colors <paramref name="target"/>'s own material (a per-object copy; the asset is not changed).</summary>
        /// <param name="target">The object.</param>
        /// <param name="color">The new color.</param>
        public static void ApplyColor(Renderer target, Color color) => SceneObjectSelector.ApplyColor(target, color);

        /// <summary>An object's current color.</summary>
        /// <param name="target">The object.</param>
        /// <returns>The color of its material.</returns>
        public static Color CurrentColor(Renderer target) => SceneObjectSelector.CurrentColor(target);

        /// <summary>An object's shape ("cube", "sphere", ...), from its mesh or its collider; "object" if unknown.</summary>
        /// <param name="target">The object.</param>
        /// <returns>The shape's name.</returns>
        public static string Shape(Renderer target) => SceneObjectSelector.Shape(target);
    }

    /// <summary>
    /// GPT-Live tool that makes objects in the scene bigger or smaller, e.g. "make the cube twice as big", "make the
    /// sphere a bit smaller", "make the cylinder 20 centimeters tall", "make the cube as big as the sphere" or "put
    /// them back to their normal size". Which object is said as for the color (<see cref="SceneObjectSelector"/>).
    /// Objects keep their proportions and glide to their new size (<see cref="ObjectTweener"/>).
    /// </summary>
    [Serializable]
    public class ObjectScaleTool : GptLiveTool
    {
        [SerializeField]
        [Tooltip("Smallest an object can be made: its largest side, in metres.")]
        private float m_MinSize = 0.02f;

        [SerializeField]
        [Tooltip("Largest an object can be made: its largest side, in metres.")]
        private float m_MaxSize = 0.6f;

        [NonSerialized] private SceneObjectSelector m_Selector;
        [NonSerialized] private ObjectTweener m_Tweener;
        private readonly List<Renderer> m_Picked = new List<Renderer>();
        private readonly Dictionary<Transform, Vector3> m_OriginalScales = new Dictionary<Transform, Vector3>();

        /// <summary>Smallest an object can be made: its largest side, in metres.</summary>
        public float minSize
        {
            get => m_MinSize;
            set => m_MinSize = Mathf.Max(0.001f, value);
        }

        /// <summary>Largest an object can be made: its largest side, in metres.</summary>
        public float maxSize
        {
            get => m_MaxSize;
            set => m_MaxSize = Mathf.Max(m_MinSize, value);
        }

        /// <inheritdoc/>
        public override string toolName => "set_object_scale";

        /// <inheritdoc/>
        public override string description =>
            "Make one or more of the objects in the scene bigger or smaller, keeping their proportions: by a factor " +
            "(\"twice as big\" = 2, \"half the size\" = 0.5, \"a bit bigger\" = 1.25, \"a bit smaller\" = 0.8), to a " +
            "size in centimeters, to the same size as another object, or back to their original size. Say which " +
            "object the way the user did, as for the color. The result lists every object with its size.";

        /// <inheritdoc/>
        public override JObject parameters
        {
            get
            {
                var properties = new JObject
                {
                    ["factor"] = new JObject
                    {
                        ["type"] = "number",
                        ["description"] = "Multiply the object's size by this: 2 = twice as big, 0.5 = half the size.",
                    },
                    ["size_cm"] = new JObject
                    {
                        ["type"] = "number",
                        ["description"] = "Make the object's largest side this many centimeters.",
                    },
                    ["same_as"] = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "Make the object as big as this other object, named as the user did or as " +
                                          "the result lists it (\"the sphere\", \"the left cube\").",
                    },
                    ["reset"] = new JObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "True to put the object back to its original size.",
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

        protected internal override void Awake()
        {
            var tools = (ObjectTools)host;
            m_Selector = tools.selector;
            m_Tweener = tools.tweener;
        }

        protected internal override void Start() => RememberOriginalScales();

        /// <inheritdoc/>
        public override JToken Invoke(JObject arguments)
        {
            RememberOriginalScales();
            if (!m_Selector.TrySelect(arguments, m_Picked, out string problem))
                return new JObject { ["error"] = problem, ["objects"] = m_Selector.Describe() };

            bool reset = (bool?)arguments["reset"] ?? false;
            float? factor = (float?)arguments["factor"];
            float? sizeCm = (float?)arguments["size_cm"];
            string sameAs = (string)arguments["same_as"];

            float referenceSize = 0f;
            if (!reset && !string.IsNullOrWhiteSpace(sameAs))
            {
                var others = new List<Renderer>(m_Selector.objects);
                others.RemoveAll(r => m_Picked.Contains(r));
                var reference = m_Selector.Resolve(sameAs, others);
                if (reference == null)
                    return new JObject { ["error"] = $"Couldn't tell which object \"{sameAs}\" is.", ["objects"] = m_Selector.Describe() };
                referenceSize = SceneObjectSelector.LargestSize(reference);
            }
            if (!reset && referenceSize <= 0f && (sizeCm == null || sizeCm <= 0f) && (factor == null || factor <= 0f))
                return new JObject { ["error"] = "Say how big: factor, size_cm, same_as or reset.", ["objects"] = m_Selector.Describe() };

            var scaled = new JArray();
            var changed = new List<Renderer>();
            var notes = new JArray();
            foreach (var r in m_Picked)
            {
                if (SceneObjectSelector.IsHeld(r))
                {
                    notes.Add($"{m_Selector.Label(r)} is in the user's hand: left as it is.");
                    continue;
                }
                var t = r.transform;
                m_Tweener.Begin(t);
                float current = Mathf.Max(1e-4f, SceneObjectSelector.LargestSize(r));
                Vector3 goal;
                if (reset)
                    goal = m_OriginalScales.TryGetValue(t, out var original) ? original : t.localScale;
                else if (referenceSize > 0f)
                    goal = t.localScale * (referenceSize / current);
                else if (sizeCm != null && sizeCm > 0f)
                    goal = t.localScale * (sizeCm.Value / 100f / current);
                else
                    goal = t.localScale * factor.Value;

                // Never too small to see or too big for the room.
                float goalSize = current * MaxRatio(goal, t.localScale);
                float clamped = Mathf.Clamp(goalSize, m_MinSize, m_MaxSize);
                if (!Mathf.Approximately(clamped, goalSize))
                {
                    goal *= clamped / goalSize;
                    notes.Add($"{m_Selector.Label(r)} was kept between {m_MinSize * 100f:0} and {m_MaxSize * 100f:0} cm.");
                }
                t.localScale = goal;
                changed.Add(r);
                scaled.Add(new JObject
                {
                    ["object"] = m_Selector.Label(r),
                    ["size_cm"] = Mathf.Round(SceneObjectSelector.LargestSize(r) * 1000f) / 10f,
                });
            }
            var objects = m_Selector.Describe();
            m_Tweener.Play();
            m_Selector.NotifyChanged(toolName, changed);

            var result = new JObject { ["scaled"] = scaled, ["objects"] = objects };
            if (notes.Count > 0)
                result["notes"] = notes;
            return result;
        }

        // How many times larger the goal scale is than the current one (the largest axis ratio).
        private static float MaxRatio(Vector3 goal, Vector3 current)
        {
            float ratio = 0f;
            for (int i = 0; i < 3; i++)
                if (Mathf.Abs(current[i]) > 1e-6f)
                    ratio = Mathf.Max(ratio, Mathf.Abs(goal[i] / current[i]));
            return ratio > 0f ? ratio : 1f;
        }

        // Each object's scale when the scene starts (or when the tool first sees it), for "back to the original size".
        private void RememberOriginalScales()
        {
            foreach (var r in m_Selector.objects)
                if (r != null && !m_OriginalScales.ContainsKey(r.transform))
                    m_OriginalScales[r.transform] = r.transform.localScale;
        }
    }

    /// <summary>
    /// GPT-Live tool that moves objects in the scene, e.g. "move the cube to the left", "move the sphere 20
    /// centimeters closer", "lift the cylinder up a bit", "put the sphere on top of the cube", "put the cube next to
    /// the cylinder" or "bring the sphere in front of me". Directions are from the user's point of view. Which object is
    /// said as for the color (<see cref="SceneObjectSelector"/>); several objects move together, keeping their places
    /// relative to each other. Objects glide to their new place (<see cref="ObjectTweener"/>).
    /// </summary>
    [Serializable]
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

        [NonSerialized] private RoomTable m_Table;

        [NonSerialized] private SceneObjectSelector m_Selector;
        [NonSerialized] private ObjectTweener m_Tweener;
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

        /// <inheritdoc/>
        public override string toolName => "move_object";

        /// <inheritdoc/>
        public override string description =>
            "Move one or more of the objects in the scene: in a direction from the user's point of view (left, right, " +
            "closer to the user, away, up, down) by some centimeters, and/or to a place next to another object (left " +
            "of, right of, in front of = between it and the user, behind, on top of, next to), in front of the user, " +
            "or onto the real table in the room (\"put it on the table\", a free spot on the tabletop). Several " +
            "objects move together. Say which object the way the user did, as for the color. To lay out several " +
            "objects in a row, stack, circle or grid, use arrange_objects instead.";

        /// <inheritdoc/>
        public override JObject parameters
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

        protected internal override void Awake()
        {
            var tools = (ObjectTools)host;
            m_Selector = tools.selector;
            m_Tweener = tools.tweener;
            m_Table = tools.room != null ? tools.room.table : null;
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
            m_Selector.NotifyChanged(toolName, m_Picked);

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
            if (m_Table == null || !m_Table.hasTable)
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

    /// <summary>
    /// GPT-Live tool that lays several objects out together, e.g. "line them up", "put them in a row from smallest to
    /// largest", "stack them", "arrange the cubes in a circle", "put them in a grid" or "line them up sphere, cube,
    /// cylinder". The layout is centered where the objects are now and seen from the user: a row goes left to right, a
    /// column away from the user, a stack upward. Objects are turned square to the user and glide into place
    /// (<see cref="ObjectTweener"/>).
    /// </summary>
    [Serializable]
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

        [NonSerialized] private RoomTable m_Table;

        [NonSerialized] private SceneObjectSelector m_Selector;
        [NonSerialized] private ObjectTweener m_Tweener;
        private readonly List<Renderer> m_Picked = new List<Renderer>();

        /// <summary>Space between neighbouring objects when the user doesn't say, in metres.</summary>
        public float defaultSpacing
        {
            get => m_DefaultSpacing;
            set => m_DefaultSpacing = Mathf.Max(0f, value);
        }

        /// <inheritdoc/>
        public override string toolName => "arrange_objects";

        /// <inheritdoc/>
        public override string description =>
            "Lay several of the objects in the scene out together: in a row (left to right from the user's point of " +
            "view), a column (one behind the other, going away from the user), a stack (on top of each other), a " +
            "circle or a grid. Optionally in an order: the objects listed by name, or sorted by size, color or shape. " +
            "By default every object is arranged; give a shape or current color to arrange only those. With on_table, " +
            "the layout is put on the real table in the room (\"put them all on the table\", \"line them up on the " +
            "table\"). To move one object, use move_object instead.";

        /// <inheritdoc/>
        public override JObject parameters => new JObject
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

        protected internal override void Awake()
        {
            var tools = (ObjectTools)host;
            m_Selector = tools.selector;
            m_Tweener = tools.tweener;
            m_Table = tools.room != null ? tools.room.table : null;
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
                    if (m_Table == null || !m_Table.hasTable)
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
            m_Selector.NotifyChanged(toolName, ordered);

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

    /// <summary>
    /// Soft contact shadows under the objects the object tools work on (<see cref="SceneObjectSelector"/>), on the
    /// room's real table (<see cref="RoomTable"/>): an object over the table casts a shadow that is dark and crisp when
    /// it rests on the tabletop, and grows wider, softer and fainter as it rises, gone above Max Height. A cube casts a
    /// rounded square that turns with it (rounder the higher it is), a sphere or a cylinder a round shadow.
    /// <para>With Show Topic Color on, while you point at a topic on the orb's pill, the shadows of the objects that
    /// topic changed take on its color (<see cref="TopicObjectLinks"/>), and go back to dark when you point away. Only
    /// these objects' shadows change; the orb's own shadow (<see cref="OrbShadow"/>) never does.</para>
    /// </summary>
    [Serializable]
    public class ObjectShadows : AgentPart
    {
        private static readonly int k_Color = Shader.PropertyToID("_Color");
        private static readonly int k_Size = Shader.PropertyToID("_Size");
        private static readonly int k_Radius = Shader.PropertyToID("_Radius");
        private static readonly int k_HalfLength = Shader.PropertyToID("_HalfLength");
        private static readonly int k_HalfWidth = Shader.PropertyToID("_HalfWidth");
        private static readonly int k_Blur = Shader.PropertyToID("_Blur");
        private const float k_SurfaceOffset = 0.002f;   // above the tabletop, so it does not flicker into it

        [SerializeField]
        [Tooltip("Material with the CART/SoftShadow shader (OrbShadow).")]
        private Material m_ShadowMaterial;

        [NonSerialized] private RoomTable m_Table;

        [SerializeField]
        [Tooltip("Height of an object's bottom above the table, in metres, at which its shadow has faded out.")]
        private float m_MaxHeight = 0.35f;

        [SerializeField]
        [Tooltip("Darkness of a shadow when its object rests on the table, 0 to 1.")]
        [Range(0f, 1f)]
        private float m_Opacity = 0.55f;

        [SerializeField]
        [Tooltip("Blur of the shadow's edge when the object rests on the table, in metres.")]
        private float m_BaseBlur = 0.008f;

        [SerializeField]
        [Tooltip("Extra blur per metre of height.")]
        private float m_BlurPerMetre = 0.25f;

        [SerializeField]
        [Tooltip("How much wider the shadow gets per metre of height, as a fraction of the object's footprint.")]
        private float m_SpreadPerMetre = 1.5f;

        [SerializeField]
        [Tooltip("Roundness of a cube's shadow corners when it rests on the table, as a share of its half width.")]
        [Range(0f, 1f)]
        private float m_CornerRoundness = 0.18f;

        [SerializeField]
        [Tooltip("Tint a shadow with a topic's color while you point at that topic on the orb's pill. Off = the " +
                 "shadows always stay dark.")]
        private bool m_ShowTopicColor;

        [NonSerialized] private TopicObjectLinks m_TopicLinks;

        [SerializeField]
        [Tooltip("Brightness of the topic's color in a shadow, 0 to 1 (lower = a deeper shade of it).")]
        [Range(0f, 1f)]
        private float m_TopicBrightness = 0.85f;

        [SerializeField]
        [Tooltip("Opacity of a shadow in a topic's color, 0 to 1 (a little stronger than a plain shadow, so it reads).")]
        [Range(0f, 1f)]
        private float m_TopicOpacity = 0.75f;

        private sealed class Shadow
        {
            public Renderer Target;
            public Transform Quad;
            public Renderer Renderer;
        }

        private readonly List<Shadow> m_Shadows = new List<Shadow>();
        [NonSerialized] private SceneObjectSelector m_Selector;
        [NonSerialized] private ObjectTweener m_Tweener;
        private MaterialPropertyBlock m_Block;
        private Mesh m_Quad;

        /// <summary>Material with the CART/SoftShadow shader.</summary>
        public Material shadowMaterial
        {
            get => m_ShadowMaterial;
            set => m_ShadowMaterial = value;
        }

        /// <summary>Height of an object's bottom above the table, in metres, at which its shadow has faded out.</summary>
        public float maxHeight
        {
            get => m_MaxHeight;
            set => m_MaxHeight = Mathf.Max(0.01f, value);
        }

        /// <summary>Darkness of a shadow when its object rests on the table, 0 to 1.</summary>
        public float opacity
        {
            get => m_Opacity;
            set => m_Opacity = Mathf.Clamp01(value);
        }

        /// <summary>Blur of the shadow's edge when the object rests on the table, in metres.</summary>
        public float baseBlur
        {
            get => m_BaseBlur;
            set => m_BaseBlur = Mathf.Max(0f, value);
        }

        /// <summary>Extra blur per metre of height.</summary>
        public float blurPerMetre
        {
            get => m_BlurPerMetre;
            set => m_BlurPerMetre = Mathf.Max(0f, value);
        }

        /// <summary>How much wider the shadow gets per metre of height, as a fraction of the object's footprint.</summary>
        public float spreadPerMetre
        {
            get => m_SpreadPerMetre;
            set => m_SpreadPerMetre = Mathf.Max(0f, value);
        }

        /// <summary>Roundness of a cube's shadow corners when it rests on the table, as a share of its half width.</summary>
        public float cornerRoundness
        {
            get => m_CornerRoundness;
            set => m_CornerRoundness = Mathf.Clamp01(value);
        }

        /// <summary>Whether a shadow takes a topic's color while you point at that topic on the orb's pill.</summary>
        public bool showTopicColor
        {
            get => m_ShowTopicColor;
            set => m_ShowTopicColor = value;
        }

        /// <summary>Brightness of the topic's color in a shadow, 0 to 1.</summary>
        public float topicBrightness
        {
            get => m_TopicBrightness;
            set => m_TopicBrightness = Mathf.Clamp01(value);
        }

        /// <summary>Opacity of a shadow in a topic's color, 0 to 1.</summary>
        public float topicOpacity
        {
            get => m_TopicOpacity;
            set => m_TopicOpacity = Mathf.Clamp01(value);
        }

        protected internal override void Awake()
        {
            var tools = (ObjectTools)host;
            m_Selector = tools.selector;
            m_Tweener = tools.tweener;
            m_Table = tools.room != null ? tools.room.table : null;
            m_TopicLinks = tools.topics != null ? tools.topics.links : null;
            m_Block = new MaterialPropertyBlock();
            m_Quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            if (m_ShadowMaterial == null)
                Debug.LogWarning("[ObjectShadows] Assign the OrbShadow material; the objects will cast no shadows.", host);
        }

        protected internal override void OnDisable()
        {
            foreach (var shadow in m_Shadows)
                if (shadow.Renderer != null)
                    shadow.Renderer.enabled = false;
        }

        protected internal override void OnDestroy()
        {
            foreach (var shadow in m_Shadows)
                if (shadow.Quad != null)
                    Destroy(shadow.Quad.gameObject);
        }

        protected internal override void LateUpdate()
        {
            if (m_ShadowMaterial == null || m_Selector == null)
                return;
            foreach (var r in m_Selector.objects)
                if (r != null && Find(r) == null)
                    m_Shadows.Add(MakeShadow(r));

            for (int i = m_Shadows.Count - 1; i >= 0; i--)
            {
                var shadow = m_Shadows[i];
                if (shadow.Target == null)
                {
                    if (shadow.Quad != null)
                        Destroy(shadow.Quad.gameObject);
                    m_Shadows.RemoveAt(i);
                    continue;
                }
                UpdateShadow(shadow);
            }
        }

        // Under the object on the tabletop, when it is over the table and not too high above it.
        private void UpdateShadow(Shadow shadow)
        {
            var r = shadow.Target;
            Bounds bounds = r.bounds;
            if (!r.enabled || m_Table == null || !m_Table.TryGetPointAbove(bounds.center, 0f, out Vector3 onTable))
            {
                shadow.Renderer.enabled = false;
                return;
            }
            float height = Mathf.Max(0f, bounds.min.y - onTable.y);
            float heightShare = Mathf.Clamp01(height / m_MaxHeight);
            float fade = (1f - heightShare) * (1f - heightShare);   // fades quickly at first, like a real contact shadow
            if (m_Tweener != null)
                fade *= m_Tweener.Visibility(r.transform);
            if (fade <= 0.001f)
            {
                shadow.Renderer.enabled = false;
                return;
            }

            // The object's footprint along its own sides, laid flat.
            var t = r.transform;
            Vector3 size = SceneObjectSelector.Size(r);
            Vector3 alongX = Vector3.ProjectOnPlane(t.right, Vector3.up);
            Vector3 alongZ = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            float footX = Mathf.Abs(size.x) * Mathf.Max(alongX.magnitude, 0.01f);
            float footZ = Mathf.Abs(size.z) * Mathf.Max(alongZ.magnitude, 0.01f);
            float spread = 1f + height * m_SpreadPerMetre;
            float blur = m_BaseBlur + height * m_BlurPerMetre;

            Vector3 axis;              // the quad's x
            float halfLength, halfWidth, radius;
            if (SceneObjectSelector.Shape(r) == "cube")
            {
                // A rounded rectangle along the cube's sides, its corners rounder the higher it is.
                axis = alongX;
                float halfX = 0.5f * footX * spread;
                float halfZ = 0.5f * footZ * spread;
                radius = Mathf.Min(halfX, halfZ) * Mathf.Lerp(m_CornerRoundness, 0.7f, heightShare);
                halfLength = halfX - radius;
                halfWidth = halfZ - radius;
            }
            else
            {
                // Round (a sphere, a cylinder), or a capsule along the longer side.
                axis = footX >= footZ ? alongX : alongZ;
                radius = 0.5f * Mathf.Min(footX, footZ) * 0.92f * spread;
                halfLength = 0.5f * Mathf.Abs(footX - footZ) * spread;
                halfWidth = 0f;
            }
            if (axis.sqrMagnitude < 1e-6f)
                axis = Vector3.right;
            axis.Normalize();
            var quadSize = new Vector2(2f * (halfLength + radius + blur), 2f * (halfWidth + radius + blur)) * 1.1f;

            Vector3 under = new Vector3(bounds.center.x, onTable.y, bounds.center.z);
            Vector3 forward = Vector3.Cross(axis, Vector3.up);
            var lying = Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);   // the quad faces up
            shadow.Quad.SetPositionAndRotation(under + Vector3.up * k_SurfaceOffset, lying);
            shadow.Quad.localScale = new Vector3(quadSize.x, quadSize.y, 1f);

            // Dark, or the color of the topic pointed at on the pill, if that topic changed this object.
            var color = new Color(0f, 0f, 0f, m_Opacity);
            if (m_ShowTopicColor && m_TopicLinks != null && m_TopicLinks.TryGetTint(r, out Color topic, out float amount))
            {
                Color tinted = topic * m_TopicBrightness;
                tinted.a = Mathf.Max(m_Opacity, m_TopicOpacity);
                color = Color.Lerp(color, tinted, amount);
            }
            color.a *= fade;
            shadow.Renderer.GetPropertyBlock(m_Block);
            m_Block.SetColor(k_Color, color);
            m_Block.SetVector(k_Size, quadSize);
            m_Block.SetFloat(k_Radius, radius);
            m_Block.SetFloat(k_HalfLength, halfLength);
            m_Block.SetFloat(k_HalfWidth, halfWidth);
            m_Block.SetFloat(k_Blur, blur);
            shadow.Renderer.SetPropertyBlock(m_Block);
            shadow.Renderer.enabled = true;
        }

        private Shadow MakeShadow(Renderer target)
        {
            // Not under the object, so its scale and rotation do not affect the shadow.
            var go = new GameObject($"{target.name} Shadow");
            go.AddComponent<MeshFilter>().sharedMesh = m_Quad;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = m_ShadowMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            return new Shadow { Target = target, Quad = go.transform, Renderer = renderer };
        }

        private Shadow Find(Renderer target)
        {
            foreach (var shadow in m_Shadows)
                if (shadow.Target == target)
                    return shadow;
            return null;
        }
    }
}
