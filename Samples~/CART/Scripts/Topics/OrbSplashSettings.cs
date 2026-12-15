using System;
using UnityEngine;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Every number of the agent orb's "drop splashes into the orb" effect (<see cref="OrbTopicsFeedback"/>), matching
    /// the web animation. Sizes and positions are fractions of the orb's diameter D, relative to its center, +y up;
    /// times are in seconds; easing curves are CSS cubic-bezier control points (x1, y1, x2, y2).
    /// </summary>
    [Serializable]
    public class OrbSplashSettings
    {
        /// <summary>One wisp of the splash.</summary>
        [Serializable]
        public struct Wisp
        {
            [Tooltip("Width (D). Its height is Wisp Aspect × width.")]
            public float width;

            [Tooltip("Where it drifts to, relative to the impact point (D).")]
            public Vector2 endOffset;

            [Tooltip("Rotation (degrees).")]
            public float rotation;

            public Wisp(float width, float dx, float dy, float rotation)
            {
                this.width = width;
                endOffset = new Vector2(dx, dy);
                this.rotation = rotation;
            }
        }

        [Header("Resting colors (blobs)")]
        [Tooltip("Edge softness σ of a resting color (D).")]
        public float blobSoftness = 0.08f;

        [Tooltip("Opacity of a resting color.")]
        public float blobOpacity = 0.88f;

        [Tooltip("Slots, newest first: center x, y and diameter (D).")]
        public Vector3[] slots =
        {
            new Vector3(0f, 0.18f, 0.60f), new Vector3(-0.18f, -0.11f, 0.52f), new Vector3(0.18f, -0.11f, 0.52f),
            new Vector3(0f, -0.29f, 0.43f), new Vector3(-0.25f, 0.13f, 0.40f), new Vector3(0.25f, 0.13f, 0.40f),
        };

        [Tooltip("Gentle drift of the resting colors (D); not in the web version. 0 = still.")]
        public float idleDrift = 0.02f;

        [Tooltip("Speed of the drift (radians per second).")]
        public float idleSpeed = 0.5f;

        [Tooltip("Seconds a color pushed out of view (a 7th topic) takes to fade.")]
        public float leaveSeconds = 0.3f;

        [Header("Model speaking")]
        [Tooltip("How much the colors swell at the model's full voice (0.2 = 20% larger).")]
        public float modelSwell = 0.2f;

        [Tooltip("How much faster the colors drift at the model's full voice (2 = three times as fast).")]
        public float modelDriftBoost = 2.5f;

        [Tooltip("How far the colors sway around the orb's center at the model's full voice (degrees).")]
        public float modelSway = 14f;

        [Tooltip("How far the colors drift while the model speaks (D), in place of the idle drift.")]
        public float modelDrift = 0.045f;

        [Tooltip("Opacity of the grey mist that pulses with the model's voice while the orb has no colors yet.")]
        public float mistOpacity = 0.55f;

        [Tooltip("Diameter of that mist (D).")]
        public float mistDiameter = 0.6f;

        [Header("Backend at work")]
        [Tooltip("Strength of the glow around the orb while the backend works on a handed-off task.")]
        public float glowStrength = 0.22f;

        [Tooltip("How far the glow reaches past the glass (D).")]
        public float glowWidth = 0.055f;

        [Tooltip("Seconds per pulse of the glow.")]
        public float glowPulseSeconds = 1.6f;

        [Tooltip("Color of the glow before there is a topic (it takes the newest topic's color otherwise).")]
        public Color glowColor = new Color(0.9f, 0.9f, 1f, 1f);

        [Header("Drop")]
        [Tooltip("Width and height of the teardrop (D).")]
        public Vector2 dropSize = new Vector2(0.095f, 0.116f);

        [Tooltip("Edge softness σ of the drop (D).")]
        public float dropSoftness = 0.006f;

        [Tooltip("How much narrower the drop's lower half is, 0 to 1 (rounder at the top).")]
        public float dropPinch = 0.15f;

        [Tooltip("Where the drop hangs, x and y of its center (D).")]
        public Vector2 dropHang = new Vector2(0f, 0.89f);

        [Tooltip("Color of the drop before its topic is known.")]
        public Color pendingColor = new Color(0.631f, 0.631f, 0.667f, 1f);   // #A1A1AA

        [Tooltip("How far the drop falls (D).")]
        public float fallDistance = 0.5f;

        [Tooltip("Seconds the fall takes.")]
        public float fallSeconds = 0.5f;

        [Tooltip("Easing of the fall.")]
        public Vector4 fallEase = new Vector4(0.42f, 0f, 1f, 1f);

        [Tooltip("Seconds the drop takes to turn from grey to its color.")]
        public float colorCrossfade = 0.35f;

        [Tooltip("Share of the fall at which the drop is stretched the most, still fully visible.")]
        public float stretchAt = 0.75f;

        [Tooltip("The drop's scale at that point.")]
        public Vector2 stretchScale = new Vector2(0.9f, 1.2f);

        [Tooltip("The drop's scale at the end of the fall, when it has faded out.")]
        public Vector2 impactScale = new Vector2(1.4f, 0.5f);

        [Header("Impact")]
        [Tooltip("Seconds after the fall starts when the drop hits.")]
        public float impactTime = 0.43f;

        [Tooltip("Where it hits (D): the top inside edge of the orb.")]
        public Vector2 impactPoint = new Vector2(0f, 0.42f);

        [Tooltip("Seconds after the impact when the splash is cleared.")]
        public float spriteLifetime = 1.4f - 0.43f;

        [Header("Ink wash")]
        [Tooltip("Center of the ink wash (D).")]
        public Vector2 inkCenter = new Vector2(0f, 0.44f);

        [Tooltip("Diameter the ink wash grows to (D).")]
        public float inkDiameter = 1.6f;

        [Tooltip("Seconds it grows for.")]
        public float inkSeconds = 1.1f;

        [Tooltip("Easing of its growth.")]
        public Vector4 inkEase = new Vector4(0.15f, 0.7f, 0.3f, 1f);

        [Tooltip("Its gradient: alpha at the center, alpha at the middle stop, middle stop, transparent stop.")]
        public Vector4 inkGradient = new Vector4(0.7f, 0.25f, 0.35f, 0.62f);

        [Tooltip("Its opacity: at the start, at the middle, the middle's share of the time (0 at the end).")]
        public Vector3 inkOpacity = new Vector3(0.9f, 0.55f, 0.6f);

        [Header("Wisps")]
        [Tooltip("The wisps: width, end offset and rotation.")]
        public Wisp[] wisps =
        {
            new Wisp(0.70f, -0.21f, -0.17f, -18f), new Wisp(0.64f, 0.17f, -0.18f, 22f),
            new Wisp(0.90f, 0f, -0.37f, 0f), new Wisp(0.46f, -0.03f, -0.07f, 40f),
        };

        [Tooltip("Height of a wisp as a share of its width.")]
        public float wispAspect = 0.7f;

        [Tooltip("Edge softness σ of a wisp (D).")]
        public float wispSoftness = 0.05f;

        [Tooltip("Scale a wisp starts at.")]
        public float wispStartScale = 0.15f;

        [Tooltip("Seconds a wisp lasts.")]
        public float wispSeconds = 1.25f;

        [Tooltip("Easing of a wisp's growth and drift.")]
        public Vector4 wispEase = new Vector4(0.2f, 0.75f, 0.25f, 1f);

        [Tooltip("A wisp's gradient: alpha at the center, alpha at the middle stop, middle stop, transparent stop.")]
        public Vector4 wispGradient = new Vector4(1f, 0.55f, 0.45f, 0.72f);

        [Tooltip("A wisp's opacity: at the start, at the middle, the middle's share of the time (0 at the end).")]
        public Vector3 wispOpacity = new Vector3(0.95f, 0.85f, 0.35f);

        [Tooltip("How much a wisp's outline wobbles, as a share of its radius.")]
        public float wispWobble = 0.12f;

        [Tooltip("Random change of each wisp's end offset, per splash (D).")]
        public float randomOffset = 0.05f;

        [Tooltip("Random change of each wisp's rotation, per splash (degrees).")]
        public float randomRotation = 7f;

        [Tooltip("Random delay of each wisp's start, per splash (seconds).")]
        public float randomDelay = 0.08f;

        [Header("New color")]
        [Tooltip("Where a new color appears (D).")]
        public Vector2 newStart = new Vector2(0f, 0.45f);

        [Tooltip("Diameter it appears at (D).")]
        public float newStartDiameter = 0.04f;

        [Tooltip("Edge softness σ it appears with (D).")]
        public float newStartSoftness = 0.03f;

        [Tooltip("Seconds its softness takes to ease back to the resting colors' softness.")]
        public float newSoftnessSeconds = 0.7f;

        [Tooltip("Seconds colors take to glide to new slots (and a new color to grow).")]
        public float moveSeconds = 1.1f;

        [Tooltip("Easing of the glide, with an overshoot.")]
        public Vector4 moveEase = new Vector4(0.22f, 1.3f, 0.36f, 1f);

        [Tooltip("Scale the other colors shrink to when a new color arrives.")]
        public float othersShrink = 0.82f;

        [Tooltip("Seconds they take to spring back.")]
        public float othersSeconds = 0.45f;

        [Tooltip("Easing of the spring back.")]
        public Vector4 othersEase = new Vector4(0.3f, 1.6f, 0.5f, 1f);

        [Header("Merge")]
        [Tooltip("Scale the joined color jumps to.")]
        public float mergeScale = 1.28f;

        [Tooltip("Edge softness σ it sharpens to (D).")]
        public float mergeSoftness = 0.04f;

        [Tooltip("Seconds it takes to ease back.")]
        public float mergeSeconds = 0.75f;

        [Tooltip("Easing back.")]
        public Vector4 mergeEase = new Vector4(0.25f, 0.1f, 0.25f, 1f);

        [Header("Ignored")]
        [Tooltip("How far the drop rises (D).")]
        public float ignoreRise = 0.14f;

        [Tooltip("Scale it grows to.")]
        public float ignoreScale = 2.4f;

        [Tooltip("Edge softness σ it blurs out to (D).")]
        public float ignoreSoftness = 0.12f;

        [Tooltip("Seconds it takes.")]
        public float ignoreSeconds = 0.8f;

        [Tooltip("Easing.")]
        public Vector4 ignoreEase = new Vector4(0.25f, 0.1f, 0.25f, 1f);

        /// <summary>A CSS cubic-bezier easing: the curve's y where its x is <paramref name="x"/> (0 to 1).</summary>
        public static float Ease(Vector4 curve, float x)
        {
            if (x <= 0f)
                return 0f;
            if (x >= 1f)
                return 1f;
            // Solve x(t) = x for t (Newton, then bisection as a fallback), then return y(t).
            float t = x;
            for (int i = 0; i < 8; i++)
            {
                float error = Bezier(curve.x, curve.z, t) - x;
                if (Mathf.Abs(error) < 1e-5f)
                    return Bezier(curve.y, curve.w, t);
                float slope = BezierSlope(curve.x, curve.z, t);
                if (Mathf.Abs(slope) < 1e-6f)
                    break;
                t -= error / slope;
            }
            float lo = 0f, hi = 1f;
            t = x;
            for (int i = 0; i < 30; i++)
            {
                float value = Bezier(curve.x, curve.z, t);
                if (Mathf.Abs(value - x) < 1e-5f)
                    break;
                if (value < x) lo = t; else hi = t;
                t = (lo + hi) * 0.5f;
            }
            return Bezier(curve.y, curve.w, t);
        }

        private static float Bezier(float p1, float p2, float t)
        {
            float u = 1f - t;
            return 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t;
        }

        private static float BezierSlope(float p1, float p2, float t)
        {
            float u = 1f - t;
            return 3f * u * u * p1 + 6f * u * t * (p2 - p1) + 3f * t * t * (1f - p2);
        }
    }
}
