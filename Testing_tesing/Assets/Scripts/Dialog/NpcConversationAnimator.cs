using System;
using System.Text;
using UnityEngine;

namespace Dialog
{
    // Animates an NPC's mouth in sync with spoken dialogue (both TTS audio/visemes and
    // text-only streaming fallback when muted) and adds subtle, natural head & neck
    // movement during conversations on top of the character's Idle animation.
    public class NpcConversationAnimator : MonoBehaviour
    {
        [Header("Lip-Sync")]
        [SerializeField, Range(0.5f, 1.5f)] private float mouthIntensity = 1.0f;
        [SerializeField] private float mouthAttackSpeed = 22f;
        [SerializeField] private float mouthReleaseSpeed = 14f;

        [Header("Conversational Head Motion")]
        [SerializeField] private bool enableHeadMotion = true;
        [SerializeField, Range(0f, 1f)] private float neckShare = 0.35f;
        [SerializeField] private float maxLookYaw = 18f;
        [SerializeField] private float maxLookPitch = 12f;

        Transform headBone;
        Transform neckBone;
        NpcMouthBlendShapes mouthRig;

        ConversationSession session;
        DialogSpeech speech;
        Transform listener;
        bool inConversation;

        // Text-driven fallback for when TTS is muted or unavailable.
        readonly LipSyncTimeline.TextStreamDriver textDriver = new LipSyncTimeline.TextStreamDriver();
        readonly StringBuilder streamBuffer = new StringBuilder();
        bool streamInsideAction;
        bool streamPrefixPending;
        string streamNamePrefix = "";

        VisemePose currentPose;
        float smoothedEnergy;

        // Head motion state (additive degrees around character-root Right/Up/Forward).
        float conversationBlend;
        float talkBlend;
        float currentPitch;
        float currentYaw;
        float currentRoll;
        float nodTimer = -1f;
        float noiseSeed;

        // Emotional head/gaze posture state driven by the active <Voice><Tone>.
        string activePosture = "composed";
        float posturePitch;
        float postureYaw;
        float postureRoll;
        float postureNodScale = 1f;
        float postureSwayScale = 1f;
        float flusterTimer = -1f;

        public bool HasMouthRig => mouthRig != null && mouthRig.IsReady;
        public bool HasHeadRig => headBone != null;

        void Awake()
        {
            // Unique phase per character so multiple NPCs never move in lockstep.
            noiseSeed = (Mathf.Abs(name.GetHashCode() % 1000) * 0.137f) % 100f + 13.7f;
        }

        void Start()
        {
            InitializeRig();
        }

        public void InitializeRig()
        {
            if (headBone == null)
                FindHeadBones();
            if (mouthRig == null && headBone != null)
                mouthRig = NpcMouthBlendShapes.Build(transform, headBone);
        }

        public void BeginConversation(ConversationSession newSession, DialogSpeech dialogSpeech, Transform playerHead)
        {
            EndConversation();
            InitializeRig();

            session = newSession;
            speech = dialogSpeech;
            listener = playerHead;
            inConversation = session != null;
            if (!inConversation)
                return;

            streamNamePrefix = string.IsNullOrEmpty(session.Character?.Name) ? "" : session.Character.Name + ":";
            session.NpcReplyStarted += OnNpcReplyStarted;
            session.NpcToken += OnNpcToken;
            session.NpcReplyCompleted += OnNpcReplyCompleted;
            session.ReplyFailed += OnReplyFailed;
            session.ToneChanged += OnToneChanged;
            ApplyTonePosture(session.ActiveTone);

            // Feed the opening greeting to the text-only fallback driver so muted mode animates too.
            if (session.Transcript.Count > 0)
            {
                string spokenGreeting = ActionText.Spoken(session.Transcript[0].content);
                if (!string.IsNullOrWhiteSpace(spokenGreeting))
                    textDriver.AppendSpoken(spokenGreeting, Time.time);
            }
        }

        public void EndConversation()
        {
            if (session != null)
            {
                session.NpcReplyStarted -= OnNpcReplyStarted;
                session.NpcToken -= OnNpcToken;
                session.NpcReplyCompleted -= OnNpcReplyCompleted;
                session.ReplyFailed -= OnReplyFailed;
                session.ToneChanged -= OnToneChanged;
            }
            session = null;
            speech = null;
            listener = null;
            inConversation = false;
            textDriver.Reset();
            streamBuffer.Clear();
            streamInsideAction = false;
            streamPrefixPending = false;
            nodTimer = -1f;
            activePosture = "composed";
            flusterTimer = -1f;
        }

        void OnDestroy()
        {
            EndConversation();
            mouthRig?.Dispose();
            mouthRig = null;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f)
                return;

            VisemePose targetPose = SampleTargetPose(out bool activelyTalking);

            // Smooth mouth pose with brisk attack (crisp syllables) and softer release.
            currentPose.Open = DampPose(currentPose.Open, targetPose.Open * mouthIntensity, dt);
            currentPose.Wide = DampPose(currentPose.Wide, targetPose.Wide * mouthIntensity, dt);
            currentPose.Round = DampPose(currentPose.Round, targetPose.Round * mouthIntensity, dt);
            currentPose.Closed = DampPose(currentPose.Closed, targetPose.Closed * mouthIntensity, dt);
            currentPose.Energy = DampPose(currentPose.Energy, targetPose.Energy, dt);

            mouthRig?.Apply(currentPose);

            // Low-pass speech energy for phrase-level head emphasis nods (not jittery per-phoneme).
            smoothedEnergy = Mathf.Lerp(smoothedEnergy, targetPose.Energy, 1f - Mathf.Exp(-4.5f * dt));

            float convTarget = inConversation ? 1f : 0f;
            float convRate = inConversation ? 3.5f : 2.2f;
            conversationBlend = Mathf.MoveTowards(conversationBlend, convTarget, convRate * dt);

            float talkTarget = (inConversation && activelyTalking) ? 1f : 0f;
            float talkRate = activelyTalking ? 4.5f : 2.2f;
            talkBlend = Mathf.MoveTowards(talkBlend, talkTarget, talkRate * dt);

            if (nodTimer >= 0f)
            {
                nodTimer += dt;
                if (nodTimer > 0.7f)
                    nodTimer = -1f;
            }

            if (flusterTimer >= 0f)
            {
                flusterTimer += dt;
                if (flusterTimer > 1.4f)
                    flusterTimer = -1f;
            }

            GetPostureTargets(activePosture, out float tpPitch, out float tpYaw, out float tpRoll, out float tpNod, out float tpSway);
            float pSmooth = 1f - Mathf.Exp(-3.2f * dt);
            posturePitch = Mathf.Lerp(posturePitch, tpPitch, pSmooth);
            postureYaw = Mathf.Lerp(postureYaw, tpYaw, pSmooth);
            postureRoll = Mathf.Lerp(postureRoll, tpRoll, pSmooth);
            postureNodScale = Mathf.Lerp(postureNodScale, tpNod, pSmooth);
            postureSwayScale = Mathf.Lerp(postureSwayScale, tpSway, pSmooth);
        }

        // Runs after Unity's Animator evaluates the Idle clip so our head & neck rotations
        // layer cleanly on top of the existing Idle animation without fighting it.
        void LateUpdate()
        {
            if (!enableHeadMotion || headBone == null || conversationBlend <= 0.001f)
                return;

            float dt = Time.deltaTime;
            ComputeTargetHeadAngles(out float targetPitch, out float targetYaw, out float targetRoll);

            float smooth = 1f - Mathf.Exp(-5.5f * dt);
            currentPitch = Mathf.Lerp(currentPitch, targetPitch, smooth);
            currentYaw = Mathf.Lerp(currentYaw, targetYaw, smooth);
            currentRoll = Mathf.Lerp(currentRoll, targetRoll, smooth);

            float pitch = Mathf.Clamp(currentPitch, -16f, 16f) * conversationBlend;
            float yaw = Mathf.Clamp(currentYaw, -24f, 24f) * conversationBlend;
            float roll = Mathf.Clamp(currentRoll, -10f, 10f) * conversationBlend;

            if (neckBone != null)
            {
                float ns = Mathf.Clamp01(neckShare);
                ApplyAdditiveWorldRotation(neckBone, pitch * ns, yaw * ns, roll * ns);
                ApplyAdditiveWorldRotation(headBone, pitch * (1f - ns), yaw * (1f - ns), roll * (1f - ns));
            }
            else
            {
                ApplyAdditiveWorldRotation(headBone, pitch, yaw, roll);
            }
        }

        VisemePose SampleTargetPose(out bool activelyTalking)
        {
            activelyTalking = false;
            if (!inConversation)
                return VisemePose.Rest;

            bool ttsActive = speech != null && speech.IsEnabled && !speech.Muted;
            if (ttsActive)
            {
                if (speech.TrySampleLipSync(out VisemePose audioPose))
                {
                    activelyTalking = audioPose.Energy > 0.06f || audioPose.Open > 0.05f || audioPose.Round > 0.08f || audioPose.Wide > 0.08f;
                    return audioPose;
                }
                return VisemePose.Rest;
            }

            // Voice is muted or unavailable: drive mouth in sync with the spoken words in the text.
            if (textDriver.IsSpeaking(Time.time))
            {
                VisemePose textPose = textDriver.Sample(Time.time);
                activelyTalking = textPose.Energy > 0.06f || textPose.Open > 0.05f;
                return textPose;
            }
            return VisemePose.Rest;
        }

        void ComputeTargetHeadAngles(out float pitch, out float yaw, out float roll)
        {
            float t = Time.time;

            // 1. Subtle eye-contact bias toward the player's camera height/angle.
            float lookPitch = 0f;
            float lookYaw = 0f;
            if (listener != null)
            {
                Vector3 toListenerWorld = listener.position - headBone.position;
                Vector3 localDir = transform.InverseTransformDirection(toListenerWorld);
                float horiz = Mathf.Sqrt(localDir.x * localDir.x + localDir.z * localDir.z);
                if (horiz > 0.1f && localDir.z > 0.05f)
                {
                    lookYaw = Mathf.Clamp(Mathf.Atan2(localDir.x, localDir.z) * Mathf.Rad2Deg, -maxLookYaw, maxLookYaw) * 0.65f;
                    lookPitch = Mathf.Clamp(-Mathf.Atan2(localDir.y, horiz) * Mathf.Rad2Deg, -maxLookPitch, maxLookPitch) * 0.70f;
                }
            }

            // 2. Organic multi-frequency Perlin motion (calm while listening, slightly livelier while talking).
            float nPitchSlow = SignedNoise(noiseSeed + 1.1f, t * 0.42f);
            float nPitchFast = SignedNoise(noiseSeed + 7.3f, t * 1.15f);
            float nYaw = SignedNoise(noiseSeed + 19.7f, t * 0.34f);
            float nRoll = SignedNoise(noiseSeed + 37.9f, t * 0.38f);

            // Listening motion: gentle attentive tilt and subtle breathing sway.
            float listenPitch = nPitchSlow * 1.6f * postureSwayScale;
            float listenYaw = nYaw * 2.6f * postureSwayScale;
            float listenRoll = nRoll * 2.6f * postureSwayScale;

            // Talking motion: subtle phrase emphasis nods coupled to speech energy, mild turns and tilts.
            float emphasisNod = (0.35f + 0.65f * smoothedEnergy) * (nPitchFast * 3.0f + smoothedEnergy * 2.2f) * postureNodScale;
            float talkPitch = nPitchSlow * 2.2f * postureSwayScale + emphasisNod;
            float talkYaw = (nYaw * 5.2f + SignedNoise(noiseSeed + 53.1f, t * 0.85f) * 1.8f) * postureSwayScale;
            float talkRoll = nRoll * 4.4f * postureSwayScale;

            // Brief, natural acknowledgment nod when the player sends a line.
            float ackNod = 0f;
            if (nodTimer >= 0f && nodTimer <= 0.7f)
            {
                float u = nodTimer / 0.7f;
                ackNod = Mathf.Sin(u * Mathf.PI) * 4.2f * postureNodScale;
            }

            // Quick glance away and back when caught off guard / flustered.
            float flusterYaw = 0f;
            float flusterPitch = 0f;
            if (flusterTimer >= 0f && flusterTimer <= 1.4f)
            {
                float u = flusterTimer / 1.4f;
                float env = u < 0.25f ? u / 0.25f : 1f - (u - 0.25f) / 0.75f;
                env = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(env));
                flusterYaw = env * 9.5f;
                flusterPitch = env * 3.0f;
            }

            pitch = lookPitch + Mathf.Lerp(listenPitch, talkPitch, talkBlend) + ackNod + posturePitch + flusterPitch;
            yaw = lookYaw + Mathf.Lerp(listenYaw, talkYaw, talkBlend) + postureYaw + flusterYaw;
            roll = Mathf.Lerp(listenRoll, talkRoll, talkBlend) + postureRoll;
        }

        void OnToneChanged(string toneId)
        {
            ApplyTonePosture(toneId);
        }

        void ApplyTonePosture(string toneId)
        {
            string posture = session?.Character?.Voice?.FindTone(toneId)?.Posture ?? "composed";
            activePosture = posture;
            if (string.Equals(posture, "flustered", StringComparison.OrdinalIgnoreCase))
                flusterTimer = 0f;
        }

        static void GetPostureTargets(string posture, out float pitch, out float yaw, out float roll, out float nodScale, out float swayScale)
        {
            switch ((posture ?? "composed").ToLowerInvariant())
            {
                case "engaged":
                    pitch = -2.2f; yaw = 0f; roll = 3.2f; nodScale = 1.30f; swayScale = 1.15f; return;
                case "warm":
                    pitch = -1.0f; yaw = 0f; roll = 2.0f; nodScale = 1.15f; swayScale = 1.05f; return;
                case "weary":
                    pitch = 4.2f; yaw = -1.5f; roll = -1.8f; nodScale = 0.65f; swayScale = 0.65f; return;
                case "uneasy":
                    pitch = 1.2f; yaw = 0f; roll = -1.5f; nodScale = 0.95f; swayScale = 1.35f; return;
                case "guarded":
                    pitch = -1.2f; yaw = 6.5f; roll = -2.0f; nodScale = 0.50f; swayScale = 0.75f; return;
                case "vulnerable":
                    pitch = 5.0f; yaw = -4.5f; roll = -2.5f; nodScale = 0.60f; swayScale = 0.60f; return;
                case "flustered":
                    pitch = 0.8f; yaw = 1.8f; roll = 2.5f; nodScale = 1.10f; swayScale = 1.25f; return;
                default:
                    pitch = 0f; yaw = 0f; roll = 0f; nodScale = 1.0f; swayScale = 1.0f; return;
            }
        }

        // Rotates a bone additively around the character's anatomical world axes (Up, Right, Forward),
        // making the motion independent of Blender/FBX local bone roll conventions.
        void ApplyAdditiveWorldRotation(Transform bone, float pitchDeg, float yawDeg, float rollDeg)
        {
            Quaternion delta =
                Quaternion.AngleAxis(yawDeg, transform.up) *
                Quaternion.AngleAxis(pitchDeg, transform.right) *
                Quaternion.AngleAxis(rollDeg, transform.forward);
            bone.rotation = delta * bone.rotation;
        }

        float DampPose(float current, float target, float dt)
        {
            float speed = target > current ? mouthAttackSpeed : mouthReleaseSpeed;
            return Mathf.Lerp(current, Mathf.Clamp01(target), 1f - Mathf.Exp(-speed * dt));
        }

        static float SignedNoise(float seed, float t)
        {
            return Mathf.PerlinNoise(seed, t) * 2f - 1f;
        }

        void FindHeadBones()
        {
            Transform[] all = GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                string n = all[i].name;
                if (headBone == null && n.Equals("head", StringComparison.OrdinalIgnoreCase))
                    headBone = all[i];
                else if (neckBone == null && (n.Equals("neck_01", StringComparison.OrdinalIgnoreCase) || n.Equals("neck", StringComparison.OrdinalIgnoreCase)))
                    neckBone = all[i];
            }

            if (headBone == null)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        headBone = all[i];
                        break;
                    }
                }
            }

            if (neckBone == null && headBone != null && headBone.parent != null && headBone.parent != transform)
                neckBone = headBone.parent;
        }

        // ---------- Conversation events (for acknowledgment nod + muted text-driven lip-sync) ----------

        void OnNpcReplyStarted()
        {
            textDriver.Reset();
            streamBuffer.Clear();
            streamInsideAction = false;
            streamPrefixPending = true;
            nodTimer = 0f; // gentle nod showing the NPC registered the player's message
        }

        void OnNpcToken(string token)
        {
            if (string.IsNullOrEmpty(token))
                return;

            // Only advance the text-only fallback while TTS is muted/unavailable.
            if (speech != null && speech.IsEnabled && !speech.Muted)
                return;

            streamBuffer.Append(token);
            FlushStreamedSpokenWords(false);
        }

        void OnNpcReplyCompleted(string reply)
        {
            if (speech != null && speech.IsEnabled && !speech.Muted)
            {
                streamBuffer.Clear();
                return;
            }

            if (streamBuffer.Length > 0)
                FlushStreamedSpokenWords(true);
            else if (!string.IsNullOrWhiteSpace(reply))
                textDriver.AppendSpoken(ActionText.Spoken(reply), Time.time);
        }

        void OnReplyFailed(string _)
        {
            textDriver.Reset();
            streamBuffer.Clear();
            streamInsideAction = false;
            streamPrefixPending = false;
        }

        // Streams completed spoken words (skipping *stage actions*) into the text-only driver.
        void FlushStreamedSpokenWords(bool flushAll)
        {
            string buf = streamBuffer.ToString();
            if (streamPrefixPending)
            {
                int i = 0;
                while (i < buf.Length && char.IsWhiteSpace(buf[i])) i++;
                if (i >= buf.Length)
                    return;
                if (streamNamePrefix.Length > 0)
                {
                    string tail = buf.Substring(i);
                    if (!flushAll && tail.Length < streamNamePrefix.Length &&
                        streamNamePrefix.StartsWith(tail, StringComparison.OrdinalIgnoreCase))
                        return;
                    if (tail.StartsWith(streamNamePrefix, StringComparison.OrdinalIgnoreCase))
                        i += streamNamePrefix.Length;
                }
                buf = buf.Substring(i);
                streamBuffer.Clear();
                streamBuffer.Append(buf);
                streamPrefixPending = false;
            }

            int emitUpTo = flushAll ? buf.Length : LastWordBoundary(buf);
            if (emitUpTo <= 0)
                return;

            var spoken = new StringBuilder(emitUpTo);
            for (int i = 0; i < emitUpTo; i++)
            {
                char ch = buf[i];
                if (ch == '*')
                {
                    // Treat * wrapped around stage directions as toggle; ignore standalone censored stars inside words.
                    bool prevLetter = i > 0 && char.IsLetterOrDigit(buf[i - 1]);
                    bool nextLetter = i + 1 < buf.Length && char.IsLetterOrDigit(buf[i + 1]);
                    if (!(prevLetter && nextLetter))
                    {
                        streamInsideAction = !streamInsideAction;
                        spoken.Append(' ');
                        continue;
                    }
                }
                if (!streamInsideAction)
                    spoken.Append(ch);
            }

            streamBuffer.Remove(0, emitUpTo);
            string chunk = spoken.ToString();
            if (!string.IsNullOrWhiteSpace(chunk))
                textDriver.AppendSpoken(chunk, Time.time);
        }

        static int LastWordBoundary(string s)
        {
            for (int i = s.Length - 1; i >= 0; i--)
            {
                if (char.IsWhiteSpace(s[i]))
                    return i + 1;
            }
            return 0;
        }
    }
}
