using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRC.Toolkit.Core;

namespace XRC.Projects.CART
{
    /// <summary>
    /// The objects the GPT-Live object tools work on (<see cref="CubeColorTool"/>, <see cref="ObjectScaleTool"/>,
    /// <see cref="ObjectMoveTool"/>, <see cref="ObjectArrangeTool"/>), and how a request says which of them it means:
    /// by shape ("the sphere"), by place from the user's point of view (left, middle, right, nearest, farthest), by
    /// current color ("the red one"), the one the user is looking at, the one changed last, or all of them. The tools
    /// share one selector, so "it" means the object any of them changed last.
    /// </summary>
    public class SceneObjectSelector : MonoBehaviour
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

        private void Update()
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
        public JArray Labels(IEnumerable<Renderer> objects)
        {
            var list = new JArray();
            foreach (var r in objects)
                list.Add(Label(r));
            return list;
        }

        // ---------- shared helpers ----------

        /// <summary>An object's shape ("cube", "sphere", ...), from its mesh or its collider; "object" if unknown.</summary>
        public static string Shape(Renderer r)
        {
            string[] words = ShapeWords(r);
            return words != null ? words[0] : "object";
        }

        /// <summary>Whether a hand is holding the object (tools leave it where the hand puts it).</summary>
        public static bool IsHeld(Renderer r) =>
            r != null && r.TryGetComponent<XRGrabInteractable>(out var grab) && grab.isSelected;

        /// <summary>The object's size along its own axes, in metres (its mesh's size times its scale).</summary>
        public static Vector3 Size(Renderer r)
        {
            if (r == null)
                return Vector3.zero;
            if (r.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null)
                return Vector3.Scale(filter.sharedMesh.bounds.size, r.transform.lossyScale);
            return r.bounds.size;
        }

        /// <summary>The object's largest side, in metres.</summary>
        public static float LargestSize(Renderer r)
        {
            Vector3 size = Size(r);
            return Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        }

        /// <summary>Moves the object so the center of its bounds is at <paramref name="center"/>.</summary>
        public static void PlaceCenter(Renderer r, Vector3 center) =>
            r.transform.position += center - r.bounds.center;

        /// <summary>Half the width of <paramref name="bounds"/> along a direction.</summary>
        public static float HalfExtent(Bounds bounds, Vector3 direction) =>
            Mathf.Abs(direction.x) * bounds.extents.x + Mathf.Abs(direction.y) * bounds.extents.y
            + Mathf.Abs(direction.z) * bounds.extents.z;

        /// <summary>The user's head (the main camera), or null.</summary>
        public static Transform Head()
        {
            var camera = Camera.main;
            return camera != null ? camera.transform : null;
        }

        /// <summary>The user's right and forward directions, level with the floor.</summary>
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
        public static float Across(Renderer r)
        {
            var head = Head();
            return head != null ? head.InverseTransformPoint(r.bounds.center).x : r.bounds.center.x;
        }

        /// <summary>How far the object is from your head.</summary>
        public static float Distance(Renderer r)
        {
            var head = Head();
            return head != null ? (r.bounds.center - head.position).magnitude : r.bounds.center.magnitude;
        }

        /// <summary>Colors the object's own material (a per-object copy; the asset is not changed).</summary>
        public static void ApplyColor(Renderer r, Color color)
        {
            if (r == null)
                return;
            Material material = r.material;
            if (material.HasProperty(k_BaseColor)) material.SetColor(k_BaseColor, color);
            if (material.HasProperty(k_Color)) material.SetColor(k_Color, color);
        }

        /// <summary>An object's current color.</summary>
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
}
