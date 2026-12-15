using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// GPT-Live tool that makes objects in the scene bigger or smaller, e.g. "make the cube twice as big", "make the
    /// sphere a bit smaller", "make the cylinder 20 centimeters tall", "make the cube as big as the sphere" or "put
    /// them back to their normal size". Which object is said as for the color (<see cref="SceneObjectSelector"/>).
    /// Objects keep their proportions and glide to their new size (<see cref="ObjectTweener"/>).
    /// </summary>
    [RequireComponent(typeof(SceneObjectSelector))]
    [RequireComponent(typeof(ObjectTweener))]
    public class ObjectScaleTool : GptLiveTool
    {
        [SerializeField]
        [Tooltip("Smallest an object can be made: its largest side, in metres.")]
        private float m_MinSize = 0.02f;

        [SerializeField]
        [Tooltip("Largest an object can be made: its largest side, in metres.")]
        private float m_MaxSize = 0.6f;

        private SceneObjectSelector m_Selector;
        private ObjectTweener m_Tweener;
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
        public override string ToolName => "set_object_scale";

        /// <inheritdoc/>
        public override string Description =>
            "Make one or more of the objects in the scene bigger or smaller, keeping their proportions: by a factor " +
            "(\"twice as big\" = 2, \"half the size\" = 0.5, \"a bit bigger\" = 1.25, \"a bit smaller\" = 0.8), to a " +
            "size in centimeters, to the same size as another object, or back to their original size. Say which " +
            "object the way the user did, as for the color. The result lists every object with its size.";

        /// <inheritdoc/>
        public override JObject Parameters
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

        private void Awake()
        {
            m_Selector = GetComponent<SceneObjectSelector>();
            if (m_Selector == null)
                m_Selector = gameObject.AddComponent<SceneObjectSelector>();
            m_Tweener = GetComponent<ObjectTweener>();
            if (m_Tweener == null)
                m_Tweener = gameObject.AddComponent<ObjectTweener>();
        }

        private void Start() => RememberOriginalScales();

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
            m_Selector.NotifyChanged(ToolName, changed);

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
}
