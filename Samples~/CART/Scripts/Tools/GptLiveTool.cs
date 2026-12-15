using Newtonsoft.Json.Linq;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Base class for a function that GPT-Live's backend model can call.
    /// Add a subclass to any active object in the scene; <see cref="GptLiveSession"/> picks up every enabled one when it connects.
    /// </summary>
    public abstract class GptLiveTool : MonoBehaviour
    {
        /// <summary>Function name the model calls, e.g. "set_cube_color". Letters, digits, _ and - only.</summary>
        public abstract string ToolName { get; }

        /// <summary>What the function does and when to use it. The model reads this to decide when to call it.</summary>
        public abstract string Description { get; }

        /// <summary>JSON Schema of the arguments object. Null = no arguments.</summary>
        public virtual JObject Parameters => null;

        /// <summary>Runs the function on the main thread. The return value (any JSON, or null) is sent back to the model.</summary>
        public abstract JToken Invoke(JObject arguments);
    }
}
