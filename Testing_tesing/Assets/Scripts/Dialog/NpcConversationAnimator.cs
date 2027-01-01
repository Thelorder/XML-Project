using System;
using System.Text;
using UnityEngine;

namespace Dialog
{
    // Animates an NPC's mouth (lip-sync) AND expressive upper body (spine/chest, shoulders/clavicles,
    // upper arms, forearms, hands, neck, and head) in sync with:
    //   - The Actor LLM's active emotional <Tone> (via session.ToneChanged)
    //   - Live conversation rapport & emotional spikes (via session.TurnAnalyzed: cold/warm/hurt/touched)
    //   - Real-time TTS speech energy (smoothedEnergy)
    //   - Physical *stage actions* in replies (*sighs*, *chuckles*, *shrugs*, *shakes head*, *scoffs*)
    //
    // Layers additively on top of the character's Idle clip in LateUpdate(), parent-to-child,
    // around anatomical world axes so rotations work identically across Maya, Lily, and Marcus FBXs.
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

        [Header("Full-Body Emotional Motion")]
        [SerializeField] private bool enableBodyMotion = true;
        [SerializeField, Range(0f, 1.5f)] private float bodyMotionIntensity = 1.0f;
        [SerializeField, Range(0f, 1.5f)] private float armGestureIntensity = 1.0f;

        // Verified FBX skeleton bones (identical across Woman.fbx, Lily.fbx, Marcus.fbx).
        const int IdxSpine01 = 0;
        const int IdxSpine02 = 1;
        const int IdxSpine03 = 2;
        const int IdxClavicleL = 3;
        const int IdxClavicleR = 4;
        const int IdxUpperArmL = 5;
        const int IdxUpperArmR = 6;
        const int IdxLowerArmL = 7;
        const int IdxLowerArmR = 8;
        const int IdxHandL = 9;
        const int IdxHandR = 10;
        const int IdxNeck = 11;
        const int IdxHead = 12;
        const int BoneCount = 13;

        struct BoneTrack
        {
            public Transform Bone;
            public Quaternion BaseLocalRotation;
            public Quaternion LastAppliedLocalRotation;
            public bool HasApplied;
        }

        readonly BoneTrack[] trackedBones = new BoneTrack[BoneCount];

        Transform spine01;
        Transform spine02;
        Transform spine03;
        Transform neckBone;
        Transform headBone;
        Transform clavicleL;
        Transform clavicleR;
        Transform upperArmL;
        Transform upperArmR;
        Transform lowerArmL;
        Transform lowerArmR;
        Transform handL;
        Transform handR;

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

        // Conversation blend & head motion state.
        float conversationBlend;
        float talkBlend;
        float currentPitch;
        float currentYaw;
        float currentRoll;
        float nodTimer = -1f;
        float noiseSeed;

        // Emotional full-body posture state (smoothed every frame).
        string activePosture = "composed";
        float posturePitch;
        float postureYaw;
        float postureRoll;
        float postureNodScale = 1f;
        float postureSwayScale = 1f;

        float chestPitch;
        float chestYaw;
        float chestRoll;
        float clavicleLift;       // positive = shrug/raise UP
        float upperArmPitch;      // negative = swing forward toward player
        float upperArmOut;        // positive = lift outward away from torso
        float elbowPitch;         // negative = flex forearm forward/up
        float armEnergy = 0.75f;  // amplitude multiplier for speech-synced arm gestures
        float breathRate = 0.28f; // Hz
        float breathAmp = 1.0f;
        float breathPhase;

        // Smoothed speech-gated gesture drive and arm/hand angles (prevents rapid flapping).
        float smoothedGestureDrive;
        float curLUpperPitch, curLUpperOut, curLElbowPitch, curLElbowYaw, curLHandPitch, curLHandRoll;
        float curRUpperPitch, curRUpperOut, curRElbowPitch, curRElbowYaw, curRHandPitch, curRHandRoll;

        // One-shot physical impulse timers driven by LLM *actions* and emotional events.
        float flusterTimer = -1f;
        float sighTimer = -1f;
        float chuckleTimer = -1f;
        float shrugTimer = -1f;
        float headShakeTimer = -1f;

        struct BodyPosture
        {
            public float ChestPitch;
            public float ChestYaw;
            public float ChestRoll;
            public float ClavicleLift;
            public float UpperArmPitch;
            public float UpperArmOut;
            public float ElbowPitch;
            public float ArmEnergy;
            public float BreathRate;
            public float BreathAmp;
        }

        public bool HasMouthRig => mouthRig != null && mouthRig.IsReady;
        public bool HasHeadRig => headBone != null;
        public bool HasBodyRig => spine02 != null || spine03 != null || upperArmL != null || upperArmR != null;

        void Awake()
        {
            // Unique phase per character so multiple NPCs never move in lockstep.
            noiseSeed = (Mathf.Abs(name.GetHashCode() % 1000) * 0.137f) % 100f + 13.7f;
            breathPhase = (noiseSeed * 0.73f) % (Mathf.PI * 2f);
        }

        void Start()
        {
            InitializeRig();
        }

        public void InitializeRig()
        {
            if (headBone == null)
                FindBodyBones();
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
            session.TurnAnalyzed += OnTurnAnalyzed;
            ApplyTonePosture(session.ActiveTone);

            if (session.Transcript.Count > 0)
            {
                string greeting = session.Transcript[0].content;
                TriggerActionImpulses(greeting);
                string spokenGreeting = ActionText.Spoken(greeting);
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
                session.TurnAnalyzed -= OnTurnAnalyzed;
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
            flusterTimer = -1f;
            sighTimer = -1f;
            chuckleTimer = -1f;
            shrugTimer = -1f;
            headShakeTimer = -1f;
            activePosture = "composed";
        }

        void OnDisable()
        {
            RestoreAppliedBones();
        }

        void OnDestroy()
        {
            RestoreAppliedBones();
            EndConversation();
            mouthRig?.Dispose();
            mouthRig = null;
        }

        void Update()
        {
            RestoreAppliedBones();

            float dt = Time.deltaTime;
            if (dt <= 0f)
                return;

            VisemePose targetPose = SampleTargetPose(out bool activelyTalking);

            currentPose.Open = DampPose(currentPose.Open, targetPose.Open * mouthIntensity, dt);
            currentPose.Wide = DampPose(currentPose.Wide, targetPose.Wide * mouthIntensity, dt);
            currentPose.Round = DampPose(currentPose.Round, targetPose.Round * mouthIntensity, dt);
            currentPose.Closed = DampPose(currentPose.Closed, targetPose.Closed * mouthIntensity, dt);
            currentPose.Energy = DampPose(currentPose.Energy, targetPose.Energy, dt);

            mouthRig?.Apply(currentPose);

            smoothedEnergy = Mathf.Lerp(smoothedEnergy, targetPose.Energy, 1f - Mathf.Exp(-4.8f * dt));

            float convTarget = inConversation ? 1f : 0f;
            float convRate = inConversation ? 3.5f : 2.2f;
            conversationBlend = Mathf.MoveTowards(conversationBlend, convTarget, convRate * dt);

            float talkTarget = (inConversation && activelyTalking) ? 1f : 0f;
            float talkRate = activelyTalking ? 4.8f : 2.4f;
            talkBlend = Mathf.MoveTowards(talkBlend, talkTarget, talkRate * dt);

            AdvanceTimer(ref nodTimer, 0.7f, dt);
            AdvanceTimer(ref flusterTimer, 1.4f, dt);
            AdvanceTimer(ref sighTimer, 1.5f, dt);
            AdvanceTimer(ref chuckleTimer, 1.2f, dt);
            AdvanceTimer(ref shrugTimer, 1.0f, dt);
            AdvanceTimer(ref headShakeTimer, 1.1f, dt);

            // Smooth head posture parameters.
            GetHeadPostureTargets(activePosture, out float tpPitch, out float tpYaw, out float tpRoll, out float tpNod, out float tpSway);
            float pSmooth = 1f - Mathf.Exp(-3.4f * dt);
            posturePitch = Mathf.Lerp(posturePitch, tpPitch, pSmooth);
            postureYaw = Mathf.Lerp(postureYaw, tpYaw, pSmooth);
            postureRoll = Mathf.Lerp(postureRoll, tpRoll, pSmooth);
            postureNodScale = Mathf.Lerp(postureNodScale, tpNod, pSmooth);
            postureSwayScale = Mathf.Lerp(postureSwayScale, tpSway, pSmooth);

            // Smooth full-body posture parameters (incorporating live Rapport band bias).
            BodyPosture targetBody = GetBodyPosture(activePosture, session?.Rapport);
            float bSmooth = 1f - Mathf.Exp(-2.8f * dt);
            chestPitch = Mathf.Lerp(chestPitch, targetBody.ChestPitch, bSmooth);
            chestYaw = Mathf.Lerp(chestYaw, targetBody.ChestYaw, bSmooth);
            chestRoll = Mathf.Lerp(chestRoll, targetBody.ChestRoll, bSmooth);
            clavicleLift = Mathf.Lerp(clavicleLift, targetBody.ClavicleLift, bSmooth);
            upperArmPitch = Mathf.Lerp(upperArmPitch, targetBody.UpperArmPitch, bSmooth);
            upperArmOut = Mathf.Lerp(upperArmOut, targetBody.UpperArmOut, bSmooth);
            elbowPitch = Mathf.Lerp(elbowPitch, targetBody.ElbowPitch, bSmooth);
            armEnergy = Mathf.Lerp(armEnergy, targetBody.ArmEnergy, bSmooth);
            breathRate = Mathf.Lerp(breathRate, targetBody.BreathRate, bSmooth);
            breathAmp = Mathf.Lerp(breathAmp, targetBody.BreathAmp, bSmooth);

            breathPhase += dt * breathRate * Mathf.PI * 2f;
            if (breathPhase > Mathf.PI * 200f)
                breathPhase -= Mathf.PI * 200f;

            // Strictly gate arm/hand gestures on active speech (0 when listening/idle).
            float targetGestureDrive = talkBlend * armEnergy * (0.28f + 0.72f * smoothedEnergy);
            smoothedGestureDrive = Mathf.Lerp(smoothedGestureDrive, targetGestureDrive, 1f - Mathf.Exp(-4.5f * dt));
        }

        // Runs after Unity's Animator evaluates the Idle clip so our spine, shoulders, arms,
        // hands, neck, and head layer cleanly parent-to-child without fighting the Idle clip.
        void LateUpdate()
        {
            if (conversationBlend <= 0.001f)
                return;

            float dt = Time.deltaTime;
            float totalSpinePitch = 0f;
            float totalSpineYaw = 0f;

            if (enableBodyMotion && HasBodyRig && bodyMotionIntensity > 0.001f)
                ApplyUpperBodyMotion(dt, out totalSpinePitch, out totalSpineYaw);

            if (!enableHeadMotion || headBone == null)
                return;

            ComputeTargetHeadAngles(totalSpinePitch, totalSpineYaw, out float targetPitch, out float targetYaw, out float targetRoll);

            float smooth = 1f - Mathf.Exp(-5.5f * dt);
            currentPitch = Mathf.Lerp(currentPitch, targetPitch, smooth);
            currentYaw = Mathf.Lerp(currentYaw, targetYaw, smooth);
            currentRoll = Mathf.Lerp(currentRoll, targetRoll, smooth);

            float pitch = Mathf.Clamp(currentPitch, -18f, 18f) * conversationBlend;
            float yaw = Mathf.Clamp(currentYaw, -26f, 26f) * conversationBlend;
            float roll = Mathf.Clamp(currentRoll, -12f, 12f) * conversationBlend;

            if (neckBone != null)
            {
                float ns = Mathf.Clamp01(neckShare);
                ApplyAdditiveWorldRotation(IdxNeck, pitch * ns, yaw * ns, roll * ns);
                ApplyAdditiveWorldRotation(IdxHead, pitch * (1f - ns), yaw * (1f - ns), roll * (1f - ns));
            }
            else
            {
                ApplyAdditiveWorldRotation(IdxHead, pitch, yaw, roll);
            }
        }

        void ApplyUpperBodyMotion(float dt, out float totalSpinePitch, out float totalSpineYaw)
        {
            float t = Time.time;
            float w = conversationBlend * bodyMotionIntensity;
            float armW = conversationBlend * armGestureIntensity * bodyMotionIntensity;

            // Continuous organic breathing cycle.
            float breath = Mathf.Sin(breathPhase) * breathAmp;

            // Evaluate one-shot physical impulse envelopes.
            float sighChest = 0f, sighShoulder = 0f;
            if (sighTimer >= 0f && sighTimer <= 1.5f)
            {
                float u = sighTimer / 1.5f;
                if (u < 0.28f)
                {
                    // Quick inhale up.
                    float inh = Mathf.Sin((u / 0.28f) * Mathf.PI * 0.5f);
                    sighChest = -2.8f * inh;
                    sighShoulder = 5.0f * inh;
                }
                else
                {
                    // Long heavy exhale drop.
                    float exh = (u - 0.28f) / 0.72f;
                    float drop = Mathf.Sin(exh * Mathf.PI);
                    sighChest = Mathf.Lerp(-2.8f, 4.8f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(exh * 1.6f))) * (1f - exh * 0.35f);
                    sighShoulder = -4.5f * drop;
                }
            }

            float chuckleChest = 0f, chuckleShoulder = 0f;
            if (chuckleTimer >= 0f && chuckleTimer <= 1.2f)
            {
                float u = chuckleTimer / 1.2f;
                float env = Mathf.Sin(u * Mathf.PI);
                float bounce = Mathf.Sin(u * Mathf.PI * 5f);
                chuckleChest = bounce * env * 2.4f;
                chuckleShoulder = Mathf.Abs(bounce) * env * 4.2f;
            }

            float shrugEnv = 0f;
            if (shrugTimer >= 0f && shrugTimer <= 1.0f)
            {
                float u = shrugTimer / 1.0f;
                shrugEnv = Mathf.Sin(u * Mathf.PI);
            }

            float flusterEnv = 0f;
            if (flusterTimer >= 0f && flusterTimer <= 1.4f)
            {
                float u = flusterTimer / 1.4f;
                flusterEnv = u < 0.25f ? u / 0.25f : 1f - (u - 0.25f) / 0.75f;
                flusterEnv = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(flusterEnv));
            }

            float shakeTurn = 0f;
            if (headShakeTimer >= 0f && headShakeTimer <= 1.1f)
            {
                float u = headShakeTimer / 1.1f;
                shakeTurn = Mathf.Sin(u * Mathf.PI) * 3.5f;
            }

            // Organic torso sway so the NPC never looks frozen like a mannequin.
            float swayPitch = SignedNoise(noiseSeed + 101.3f, t * 0.28f) * 1.4f * postureSwayScale;
            float swayYaw = SignedNoise(noiseSeed + 117.9f, t * 0.22f) * 2.4f * postureSwayScale;
            float swayRoll = SignedNoise(noiseSeed + 131.7f, t * 0.25f) * 1.6f * postureSwayScale;

            // Talking chest lift/emphasis coupled to live TTS audio loudness.
            float speechLean = talkBlend * (-1.4f + smoothedEnergy * 2.2f);

            totalSpinePitch = (chestPitch + swayPitch + speechLean - breath * 1.1f + sighChest + chuckleChest - flusterEnv * 2.5f) * w;
            totalSpineYaw = (chestYaw + swayYaw + shakeTurn + flusterEnv * 4.0f) * w;
            float totalSpineRoll = (chestRoll + swayRoll) * w;

            totalSpinePitch = Mathf.Clamp(totalSpinePitch, -14f, 16f);
            totalSpineYaw = Mathf.Clamp(totalSpineYaw, -18f, 18f);
            totalSpineRoll = Mathf.Clamp(totalSpineRoll, -10f, 10f);

            // 1. Spine / Chest (parent-to-child split: 25% / 35% / 40%).
            if (spine01 != null)
                ApplyAdditiveWorldRotation(IdxSpine01, totalSpinePitch * 0.25f, totalSpineYaw * 0.25f, totalSpineRoll * 0.25f);
            if (spine02 != null)
                ApplyAdditiveWorldRotation(IdxSpine02, totalSpinePitch * 0.35f, totalSpineYaw * 0.35f, totalSpineRoll * 0.35f);
            if (spine03 != null)
                ApplyAdditiveWorldRotation(IdxSpine03, totalSpinePitch * 0.40f, totalSpineYaw * 0.40f, totalSpineRoll * 0.40f);

            // 2. Clavicles / Shoulders (left: +roll UP, right: -roll UP).
            float shoulderUp = (clavicleLift + breath * 1.4f + sighShoulder + chuckleShoulder + shrugEnv * 9.5f + flusterEnv * 4.0f) * w;
            shoulderUp = Mathf.Clamp(shoulderUp, -10f, 14f);
            if (clavicleL != null)
                ApplyAdditiveWorldRotation(IdxClavicleL, 0f, 0f, shoulderUp);
            if (clavicleR != null)
                ApplyAdditiveWorldRotation(IdxClavicleR, 0f, 0f, -shoulderUp);

            // 3. Asymmetric speech-synced arms & hands (right leads emphasis, left echoes organically).
            float gestureDrive = smoothedGestureDrive;

            float rWave1 = SignedNoise(noiseSeed + 211.1f, t * 0.56f);
            float rWave2 = SignedNoise(noiseSeed + 229.7f, t * 0.44f);
            float lWave1 = SignedNoise(noiseSeed + 257.3f, t * 0.48f);
            float lWave2 = SignedNoise(noiseSeed + 271.9f, t * 0.39f);

            // Hanging arms: -pitch swings FORWARD (+Z) toward player / lifts forearm.
            float targetRUpperPitch = (upperArmPitch - gestureDrive * (6.5f + rWave1 * 6.5f) - shrugEnv * 4.0f - flusterEnv * 4.5f) * armW;
            float targetLUpperPitch = (upperArmPitch - gestureDrive * (4.2f + lWave1 * 4.8f) - shrugEnv * 3.5f - flusterEnv * 2.5f) * armW;

            // Outward lift: left +roll outward, right -roll outward.
            float targetRUpperOut = (upperArmOut + gestureDrive * (4.5f + rWave2 * 3.5f) + shrugEnv * 8.0f) * armW;
            float targetLUpperOut = (upperArmOut + gestureDrive * (3.0f + lWave2 * 2.8f) + shrugEnv * 8.0f) * armW;

            float targetRElbowPitch = (elbowPitch - gestureDrive * (10.5f + rWave1 * 7.5f) - shrugEnv * 14.0f - flusterEnv * 11.0f) * armW;
            float targetLElbowPitch = (elbowPitch - gestureDrive * (7.0f + lWave1 * 6.0f) - shrugEnv * 14.0f - flusterEnv * 7.0f) * armW;

            // Subtle outward forearm fan for open expressive palms.
            float targetRElbowYaw = (gestureDrive * rWave2 * 7.0f + shrugEnv * 10.0f) * armW;
            float targetLElbowYaw = (-gestureDrive * lWave2 * 5.5f - shrugEnv * 10.0f) * armW;

            // Restrained wrist/hand motion (±8° pitch, ±10° roll + shrug impulse).
            float targetLHandPitch = -gestureDrive * lWave1 * 6.5f * armW;
            float targetLHandRoll = (gestureDrive * lWave2 * 5.5f + shrugEnv * 10.0f) * armW;
            float targetRHandPitch = -gestureDrive * rWave1 * 8.0f * armW;
            float targetRHandRoll = (-gestureDrive * rWave2 * 6.5f - shrugEnv * 10.0f) * armW;

            float armSmooth = 1f - Mathf.Exp(-5.0f * dt);
            curLUpperPitch = Mathf.Lerp(curLUpperPitch, targetLUpperPitch, armSmooth);
            curLUpperOut = Mathf.Lerp(curLUpperOut, targetLUpperOut, armSmooth);
            curLElbowPitch = Mathf.Lerp(curLElbowPitch, targetLElbowPitch, armSmooth);
            curLElbowYaw = Mathf.Lerp(curLElbowYaw, targetLElbowYaw, armSmooth);
            curLHandPitch = Mathf.Lerp(curLHandPitch, targetLHandPitch, armSmooth);
            curLHandRoll = Mathf.Lerp(curLHandRoll, targetLHandRoll, armSmooth);

            curRUpperPitch = Mathf.Lerp(curRUpperPitch, targetRUpperPitch, armSmooth);
            curRUpperOut = Mathf.Lerp(curRUpperOut, targetRUpperOut, armSmooth);
            curRElbowPitch = Mathf.Lerp(curRElbowPitch, targetRElbowPitch, armSmooth);
            curRElbowYaw = Mathf.Lerp(curRElbowYaw, targetRElbowYaw, armSmooth);
            curRHandPitch = Mathf.Lerp(curRHandPitch, targetRHandPitch, armSmooth);
            curRHandRoll = Mathf.Lerp(curRHandRoll, targetRHandRoll, armSmooth);

            // Left arm chain.
            if (upperArmL != null)
                ApplyAdditiveWorldRotation(IdxUpperArmL, Mathf.Clamp(curLUpperPitch, -34f, 16f), 0f, Mathf.Clamp(curLUpperOut, -14f, 26f));
            if (lowerArmL != null)
                ApplyAdditiveWorldRotation(IdxLowerArmL, Mathf.Clamp(curLElbowPitch, -48f, 8f), Mathf.Clamp(curLElbowYaw, -20f, 20f), 0f);
            if (handL != null)
                ApplyAdditiveWorldRotation(IdxHandL, Mathf.Clamp(curLHandPitch, -8f, 8f), 0f, Mathf.Clamp(curLHandRoll, -10f, 10f));

            // Right arm chain.
            if (upperArmR != null)
                ApplyAdditiveWorldRotation(IdxUpperArmR, Mathf.Clamp(curRUpperPitch, -38f, 16f), 0f, -Mathf.Clamp(curRUpperOut, -14f, 28f));
            if (lowerArmR != null)
                ApplyAdditiveWorldRotation(IdxLowerArmR, Mathf.Clamp(curRElbowPitch, -52f, 8f), Mathf.Clamp(curRElbowYaw, -22f, 22f), 0f);
            if (handR != null)
                ApplyAdditiveWorldRotation(IdxHandR, Mathf.Clamp(curRHandPitch, -8f, 8f), 0f, Mathf.Clamp(curRHandRoll, -10f, 10f));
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

            if (textDriver.IsSpeaking(Time.time))
            {
                VisemePose textPose = textDriver.Sample(Time.time);
                activelyTalking = textPose.Energy > 0.06f || textPose.Open > 0.05f;
                return textPose;
            }
            return VisemePose.Rest;
        }

        void ComputeTargetHeadAngles(float spinePitchApplied, float spineYawApplied, out float pitch, out float yaw, out float roll)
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

            // 2. Organic multi-frequency Perlin motion.
            float nPitchSlow = SignedNoise(noiseSeed + 1.1f, t * 0.42f);
            float nPitchFast = SignedNoise(noiseSeed + 7.3f, t * 1.15f);
            float nYaw = SignedNoise(noiseSeed + 19.7f, t * 0.34f);
            float nRoll = SignedNoise(noiseSeed + 37.9f, t * 0.38f);

            float listenPitch = nPitchSlow * 1.8f * postureSwayScale;
            float listenYaw = nYaw * 2.8f * postureSwayScale;
            float listenRoll = nRoll * 2.8f * postureSwayScale;

            float emphasisNod = (0.35f + 0.65f * smoothedEnergy) * (nPitchFast * 3.2f + smoothedEnergy * 2.6f) * postureNodScale;
            float talkPitch = nPitchSlow * 2.4f * postureSwayScale + emphasisNod;
            float talkYaw = (nYaw * 5.4f + SignedNoise(noiseSeed + 53.1f, t * 0.85f) * 2.0f) * postureSwayScale;
            float talkRoll = nRoll * 4.8f * postureSwayScale;

            float ackNod = 0f;
            if (nodTimer >= 0f && nodTimer <= 0.7f)
                ackNod = Mathf.Sin((nodTimer / 0.7f) * Mathf.PI) * 4.5f * postureNodScale;

            float flusterYaw = 0f;
            float flusterPitch = 0f;
            if (flusterTimer >= 0f && flusterTimer <= 1.4f)
            {
                float u = flusterTimer / 1.4f;
                float env = u < 0.25f ? u / 0.25f : 1f - (u - 0.25f) / 0.75f;
                env = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(env));
                flusterYaw = env * 10.0f;
                flusterPitch = env * 3.2f;
            }

            float shakeYaw = 0f;
            if (headShakeTimer >= 0f && headShakeTimer <= 1.1f)
            {
                float u = headShakeTimer / 1.1f;
                shakeYaw = Mathf.Sin(u * Mathf.PI * 5f) * Mathf.Sin(u * Mathf.PI) * 8.5f;
            }

            float sighHeadDip = 0f;
            if (sighTimer >= 0f && sighTimer <= 1.5f)
            {
                float u = sighTimer / 1.5f;
                sighHeadDip = u < 0.28f ? -2.2f * (u / 0.28f) : 4.2f * Mathf.Sin(((u - 0.28f) / 0.72f) * Mathf.PI);
            }

            float chuckleHeadLift = 0f;
            if (chuckleTimer >= 0f && chuckleTimer <= 1.2f)
            {
                float u = chuckleTimer / 1.2f;
                chuckleHeadLift = -2.4f * Mathf.Sin(u * Mathf.PI);
            }

            // Counter-rotate partially against spine pitch/yaw so eye contact stays natural when leaning/turning.
            float compPitch = -spinePitchApplied * 0.60f;
            float compYaw = -spineYawApplied * 0.55f;

            pitch = lookPitch + compPitch + Mathf.Lerp(listenPitch, talkPitch, talkBlend) + ackNod + posturePitch + flusterPitch + sighHeadDip + chuckleHeadLift;
            yaw = lookYaw + compYaw + Mathf.Lerp(listenYaw, talkYaw, talkBlend) + postureYaw + flusterYaw + shakeYaw;
            roll = Mathf.Lerp(listenRoll, talkRoll, talkBlend) + postureRoll;
        }

        void OnToneChanged(string toneId)
        {
            ApplyTonePosture(toneId);
        }

        void OnTurnAnalyzed(TurnAnalysis result)
        {
            if (result == null || result.Failed)
                return;
            if (session?.Rapport?.Hurt == true)
                headShakeTimer = 0f;
            else if (session?.Rapport?.Touched == true && sighTimer < 0f)
                sighTimer = 0f;
        }

        void ApplyTonePosture(string toneId)
        {
            string posture = session?.Character?.Voice?.FindTone(toneId)?.Posture ?? "composed";
            activePosture = posture;
            if (string.Equals(posture, "flustered", StringComparison.OrdinalIgnoreCase))
                flusterTimer = 0f;
            else if (string.Equals(posture, "weary", StringComparison.OrdinalIgnoreCase))
                sighTimer = 0f;
        }

        void TriggerActionImpulses(string replyText)
        {
            if (string.IsNullOrEmpty(replyText))
                return;
            foreach (string rawAction in ActionText.Actions(replyText))
            {
                string act = rawAction.ToLowerInvariant();
                if (ContainsAny(act, "sigh", "exhale", "rubs eyes", "rubs her eyes", "rubs his eyes", "slump"))
                    sighTimer = 0f;
                else if (ContainsAny(act, "laugh", "chuckl", "snort", "giggl", "grin"))
                    chuckleTimer = 0f;
                else if (ContainsAny(act, "shrug", "spreads hands", "raises hands", "palms up"))
                    shrugTimer = 0f;
                else if (ContainsAny(act, "shakes head", "shakes her head", "shakes his head", "scoff", "frown", "rolls eyes", "rolls her eyes", "rolls his eyes"))
                    headShakeTimer = 0f;
                else if (ContainsAny(act, "blush", "looks away", "fluster", "stammer"))
                    flusterTimer = 0f;
            }
        }

        static bool ContainsAny(string text, params string[] terms)
        {
            for (int i = 0; i < terms.Length; i++)
            {
                if (text.IndexOf(terms[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        static void GetHeadPostureTargets(string posture, out float pitch, out float yaw, out float roll, out float nodScale, out float swayScale)
        {
            switch ((posture ?? "composed").ToLowerInvariant())
            {
                case "engaged":
                    pitch = -2.2f; yaw = 0f; roll = 3.5f; nodScale = 1.35f; swayScale = 1.18f; return;
                case "warm":
                    pitch = -1.2f; yaw = 0f; roll = 2.4f; nodScale = 1.20f; swayScale = 1.08f; return;
                case "weary":
                    pitch = 5.0f; yaw = -2.0f; roll = -2.2f; nodScale = 0.60f; swayScale = 0.62f; return;
                case "uneasy":
                    pitch = 1.5f; yaw = 0f; roll = -1.8f; nodScale = 0.95f; swayScale = 1.38f; return;
                case "guarded":
                    pitch = -1.5f; yaw = 7.5f; roll = -2.5f; nodScale = 0.48f; swayScale = 0.72f; return;
                case "vulnerable":
                    pitch = 5.8f; yaw = -5.0f; roll = -2.8f; nodScale = 0.58f; swayScale = 0.58f; return;
                case "flustered":
                    pitch = 1.0f; yaw = 2.2f; roll = 2.8f; nodScale = 1.12f; swayScale = 1.28f; return;
                default:
                    pitch = 0f; yaw = 0f; roll = 0f; nodScale = 1.0f; swayScale = 1.0f; return;
            }
        }

        static BodyPosture GetBodyPosture(string posture, RapportModel rapport)
        {
            BodyPosture p;
            switch ((posture ?? "composed").ToLowerInvariant())
            {
                case "engaged":
                    p = new BodyPosture { ChestPitch = 5.5f, ChestYaw = 0f, ChestRoll = 1.2f, ClavicleLift = -1.5f, UpperArmPitch = -10f, UpperArmOut = 7f, ElbowPitch = -22f, ArmEnergy = 1.35f, BreathRate = 0.34f, BreathAmp = 1.10f };
                    break;
                case "warm":
                    p = new BodyPosture { ChestPitch = 3.5f, ChestYaw = 0f, ChestRoll = 0.8f, ClavicleLift = -1.0f, UpperArmPitch = -8f, UpperArmOut = 5f, ElbowPitch = -18f, ArmEnergy = 1.15f, BreathRate = 0.28f, BreathAmp = 1.00f };
                    break;
                case "weary":
                    p = new BodyPosture { ChestPitch = 7.0f, ChestYaw = -1.5f, ChestRoll = -1.2f, ClavicleLift = -4.5f, UpperArmPitch = -2f, UpperArmOut = -1f, ElbowPitch = -6f, ArmEnergy = 0.35f, BreathRate = 0.20f, BreathAmp = 1.35f };
                    break;
                case "uneasy":
                    p = new BodyPosture { ChestPitch = 2.0f, ChestYaw = 1.5f, ChestRoll = -0.8f, ClavicleLift = 4.5f, UpperArmPitch = -9f, UpperArmOut = -4f, ElbowPitch = -20f, ArmEnergy = 0.85f, BreathRate = 0.42f, BreathAmp = 0.85f };
                    break;
                case "guarded":
                    p = new BodyPosture { ChestPitch = -4.5f, ChestYaw = 8.0f, ChestRoll = -1.4f, ClavicleLift = 5.5f, UpperArmPitch = -4f, UpperArmOut = -6f, ElbowPitch = -16f, ArmEnergy = 0.45f, BreathRate = 0.34f, BreathAmp = 0.78f };
                    break;
                case "vulnerable":
                    p = new BodyPosture { ChestPitch = 5.0f, ChestYaw = -4.5f, ChestRoll = -1.5f, ClavicleLift = -3.5f, UpperArmPitch = -5f, UpperArmOut = -2f, ElbowPitch = -12f, ArmEnergy = 0.40f, BreathRate = 0.22f, BreathAmp = 1.25f };
                    break;
                case "flustered":
                    p = new BodyPosture { ChestPitch = -1.0f, ChestYaw = 3.0f, ChestRoll = 1.5f, ClavicleLift = 4.0f, UpperArmPitch = -8f, UpperArmOut = -2f, ElbowPitch = -24f, ArmEnergy = 1.10f, BreathRate = 0.40f, BreathAmp = 1.05f };
                    break;
                default:
                    p = new BodyPosture { ChestPitch = 0f, ChestYaw = 0f, ChestRoll = 0f, ClavicleLift = 0f, UpperArmPitch = -3f, UpperArmOut = 1f, ElbowPitch = -10f, ArmEnergy = 0.75f, BreathRate = 0.27f, BreathAmp = 1.00f };
                    break;
            }

            // Layer live Rapport band bias so body language reflects accumulated trust too.
            if (rapport != null)
            {
                bool isGuarded = string.Equals(posture, "guarded", StringComparison.OrdinalIgnoreCase);
                if (rapport.Band == RapportModel.Cold && !isGuarded)
                {
                    p.ChestPitch -= 2.0f;
                    p.ChestYaw += 4.0f;
                    p.ClavicleLift += 2.2f;
                    p.UpperArmOut -= 2.5f;
                    p.ArmEnergy *= 0.80f;
                }
                else if (rapport.Band == RapportModel.Warm && !isGuarded)
                {
                    p.ChestPitch += 1.8f;
                    p.UpperArmOut += 2.2f;
                    p.ElbowPitch -= 4.0f;
                    p.ArmEnergy *= 1.15f;
                }
            }
            return p;
        }

        // Restores any bones whose localRotation was not overwritten since our last LateUpdate,
        // preventing frame-to-frame accumulation on static/constant Idle bones (such as forearms/hands).
        void RestoreAppliedBones()
        {
            for (int i = 0; i < BoneCount; i++)
            {
                if (!trackedBones[i].HasApplied)
                    continue;
                Transform bone = trackedBones[i].Bone;
                if (bone != null && Quaternion.Angle(bone.localRotation, trackedBones[i].LastAppliedLocalRotation) < 0.5f)
                    bone.localRotation = trackedBones[i].BaseLocalRotation;
                trackedBones[i].HasApplied = false;
            }
        }

        // Rotates a bone additively around the character's anatomical world axes (Up, Right, Forward),
        // making the motion independent of Blender/FBX local bone roll conventions.
        void ApplyAdditiveWorldRotation(int boneIndex, float pitchDeg, float yawDeg, float rollDeg)
        {
            Transform bone = trackedBones[boneIndex].Bone;
            if (bone == null)
                return;

            if (trackedBones[boneIndex].HasApplied)
                bone.localRotation = trackedBones[boneIndex].BaseLocalRotation;
            else
                trackedBones[boneIndex].BaseLocalRotation = bone.localRotation;

            Quaternion delta =
                Quaternion.AngleAxis(yawDeg, transform.up) *
                Quaternion.AngleAxis(pitchDeg, transform.right) *
                Quaternion.AngleAxis(rollDeg, transform.forward);
            bone.rotation = delta * bone.rotation;

            trackedBones[boneIndex].LastAppliedLocalRotation = bone.localRotation;
            trackedBones[boneIndex].HasApplied = true;
        }

        static void AdvanceTimer(ref float timer, float duration, float dt)
        {
            if (timer < 0f)
                return;
            timer += dt;
            if (timer > duration)
                timer = -1f;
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

        void FindBodyBones()
        {
            Transform[] all = GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform tr = all[i];
                string n = tr.name;
                if (spine01 == null && n.Equals("spine_01", StringComparison.OrdinalIgnoreCase)) spine01 = tr;
                else if (spine02 == null && n.Equals("spine_02", StringComparison.OrdinalIgnoreCase)) spine02 = tr;
                else if (spine03 == null && (n.Equals("spine_03", StringComparison.OrdinalIgnoreCase) || n.Equals("chest", StringComparison.OrdinalIgnoreCase))) spine03 = tr;
                else if (neckBone == null && (n.Equals("neck_01", StringComparison.OrdinalIgnoreCase) || n.Equals("neck", StringComparison.OrdinalIgnoreCase))) neckBone = tr;
                else if (headBone == null && n.Equals("head", StringComparison.OrdinalIgnoreCase)) headBone = tr;
                else if (clavicleL == null && (n.Equals("clavicle_l", StringComparison.OrdinalIgnoreCase) || n.Equals("LeftShoulder", StringComparison.OrdinalIgnoreCase))) clavicleL = tr;
                else if (clavicleR == null && (n.Equals("clavicle_r", StringComparison.OrdinalIgnoreCase) || n.Equals("RightShoulder", StringComparison.OrdinalIgnoreCase))) clavicleR = tr;
                else if (upperArmL == null && (n.Equals("upperarm_l", StringComparison.OrdinalIgnoreCase) || n.Equals("LeftArm", StringComparison.OrdinalIgnoreCase))) upperArmL = tr;
                else if (upperArmR == null && (n.Equals("upperarm_r", StringComparison.OrdinalIgnoreCase) || n.Equals("RightArm", StringComparison.OrdinalIgnoreCase))) upperArmR = tr;
                else if (lowerArmL == null && (n.Equals("lowerarm_l", StringComparison.OrdinalIgnoreCase) || n.Equals("LeftForeArm", StringComparison.OrdinalIgnoreCase))) lowerArmL = tr;
                else if (lowerArmR == null && (n.Equals("lowerarm_r", StringComparison.OrdinalIgnoreCase) || n.Equals("RightForeArm", StringComparison.OrdinalIgnoreCase))) lowerArmR = tr;
                else if (handL == null && (n.Equals("hand_l", StringComparison.OrdinalIgnoreCase) || n.Equals("LeftHand", StringComparison.OrdinalIgnoreCase))) handL = tr;
                else if (handR == null && (n.Equals("hand_r", StringComparison.OrdinalIgnoreCase) || n.Equals("RightHand", StringComparison.OrdinalIgnoreCase))) handR = tr;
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

            trackedBones[IdxSpine01].Bone = spine01;
            trackedBones[IdxSpine02].Bone = spine02;
            trackedBones[IdxSpine03].Bone = spine03;
            trackedBones[IdxClavicleL].Bone = clavicleL;
            trackedBones[IdxClavicleR].Bone = clavicleR;
            trackedBones[IdxUpperArmL].Bone = upperArmL;
            trackedBones[IdxUpperArmR].Bone = upperArmR;
            trackedBones[IdxLowerArmL].Bone = lowerArmL;
            trackedBones[IdxLowerArmR].Bone = lowerArmR;
            trackedBones[IdxHandL].Bone = handL;
            trackedBones[IdxHandR].Bone = handR;
            trackedBones[IdxNeck].Bone = neckBone;
            trackedBones[IdxHead].Bone = headBone;
            for (int i = 0; i < BoneCount; i++)
                trackedBones[i].HasApplied = false;
        }

        // ---------- Conversation events (nods, action impulses + muted text-driven lip-sync) ----------

        void OnNpcReplyStarted()
        {
            textDriver.Reset();
            streamBuffer.Clear();
            streamInsideAction = false;
            streamPrefixPending = true;
            nodTimer = 0f;
        }

        void OnNpcToken(string token)
        {
            if (string.IsNullOrEmpty(token))
                return;

            if (speech != null && speech.IsEnabled && !speech.Muted)
                return;

            streamBuffer.Append(token);
            FlushStreamedSpokenWords(false);
        }

        void OnNpcReplyCompleted(string reply)
        {
            TriggerActionImpulses(reply);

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
