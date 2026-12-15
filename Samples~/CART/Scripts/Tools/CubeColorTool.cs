using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// GPT-Live tool that changes the color of the objects in the scene (cubes, a sphere, ...), e.g. "make the cube
    /// red", "turn the sphere teal", "make the left one blue", "make the red cube green" or "make this one pink" (the
    /// one you look at). Which object is said the way the user did, as <see cref="SceneObjectSelector"/> reads it: by
    /// its shape, by where it is from your point of view, by its current color, the one you are looking at, the one
    /// changed last, or all of them.
    /// </summary>
    [RequireComponent(typeof(SceneObjectSelector))]
    public class CubeColorTool : GptLiveTool
    {
        private SceneObjectSelector m_Selector;
        private readonly List<Renderer> m_Picked = new List<Renderer>();

        /// <summary>The objects' selector, shared by the object tools.</summary>
        public SceneObjectSelector Selector
        {
            get
            {
                if (m_Selector == null && !TryGetComponent(out m_Selector))
                    m_Selector = gameObject.AddComponent<SceneObjectSelector>();
                return m_Selector;
            }
        }

        /// <summary>
        /// The object a call is most likely about before it arrives: the one you are looking at (or looked at last),
        /// else the one changed last, else the first. Null if there are none.
        /// </summary>
        public Renderer Target => Selector.target;

        /// <summary>
        /// When true and something listens to <see cref="ColorRequested"/>, a call does not color the objects itself:
        /// it raises the event once per object, and the listener applies the color with <see cref="ApplyColor"/> when it
        /// is ready (for example once an effect has reached the object). The model is answered at once either way.
        /// </summary>
        public bool DeferColor { get; set; }

        /// <summary>Raised with an object and its requested color when <see cref="DeferColor"/> is on, once per object.</summary>
        public event Action<Renderer, Color> ColorRequested;

        /// <inheritdoc/>
        public override string ToolName => "set_object_color";

        /// <inheritdoc/>
        public override string Description =>
            "Change the color of one or more of the objects in the scene (cubes, a sphere, ...). Say which object the " +
            "way the user did: by its shape (\"the sphere\", \"the cubes\"), its position from the user's point of view " +
            "(left, middle, right, nearest, farthest), its current color (\"the red one\"), the one the user is " +
            "looking at (\"this one\", \"that\"), the one changed last (\"it\", \"again\"), or all of them. Never call a " +
            "sphere a cube: the result lists every object with its shape. Takes a color name (red, orange, yellow, " +
            "green, cyan, blue, purple, magenta, pink, white, gray, black, brown, ...) or a hex code like #FF8800.";

        /// <inheritdoc/>
        public override JObject Parameters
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

        /// <inheritdoc/>
        public override JToken Invoke(JObject arguments)
        {
            var selector = Selector;
            string requested = (string)arguments["color"];
            if (!SceneObjectSelector.TryParseColor(requested, out Color color))
                return new JObject { ["error"] = $"Unknown color \"{requested}\". Use a common color name or a hex code like #FF8800." };
            if (!selector.TrySelect(arguments, m_Picked, out string problem))
                return new JObject { ["error"] = problem, ["objects"] = selector.Describe() };

            var colored = new JArray();
            foreach (var target in m_Picked)
            {
                if (DeferColor && ColorRequested != null)
                    ColorRequested.Invoke(target, color);   // the listener colors it when its effect arrives
                else
                    ApplyColor(target, color);
                colored.Add(selector.Label(target));
            }
            selector.NotifyChanged(ToolName, m_Picked);
            return new JObject
            {
                ["colored"] = colored,
                ["color"] = "#" + ColorUtility.ToHtmlStringRGB(color),
                ["objects"] = selector.Describe(),
            };
        }

        /// <summary>
        /// The objects a call is most likely about before it arrives, read from what the user said (see
        /// <see cref="SceneObjectSelector.GuessTargets"/>).
        /// </summary>
        public void GuessTargets(string text, List<Renderer> results) => Selector.GuessTargets(text, results);

        /// <summary>Whether <paramref name="text"/> mentions one of the objects: its shape, or a word for any object.</summary>
        public bool IsMentioned(string text) => Selector.IsMentioned(text);

        /// <summary>Colors <paramref name="target"/>'s own material (a per-object copy; the asset is not changed).</summary>
        public static void ApplyColor(Renderer target, Color color) => SceneObjectSelector.ApplyColor(target, color);

        /// <summary>An object's current color.</summary>
        public static Color CurrentColor(Renderer target) => SceneObjectSelector.CurrentColor(target);

        /// <summary>An object's shape ("cube", "sphere", ...), from its mesh or its collider; "object" if unknown.</summary>
        public static string Shape(Renderer target) => SceneObjectSelector.Shape(target);
    }
}
