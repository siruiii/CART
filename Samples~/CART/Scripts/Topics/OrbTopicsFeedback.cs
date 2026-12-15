using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace XRC.Projects.CART
{
    /// <summary>
    /// Shows <see cref="OrbTopicsLogic"/> on the agent orb, recreating the web animation "drop splashes into the orb".
    /// The colors inside are soft shapes on a disc at the orb's center facing the user (<c>CART/OrbSplash</c>):
    /// each topic is a soft blob at its slot. While you speak, a small pearl bead hangs above the orb and swells with
    /// your voice; while the topic agent sorts the prompt it waits, bobbing. Once sorted, a teardrop falls from there,
    /// grey turning to the topic's color, and at the impact an ink wash blooms and four wobbly wisps drift down; a new
    /// topic's color grows in with a springy overshoot while the others shrink and spring back, or the topic the
    /// prompt joined jumps and sharpens. An ignored prompt's drop rises, grows and blurs away. Everything is clipped to
    /// the glass except the drop; the orb itself never changes. When the orb opens into the pill, each topic becomes
    /// its own round blob on the pill, left of the buttons (<see cref="OrbControlsFeedback.extraOpenWidth"/>). Every
    /// number of the animation is in <see cref="settings"/>.
    /// </summary>
    [RequireComponent(typeof(OrbTopicsLogic))]
    [DefaultExecutionOrder(50)]   // after OrbControlsFeedback has shaped the orb this frame
    public class OrbTopicsFeedback : MonoBehaviour
    {
        /// <summary>What a splash does with its topic.</summary>
        public enum SplashKind
        {
            /// <summary>A new topic: its color grows in, the others make room.</summary>
            New,

            /// <summary>The prompt joined a topic: that color jumps and sharpens.</summary>
            Merge,

            /// <summary>Not a request: the drop rises and blurs away, no splash.</summary>
            Ignore,
        }

        private sealed class TopicView
        {
            public string Id;
            public UnityEngine.Color Color;
            public float Seed;
            public int Slot = -1;
            public Vector2 FromPos, ToPos;
            public float FromDiameter, ToDiameter;
            public float MoveStart = float.NegativeInfinity;
            public float SoftFrom, SoftStart = float.NegativeInfinity, SoftSeconds = 1f;
            public Vector4 SoftEase;
            public float PulseFrom = 1f, PulseStart = float.NegativeInfinity, PulseSeconds = 1f;
            public Vector4 PulseEase;
            public float VisibleFrom;
            public Vector2 PillPos;
            public float PillDiameter;
            public bool Leaving;
            public float LeaveStart;
            public Vector2 LastAt;        // where it was last drawn (D), even while claimed
            public float LastDiameter;    // its size there (D)
            public bool HasPlace;
            public float Hover;           // pointed at on the pill, 0 to 1, eased
        }

        private sealed class SplashSprite
        {
            public bool Wisp;
            public float Start, Seconds;
            public Vector2 From, To;
            public float FromScale, ToScale;
            public Vector2 Radius;   // at scale 1 (D)
            public float Rotation;   // radians
            public UnityEngine.Color Color;
            public float Seed;
        }

        private const int k_MaxBlobs = 6;     // matches MAX_BLOBS in OrbSplash.shader
        private const int k_MaxSprites = 5;   // matches MAX_SPRITES
        private static readonly Vector4 k_CssEase = new Vector4(0.25f, 0.1f, 0.25f, 1f);

        [SerializeField]
        [Tooltip("Material with the CART/OrbSplash shader (OrbSplash): the colors, the splash and the falling drop.")]
        private Material m_SplashMaterial;

        [SerializeField]
        [Tooltip("Material of the bead above the orb while you speak: the orb's pearl (PearlOrb).")]
        private Material m_DropMaterial;

        [SerializeField]
        [Tooltip("The orb's shape and pill. Empty = the one on this GameObject.")]
        private OrbControlsFeedback m_Shape;

        [SerializeField]
        [Tooltip("Width each topic takes on the open pill, in metres.")]
        private float m_TopicWidth = 0.032f;

        [SerializeField]
        [Tooltip("How much the bead swells with your voice while you speak (1 = twice its size at full voice).")]
        private float m_VoiceSwell = 1.3f;

        [SerializeField]
        [Tooltip("Shifts the drop, its fall and the impact sideways (D): positive to the user's right. 0 = as the web version.")]
        private float m_DropOffsetX;

        [SerializeField]
        [Tooltip("Every number of the drop, the splash and the colors.")]
        private OrbSplashSettings m_Settings = new OrbSplashSettings();

        private static readonly int k_BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int k_Diameter = Shader.PropertyToID("_Diameter");
        private static readonly int k_QuadSize = Shader.PropertyToID("_QuadSize");
        private static readonly int k_QuadOffset = Shader.PropertyToID("_QuadOffset");
        private static readonly int k_ClipRadius = Shader.PropertyToID("_ClipRadius");
        private static readonly int k_ClipHalfLength = Shader.PropertyToID("_ClipHalfLength");
        private static readonly int k_BlobA = Shader.PropertyToID("_BlobA");
        private static readonly int k_BlobB = Shader.PropertyToID("_BlobB");
        private static readonly int k_BlobC = Shader.PropertyToID("_BlobC");
        private static readonly int k_BlobCount = Shader.PropertyToID("_BlobCount");
        private static readonly int k_SpriteA = Shader.PropertyToID("_SpriteA");
        private static readonly int k_SpriteB = Shader.PropertyToID("_SpriteB");
        private static readonly int k_SpriteC = Shader.PropertyToID("_SpriteC");
        private static readonly int k_SpriteD = Shader.PropertyToID("_SpriteD");
        private static readonly int k_SpriteE = Shader.PropertyToID("_SpriteE");
        private static readonly int k_SpriteCount = Shader.PropertyToID("_SpriteCount");
        private static readonly int k_DropA = Shader.PropertyToID("_DropA");
        private static readonly int k_DropB = Shader.PropertyToID("_DropB");
        private static readonly int k_DropC = Shader.PropertyToID("_DropC");
        private static readonly int k_Glow = Shader.PropertyToID("_Glow");
        private static readonly int k_GlowWidth = Shader.PropertyToID("_GlowWidth");

        private OrbTopicsLogic m_Logic;
        private Transform m_Root;
        private Renderer m_Disc, m_Bead;
        private UnityEngine.Color m_BeadBase = UnityEngine.Color.white;
        private MaterialPropertyBlock m_Block;
        private readonly Dictionary<string, TopicView> m_Views = new Dictionary<string, TopicView>();
        private readonly List<TopicView> m_Order = new List<TopicView>();
        private readonly List<SplashSprite> m_Sprites = new List<SplashSprite>();
        private readonly Dictionary<string, float> m_Claimed = new Dictionary<string, float>();   // how far each color is drawn out
        private readonly List<string> m_Remove = new List<string>();
        private readonly HashSet<string> m_Keep = new HashSet<string>();
        private readonly Vector4[] m_BlobA = new Vector4[k_MaxBlobs];
        private readonly Vector4[] m_BlobB = new Vector4[k_MaxBlobs];
        private readonly Vector4[] m_BlobC = new Vector4[k_MaxBlobs];
        private readonly Vector4[] m_SpriteA = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteB = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteC = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteD = new Vector4[k_MaxSprites];
        private readonly Vector4[] m_SpriteE = new Vector4[k_MaxSprites];

        private float m_FallStart = float.NegativeInfinity, m_IgnoreStart = float.NegativeInfinity;
        private UnityEngine.Color m_FallColor;
        private float m_BeadAlpha;
        private float m_DriftTime, m_SwayTime;
        private float m_Glow;

        /// <summary>Material with the CART/OrbSplash shader: the colors, the splash and the falling drop.</summary>
        public Material splashMaterial
        {
            get => m_SplashMaterial;
            set => m_SplashMaterial = value;
        }

        /// <summary>Material of the bead above the orb while you speak.</summary>
        public Material dropMaterial
        {
            get => m_DropMaterial;
            set => m_DropMaterial = value;
        }

        /// <summary>The orb's shape and pill.</summary>
        public OrbControlsFeedback shape
        {
            get => m_Shape;
            set => m_Shape = value;
        }

        /// <summary>Width each topic takes on the open pill, in metres.</summary>
        public float topicWidth
        {
            get => m_TopicWidth;
            set => m_TopicWidth = value;
        }

        /// <summary>How much the bead swells with your voice while you speak.</summary>
        public float voiceSwell
        {
            get => m_VoiceSwell;
            set => m_VoiceSwell = value;
        }

        /// <summary>Shifts the drop, its fall and the impact sideways (D).</summary>
        public float dropOffsetX
        {
            get => m_DropOffsetX;
            set => m_DropOffsetX = value;
        }

        /// <summary>Every number of the drop, the splash and the colors.</summary>
        public OrbSplashSettings settings => m_Settings;

        /// <summary>Color of the glow around the orb while the backend works.</summary>
        public UnityEngine.Color currentGlowColor { get; private set; }

        /// <summary>Strength of that glow right now, pulse included; 0 when the backend is idle.</summary>
        public float currentGlow { get; private set; }

        private void Awake()
        {
            m_Logic = GetComponent<OrbTopicsLogic>();
            if (m_Shape == null)
                m_Shape = GetComponent<OrbControlsFeedback>();
            m_Block = new MaterialPropertyBlock();

            // Laid out in metres, so the root undoes the orb's scale; it keeps the orb's rotation, which faces the user.
            m_Root = new GameObject("Topics").transform;
            m_Root.SetParent(transform, false);
            if (m_SplashMaterial == null)
            {
                Debug.LogWarning("[OrbTopicsFeedback] Assign the OrbSplash material; the drop and topics will not show.", this);
                return;
            }
            m_Disc = MakeRenderer("Colors", Resources.GetBuiltinResource<Mesh>("Quad.fbx"), m_SplashMaterial);
            if (m_DropMaterial != null)
            {
                m_Bead = MakeRenderer("Bead", Resources.GetBuiltinResource<Mesh>("Sphere.fbx"), m_DropMaterial);
                if (m_DropMaterial.HasProperty(k_BaseColor))
                    m_BeadBase = m_DropMaterial.GetColor(k_BaseColor);
            }
        }

        private void OnEnable()
        {
            m_Logic.topicDecided += OnTopicDecided;
            m_Logic.utteranceIgnored += OnIgnored;
        }

        private void OnDisable()
        {
            m_Logic.topicDecided -= OnTopicDecided;
            m_Logic.utteranceIgnored -= OnIgnored;
            if (m_Shape != null)
                m_Shape.extraOpenWidth = 0f;
        }

        private void LateUpdate()
        {
            if (m_Disc == null)
                return;
            float now = Time.unscaledTime;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            float diameter = Mathf.Max(1e-4f, transform.lossyScale.x);
            m_Root.localPosition = Vector3.zero;
            m_Root.localRotation = Quaternion.identity;
            m_Root.localScale = Vector3.one / diameter;

            var topics = m_Logic.topics;
            if (m_Shape != null)
                m_Shape.extraOpenWidth = topics.Count > 0 ? topics.Count * m_TopicWidth + 0.008f : 0f;

            SyncTopics(topics, now, diameter);
            DrawDisc(now, diameter);
            UpdateBead(now, dt, diameter);
        }

        /// <summary>
        /// Plays the drop and its splash in <paramref name="color"/>, starting now: it falls and splashes
        /// (<see cref="SplashKind.New"/>, <see cref="SplashKind.Merge"/>), or rises and blurs away
        /// (<see cref="SplashKind.Ignore"/>). The topic colors are changed only for prompts the topic agent sorted.
        /// </summary>
        /// <param name="color">The topic's color.</param>
        /// <param name="kind">What happens with the topic.</param>
        public void Splash(UnityEngine.Color color, SplashKind kind)
        {
            float now = Time.unscaledTime;
            if (kind == SplashKind.Ignore)
            {
                m_IgnoreStart = now;
                return;
            }

            var s = m_Settings;
            m_FallStart = now;
            m_FallColor = color;
            float impact = now + s.impactTime;
            Vector2 offset = new Vector2(m_DropOffsetX, 0f);

            // The splash: the ink wash, then the wisps. Older splash sprites make room.
            while (m_Sprites.Count > k_MaxSprites - 1 - s.wisps.Length && m_Sprites.Count > 0)
                m_Sprites.RemoveAt(0);
            m_Sprites.Add(new SplashSprite
            {
                Wisp = false, Start = impact, Seconds = s.inkSeconds,
                From = s.inkCenter + offset, To = s.inkCenter + offset, FromScale = 0f, ToScale = 1f,
                Radius = Vector2.one * (s.inkDiameter * 0.5f), Color = color,
            });
            foreach (var w in s.wisps)
            {
                if (m_Sprites.Count >= k_MaxSprites)
                    break;
                var end = w.endOffset + new Vector2(Random.Range(-s.randomOffset, s.randomOffset), Random.Range(-s.randomOffset, s.randomOffset));
                m_Sprites.Add(new SplashSprite
                {
                    Wisp = true, Start = impact + Random.Range(0f, s.randomDelay), Seconds = s.wispSeconds,
                    From = s.impactPoint + offset, To = s.impactPoint + offset + end,
                    FromScale = s.wispStartScale, ToScale = 1f,
                    Radius = new Vector2(w.width * 0.5f, w.width * s.wispAspect * 0.5f),
                    Rotation = (w.rotation + Random.Range(-s.randomRotation, s.randomRotation)) * Mathf.Deg2Rad,
                    Color = color, Seed = Random.Range(0f, 6.2832f),
                });
            }
        }

        /// <summary>
        /// The topic pointed at on the open pill (<see cref="TopicObjectLinks"/>): its blob swells a little. Null for
        /// none.
        /// </summary>
        public string highlightedTopicId { get; set; }

        /// <summary>The newest topic in the orb (the one the conversation is on), or null if there is none.</summary>
        public string newestTopicId
        {
            get
            {
                for (int i = m_Order.Count - 1; i >= 0; i--)
                    if (!m_Order[i].Leaving)
                        return m_Order[i].Id;
                return null;
            }
        }

        /// <summary>
        /// Where a topic's color is now: its center in world space, its diameter in metres and its color. False if the
        /// topic is not in the orb, or has not appeared yet (its drop is still falling).
        /// </summary>
        public bool TryGetTopicPlace(string topicId, out Vector3 world, out float diameter, out UnityEngine.Color color)
        {
            world = default;
            diameter = 0f;
            color = m_Settings.pendingColor;
            if (topicId == null || !m_Views.TryGetValue(topicId, out var v) || !v.HasPlace
                || Time.unscaledTime < v.VisibleFrom || m_Root == null)
                return false;
            float d = transform.lossyScale.x;
            world = m_Root.TransformPoint(new Vector3(v.LastAt.x * d, v.LastAt.y * d, 0f));
            diameter = v.LastDiameter * d;
            color = v.Color;
            return true;
        }

        /// <summary>
        /// Takes a topic's color out of the orb, for an errand elsewhere, until <see cref="Release"/>. With
        /// <paramref name="amount"/> below 1 the color is only partly drawn out: it thins and diffuses in its place, so
        /// it can be blown out of the orb and seep back in gradually (see <see cref="SetClaimAmount"/>).
        /// </summary>
        public void Claim(string topicId, float amount = 1f)
        {
            if (topicId != null)
                m_Claimed[topicId] = Mathf.Clamp01(amount);
        }

        /// <summary>How far a claimed color is drawn out of the orb: 0 = fully in its place, 1 = gone.</summary>
        public void SetClaimAmount(string topicId, float amount)
        {
            if (topicId != null && m_Claimed.ContainsKey(topicId))
                m_Claimed[topicId] = Mathf.Clamp01(amount);
        }

        /// <summary>Puts a claimed color back in its place; it settles in softly, sharpening as it does.</summary>
        public void Release(string topicId)
        {
            if (topicId == null || !m_Claimed.TryGetValue(topicId, out float amount) || !m_Claimed.Remove(topicId)
                || !m_Views.TryGetValue(topicId, out var v))
                return;
            float now = Time.unscaledTime;
            v.SoftFrom = Mathf.Lerp(m_Settings.blobSoftness, m_Settings.mergeSoftness, 0.5f + 0.5f * amount);
            v.SoftStart = now;
            v.SoftSeconds = m_Settings.mergeSeconds;
            v.SoftEase = k_CssEase;
        }

        // ---------- events ----------

        private void OnTopicDecided(OrbTopicsLogic.Topic topic, bool isNew)
        {
            float now = Time.unscaledTime;
            var s = m_Settings;
            bool isNewView = isNew || !m_Views.ContainsKey(topic.id);
            Splash(topic.color, isNewView ? SplashKind.New : SplashKind.Merge);
            float impact = now + s.impactTime;

            // Everyone glides to their new slots from the impact on; the color that was hit jumps or grows in.
            var topics = m_Logic.topics;
            int n = topics.Count;
            for (int i = 0; i < n; i++)
            {
                var t = topics[i];
                int slot = Mathf.Min(n - 1 - i, s.slots.Length - 1);   // 0 = newest
                if (!m_Views.TryGetValue(t.id, out var v))
                {
                    v = NewView(t);
                    m_Views[t.id] = v;
                    if (t.id == topic.id)
                    {
                        // Appears at the impact as a small, sharp dot and grows into its slot.
                        v.FromPos = s.newStart + new Vector2(m_DropOffsetX, 0f);
                        v.FromDiameter = s.newStartDiameter;
                        v.VisibleFrom = impact;
                        v.SoftFrom = s.newStartSoftness;
                        v.SoftStart = impact;
                        v.SoftSeconds = s.newSoftnessSeconds;
                        v.SoftEase = k_CssEase;
                    }
                }
                else
                {
                    Pose(v, now, out v.FromPos, out v.FromDiameter);
                    if (t.id == topic.id)
                    {
                        // Joined: jumps and sharpens, then eases back.
                        v.PulseFrom = s.mergeScale;
                        v.PulseStart = impact;
                        v.PulseSeconds = s.mergeSeconds;
                        v.PulseEase = s.mergeEase;
                        v.SoftFrom = s.mergeSoftness;
                        v.SoftStart = impact;
                        v.SoftSeconds = s.mergeSeconds;
                        v.SoftEase = s.mergeEase;
                    }
                    else if (isNewView)
                    {
                        // Makes room: shrinks, then springs back.
                        v.PulseFrom = s.othersShrink;
                        v.PulseStart = impact;
                        v.PulseSeconds = s.othersSeconds;
                        v.PulseEase = s.othersEase;
                    }
                }
                Vector3 target = s.slots[slot];
                v.Slot = slot;
                v.ToPos = new Vector2(target.x, target.y);
                v.ToDiameter = target.z;
                v.MoveStart = impact;
            }
        }

        private void OnIgnored(string text) => Splash(m_Settings.pendingColor, SplashKind.Ignore);

        // ---------- topics ----------

        private float Open => m_Shape != null ? m_Shape.openProgress : 0f;

        private TopicView NewView(OrbTopicsLogic.Topic topic) => new TopicView
        {
            Id = topic.id,
            Color = topic.color,
            Seed = Random.Range(0f, 6.2832f),
            SoftFrom = m_Settings.blobSoftness,
        };

        // Keeps the views in step with the topics (a topic pushed out fades; one that appeared without a splash, such
        // as after Clear topics, takes its slot at once), and sets each one's place on the pill.
        private void SyncTopics(IReadOnlyList<OrbTopicsLogic.Topic> topics, float now, float diameter)
        {
            var s = m_Settings;
            int n = topics.Count;
            float pillHeight = m_Shape != null ? m_Shape.openHeight : 0.05f;
            float pillLeft = m_Shape != null ? -m_Shape.fullOpenWidth * 0.5f : 0f;

            m_Keep.Clear();
            m_Order.Clear();
            for (int i = 0; i < n; i++)
            {
                var t = topics[i];
                m_Keep.Add(t.id);
                int slot = Mathf.Min(n - 1 - i, s.slots.Length - 1);
                if (!m_Views.TryGetValue(t.id, out var v))
                {
                    v = NewView(t);
                    m_Views[t.id] = v;
                }
                if (v.Slot != slot && now >= v.MoveStart)
                {
                    // Not placed by a splash: glides to its slot from where it is.
                    if (v.Slot < 0)
                    {
                        Vector3 at = s.slots[slot];
                        v.FromPos = new Vector2(at.x, at.y);
                        v.FromDiameter = at.z;
                    }
                    else
                    {
                        Pose(v, now, out v.FromPos, out v.FromDiameter);
                    }
                    Vector3 target = s.slots[slot];
                    v.Slot = slot;
                    v.ToPos = new Vector2(target.x, target.y);
                    v.ToDiameter = target.z;
                    v.MoveStart = now;
                }
                v.Leaving = false;

                // On the pill: oldest on the left, left of the buttons, a round blob.
                v.PillPos = new Vector2(pillLeft + pillHeight * 0.35f + (i + 0.5f) * m_TopicWidth, 0f) / diameter;
                v.PillDiameter = Mathf.Min(m_TopicWidth * 0.76f, pillHeight * 0.6f) / diameter;
                m_Order.Add(v);
            }

            m_Remove.Clear();
            foreach (var v in m_Views.Values)
            {
                if (m_Keep.Contains(v.Id))
                    continue;
                if (!v.Leaving)
                {
                    v.Leaving = true;
                    v.LeaveStart = now;
                }
                if (now - v.LeaveStart > s.leaveSeconds)
                    m_Remove.Add(v.Id);
                else
                    m_Order.Insert(0, v);   // drawn beneath the others while it fades
            }
            foreach (string id in m_Remove)
                m_Views.Remove(id);
        }

        // Where a color is inside the orb at a moment, gliding from its last place to its slot.
        private void Pose(TopicView v, float now, out Vector2 pos, out float diameter)
        {
            float k = now < v.MoveStart ? 0f : OrbSplashSettings.Ease(m_Settings.moveEase, (now - v.MoveStart) / m_Settings.moveSeconds);
            pos = Vector2.LerpUnclamped(v.FromPos, v.ToPos, k);
            diameter = Mathf.LerpUnclamped(v.FromDiameter, v.ToDiameter, k);
        }

        private static float Track(float now, float start, float seconds, Vector4 ease, float from, float to)
        {
            if (now < start)
                return from;
            return Mathf.LerpUnclamped(from, to, OrbSplashSettings.Ease(ease, (now - start) / Mathf.Max(1e-4f, seconds)));
        }

        // ---------- disc ----------

        private void DrawDisc(float now, float diameter)
        {
            var s = m_Settings;
            float open = Open;
            float closed = 1f - open;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            // The model speaking: the colors drift faster and further, sway around the center and swell with its
            // voice (inside the orb only; on the pill they stay in their places).
            float voice = m_Logic.modelLevel * closed;
            m_DriftTime += dt * s.idleSpeed * (1f + s.modelDriftBoost * voice);
            m_SwayTime += dt * (0.9f + 1.5f * voice);
            float driftAmount = Mathf.Lerp(s.idleDrift, s.modelDrift, Mathf.Clamp01(voice * 2.5f)) * closed;
            float sway = Mathf.Sin(m_SwayTime * 2.2f) * s.modelSway * Mathf.Deg2Rad * voice;
            float swell = 1f + s.modelSwell * voice;

            // The backend at work: a soft glow pulses around the glass.
            m_Glow += ((m_Logic.isDelegating ? 1f : 0f) - m_Glow) * (1f - Mathf.Exp(-dt / (m_Logic.isDelegating ? 0.35f : 0.6f)));

            // The disc covers the glass (circle or pill), the glow around it and the drop's path above it.
            float glass = m_Shape != null && m_Shape.shapeRadius > 0f ? m_Shape.shapeRadius : 0.5f * diameter;
            float half = m_Shape != null ? m_Shape.shapeHalfLength : 0f;
            float reach = 2.5f * s.glowWidth * diameter;
            float width = 2f * (Mathf.Max(half + glass, 0.5f * diameter) + reach) + 0.01f;
            float bottom = -Mathf.Max(glass, 0.5f * diameter) - reach - 0.01f;
            float top = (s.dropHang.y + s.ignoreRise + s.dropSize.y * s.ignoreScale) * diameter;
            var quadSize = new Vector2(width, top - bottom);
            var quadCenter = new Vector2(0f, (top + bottom) * 0.5f);
            m_Disc.transform.localPosition = quadCenter;
            m_Disc.transform.localRotation = Quaternion.identity;
            m_Disc.transform.localScale = new Vector3(quadSize.x, quadSize.y, 1f);

            // Blobs.
            int blobs = 0;
            foreach (var v in m_Order)
            {
                if (blobs >= k_MaxBlobs)
                    break;
                if (now < v.VisibleFrom)
                    continue;
                Pose(v, now, out var pos, out float size);
                float pulse = now < v.PulseStart ? 1f : Track(now, v.PulseStart, v.PulseSeconds, v.PulseEase, v.PulseFrom, 1f);
                float soft = now < v.SoftStart ? v.SoftFrom : Track(now, v.SoftStart, v.SoftSeconds, v.SoftEase, v.SoftFrom, s.blobSoftness);
                if (now >= v.SoftStart + v.SoftSeconds)
                    soft = s.blobSoftness;
                pos += new Vector2(Mathf.Sin(m_DriftTime + v.Seed), Mathf.Sin(m_DriftTime * 0.83f + v.Seed * 1.7f)) * driftAmount;
                if (sway != 0f)
                {
                    float c = Mathf.Cos(sway), sn = Mathf.Sin(sway);
                    pos = new Vector2(c * pos.x - sn * pos.y, sn * pos.x + c * pos.y);
                }
                float opacity = s.blobOpacity * (v.Leaving ? 1f - (now - v.LeaveStart) / s.leaveSeconds : 1f);

                Vector2 at = Vector2.Lerp(pos, v.PillPos, open);
                float d = Mathf.Lerp(size * pulse * swell, v.PillDiameter, open);
                // Pointed at on the pill: it swells a little and comes to full strength.
                float hovered = v.Id == highlightedTopicId ? 1f : 0f;
                v.Hover += (hovered - v.Hover) * (1f - Mathf.Exp(-dt / 0.08f));
                d *= 1f + 0.25f * v.Hover * open;
                opacity = Mathf.Lerp(opacity, 1f, v.Hover * open);
                v.LastAt = at;
                v.LastDiameter = d;
                v.HasPlace = true;
                float sigma = Mathf.Lerp(soft, 0.03f, open);
                if (m_Claimed.TryGetValue(v.Id, out float drawn))
                {
                    // Out of the orb on an errand (OrbObjectHighlighter); its place is kept for its return. Partly
                    // drawn out, it thins and diffuses outward, like ink caught by a draft.
                    if (drawn >= 0.999f)
                        continue;
                    opacity *= 1f - drawn;
                    sigma += drawn * 0.12f;
                    d *= 1f + 0.3f * drawn;
                }
                m_BlobA[blobs] = new Vector4(at.x, at.y, d * 0.5f, d * 0.5f);
                m_BlobB[blobs] = new Vector4(0f, sigma, opacity, 0f);
                m_BlobC[blobs] = v.Color;
                blobs++;
            }

            // No colors yet while the model speaks: a soft grey mist pulses with its voice.
            if (blobs == 0 && voice > 0.01f)
            {
                float d = s.mistDiameter * (0.75f + 0.55f * voice);
                m_BlobA[0] = new Vector4(0f, -0.04f, d * 0.5f, d * 0.5f);
                m_BlobB[0] = new Vector4(0f, 0.12f, Mathf.Clamp01(s.mistOpacity * (0.4f + 0.9f * voice)), 0f);
                m_BlobC[0] = s.pendingColor;
                blobs = 1;
            }

            // Splash sprites (they belong to the sphere: gone quickly if the orb opens).
            float sphere = 1f - Mathf.SmoothStep(0f, 1f, open / 0.25f);
            int sprites = 0;
            for (int i = m_Sprites.Count - 1; i >= 0; i--)
                if (now - m_Sprites[i].Start > m_Sprites[i].Seconds || now > m_Sprites[i].Start + s.spriteLifetime + s.randomDelay)
                    m_Sprites.RemoveAt(i);
            foreach (var sp in m_Sprites)
            {
                if (sprites >= k_MaxSprites)
                    break;
                float k = (now - sp.Start) / sp.Seconds;
                if (k < 0f)
                    continue;
                Vector4 ease = sp.Wisp ? s.wispEase : s.inkEase;
                Vector3 op = sp.Wisp ? s.wispOpacity : s.inkOpacity;
                float e = OrbSplashSettings.Ease(ease, k);
                Vector2 at = Vector2.LerpUnclamped(sp.From, sp.To, e);
                float scale = Mathf.LerpUnclamped(sp.FromScale, sp.ToScale, e);
                float opacity = k < op.z ? Mathf.Lerp(op.x, op.y, k / op.z) : Mathf.Lerp(op.y, 0f, (k - op.z) / (1f - op.z));
                m_SpriteA[sprites] = new Vector4(at.x, at.y, sp.Radius.x * scale, sp.Radius.y * scale);
                m_SpriteB[sprites] = new Vector4(sp.Rotation, sp.Wisp ? s.wispSoftness : 0.001f, opacity * sphere, sp.Wisp ? 1f : 0f);
                m_SpriteC[sprites] = sp.Color;
                m_SpriteD[sprites] = sp.Wisp ? s.wispGradient : s.inkGradient;
                m_SpriteE[sprites] = new Vector4(s.wispWobble, sp.Seed, now - sp.Start, 0f);
                sprites++;
            }

            // The drop: falling, or rising away when ignored.
            Vector4 dropA = Vector4.zero, dropB = Vector4.zero;
            UnityEngine.Color dropC = s.pendingColor;
            Vector2 hang = s.dropHang + new Vector2(m_DropOffsetX, 0f);
            float fall = (now - m_FallStart) / s.fallSeconds;
            float rise = (now - m_IgnoreStart) / s.ignoreSeconds;
            if (fall >= 0f && fall < 1f)
            {
                float y = hang.y - s.fallDistance * OrbSplashSettings.Ease(s.fallEase, fall);
                Vector2 scale;
                float opacity;
                if (fall < s.stretchAt)
                {
                    scale = Vector2.Lerp(Vector2.one, s.stretchScale, OrbSplashSettings.Ease(s.fallEase, fall / s.stretchAt));
                    opacity = 1f;
                }
                else
                {
                    float k = OrbSplashSettings.Ease(s.fallEase, (fall - s.stretchAt) / (1f - s.stretchAt));
                    scale = Vector2.Lerp(s.stretchScale, s.impactScale, k);
                    opacity = 1f - k;
                }
                dropA = new Vector4(hang.x, y, s.dropSize.x * 0.5f * scale.x, s.dropSize.y * 0.5f * scale.y);
                dropB = new Vector4(s.dropSoftness, opacity, s.dropPinch, 0f);
                dropC = UnityEngine.Color.Lerp(s.pendingColor, m_FallColor, Mathf.Clamp01((now - m_FallStart) / s.colorCrossfade));
            }
            else if (rise >= 0f && rise < 1f)
            {
                float e = OrbSplashSettings.Ease(s.ignoreEase, rise);
                float scale = Mathf.Lerp(1f, s.ignoreScale, e);
                dropA = new Vector4(hang.x, hang.y + s.ignoreRise * e, s.dropSize.x * 0.5f * scale, s.dropSize.y * 0.5f * scale);
                dropB = new Vector4(Mathf.Lerp(s.dropSoftness, s.ignoreSoftness, e), 1f - e, s.dropPinch, 0f);
            }

            m_Block.Clear();
            m_Block.SetFloat(k_Diameter, diameter);
            m_Block.SetVector(k_QuadSize, quadSize);
            m_Block.SetVector(k_QuadOffset, quadCenter);
            m_Block.SetFloat(k_ClipRadius, glass * 0.985f);
            m_Block.SetFloat(k_ClipHalfLength, half);
            m_Block.SetVectorArray(k_BlobA, m_BlobA);
            m_Block.SetVectorArray(k_BlobB, m_BlobB);
            m_Block.SetVectorArray(k_BlobC, m_BlobC);
            m_Block.SetFloat(k_BlobCount, blobs);
            m_Block.SetVectorArray(k_SpriteA, m_SpriteA);
            m_Block.SetVectorArray(k_SpriteB, m_SpriteB);
            m_Block.SetVectorArray(k_SpriteC, m_SpriteC);
            m_Block.SetVectorArray(k_SpriteD, m_SpriteD);
            m_Block.SetVectorArray(k_SpriteE, m_SpriteE);
            m_Block.SetFloat(k_SpriteCount, sprites);
            m_Block.SetVector(k_DropA, dropA);
            m_Block.SetVector(k_DropB, dropB);
            m_Block.SetVector(k_DropC, dropC);

            // The glow takes the newest topic's color (the one being worked on, most likely).
            var glowColor = m_Order.Count > 0 ? m_Order[m_Order.Count - 1].Color : s.glowColor;
            float pulse01 = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * now / Mathf.Max(0.1f, s.glowPulseSeconds));
            float glow = m_Glow * s.glowStrength * Mathf.Lerp(0.55f, 1f, pulse01);
            m_Block.SetVector(k_Glow, new Vector4(glowColor.r, glowColor.g, glowColor.b, glow));
            currentGlowColor = glowColor;
            currentGlow = glow;
            m_Block.SetFloat(k_GlowWidth, s.glowWidth * diameter);
            m_Disc.SetPropertyBlock(m_Block);
            m_Disc.enabled = blobs > 0 || sprites > 0 || dropB.y > 0.001f || glow > 0.001f;
        }

        // ---------- bead ----------

        // The pearl bead while you speak and while the topic agent sorts; the falling or rising drop replaces it.
        private void UpdateBead(float now, float dt, float diameter)
        {
            if (m_Bead == null)
                return;
            var s = m_Settings;
            bool dropping = (now - m_FallStart) < s.fallSeconds || (now - m_IgnoreStart) < s.ignoreSeconds;
            float size = s.dropSize.x * diameter;
            Vector2 hang = (s.dropHang + new Vector2(m_DropOffsetX, 0f)) * diameter;
            Vector3 pos = new Vector3(hang.x, hang.y, 0f);
            float target;
            if (dropping)
            {
                target = 0f;
                m_BeadAlpha = 0f;   // the drop takes its place at once
            }
            else if (m_Logic.isSorting && !m_Logic.isHearing)
            {
                // Waits, bobbing gently.
                pos.y += 0.25f * size * (0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * now));
                target = 1f;
            }
            else
            {
                // Swells with your voice.
                size *= 1f + m_Logic.voiceLevel * m_VoiceSwell;
                target = m_Logic.isHearing ? 1f : 0f;
            }
            m_BeadAlpha += (target - m_BeadAlpha) * (1f - Mathf.Exp(-dt / 0.08f));
            float alpha = m_BeadAlpha * (1f - Mathf.SmoothStep(0f, 1f, Open / 0.3f));   // steps aside on the pill

            m_Bead.transform.localPosition = pos;
            // Quivers with your voice: a quick squash and stretch on top of the swell.
            float quiver = m_Logic.isHearing ? m_Logic.voiceLevel * 0.1f * Mathf.Sin(now * 31f) : 0f;
            m_Bead.transform.localScale = new Vector3(1f + quiver, 1f - quiver, 1f + quiver) * size;
            m_Bead.enabled = alpha > 0.005f;
            if (!m_Bead.enabled)
                return;
            var tint = m_BeadBase;
            tint.a = m_BeadBase.a * alpha;
            m_Block.Clear();
            m_Block.SetColor(k_BaseColor, tint);
            m_Bead.SetPropertyBlock(m_Block);
        }

        private Renderer MakeRenderer(string objectName, Mesh mesh, Material material)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(m_Root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return r;
        }
    }
}
