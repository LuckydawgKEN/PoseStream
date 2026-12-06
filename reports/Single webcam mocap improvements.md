# Fix geometry tonight, move to GPU later

PoseStream's biggest visible flaws are geometric, not computational. These are arms with wrong depth (the forearm in front of the face), no forearm twist, foot sliding, and hands that drop out at distance. Each of them can be fixed tonight in Python or C# at almost no runtime cost, without touching the inference stack. The best-evidenced changes are three. The first is a projection-consistent bone-length re-solve of MediaPipe's weak z axis; a closely related published method cut BlazePose 3D error by 10.2% and segment-angle error by 16.6%. The second is a full two-axis bone basis with a forearm twist split in Unity. The third is MediaPipe Holistic's own rotated, finger-centred hand crop. Running pose estimation on the GPU gives a significant improvement only if you change the model as well. The PyPI MediaPipe wheel has no working GPU delegate on Windows, so "the same model on the GPU" means re-implementing BlazePose in ONNX Runtime, and that mostly buys frame rate. The real step change comes from GPU-class models: RTMW (133 whole-body keypoints, hand AP 66.4), or the brand-new InstantHMR (metric 3D body, 0.98 ms per person measured on an RTX 4070). Both are future work, not tonight's demo. For the viva, report reference-free metrics you can actually measure, show a before/after A/B against your fallback build, and present everything else honestly as estimates.

## GPU helps only when it unlocks a better model

The direct route is closed. A GitHub feature request for "GPU support in PyPI package on Windows" is still open ([mediapipe issues](https://www.Github.com/google/mediapipe/issues)), users report `Delegate.GPU` not working ([mediapipe #5503](https://github.com/google-ai-edge/mediapipe/issues/5503)), and Google's own setup guide promises GPU only "where supported by the platform and model" ([Setup guide for Python](https://developers.google.cn/edge/mediapipe/solutions/setup_python)). The Unity-side MediaPipe plugin also states that GPU mode is not supported on Windows ([MediaPipeUnityPlugin](https://github.com/homuler/MediaPipeUnityPlugin)). No source found here shows a 2026 MediaPipe release that changed this, so treat it as unresolved but almost certainly still true.

The GPU's raw speed advantage is large. On the same model family, RTMPose-l at 384x288 takes **44.58 ms on an i7-11700 CPU against 7.68 ms on a GTX 1660 Ti with TensorRT FP16**, about 5.8x faster ([mmpose RTMPose](https://github.com/open-mmlab/mmpose/tree/main/projects/rtmpose)). Google measured BlazePose heavy at **97 fps on a GTX 1070 desktop** in 2021 ([TF blog](https://blog.tensorflow.org/2021/08/3d-pose-detection-with-mediapipe-blazepose-ghum-tfjs.html)). An RTX 4070 Laptop is far stronger than either card. But PoseStream runs at about 24 fps with pose_landmarker_full, and moving that same model to the GPU raises fps without changing what the avatar does wrong. MediaPipe's world-landmark z remains the weak axis whatever hardware runs it. Its developers report **MPJPE of 121 mm on hard in-the-wild poses** ([arXiv 2206.11678](https://arxiv.org/abs/2206.11678v1)), and an independent lab measured about **122 mm for BlazePose's direct 3D output** ([THESAI paper](https://thesai.org/Downloads/Volume17No10/Paper_65-Accuracy_and_Reliability_of_Monocular_3D_Pose.pdf)). Errors that large are exactly the 10-30 cm limb-end depth mistakes behind the forearm-through-face bug. You cannot filter or accelerate that error away.

What the GPU does unlock is a different class of model, in three tiers:

- **Frame rate only, with identical semantics.** Run BlazePose heavy as ONNX. Unity publishes a tf2onnx conversion (`pose_landmarks_detector_heavy.onnx`, 55.2 MB) ([Unity HF models](https://huggingface.co/unity/inference-engine-blaze-pose/tree/main/models)). The cost is that you must re-implement the detector, the anchor decoding and the ROI tracking yourself.
- **Better 2D and hands from one network.** Run RTMW through rtmlib. The code is Apache-2.0, it needs only numpy, OpenCV and onnxruntime, and has no mmcv ([rtmlib](https://github.com/Tau-J/rtmlib)). RTMW-x at 384x288 reaches **70.2 whole-body AP and 66.4 hand AP** on COCO-WholeBody ([RTMW arXiv](https://arxiv.org/abs/2407.08634)).
- **Genuinely better 3D.** InstantHMR (arXiv, 6 Nov 2026) regresses a Momentum Human Rig body with 70 keypoints in metres in the camera frame. It scores **PA-MPJPE 40.0 mm on 3DPW** and runs at **0.98 ms per person (medium) on an RTX 4070 with TensorRT** ([InstantHMR arXiv](https://arxiv.org/abs/2611.09195)). Its detector costs about 27 ms, but the API accepts your own boxes, and it supports Windows only on Python 3.10-3.12 ([InstantHMR repo](https://github.com/Naturalpad-studio/InstantHMR)).

On Python 3.14 the runtime is available: `onnxruntime-gpu==1.24.4` ships a Windows cp314 wheel ([PyPI](https://pypi.org/project/onnxruntime-gpu/1.24.4/)). It conflicts with the CPU `onnxruntime` package, so uninstall that first.

**The verdict.** Yes, the GPU is the path to a significant improvement, but through model choice, and none of these paths has been benchmarked end-to-end on an RTX 4070 Laptop. If you try anything GPU-related tonight, make it the rtmlib RTMW experiment in a throwaway branch. Do not let it displace the geometric fixes below, which target the faults the audience will actually see. Also profile first. If the 24 fps ceiling comes from the camera, capture or threading rather than inference, then the GPU will not move it at all. This report did not establish where your bottleneck is.

## Seven fixes that fit in tonight's hours

The ranking below orders tonight's changes by visible gain per hour of risk. Each one is cheap at runtime (well under 1 ms of CPU) and independent of the others, so you can land them one at a time and fall back if one misbehaves.

| Rank | Change | Where | Expected gain | Effort | Windows | Licence |
|---|---|---|---|---|---|---|
| 0 | Capture hygiene: 1080p or higher, bright even light, fast shutter, short sleeves, chest-height camera | Setup | Higher hand detection, less blur | Minutes | Yes | n/a |
| 1 | Two-axis bone basis (LookRotation) plus forearm twist split | Unity C# | Fixes candy-wrapper and arm roll; largest fidelity gain | 1-3 h | Yes | Own code |
| 2 | Bone-length calibration plus projection-consistent z re-solve with sign hysteresis; joint-limit and torso-collision sign choice | Python | Fixes forearm-in-front-of-face and limb flips; ~10% less 3D error in a similar published method | 2-3 h | Yes | Algorithm from papers |
| 3 | Holistic-style rotated, middle-finger-centred hand crop; thresholds ~0.3; bicubic resample | Python | Higher hand recall at distance | 1-2 h | Yes | MediaPipe (Apache-2.0, assumed) |
| 4 | Outlier and visibility gating; per-axis One Euro with heavier z; frame-rate-independent rotation smoothing in LateUpdate | Python + C# | Removes single-frame pops and residual jitter | 1-2 h | Yes | Own code |
| 5 | Foot-contact state machine, analytic two-bone IK foot lock, smoothed hip height | Unity C# | Removes foot sliding and bobbing | 2-4 h | Yes | Own code |
| 6 | Hand dropout: hold, then decay to a relaxed pose | Unity or Python | Hides 45-70% hand dropout gracefully | 1-2 h | Yes | Own code |
| 7 | Spine distribution (Spine/Chest/UpperChest) plus clavicle lift | Unity C# | Torso bends naturally rather than hinging | ~1 h | Yes | Own code |

**Capture hygiene costs nothing and multiplies everything else.** DeepMotion's own hand-tracking guidance asks for at least 1920x1080, neutral even lighting, hand-to-background contrast, uncovered wrists, and no hand-on-face or hand-to-hand contact ([DeepMotion guide](https://deepmotion.com/article/hand-tracking-video-capture-guidelines)). Fast hand movement breaks tracking far more readily than fast finger movement ([VTube Studio wiki](https://github.com/DenchiSoft/VTubeStudio/wiki/Hand-Tracking)), so lock the exposure short and add light. The exposure numbers and chest-height placement are engineering judgement, not sourced values. Choreograph the demo around these limits: slower arm moves, hands away from the face, and full-body framing as close as the lens allows.

**The bone basis fix is the single highest-value Unity change.** A `FromToRotation` carries no roll information, which is why the forearm cannot twist and the upper arm faces the wrong way. Replace it with one full basis per bone:

- **Upper arm:** the bone direction is the primary axis. Use the elbow-plane normal, `Cross(elbow−shoulder, wrist−elbow)`, as the secondary axis.
- **Hand:** use the palm normal, `Cross(indexMCP−wrist, pinkyMCP−wrist)`, flipped for one side. You already compute palm-relative fingers, so this vector exists.
- **Applying it:** compose `LookRotation(fwd, up) * Inverse(restBasis) * restWorldRot`, with the rest basis calibrated once from the avatar's bind pose.
- **Twist split:** decompose the hand's rotation about the forearm axis (swing-twist) and put about 60% of the twist on LowerArm and 40% on Hand. Clamp it to about ±90°.

This mirrors Unity's own Humanoid default, where `lowerArmTwist` (0-1, default 0.5) distributes lower-arm roll between elbow and wrist ([Unity docs](https://docs.unity3d.com/kr//ScriptReference/HumanDescription-lowerArmTwist.html)). Mixamo rigs have no twist bones, so the split must be done in rotation math, not with Animation Rigging's TwistCorrection, which needs dedicated twist nodes ([TwistCorrection docs](https://docs.unity3d.com/Packages/com.unity.animation.rigging@1.3/manual/constraints/TwistCorrection.html)). For comparison, Kalidokit (MIT) solves arms with heuristic Euler angles and clamps such as LowerArm.z ∈ [−2.14, 0] ([calcArms.ts](https://raw.githubusercontent.com/yeemachine/kalidokit/main/src/PoseSolver/calcArms.ts)). The basis approach is more principled. When the arm is nearly straight the elbow normal vanishes, so reuse the previous frame's up vector there.

**The depth re-solve attacks the root cause of the forearm-in-front-of-face bug.** Taylor (2000) showed that, under scaled orthographic projection with known segment lengths, an articulated pose from one image is determined up to a scale plus a front/back flag per segment. Against mocap his method reached **mean and median joint-angle errors of 5.27° and 3.81°** ([Taylor project page](https://seas.upenn.edu/~cjtaylor/RESEARCH/projects/Johansson/Johansson.html)). A 2025 post-processor for BlazePose applies the same idea in real time: it fuses BlazePose's 2D and 3D outputs, penalises bone-length deviation and refines lengths with an adaptive Kalman filter. On Physio2.2M it reports **10.2% lower MPJPE and 16.6% lower segment-angle error** ([arXiv 2512.06783](https://arxiv.org/abs/2512.06783)). No code is published, so you would implement a simplified version:

1. **Calibrate.** Take median bone lengths over a few seconds of high-visibility frames.
2. **Estimate scale.** Derive a heavily smoothed pixels-per-metre scale from the torso.
3. **Re-solve depth.** For each limb bone, from the root outward, compute the depth magnitude as `|Δz| = sqrt(L² − Δx² − Δy²)`.
4. **Choose the sign.** Take MediaPipe's sign only when it is decisive. Otherwise keep last frame's sign (hysteresis), and flip the sign if it would hyperextend the elbow or knee or push the hand inside your existing torso collider or a head sphere.

When the real forearm lies beside the head, it is nearly parallel to the image plane, so the solved `|Δz|` is small and the arm is pulled back out of the face. The recipe and its thresholds are inference from standard weak-perspective geometry, so tune them on a recorded clip.

**The hand crop should copy MediaPipe Holistic exactly.** Holistic builds its pose-to-hand ROI as follows ([calculator source](https://raw.githubusercontent.com/google-ai-edge/mediapipe/master/mediapipe/modules/holistic_landmark/calculators/hand_detections_from_pose_to_rects_calculator.cc); [recrop graph](https://raw.githubusercontent.com/google-ai-edge/mediapipe/master/mediapipe/modules/holistic_landmark/hand_landmarks_from_pose_to_recrop_roi.pbtxt)):

- **Centre:** the estimated middle-finger base, `(2·index + pinky)/3`, not the wrist.
- **Size:** side = 2 × |middle − wrist|, then scaled ×2.7 with `shift_y −0.1`.
- **Rotation:** the crop is rotated so the wrist-to-finger vector points up.

Google reports that pose-derived ROIs without refinement raise hand error from 9.7% to 11.8% of hand size, so alignment matters ([Google Research blog](https://research.google/blog/mediapipe-holistic-simultaneous-face-hand-and-pose-prediction-on-device/)). Your current crop is wrist-centred, unrotated and 1.25 × forearm length, which probably leaves the hand small and tilted for a palm detector that expects upright hands. Use one `warpAffine` straight from the full-resolution frame with bicubic interpolation. Then lower `min_hand_detection_confidence` and `min_hand_presence_confidence` from their 0.5 defaults ([Hand Landmarker guide](https://developers.google.com/edge/mediapipe/solutions/vision/hand_landmarker)) to about 0.3, since the pose wrist already gates false positives. Map the landmarks back through the inverse affine. No public A/B quantifies the recall gain at 30-60 px hands, so measure it on a recording.

**Smoothing and gating come next.** The One Euro authors' procedure is to start with beta = 0 and min cutoff near 1 Hz, lower the cutoff to kill slow jitter, and then raise beta to cut lag ([1€ filter](https://cristal.univ-lille.fr/~casiez/1euro)). Apply it per axis and give z a lower cutoff than x and y, because z is the noisy axis. Before filtering, reject any joint that jumps more than about 0.3 m in one frame, and freeze bones whose visibility is below 0.5. These thresholds are inference. In Unity, the current slerp with a fixed t runs inside Update(), so its smoothing strength depends on frame rate. Replace it with Daniel Holden's exact critically damped quaternion spring, driven by a half-life and real deltaTime ([The Orange Duck](https://theorangeduck.com/page/spring-roll-call)), and do all bone writes in LateUpdate. A minimal fix is `t = 1 − exp(−dt/τ)`.

**Foot locking is what separates "toy" from "research" output.** WHAM labels contact from heel and toe velocity alone (below 1 cm/frame) and corrects root velocity during contact, reaching **4.4 mm foot sliding on EMDB against 20.7 mm for GLAMR** ([WHAM](https://arxiv.org/html/2312.07531)). GVHMR pins stationary joints and runs an IK pass to reach **3.5 mm** ([GVHMR](https://arxiv.org/html/2409.06662)). Your flat-planted-feet logic already does part of this. Extend it in three steps:

- **Detect contact** when the foot is slow and near the floor, with hysteresis.
- **Lock the foot** at its touchdown position and solve the leg with a 40-line analytic two-bone IK, using the detected knee as the pole.
- **Correct the root** by moving the hips, not the foot, and smooth the hip-height drop with a spring so it does not pop when the lowest foot switches.

Hand-written IK avoids Animation Rigging's update-order pitfalls with script-written bones; that package needs an Animator plus a RigBuilder ([Rigging workflow](https://docs.unity3d.com/Packages/com.unity.animation.rigging@1.3/manual/RiggingWorkflow.html)).

**Hand dropout and the spine are polish.** For dropouts, hold the last finger pose for about 0.3-0.5 s, then blend over about 0.5 s to a relaxed curl. Frozen claws read worse than a neutral hand. No published study benchmarks this, so it is a design choice. For the spine, split one torso rotation across Spine/Chest/UpperChest at roughly 0.4/0.35/0.25, and lift the clavicle by about 30% of any arm elevation beyond 90°. These weights are heuristics, not sourced values.

**One optional, riskier experiment fits only in a fallback branch.** Install `onnxruntime-gpu==1.24.4`, then run rtmlib's `Wholebody` (RTMW-l) on CUDA and compare its hand coverage against MediaPipe on the same clip. Expect setup friction: CUDA/cuDNN DLLs, the rtmlib weight download, and mapping 133 keypoints onto your schema. RTMW's weights are trained on COCO-WholeBody, so the rtmlib README flags separate licence review for commercial use ([rtmlib](https://github.com/Tau-J/rtmlib)). For a college demo this is fine. Do not demo it unless it is clearly better.

## Future work: where the step changes live

The future-work list splits into GPU model upgrades, hands, offline quality and ecosystem.

| Rank | Change | Expected gain | Effort | Windows | Licence caveat |
|---|---|---|---|---|---|
| 1 | InstantHMR medium-commercial body in a Python 3.12 side-process, fed your own boxes; keep MediaPipe hands | Metric, body-model-consistent 3D; sub-5 ms model cost | 2-4 days | Yes (3.10-3.12) | Code Apache-2.0; weights SAM License; only `medium-commercial` is commercially trained |
| 2 | Bypass the palm detector: run the standalone hand landmark model on the aligned ROI (TFLite CPU or ONNX CUDA), self-tracking with pose fallback | Likely the largest hand detection gain | 3-5 h | Yes | MediaPipe (Apache-2.0, assumed) |
| 3 | RTMW-l/x on CUDA via rtmlib, as primary body or as fallback hand locator | 133 keypoints, hand AP 66.4 | 0.5-1 day | Yes | COCO-WholeBody-trained weights need review for commercial use |
| 4 | BlazePose heavy ONNX on CUDA | Better accuracy and fps, unchanged Unity side | 1-2 days | Yes | Apache-2.0 (Unity conversion) |
| 5 | Offline "HQ take" path: GVHMR re-solve and zero-phase Butterworth on BVH exports | Lag-free exports, foot cleanup, world root | 1-3 days | Yes | SMPL model files are non-commercial |
| 6 | VMC protocol output; HumanPoseHandler muscle-space limits | Drives VSeeFace and Warudo; free joint limits | 2-3 h each | Yes | VMC spec MIT |
| 7 | WiLoR / Fast-HaMeR fingers on own crops | Plausible fingers under blur | 1-2 days | Unofficial | Non-commercial (WiLoR CC-BY-NC-ND, MANO) |
| 8 | Causal learned lifter (PriorFormer, Pose Magic); SmoothNet | Learned depth; strong de-jitter | Unknown | Unknown | PriorFormer has no code; SmoothNet README says non-commercial |
| 9 | Physics layer (active ragdoll or PhysCap-style) | Plausible contacts, no penetration | Days to weeks | Yes | PhysCap code not released |

**InstantHMR is the highest-upside upgrade, but also the youngest.** It is the only candidate that combines measured RTX 4070 speed, metric camera-frame 3D, a commercially usable weight variant, and an existing webcam demo with One Euro filtering ([InstantHMR repo](https://github.com/Naturalpad-studio/InstantHMR)). Its body model (MHR) avoids the non-commercial SMPL licence that encumbers HMR2.0, WHAM, TRAM and SMPLer-X. Note that the SMPL licensing point comes from general knowledge and was not re-sourced here. The risks are real. The code is weeks old with no independent reproductions. It needs a separate Python 3.12 environment talking to PoseStream over a socket. And whether its 70 keypoints carry hands good enough to replace MediaPipe's is unverified. The natural hybrid is InstantHMR for the body and your existing hand_landmarker for the fingers.

**Bypassing the palm detector is the best hand upgrade per hour.** The landmark model is a separate 256x256-input network that returns a presence score and 21x3 landmarks ([mediapipe-hand-coreml](https://huggingface.co/hugging-mac/mediapipe-hand-coreml)), and a standalone copy is distributed by Qualcomm AI Hub ([HF](https://huggingface.co/qualcomm/MediaPipe-Hand-Detection)). Feeding it the Holistic-aligned crop directly removes the stage that fails most often on small hands. You would then track the next ROI from its own landmarks (scale 2.0, `shift_y −0.1`) ([landmarks_to_roi](https://raw.githubusercontent.com/google-ai-edge/mediapipe/master/mediapipe/modules/hand_landmark/hand_landmark_landmarks_to_roi.pbtxt)). Expectations should stay modest. Commercial vendors do not promise fingers from one camera at body distance either: Rokoko Vision 3.0 launched without finger tracking and recommends its gloves ([Rokoko support](https://support.rokoko.com/hc/en-us/articles/48823622640785-Best-Practices-for-Video-Capture-Rokoko-Vision-3-0)). RTMW and WiLoR offer stronger learned priors. But a top-down 384x288 whole-body crop leaves a hand only tens of pixels, and WiLoR's own paper admits failures on small hands ([WiLoR](https://arxiv.org/html/2409.12259)).

**Offline export is where research-grade quality is affordable.** GVHMR spends 46 s preprocessing a 45 s clip on an RTX 4090, while its network takes 0.28 s, and it has a static-camera flag for fixed webcams ([GVHMR](https://arxiv.org/html/2409.06662); [repo](https://github.com/zju3dv/GVHMR)). That makes a "re-solve this take" button practical even on a laptop. A zero-phase Butterworth pass at 6-10 Hz on recorded takes is simpler still. It is standard in FreeMoCap- and Pose2Sim-style pipelines ([Pose2Sim](https://pypi.org/project/pose2sim/)), and the BlazePose post-processor uses 10 Hz ([arXiv 2512.06783](https://arxiv.org/html/2512.06783v1)). This mirrors how commercial tools such as Move One and DeepMotion process in the cloud and offline ([Move One](https://move.ai/move-one); [DeepMotion](https://deepmotion.com/animate-3d)).

## Benchmark what you can measure, label what you cannot

A credible viva comes from honest, reference-free measurements, not borrowed accuracy numbers. Your fallback build is your experimental control. Record two or three fixed clips once:

- a static T-pose hold,
- arm reaches toward the camera and beside the head,
- walking on the spot,
- slow hand gestures at your demo distance.

Replay the same video files through the old and new pipelines, so that differences come from code, not performance variance.

Report five quantities, each defined the way the literature defines it:

- **Throughput.** Mean and p95 fps per stage (capture, pose, hands, filter, UDP, render). This also answers the GPU question with your own data.
- **Jitter.** Mean acceleration magnitude of joints during the static hold, converted from mm/frame² to m/s² using actual fps, following WHAM's Accel convention ([WHAM](https://arxiv.org/html/2312.07531)).
- **Bone-length coefficient of variation** for each limb over a take. It should drop sharply after the re-solve.
- **Foot sliding.** Foot velocity during contact frames, in mm (WHAM's FS definition), before and after foot lock.
- **Hand detection rate.** Percentage of frames with an accepted hand per side, old crop against new crop.

Measure end-to-end latency glass-to-glass. Film yourself and the screen with a high-frame-rate phone and count frames between a sharp movement and the avatar's response. No standard published benchmark exists for this, so describe your method.

Be explicit about what these numbers are not. They measure stability and plausibility, not accuracy against ground truth. For accuracy context, quote the literature with caveats. BlazePose GHUM reports 3D mean absolute errors of 36/39/45 mm (heavy/full/lite) on Google's internal set, which is not comparable to academic MPJPE ([BlazePose GHUM](https://arxiv.org/pdf/2206.11678.pdf)). Independent measurement of raw BlazePose 3D gives about 122 mm ([THESAI](https://thesai.org/Downloads/Volume17No10/Paper_65-Accuracy_and_Reliability_of_Monocular_3D_Pose.pdf)). State-of-the-art offline methods reach PA-MPJPE about 36 mm on 3DPW (WHAM 35.9, GVHMR 36.2) ([WHAM](https://arxiv.org/html/2312.07531); [GVHMR](https://arxiv.org/html/2409.06662)). If you have time after the presentation, run GVHMR offline on your clips and report PoseStream's agreement with it, framed as "agreement with a state-of-the-art offline reference", never as accuracy. The same study warns that MPJPE alone hides large movement-specific errors, which is a good reason to report the reach-beside-head clip separately.

## Conclusion

The central insight is that PoseStream's limits are set by monocular geometry, not by compute. A 4070 running the same 33-point model faster would reproduce the same 10-30 cm depth errors at a higher frame rate. Constraining the skeleton to fixed bone lengths, consistency with the image, and anatomical limits fixes what the audience sees. Tonight's work is a set of geometric constraints, not a hardware migration. That is also a stronger viva story: you can explain each fix from first principles (Taylor's one-parameter ambiguity, swing-twist decomposition, contact-gated IK) and show its effect with your own measured A/B.

The GPU becomes decisive the moment you change the representation. RTMW gives you 133 keypoints from one network, and InstantHMR gives a metric, body-model-consistent 3D skeleton, both in single-digit milliseconds. The licence map matters more than usual here. MHR and Apache-licensed code keep commercial options open, while anything built on SMPL, MANO, WiLoR or COCO-WholeBody weights is safe for coursework but would need relicensing before PoseStream became a product.
