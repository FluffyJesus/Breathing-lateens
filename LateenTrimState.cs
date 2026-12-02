using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace BetterLateens
{
    [DefaultExecutionOrder(-50)]
    public class LateenTrimState : MonoBehaviour
    {
        private class SheetAttachmentEntry
        {
            public Transform Transform;
            public Vector3 BaseLocalPos;
            public Vector3 LastAppliedLocalOffset;
            public Vector3 LastWrittenLocalPos;
            public bool HasWritten;
        }

        public Sail sail;

        /// <summary>
        /// 0.0 = yard peak lowered (horizontal for downwind), 0.5 = vanilla neutral, 1.0 = yard peak raised (steep upwind).
        /// Controlled by the reefing winch in Alt Mode.
        /// </summary>
        [Range(0f, 1f)]
        public float yardPitch = 0.5f;

        /// <summary>
        /// Continuous sheet length / ease (no artificial 50% split!):
        /// 0.0 = sheeted in tight to block, 1.0 = fully eased out.
        /// Controlled by the angle winch in Alt Mode.
        /// </summary>
        [Range(0f, 1f)]
        public float sheetEase = 0.15f;

        /// <summary>
        /// Optional extra reef payout (0..1) past 85% on normal reef winch (disabled when ReefExtraDropDistance == 0).
        /// </summary>
        [Range(0f, 1f)]
        public float reefExtraSlack = 0f;

        /// <summary>
        /// Which side of the mast the yard sits on: +1 = vanilla side, -1 = dipped to opposite side.
        /// </summary>
        public int dipSide = 1;

        // Live solved aerodynamic outputs (read by SailPhysicsPatches, WindCloth, LookUI, TuningWindow)
        public float EffectiveAlphaDeg { get; private set; }
        public float AerodynamicPressure { get; private set; }
        public float AerodynamicPolar { get; private set; }
        public float LiftCoeff { get; private set; }
        public float DragCoeff { get; private set; }
        public float AeroForceMag { get; private set; }
        public float StallIntensity { get; private set; }
        public float SheetTension { get; private set; }
        public float LuffIntensity { get; private set; }
        public float CamberAmount { get; private set; }
        public float SheetSlackAmount { get; private set; }
        public float CurrentSwingDeg { get; private set; }
        public float SheetStopDeg { get; private set; }
        public float CurrentDroopFactor => _currentDroopFactor;
        public float UnloadDebug { get; private set; }
        public float YardHorizDebug { get; private set; }
        public float PlaneAlignDebug { get; private set; }
        public float TackQuality { get; private set; } = 1f; // 0 = Bad Tack (against mast), 1 = Good Tack (leeward of mast)
        public bool IsDipping { get; private set; }
        public Vector3 HorizontalForceDir { get; private set; }
        public Vector3 SailNormalWorld { get; private set; } = Vector3.forward;
        public Vector3 RealSwungNormal { get; private set; } = Vector3.forward;
        public float HorizontalForceScale { get; private set; } = 1f;
        public bool HasValidAerodynamics { get; private set; }

        public Vector3 BaseWindCenterInSailSpace { get; private set; }
        internal RopeEffect SheetRopeEffect { get; private set; }

        private Transform _visualRoot;
        private Vector3 _baseVisualLocalPosition;
        private Quaternion _baseVisualLocalRotation;
        private Vector3 _baseWindCenterLocalPos;
        private Quaternion _baseWindCenterInSailRot;
        private bool _windCenterIsChildOfVisual;

        // Yard dipping state
        private float _unscaledYardLatOffset;
        private float _currentDipT; // 0.0 = dipSide +1 (vanilla), 1.0 = dipSide -1 (opposite side)
        private float _dipAnimStartT;
        private float _dipAnimTargetT;
        private float _dipAnimProgress;
        private float _dipTargetParallelDeltaDeg;
        private CapsuleCollider[] _savedMastColliders;
        private bool _mastCollidersDisabled;

        // Rigid Armature swing around the exact 3D wooden yard axis + static 3rd luff bone welded to curved yard
        private Transform _armature;
        private Vector3 _baseArmatureLocalPos;
        private Quaternion _baseArmatureLocalRot;
        private Transform _staticLuffBone;
        private Mesh _staticLuffMesh;
        private Transform _yardTopRef;
        private Transform _yardCenterRef;
        private float _luffPhaseOffset;
        private float _smoothedRopeSlack;

        // Clew bone (only used if optional ReefExtraDropDistance > 0) & sheet attachments
        private Transform _yardBone;
        private Transform _clewBone;
        private Vector3 _lastAppliedClewLocalOffset;
        private Vector3 _lastWrittenClewLocalPos;
        private Quaternion _lastAppliedClewLocalRotOffset = Quaternion.identity;
        private Quaternion _lastWrittenClewLocalRot = Quaternion.identity;
        private bool _hasWrittenClew;
        private readonly List<SheetAttachmentEntry> _sheetAttachments = new List<SheetAttachmentEntry>();
        private Transform _sheetOriginRef;
        private RopeControllerSailAngle _angleCtrl;
        private HingeJoint _hingeJoint;
        private LateenClewShaper _clewShaper;
        private LateenYardCollarSplitter _yardCollarSplitter;
        private LateenShroudShifter _shroudShifter;
        private Coroutine _clothRefreshCoroutine;
        private Vector3 _clewVisPos;
        private Vector3 _clewVisVel;
        private bool _hasClewVisState;
        private float _currentDroopFactor;
        private float _smoothedYardFlexDeg;
        private float _smoothedAeroSupport;
        private float _smoothedLuff;
        private float _lastClewCantilever;
        private float _clewBoneWeight = 1f;
        private bool _hasExactYardExtremes;
        private Vector3 _peakInVis;
        private Vector3 _tackInVis;
        private bool _hasMastPitchLimits;
        private bool _hasShipyardTiltLimits;
        private float _absMaxPitchUpDeg = 22f;
        private float _absMaxPitchDownDeg = 50f;
        private float _shipyardMinWrapDeg = 300f;
        private float _shipyardMaxPosDeg = 45f;

        public float ClewAftOffset => _clewShaper != null ? _clewShaper.ClewAft : 0f;
        public float ClewUpOffset => _clewShaper != null ? _clewShaper.ClewUp : 0f;
        public float ClewMinAft { get { _clewShaper?.EnsurePreparedForUI(); return _clewShaper != null ? _clewShaper.MinClewAft : -2f; } }
        public float ClewMaxAft { get { _clewShaper?.EnsurePreparedForUI(); return _clewShaper != null ? _clewShaper.MaxClewAft : 4f; } }
        public float ClewMinUp  { get { _clewShaper?.EnsurePreparedForUI(); return _clewShaper != null ? _clewShaper.MinClewUp  : -2.5f; } }
        public float ClewMaxUp  { get { _clewShaper?.EnsurePreparedForUI(); return _clewShaper != null ? _clewShaper.MaxClewUp  : 2.5f; } }
        public float ClewStep   { get { _clewShaper?.EnsurePreparedForUI(); return _clewShaper != null ? _clewShaper.StepSize   : 0.2f; } }

        private bool _initialized;

        public void Initialize(Sail targetSail)
        {
            if (_initialized) return;

            sail = targetSail;
            if (sail == null) return;

            _hingeJoint = sail.GetComponent<HingeJoint>();
            _luffPhaseOffset = UnityEngine.Random.Range(0f, 100f);

            if (sail.cloth != null)
            {
                Transform candidate = sail.cloth.transform.parent;
                _visualRoot = (candidate != null && candidate != sail.transform) ? candidate : sail.cloth.transform;

                _baseVisualLocalPosition = _visualRoot.localPosition;
                _baseVisualLocalRotation = _visualRoot.localRotation;

                SkinnedMeshRenderer smr = sail.cloth.GetComponent<SkinnedMeshRenderer>();
                if (smr != null && smr.bones != null && smr.bones.Length >= 2)
                {
                    _yardBone = smr.bones[0];
                    _clewBone = smr.bones[1];
                    if (_yardBone != null && _yardBone.parent != null && _yardBone.parent != sail.transform && _yardBone.parent != _visualRoot)
                    {
                        _armature = _yardBone.parent;
                        _baseArmatureLocalPos = _armature.localPosition;
                        _baseArmatureLocalRot = _armature.localRotation;
                    }
                }

                // furledSail sits dead-center on the wooden yard in all Sailwind lateen prefabs
                ReefEffectAnimUniversal reefAnim = sail.GetComponent<ReefEffectAnimUniversal>();
                if (reefAnim != null && reefAnim.furledSail != null)
                {
                    _yardCenterRef = reefAnim.furledSail.transform;
                }

                if (_visualRoot != null)
                {
                    foreach (Transform t in _visualRoot.GetComponentsInChildren<Transform>(true))
                    {
                        string lower = t.name.ToLowerInvariant();
                        if (_yardTopRef == null && lower.Contains("rope_att") && (lower.Contains("top") || lower.Contains("static")))
                        {
                            _yardTopRef = t;
                        }
                        if (_yardCenterRef == null && lower.Contains("furled"))
                        {
                            _yardCenterRef = t;
                        }
                    }
                }
            }

            if (sail.windcenter != null)
            {
                _baseWindCenterLocalPos = sail.windcenter.localPosition;
                _windCenterIsChildOfVisual = _visualRoot != null && sail.windcenter.IsChildOf(_visualRoot);
                BaseWindCenterInSailSpace = sail.transform.InverseTransformPoint(sail.windcenter.position);
                _baseWindCenterInSailRot = Quaternion.Inverse(sail.transform.rotation) * sail.windcenter.rotation;
            }

            // Measure unscaled lateral offset of the wooden yard from mast axis (Sail local Y) for clean dipping
            if (_yardCenterRef != null && _visualRoot != null)
            {
                float curLatY = sail.transform.InverseTransformPoint(_yardCenterRef.position).y;
                float scaleZ = Mathf.Max(Mathf.Abs(_visualRoot.localScale.z), 0.1f);
                _unscaledYardLatOffset = Mathf.Abs(curLatY) > 0.05f ? (curLatY / scaleZ) : 0.30f;
            }
            else
            {
                _unscaledYardLatOffset = 0.30f;
            }
            _currentDipT = dipSide >= 0 ? 0f : 1f;

            CacheSheetAttachments();
            Transform primaryClewAtt = _sheetAttachments.Count > 0 ? _sheetAttachments[0].Transform : _clewBone;
            _clewBoneWeight = MeasureClewBoneWeight(primaryClewAtt);
            MeasureExactYardExtremes();
            MeasureMastPitchLimits();
            SetupStaticLuffBone();
            _yardCollarSplitter = new LateenYardCollarSplitter(sail, _visualRoot);
            _yardCollarSplitter.SyncTransform(_baseVisualLocalPosition, _baseVisualLocalRotation, ComputeCollarCounterTiltRotation());
            _clewShaper = new LateenClewShaper(sail, this, _visualRoot, _yardCenterRef, _yardTopRef, primaryClewAtt);
            _shroudShifter = new LateenShroudShifter(sail, this);
            LateenTackVang tackVang = sail.GetComponent<LateenTackVang>() ?? sail.gameObject.AddComponent<LateenTackVang>();
            tackVang.Initialize(this);
            _initialized = true;

            if (Plugin.DebugLogHierarchy.Value)
            {
                LogHierarchy();
            }
        }

        private void OnDestroy()
        {
            _clewShaper?.Dispose();
            _yardCollarSplitter?.Dispose();
            _shroudShifter?.Dispose();
            if (_staticLuffMesh != null)
            {
                Destroy(_staticLuffMesh);
                _staticLuffMesh = null;
            }
            if (_staticLuffBone != null)
            {
                Destroy(_staticLuffBone.gameObject);
                _staticLuffBone = null;
            }
        }

        /// <summary>
        /// Decouples ONLY the curved yard-luff vertices (w1 <= 0.02f) onto a 3rd static bone ('BL_StaticLuffBone')
        /// parented directly to _visualRoot (NOT _armature). That way _armature can swing freely by swingRot
        /// (keeping the cloth clew 100% glued to the sheet rope) while the curved luff edge stays welded 0.000m
        /// to the curved wooden yard with zero mid-yard gap!
        /// </summary>
        private void SetupStaticLuffBone()
        {
            if (sail == null || sail.cloth == null || _visualRoot == null || _yardBone == null || _clewBone == null) return;
            SkinnedMeshRenderer smr = sail.cloth.GetComponent<SkinnedMeshRenderer>();
            if (smr == null || smr.sharedMesh == null || !smr.sharedMesh.isReadable) return;
            if (smr.bones == null || smr.bones.Length != 2) return;

            Mesh src = smr.sharedMesh;
            BoneWeight[] origWeights = src.boneWeights;
            Matrix4x4[] origBindposes = src.bindposes;
            Vector3[] verts = src.vertices;
            if (origWeights == null || origBindposes == null || verts == null
                || origWeights.Length != verts.Length || origBindposes.Length != 2)
            {
                return;
            }

            ClothSkinningCoefficient[] savedCoeffs = LateenClewShaper.CopyCoefficients(sail.cloth.coefficients);
            Vector3[] cVerts = sail.cloth.vertices;
            if (savedCoeffs == null || cVerts == null || savedCoeffs.Length != cVerts.Length) return;

            // 1) Build the TRUE curved spar polyline directly from vanilla zero-pinned yard vertices (maxDistance <= 0.01f),
            // strictly excluding the clew pin! This guarantees we NEVER freeze interior cloth rows that also happen to have w1 <= 0.02f!
            Transform clothSpaceTf = smr.rootBone != null ? smr.rootBone : sail.cloth.transform;
            Vector3 clewRefWorld = (_sheetAttachments.Count > 0 && _sheetAttachments[0].Transform != null)
                ? _sheetAttachments[0].Transform.position
                : _clewBone.position;
            Vector3 yardRefMid = _yardCenterRef != null ? _yardCenterRef.position : _yardBone.position;
            Vector3 yardAxisWorld = (_yardTopRef != null && (_yardTopRef.position - yardRefMid).sqrMagnitude > 1e-4f)
                ? (_yardTopRef.position - yardRefMid).normalized
                : Vector3.up;

            var pinList = new List<KeyValuePair<float, Vector3>>();
            for (int p = 0; p < cVerts.Length; p++)
            {
                if (savedCoeffs[p].maxDistance > 0.01f) continue;
                Vector3 pw = clothSpaceTf.TransformPoint(cVerts[p]);
                if ((pw - clewRefWorld).sqrMagnitude < 0.35f * 0.35f) continue;
                float along = Vector3.Dot(pw - yardRefMid, yardAxisWorld);
                pinList.Add(new KeyValuePair<float, Vector3>(along, pw));
            }
            if (pinList.Count < 2) return;
            pinList.Sort((a, b) => a.Key.CompareTo(b.Key));
            Vector3[] yardPinChain = new Vector3[pinList.Count];
            for (int i = 0; i < pinList.Count; i++) yardPinChain[i] = pinList[i].Value;

            GameObject luffBoneObj = new GameObject("BL_StaticLuffBone");
            luffBoneObj.transform.SetParent(_visualRoot, false);
            luffBoneObj.transform.position = _yardBone.position;
            luffBoneObj.transform.rotation = _yardBone.rotation;
            luffBoneObj.transform.localScale = Vector3.one;
            _staticLuffBone = luffBoneObj.transform;

            // Exact bindpose so at neutral pose (luffBone * bindpose[2]) == (_yardBone * origBindposes[0]) even with Blender 100x bone scale!
            Matrix4x4 bindpose2 = _staticLuffBone.worldToLocalMatrix * _yardBone.localToWorldMatrix * origBindposes[0];
            Matrix4x4[] newBindposes = new Matrix4x4[3] { origBindposes[0], origBindposes[1], bindpose2 };

            BoneWeight[] newWeights = new BoneWeight[origWeights.Length];
            Matrix4x4 yardBindToWorld = _yardBone.localToWorldMatrix * origBindposes[0];
            const float remapDistSq = 0.035f * 0.035f;
            int remappedCount = 0;

            for (int i = 0; i < origWeights.Length; i++)
            {
                BoneWeight bw = origWeights[i];
                float w1 = 0f;
                if (bw.boneIndex0 == 1) w1 += bw.weight0;
                if (bw.boneIndex1 == 1) w1 += bw.weight1;
                if (bw.boneIndex2 == 1) w1 += bw.weight2;
                if (bw.boneIndex3 == 1) w1 += bw.weight3;

                if (w1 <= 0.02f && DistSqPointToPolyline(yardBindToWorld.MultiplyPoint3x4(verts[i]), yardPinChain) <= remapDistSq)
                {
                    newWeights[i] = new BoneWeight { boneIndex0 = 2, weight0 = 1f };
                    remappedCount++;
                }
                else
                {
                    newWeights[i] = bw;
                }
            }

            if (remappedCount == 0)
            {
                Destroy(luffBoneObj);
                _staticLuffBone = null;
                return;
            }

            Mesh cloned = Instantiate(src);
            cloned.name = src.name + "_BL_StaticLuff";
            cloned.bindposes = newBindposes;
            cloned.boneWeights = newWeights;
            _staticLuffMesh = cloned;

            smr.bones = new Transform[3] { smr.bones[0], smr.bones[1], _staticLuffBone };
            smr.sharedMesh = cloned;

            // 2) Lace ONLY missed outer-edge cloth particles sitting directly on segments of yardPinChain (<= 2.5 cm),
            // leaving all interior cloth particles 100% free to billow smoothly!
            const float laceDistSq = 0.025f * 0.025f;
            for (int p = 0; p < cVerts.Length; p++)
            {
                if (savedCoeffs[p].maxDistance <= 0.01f) continue;
                Vector3 pw = clothSpaceTf.TransformPoint(cVerts[p]);
                if (DistSqPointToPolyline(pw, yardPinChain) <= laceDistSq)
                {
                    savedCoeffs[p].maxDistance = 0f;
                }
            }

            if (sail.cloth.coefficients != null && sail.cloth.coefficients.Length == savedCoeffs.Length)
            {
                sail.cloth.coefficients = LateenClewShaper.CopyCoefficients(savedCoeffs);
            }
            RefreshClothWithCoefficients(savedCoeffs, fullToggle: false);
        }

        private static float DistSqPointToPolyline(Vector3 p, Vector3[] chain)
        {
            float best = float.MaxValue;
            for (int i = 0; i + 1 < chain.Length; i++)
            {
                Vector3 a = chain[i];
                Vector3 ab = chain[i + 1] - a;
                float lenSq = ab.sqrMagnitude;
                float t = lenSq > 1e-6f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / lenSq) : 0f;
                Vector3 closest = a + ab * t;
                float dSq = (p - closest).sqrMagnitude;
                if (dSq < best) best = dSq;
            }
            return best;
        }

        /// <summary>
        /// Read-only measurement of the actual Peak & Tack vertices along the wooden yard (vanilla w1 <= 0.02f),
        /// cached in _visualRoot local space without modifying the mesh or Cloth.
        /// </summary>
        private void MeasureExactYardExtremes()
        {
            _hasExactYardExtremes = false;
            if (sail == null || sail.cloth == null || _visualRoot == null) return;
            SkinnedMeshRenderer smr = sail.cloth.GetComponent<SkinnedMeshRenderer>();
            if (smr == null || smr.sharedMesh == null || smr.bones == null || smr.bones.Length < 2) return;

            Mesh mesh = smr.sharedMesh;
            Vector3[] verts = mesh.vertices;
            BoneWeight[] weights = mesh.boneWeights;
            Matrix4x4[] bindposes = mesh.bindposes;
            if (verts == null || weights == null || bindposes == null || weights.Length != verts.Length || bindposes.Length < 2) return;

            Matrix4x4 b0 = smr.bones[0] != null ? smr.bones[0].localToWorldMatrix * bindposes[0] : Matrix4x4.identity;
            Vector3 yardMid = _yardCenterRef != null ? _yardCenterRef.position : sail.transform.position;
            Vector3 yardAxis = (_yardTopRef != null && (_yardTopRef.position - yardMid).sqrMagnitude > 1e-4f)
                ? (_yardTopRef.position - yardMid).normalized
                : Vector3.up;

            float maxAlong = float.MinValue;
            float minAlong = float.MaxValue;
            Vector3 bestPeak = yardMid;
            Vector3 bestTack = yardMid;
            bool found = false;

            for (int i = 0; i < verts.Length; i++)
            {
                BoneWeight bw = weights[i];
                float w1 = 0f;
                if (bw.boneIndex0 == 1) w1 += bw.weight0;
                if (bw.boneIndex1 == 1) w1 += bw.weight1;
                if (bw.boneIndex2 == 1) w1 += bw.weight2;
                if (bw.boneIndex3 == 1) w1 += bw.weight3;
                if (w1 > 0.02f) continue;

                Vector3 pWorld = b0.MultiplyPoint3x4(verts[i]);
                float along = Vector3.Dot(pWorld - yardMid, yardAxis);
                if (along > maxAlong) { maxAlong = along; bestPeak = pWorld; found = true; }
                if (along < minAlong) { minAlong = along; bestTack = pWorld; found = true; }
            }

            if (found && (bestPeak - bestTack).sqrMagnitude > 0.25f)
            {
                _peakInVis = _visualRoot.InverseTransformPoint(bestPeak);
                _tackInVis = _visualRoot.InverseTransformPoint(bestTack);
                _hasExactYardExtremes = true;
            }
        }

        private float MeasureClewBoneWeight(Transform clewRef)
        {
            if (sail == null || sail.cloth == null || clewRef == null) return 1f;
            SkinnedMeshRenderer smr = sail.cloth.GetComponent<SkinnedMeshRenderer>();
            if (smr == null || smr.sharedMesh == null || smr.bones == null || smr.bones.Length < 2) return 1f;

            Mesh mesh = smr.sharedMesh;
            Vector3[] verts = mesh.vertices;
            BoneWeight[] weights = mesh.boneWeights;
            Matrix4x4[] bindposes = mesh.bindposes;
            if (verts == null || weights == null || bindposes == null || weights.Length != verts.Length || bindposes.Length < 2) return 1f;

            Vector3 clewWorld = clewRef.position;
            Matrix4x4 b0 = smr.bones[0] != null ? smr.bones[0].localToWorldMatrix * bindposes[0] : Matrix4x4.identity;
            Matrix4x4 b1 = smr.bones[1] != null ? smr.bones[1].localToWorldMatrix * bindposes[1] : Matrix4x4.identity;

            float bestDistSq = float.MaxValue;
            float bestW1 = 1f;
            for (int i = 0; i < verts.Length; i++)
            {
                BoneWeight bw = weights[i];
                float w1 = 0f;
                if (bw.boneIndex0 == 1) w1 += bw.weight0;
                if (bw.boneIndex1 == 1) w1 += bw.weight1;
                if (bw.boneIndex2 == 1) w1 += bw.weight2;
                if (bw.boneIndex3 == 1) w1 += bw.weight3;
                if (w1 < 0.2f) continue;

                float w0 = 1f - w1;
                Vector3 pWorld = b0.MultiplyPoint3x4(verts[i]) * w0 + b1.MultiplyPoint3x4(verts[i]) * w1;
                float dSq = (pWorld - clewWorld).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestW1 = w1;
                }
            }
            return Mathf.Clamp(bestW1, 0.45f, 1.0f);
        }

        internal void RefreshClothWithCoefficients(ClothSkinningCoefficient[] savedCoeffs, bool fullToggle)
        {
            if (savedCoeffs == null || !isActiveAndEnabled) return;
            if (_clothRefreshCoroutine != null)
            {
                StopCoroutine(_clothRefreshCoroutine);
            }
            _clothRefreshCoroutine = StartCoroutine(CoRefreshClothWithCoeffs(savedCoeffs, fullToggle));
        }

        private static readonly System.Reflection.FieldInfo WindClothField = HarmonyLib.AccessTools.Field(typeof(WindCloth), "cloth");

        private System.Collections.IEnumerator CoRefreshClothWithCoeffs(ClothSkinningCoefficient[] savedCoeffs, bool fullToggle)
        {
            if (sail == null || sail.cloth == null) yield break;

            if (!fullToggle)
            {
                // Wait 2 full frames for ReefEffectAnimUniversal.Start() to finish its own RefreshCloth() & anim.Play()
                yield return new WaitForEndOfFrame();
                yield return new WaitForFixedUpdate();
                yield return new WaitForEndOfFrame();
                yield return new WaitForFixedUpdate();
                if (sail == null || sail.cloth == null) yield break;
            }

            // Unity 2019 Cloth (NvCloth) cooks rest edge lengths on AddComponent<Cloth>(), and cooks TETHER
            // constraints ONLY when re-enabled (enabled = false -> FixedUpdate -> enabled = true) AFTER coefficients are set!
            RebuildClothComponent(savedCoeffs);

            yield return new WaitForEndOfFrame();
            yield return new WaitForFixedUpdate();

            if (sail != null && sail.cloth != null)
            {
                if (savedCoeffs != null && sail.cloth.coefficients != null && sail.cloth.coefficients.Length == savedCoeffs.Length)
                {
                    sail.cloth.coefficients = LateenClewShaper.CopyCoefficients(savedCoeffs);
                }
                sail.cloth.enabled = true;
            }
            _clothRefreshCoroutine = null;
        }

        private void RebuildClothComponent(ClothSkinningCoefficient[] savedCoeffs)
        {
            if (sail == null || sail.cloth == null) return;

            Cloth oldCloth = sail.cloth;
            GameObject clothGo = oldCloth.gameObject;

            float stretching = oldCloth.stretchingStiffness;
            float bending = oldCloth.bendingStiffness;
            bool useTethers = oldCloth.useTethers;
            bool useGravity = oldCloth.useGravity;
            float damping = oldCloth.damping;
            Vector3 extAccel = oldCloth.externalAcceleration;
            Vector3 randAccel = oldCloth.randomAcceleration;
            float worldVelScale = oldCloth.worldVelocityScale;
            float worldAccScale = oldCloth.worldAccelerationScale;
            float friction = oldCloth.friction;
            float colMassScale = oldCloth.collisionMassScale;
            bool contCol = oldCloth.enableContinuousCollision;
            float virtParticles = oldCloth.useVirtualParticles;
            float solverFreq = oldCloth.clothSolverFrequency;
            float sleepThresh = oldCloth.sleepThreshold;
            CapsuleCollider[] caps = oldCloth.capsuleColliders;
            ClothSphereColliderPair[] spheres = oldCloth.sphereColliders;

            DestroyImmediate(oldCloth);

            Cloth newCloth = clothGo.AddComponent<Cloth>();
            newCloth.stretchingStiffness = stretching;
            newCloth.bendingStiffness = bending;
            newCloth.useTethers = useTethers;
            newCloth.useGravity = useGravity;
            newCloth.damping = damping;
            newCloth.externalAcceleration = extAccel;
            newCloth.randomAcceleration = randAccel;
            newCloth.worldVelocityScale = worldVelScale;
            newCloth.worldAccelerationScale = worldAccScale;
            newCloth.friction = friction;
            newCloth.collisionMassScale = colMassScale;
            newCloth.enableContinuousCollision = contCol;
            newCloth.useVirtualParticles = virtParticles;
            newCloth.clothSolverFrequency = solverFreq;
            newCloth.sleepThreshold = sleepThresh;
            if (caps != null) newCloth.capsuleColliders = caps;
            if (spheres != null) newCloth.sphereColliders = spheres;

            if (savedCoeffs != null && newCloth.coefficients != null && newCloth.coefficients.Length == savedCoeffs.Length)
            {
                newCloth.coefficients = LateenClewShaper.CopyCoefficients(savedCoeffs);
            }

            // Disable immediately so CoRefreshClothWithCoeffs re-enables AFTER FixedUpdate, cooking all NvCloth tethers!
            newCloth.enabled = false;

            sail.cloth = newCloth;
            WindCloth wc = clothGo.GetComponent<WindCloth>();
            if (wc != null && WindClothField != null)
            {
                WindClothField.SetValue(wc, newCloth);
            }
        }

        public void SetClewShape(float aft, float up, bool refreshClothAndShipyard = true)
        {
            if (!_initialized || _clewShaper == null) return;
            if (_armature != null)
            {
                _armature.localPosition = _baseArmatureLocalPos;
                _armature.localRotation = _baseArmatureLocalRot;
            }
            _clewShaper.SetClewOffset(aft, up, refreshClothAndShipyard);
        }

        public void AdjustClewShapeSteps(int aftDir, int upDir)
        {
            if (!_initialized || _clewShaper == null) return;
            _clewShaper.EnsurePreparedForUI();
            float step = _clewShaper.StepSize;
            SetClewShape(_clewShaper.ClewAft + aftDir * step, _clewShaper.ClewUp + upDir * step, true);
        }

        private void CacheSheetAttachments()
        {
            _sheetAttachments.Clear();
            SheetRopeEffect = null;
            _sheetOriginRef = null;
            var seen = new HashSet<Transform>();

            SailConnections conns = sail.GetComponent<SailConnections>();
            if (conns != null)
            {
                // In Mast.cs: midRopeAttachment is reparented onto the deck/bumkin block (midRopeAtt[mastOrder]),
                // its RopeEffect draws the true sheet (block -> sail clew), and midRe.attachment is on the sail clew.
                if (conns.midRopeAttachment != null)
                {
                    _sheetOriginRef = conns.midRopeAttachment;
                    RopeEffect midRe = conns.midRopeAttachment.GetComponent<RopeEffect>();
                    if (midRe != null)
                    {
                        SheetRopeEffect = midRe;
                        if (midRe.attachment != null)
                        {
                            TryAddAttachment(midRe.attachment, seen);
                        }
                    }
                }

                TryAddRopeControllerAttachment(conns.angleControllerMid, seen);
                TryAddRopeControllerAttachment(conns.angleControllerLeft, seen);
                TryAddRopeControllerAttachment(conns.angleControllerRight, seen);

                _angleCtrl = conns.angleControllerMid as RopeControllerSailAngle
                          ?? conns.angleControllerLeft as RopeControllerSailAngle
                          ?? conns.angleControllerRight as RopeControllerSailAngle;
            }

            if (_sheetAttachments.Count == 0 && _visualRoot != null)
            {
                foreach (Transform t in _visualRoot.GetComponentsInChildren<Transform>(true))
                {
                    string lower = t.name.ToLowerInvariant();
                    if (lower.Contains("rope_att") && lower.Contains("angle"))
                    {
                        TryAddAttachment(t, seen);
                    }
                }
            }
        }

        private void TryAddRopeControllerAttachment(RopeController rc, HashSet<Transform> seen)
        {
            if (rc == null) return;

            if (rc is RopeControllerSailAngle angleCtrl && angleCtrl.extraRopes != null)
            {
                for (int i = 0; i < angleCtrl.extraRopes.Length; i++)
                {
                    RopeEffect extra = angleCtrl.extraRopes[i];
                    if (extra != null && extra.attachment != null && extra.attachment.IsChildOf(sail.transform))
                    {
                        if (_sheetOriginRef == null) _sheetOriginRef = extra.transform;
                        if (SheetRopeEffect == null) SheetRopeEffect = extra;
                        TryAddAttachment(extra.attachment, seen);
                    }
                }
            }

            RopeEffect mainRe = rc.GetComponent<RopeEffect>();
            if (mainRe != null && mainRe.attachment != null && mainRe.attachment.IsChildOf(sail.transform))
            {
                if (_sheetOriginRef == null) _sheetOriginRef = mainRe.transform;
                if (SheetRopeEffect == null) SheetRopeEffect = mainRe;
                TryAddAttachment(mainRe.attachment, seen);
            }
        }

        private void TryAddAttachment(Transform t, HashSet<Transform> seen)
        {
            if (t == null || !seen.Add(t)) return;
            // ONLY track attachments inside _visualRoot (the clew eyelet on the sail), NEVER deck/bumkin blocks!
            if (_visualRoot != null ? !t.IsChildOf(_visualRoot) : !t.IsChildOf(sail.transform)) return;
            _sheetAttachments.Add(new SheetAttachmentEntry { Transform = t, BaseLocalPos = t.localPosition });
        }

        public void SetDipSideImmediate(int side)
        {
            dipSide = side < 0 ? -1 : 1;
            _currentDipT = dipSide >= 0 ? 0f : 1f;
            IsDipping = false;
            RestoreMastCollidersIfNeeded();
            _shroudShifter?.SyncImmediate(dipSide);
        }

        public bool CanDipNow(out string reason)
        {
            if (IsDipping)
            {
                reason = "Already dipping yard...";
                return false;
            }
            if (Plugin.RequirePrepToDip.Value)
            {
                float angleFromMast = Mathf.Abs(ComputeAngleToAlignYardWithMast());
                bool pitchOk = angleFromMast <= 10.5f;
                bool reefOk = sail != null && sail.currentUnroll <= 0.52f;
                if (!pitchOk && !reefOk)
                {
                    reason = $"Dip requires: yard within ±10° of mast ({angleFromMast:F0}°) & reefed <=50%";
                    return false;
                }
                if (!pitchOk)
                {
                    reason = $"Dip requires: align yard within ±10° of mast (now {angleFromMast:F0}°)";
                    return false;
                }
                if (!reefOk)
                {
                    reason = "Dip requires: reef sail to <=50%";
                    return false;
                }
            }
            reason = null;
            return true;
        }

        public bool TryStartDip(out string reason)
        {
            if (!CanDipNow(out reason)) return false;

            // Compute exact pitch delta needed right now to align the wooden yard strictly PARALLEL to the mast axis (Sail local Z)!
            // Works on raked/tilted masts AND ShipyardExpansion-tilted yards!
            _dipTargetParallelDeltaDeg = ComputeAngleToAlignYardWithMast();

            dipSide = -dipSide;
            _dipAnimStartT = _currentDipT;
            _dipAnimTargetT = dipSide >= 0 ? 0f : 1f;
            _dipAnimProgress = 0f;
            IsDipping = true;
            return true;
        }

        /// <summary>
        /// Returns the true upward 3D world axis of the wooden mast (immune to Blender -90° X imports
        /// where mast.forward instead of mast.up points along the mast, and immune to ShipyardExpansion tilting sail.transform!).
        /// </summary>
        private static Vector3 GetTrueMastUpWorld(Transform mastTf, Vector3 deckUpWorld)
        {
            if (mastTf == null) return deckUpWorld;
            Vector3 best = deckUpWorld;
            float bestAbsDot = 0.5f;
            Vector3 c0 = mastTf.up;
            Vector3 c1 = mastTf.forward;
            Vector3 c2 = mastTf.right;

            float d0 = Vector3.Dot(c0, deckUpWorld);
            if (Mathf.Abs(d0) > bestAbsDot) { bestAbsDot = Mathf.Abs(d0); best = d0 >= 0f ? c0 : -c0; }
            float d1 = Vector3.Dot(c1, deckUpWorld);
            if (Mathf.Abs(d1) > bestAbsDot) { bestAbsDot = Mathf.Abs(d1); best = d1 >= 0f ? c1 : -c1; }
            float d2 = Vector3.Dot(c2, deckUpWorld);
            if (Mathf.Abs(d2) > bestAbsDot) { best = d2 >= 0f ? c2 : -c2; }

            return best.normalized;
        }

        private float ComputeAngleToAlignYardWithMast()
        {
            if (_visualRoot == null) return 16f;
            if (!_hasExactYardExtremes && (_yardCenterRef == null || _yardTopRef == null)) return 16f;

            Vector3 pitchAxisLocal = GetPitchAxisVector();
            Vector3 yardWorld = _hasExactYardExtremes
                ? (_visualRoot.TransformPoint(_peakInVis) - _visualRoot.TransformPoint(_tackInVis))
                : (_yardTopRef.position - _yardCenterRef.position);
            Vector3 yardLocal = sail.transform.InverseTransformDirection(yardWorld);
            // Project both current yard direction and true wooden mast axis onto the pitch plane
            Vector3 yardProj = Vector3.ProjectOnPlane(yardLocal, pitchAxisLocal);
            Vector3 deckUpWorld = sail.shipRigidbody != null ? sail.shipRigidbody.transform.up : Vector3.up;
            Vector3 mastWorldUp = GetTrueMastUpWorld(sail.transform.parent, deckUpWorld);
            Vector3 mastLocal = sail.transform.InverseTransformDirection(mastWorldUp);
            Vector3 mastProj = Vector3.ProjectOnPlane(mastLocal, pitchAxisLocal);
            if (mastProj.sqrMagnitude < 0.0001f) mastProj = Vector3.ProjectOnPlane(Vector3.forward, pitchAxisLocal);
            if (yardProj.sqrMagnitude < 0.0001f || mastProj.sqrMagnitude < 0.0001f) return 16f;

            // Pick mast direction (+Z or -Z) closest to yardTop so we always swing the shorter way to parallel
            if (Vector3.Dot(yardProj, mastProj) < 0f)
            {
                mastProj = -mastProj;
            }

            float signedDeg = Vector3.SignedAngle(yardProj, mastProj, pitchAxisLocal);
            // Convert back to logical pitch sign if visual pitch is inverted
            return Plugin.InvertYardPitchVisual.Value ? -signedDeg : signedDeg;
        }

        private void UpdateDipAnimation()
        {
            if (!IsDipping) return;

            float duration = Mathf.Max(0.8f, Plugin.DipDurationSeconds.Value);
            _dipAnimProgress += Time.deltaTime / duration;

            // 3-stage cinematic dip:
            //   Stage 1 (0.00..0.30): swing yard smoothly parallel to the mast axis
            //   Stage 2 (0.30..0.70): slide vertical yard across to opposite side of mast (mast colliders disabled)
            //   Stage 3 (0.70..1.00): lower yard back to player's yardPitch on the new tack
            if (_dipAnimProgress >= 0.25f && _dipAnimProgress <= 0.75f)
            {
                DisableMastCollidersIfNeeded();
            }
            else
            {
                RestoreMastCollidersIfNeeded();
            }

            if (_dipAnimProgress >= 1f)
            {
                _dipAnimProgress = 1f;
                _currentDipT = _dipAnimTargetT;
                IsDipping = false;
                RestoreMastCollidersIfNeeded();
            }
            else if (_dipAnimProgress < 0.30f)
            {
                _currentDipT = _dipAnimStartT;
            }
            else if (_dipAnimProgress <= 0.70f)
            {
                float crossT = Mathf.SmoothStep(0f, 1f, (_dipAnimProgress - 0.30f) / 0.40f);
                _currentDipT = Mathf.Lerp(_dipAnimStartT, _dipAnimTargetT, crossT);
            }
            else
            {
                _currentDipT = _dipAnimTargetT;
            }
        }

        private void DisableMastCollidersIfNeeded()
        {
            if (_mastCollidersDisabled || sail == null || sail.cloth == null) return;
            _savedMastColliders = sail.cloth.capsuleColliders;
            sail.cloth.capsuleColliders = new CapsuleCollider[0];
            _mastCollidersDisabled = true;
        }

        private void RestoreMastCollidersIfNeeded()
        {
            if (!_mastCollidersDisabled) return;
            if (sail != null && sail.cloth != null && _savedMastColliders != null)
            {
                sail.cloth.capsuleColliders = _savedMastColliders;
            }
            _mastCollidersDisabled = false;
        }

        public void RefreshBasePositionFromScale()
        {
            if (!_initialized || _visualRoot == null) return;
            // Subtract current dip offset before storing new base position from scale change
            float scaleZ = Mathf.Max(Mathf.Abs(_visualRoot.localScale.z), 0.1f);
            float dipShiftY = -2f * (_unscaledYardLatOffset * scaleZ) * _currentDipT;
            Vector3 unpitchedPos = _visualRoot.localPosition - new Vector3(0f, dipShiftY, 0f);
            float pitchDeg = GetPitchDegrees();
            float visualDeg = Plugin.InvertYardPitchVisual.Value ? -pitchDeg : pitchDeg;
            Quaternion invPitch = Quaternion.Inverse(Quaternion.AngleAxis(visualDeg, GetPitchAxisVector()));
            _baseVisualLocalPosition = invPitch * unpitchedPos;
            MeasureMastPitchLimits();
            _yardCollarSplitter?.SyncTransform(_baseVisualLocalPosition, _baseVisualLocalRotation, ComputeCollarCounterTiltRotation());
        }

        /// <summary>
        /// Called after ShipyardExpansion.SailScaler.SetAngle tilts the yard in Shipyard so we update our
        /// neutral rotation and recompute absolute [mastAxis .. horizontal+10°] limits.
        /// </summary>
        public void RefreshBaseRotationFromShipyard()
        {
            if (!_initialized || _visualRoot == null) return;
            _baseVisualLocalRotation = _visualRoot.localRotation;
            _baseVisualLocalPosition = _visualRoot.localPosition;
            MeasureMastPitchLimits();
            _yardCollarSplitter?.SyncTransform(_baseVisualLocalPosition, _baseVisualLocalRotation, ComputeCollarCounterTiltRotation());
        }

        public float GetShipyardVisualTiltY()
        {
            return _visualRoot != null ? _baseVisualLocalRotation.eulerAngles.y : 0f;
        }

        public void GetShipyardTiltLimits(out float minWrapDeg, out float maxPosDeg)
        {
            if (!_hasMastPitchLimits)
            {
                MeasureMastPitchLimits();
            }
            minWrapDeg = _shipyardMinWrapDeg;
            maxPosDeg = _shipyardMaxPosDeg;
        }

        /// <summary>
        /// Computes absolute physical yard pitch limits for BOTH Shipyard Tilt and in-flight Alt-winch trim:
        ///   - Forward / vertical limit (yardPitch = 1.0): 10° PAST the mast axis (-10° from mastUp)
        ///   - Lower / horizontal limit (yardPitch = 0.0): true deck horizon + 10° (100° from deckUp)
        /// Uses exact cloth Peak <-> Tack vertices and handles raked masts and Shipyard pre-tilt cleanly.
        /// </summary>
        private Quaternion ComputeCollarCounterTiltRotation()
        {
            if (sail == null || sail.transform.parent == null) return Quaternion.identity;
            Vector3 axis = GetPitchAxisVector();
            Vector3 deckUpWorld = sail.shipRigidbody != null ? sail.shipRigidbody.transform.up : Vector3.up;
            Vector3 deckUpLocal = sail.transform.InverseTransformDirection(deckUpWorld);
            Vector3 deckUpProj = Vector3.ProjectOnPlane(deckUpLocal, axis);

            Vector3 sailMastProj = Vector3.ProjectOnPlane(Vector3.forward, axis);
            if (deckUpProj.sqrMagnitude > 1e-4f && Vector3.Dot(sailMastProj, deckUpProj) < 0f)
            {
                sailMastProj = -sailMastProj;
            }

            Vector3 trueMastLocal = sail.transform.InverseTransformDirection(GetTrueMastUpWorld(sail.transform.parent, deckUpWorld));
            Vector3 trueMastProj = Vector3.ProjectOnPlane(trueMastLocal, axis);
            if (sailMastProj.sqrMagnitude < 1e-4f || trueMastProj.sqrMagnitude < 1e-4f) return Quaternion.identity;

            float counterDeg = Vector3.SignedAngle(sailMastProj, trueMastProj, axis);
            return Quaternion.AngleAxis(counterDeg, axis);
        }

        private void MeasureMastPitchLimits()
        {
            if (_visualRoot == null) return;
            if (!_hasExactYardExtremes && (_yardCenterRef == null || _yardTopRef == null)) return;

            // Temporarily evaluate yard direction at neutral _baseVisualLocalRotation
            Quaternion savedRot = _visualRoot.localRotation;
            Vector3 savedPos = _visualRoot.localPosition;
            _visualRoot.localRotation = _baseVisualLocalRotation;
            _visualRoot.localPosition = _baseVisualLocalPosition;

            Vector3 axis = GetPitchAxisVector();
            Vector3 yardWorld = _hasExactYardExtremes
                ? (_visualRoot.TransformPoint(_peakInVis) - _visualRoot.TransformPoint(_tackInVis))
                : (_yardTopRef.position - _yardCenterRef.position);
            Vector3 yardLocal = sail.transform.InverseTransformDirection(yardWorld);
            Vector3 yardProj = Vector3.ProjectOnPlane(yardLocal, axis);

            // True upward axis of the actual wooden mast (immune to Blender -90° imports and ShipyardExpansion tilt!)
            Vector3 deckUpWorld = sail.shipRigidbody != null ? sail.shipRigidbody.transform.up : Vector3.up;
            Vector3 deckUpLocal = sail.transform.InverseTransformDirection(deckUpWorld);
            Vector3 deckUpProj = Vector3.ProjectOnPlane(deckUpLocal, axis);
            Vector3 mastWorldUp = GetTrueMastUpWorld(sail.transform.parent, deckUpWorld);
            Vector3 mastLocal = sail.transform.InverseTransformDirection(mastWorldUp);
            Vector3 mastProj = Vector3.ProjectOnPlane(mastLocal, axis);
            if (mastProj.sqrMagnitude < 1e-4f)
            {
                mastProj = Vector3.ProjectOnPlane(Vector3.forward, axis);
            }
            if (deckUpProj.sqrMagnitude > 1e-4f && Vector3.Dot(mastProj, deckUpProj) < 0f)
            {
                mastProj = -mastProj;
            }

            // Direction toward the clew (aft side of the mast) so sign is unambiguous even if yard is tilted past mast!
            Vector3 clewWorld = (_sheetAttachments.Count > 0 && _sheetAttachments[0].Transform != null)
                ? _sheetAttachments[0].Transform.position
                : (_clewBone != null ? _clewBone.position : sail.transform.position);
            Vector3 pivotWorld = _hasExactYardExtremes
                ? 0.5f * (_visualRoot.TransformPoint(_peakInVis) + _visualRoot.TransformPoint(_tackInVis))
                : (_yardCenterRef != null ? _yardCenterRef.position : sail.transform.position);
            Vector3 clewFromPivotLocal = sail.transform.InverseTransformDirection(clewWorld - pivotWorld);
            Vector3 aftDir = Vector3.ProjectOnPlane(clewFromPivotLocal, axis);
            aftDir = Vector3.ProjectOnPlane(aftDir, mastProj);

            _visualRoot.localRotation = savedRot;
            _visualRoot.localPosition = savedPos;

            if (yardProj.sqrMagnitude < 1e-4f || mastProj.sqrMagnitude < 1e-4f) return;

            yardProj.Normalize();
            mastProj.Normalize();

            // Exact lowering rotation axis matching ApplyVisualPitchAndCE() (+pitchDeg = UP toward mast, -pitchDeg = DOWN toward horizon)
            Vector3 upRotAxis = Plugin.InvertYardPitchVisual.Value ? -axis : axis;
            Vector3 downRotAxis = -upRotAxis;

            // Current angle of neutral yard from mastProj toward horizon (0° = parallel to mast, -10° = 10° past mast, +90° = perp to mast)
            float curAngleFromMast = Vector3.SignedAngle(mastProj, yardProj, downRotAxis);

            // True deck-horizontal + 10° expressed in the same angle frame from mastProj (handles raked masts!)
            float deckHorizonAngle = 90f;
            if (deckUpProj.sqrMagnitude > 1e-4f)
            {
                deckUpProj.Normalize();
                float mastRakeFromDeckUp = Vector3.SignedAngle(mastProj, deckUpProj, downRotAxis);
                deckHorizonAngle = mastRakeFromDeckUp + 90f;
            }

            float minAllowedAngle = -10f;                // 10° past the mast axis!
            float maxAllowedAngle = deckHorizonAngle + 10f; // True deck horizon + 10°!

            float availUpDeg = Mathf.Clamp(curAngleFromMast - minAllowedAngle, 0f, 95f);
            float availDownDeg = Mathf.Clamp(maxAllowedAngle - curAngleFromMast, 0f, 110f);

            // Logical pitch limits (up = toward & 10° past mast, down = toward true horizon + 10°)
            _absMaxPitchUpDeg = availUpDeg;
            _absMaxPitchDownDeg = availDownDeg;

            // ShipyardExpansion angleLimits are absolute relative to prefab 0°, so compute them ONCE at prefab neutral!
            if (!_hasShipyardTiltLimits)
            {
                bool upIsPositiveAxis = Vector3.Dot(-downRotAxis, axis) >= 0f;
                if (upIsPositiveAxis)
                {
                    _shipyardMaxPosDeg = Mathf.Clamp(availUpDeg, 1f, 95f);
                    _shipyardMinWrapDeg = 360f - Mathf.Clamp(availDownDeg, 1f, 105f);
                }
                else
                {
                    _shipyardMinWrapDeg = 360f - Mathf.Clamp(availUpDeg, 1f, 95f);
                    _shipyardMaxPosDeg = Mathf.Clamp(availDownDeg, 1f, 105f);
                }
                _hasShipyardTiltLimits = true;
            }

            _hasMastPitchLimits = true;
            if (Plugin.DebugLogHierarchy.Value)
            {
                Plugin.Log.LogInfo(
                    $"[PitchLimits] '{sail.sailName}': curAngleFromMast={curAngleFromMast:F1}° deckHoriz={deckHorizonAngle:F1}° " +
                    $"availUp={_absMaxPitchUpDeg:F1}° availDown={_absMaxPitchDownDeg:F1}° syLimits=[{_shipyardMinWrapDeg:F1}..{_shipyardMaxPosDeg:F1}]");
            }
        }

        private void Update()
        {
            if (!_initialized || sail == null) return;
            _shroudShifter?.UpdateManualShrouds();
        }

        private void LateUpdate()
        {
            if (!_initialized || sail == null) return;
            UpdateDipAnimation();
            ApplyVisualPitchAndCE();
            SolveAndApplyPressureEquilibrium();
        }

        public Vector3 GetTackWorldPosition()
        {
            if (_hasExactYardExtremes && _visualRoot != null)
            {
                return _visualRoot.TransformPoint(_tackInVis);
            }
            if (_yardCenterRef != null && _yardTopRef != null)
            {
                return 2f * _yardCenterRef.position - _yardTopRef.position;
            }
            return sail != null ? sail.transform.position : transform.position;
        }

        public float GetPitchNormalizedSigned() => (yardPitch - 0.5f) * 2f;

        public float GetPitchDegrees()
        {
            float signed = GetPitchNormalizedSigned();
            float maxUp = _hasMastPitchLimits ? _absMaxPitchUpDeg : Plugin.MaxPitchUpDegrees.Value;
            float maxDown = _hasMastPitchLimits ? _absMaxPitchDownDeg : Plugin.MaxPitchDownDegrees.Value;
            return signed >= 0f
                ? signed * maxUp
                : signed * maxDown;
        }

        public string GetPhysicalStatusLabel()
        {
            if (IsDipping) return "Dipping...";
            if (sail != null && sail.currentUnroll < 0.05f) return "Furled";
            if (LuffIntensity > 0.45f) return "Luffing";
            if (SheetTension > 0.04f) return "Taut";
            return "Slack";
        }

        public string GetTackStatusLabel()
        {
            if (IsDipping) return "Dipping";
            return TackQuality >= 0.45f ? "Good Tack" : "Bad Tack";
        }

        /// <summary>
        /// Sail aspect ratio relative to default (1.0 = default, >1 = tall & narrow, <1 = long & low).
        /// Incorporates both scale ratio and Shipyard clew-corner shaping.
        /// </summary>
        public float GetAspectRatio()
        {
            float scaleRatio = 1f;
            if (_visualRoot != null)
            {
                float sx = Mathf.Max(Mathf.Abs(_visualRoot.localScale.x), 0.1f);
                float sy = Mathf.Max(Mathf.Abs(_visualRoot.localScale.y), 0.1f);
                scaleRatio = sy / sx;
            }
            float shapeRatio = _clewShaper != null ? _clewShaper.GetShapedAspectRatio() : 1f;
            return scaleRatio * shapeRatio;
        }

        public float GetUpwindEfficiencyMultiplier()
        {
            float pitchSigned = GetPitchNormalizedSigned();
            float flatBonus = (1f - CamberAmount) * Plugin.CamberUpwindFlatBonus.Value;
            float pitchEffect = pitchSigned * Plugin.PitchUpwindBonus.Value;

            // Bad tack (sail pressed against mast) reduces upwind efficiency
            float badTackPenalty = -(1f - TackQuality) * Plugin.BadTackUpwindPenalty.Value;

            // Aspect ratio: taller/narrower sail (+log) gets sharper upwind efficiency
            float aspectLog = Mathf.Clamp(Mathf.Log(GetAspectRatio()), -0.7f, 0.7f);
            float aspectUpwind = aspectLog * 0.14f * Plugin.AspectRatioPhysicsStrength.Value;

            return Mathf.Clamp(1f + flatBonus + pitchEffect + badTackPenalty + aspectUpwind, 0.50f, 1.45f);
        }

        public float GetDriveMultiplier(float wideWindFactor)
        {
            float pitchSigned = GetPitchNormalizedSigned();
            float bellyDrive = CamberAmount * Plugin.CamberDownwindBellyBonus.Value * wideWindFactor;
            float pitchDownwind = pitchSigned < 0f
                ? (-pitchSigned) * Plugin.PitchDownwindDriveBonus.Value * wideWindFactor
                : 0f;

            // Bad tack mast interference causes mild close-hauled/beam drive loss (~-8%), negligible dead downwind
            float badTackDrive = -(1f - TackQuality) * (Plugin.BadTackUpwindPenalty.Value * 0.65f) * (1f - wideWindFactor * 0.7f);

            return Mathf.Clamp(1f + bellyDrive + pitchDownwind + badTackDrive, 0.65f, 1.45f);
        }

        public float GetSidewayForceMultiplier()
        {
            float pitchSigned = GetPitchNormalizedSigned();
            float pitchHeel = pitchSigned < 0f
                ? pitchSigned * Plugin.PitchHeelReduction.Value
                : pitchSigned * (Plugin.PitchHeelReduction.Value * 0.95f);

            // High cantilevered vertical-yard sail catches strong heeling leverage when lifted taut in a squall
            float verticalSquallHeel = _lastClewCantilever * (1f - UnloadDebug) * 0.14f;

            // Longer/lower sail (aspectLog < 0) heels less; taller/narrower sail heels slightly more
            float aspectLog = Mathf.Clamp(Mathf.Log(GetAspectRatio()), -0.7f, 0.7f);
            float aspectHeel = aspectLog * 0.14f * Plugin.AspectRatioPhysicsStrength.Value;

            return Mathf.Clamp(1f + pitchHeel + verticalSquallHeel + aspectHeel, 0.50f, 1.55f);
        }

        public float GetSheetCaptureFactor()
        {
            // Only mild spill at extreme 100% slack (1.0 -> 0.92) so optimal eased downwind running stays rewarded!
            return Mathf.Lerp(1.0f, 0.92f, Mathf.Pow(sheetEase, 2.0f));
        }

        private static float SmoothRange(float edge0, float edge1, float x)
        {
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(edge0, edge1, x));
        }

        public float GetBillowMultiplier()
        {
            // Keep WindCloth supported under load, but collapse static wind billow both when luffing
            // AND when gravity unloads the clew (UnloadDebug -> 1 in calm/light wind on high cantilevered yards).
            float baseBillow = Mathf.Lerp(Plugin.FlattenBillowTight.Value, Plugin.FullBillowCamber.Value, CamberAmount);
            float pressureSupport = Mathf.Lerp(0.85f, 1.12f, Mathf.Clamp01(AerodynamicPressure * 1.4f));
            float unloadSoften = Mathf.Lerp(1.0f, 0.15f, UnloadDebug);
            float luffCollapse = Mathf.Lerp(1.0f, 0.04f, SmoothRange(0.05f, 0.70f, LuffIntensity));
            return baseBillow * pressureSupport * unloadSoften * luffCollapse;
        }

        private Vector3 GetPitchAxisVector()
        {
            switch (Plugin.YardPitchAxis.Value)
            {
                case PitchAxisOption.LocalX: return Vector3.right;
                case PitchAxisOption.LocalZ: return Vector3.forward;
                case PitchAxisOption.LocalY:
                default:
                    return Vector3.up;
            }
        }

        private void ApplyVisualPitchAndCE()
        {
            float pitchDeg = GetPitchDegrees();

            // Elastic downward pitch flex of the wooden yard peak under strong sheet tension
            float targetFlex = (!IsDipping && sail != null && sail.currentUnroll > 0.1f)
                ? -Plugin.YardSheetFlexDeg.Value * Mathf.Clamp01(SheetTension * 1.4f) * (1f - sheetEase)
                : 0f;
            _smoothedYardFlexDeg = Mathf.Lerp(_smoothedYardFlexDeg, targetFlex, Mathf.Clamp01(Time.deltaTime * 5.0f));
            pitchDeg += _smoothedYardFlexDeg;

            // 3-stage dip: smoothly align yard strictly parallel to the mast (0..0.30), hold parallel while crossing (0.30..0.70), return (0.70..1.0)
            if (IsDipping)
            {
                float alignWeight;
                if (_dipAnimProgress < 0.30f)
                {
                    alignWeight = Mathf.SmoothStep(0f, 1f, _dipAnimProgress / 0.30f);
                }
                else if (_dipAnimProgress <= 0.70f)
                {
                    alignWeight = 1f;
                }
                else
                {
                    alignWeight = 1f - Mathf.SmoothStep(0f, 1f, (_dipAnimProgress - 0.70f) / 0.30f);
                }
                pitchDeg += _dipTargetParallelDeltaDeg * alignWeight;
            }
            float visualDeg = Plugin.InvertYardPitchVisual.Value ? -pitchDeg : pitchDeg;
            Vector3 axis = GetPitchAxisVector();

            if (_visualRoot != null)
            {
                Quaternion sailSpacePitch = Quaternion.AngleAxis(visualDeg, axis);
                _visualRoot.localRotation = sailSpacePitch * _baseVisualLocalRotation;

                // Lateral shift across the mast (Sail local Y) for yard dipping (0 = vanilla side, -2*dLat = dipped side)
                float scaleZ = Mathf.Max(Mathf.Abs(_visualRoot.localScale.z), 0.1f);
                float dipShiftY = -2f * (_unscaledYardLatOffset * scaleZ) * _currentDipT;
                _visualRoot.localPosition = (sailSpacePitch * _baseVisualLocalPosition) + new Vector3(0f, dipShiftY, 0f);
            }

            if (sail.windcenter != null)
            {
                if (!_windCenterIsChildOfVisual)
                {
                    float ceDeg = visualDeg * Plugin.CenterOfEffortShiftMult.Value;
                    Quaternion ceRot = Quaternion.AngleAxis(ceDeg, axis);
                    sail.windcenter.localPosition = ceRot * _baseWindCenterLocalPos;
                }
                sail.windcenter.rotation = sail.transform.rotation * _baseWindCenterInSailRot;
            }
        }

        private void SolveAndApplyPressureEquilibrium()
        {
            if (_armature == null)
            {
                HasValidAerodynamics = false;
                return;
            }

            // 1) Reset Armature to base local pose before applying this frame's rigid yard-axis rotation
            _armature.localPosition = _baseArmatureLocalPos;
            _armature.localRotation = _baseArmatureLocalRot;

            // In Shipyard, keep the sail crisp, taut, and centered (no pendulum droop or wind swing) so shaping is easy to read
            if (GameState.currentShipyard != null)
            {
                CurrentSwingDeg = 0f;
                _currentDroopFactor = 0f;
                _hasClewVisState = false;
                if (_clewBone != null && _hasWrittenClew)
                {
                    if ((_clewBone.localPosition - _lastWrittenClewLocalPos).sqrMagnitude < 1e-7f)
                    {
                        _clewBone.localPosition -= _lastAppliedClewLocalOffset;
                    }
                    if (Quaternion.Angle(_clewBone.localRotation, _lastWrittenClewLocalRot) < 0.05f)
                    {
                        _clewBone.localRotation = Quaternion.Inverse(_lastAppliedClewLocalRotOffset) * _clewBone.localRotation;
                    }
                    _lastAppliedClewLocalOffset = Vector3.zero;
                    _lastAppliedClewLocalRotOffset = Quaternion.identity;
                    _hasWrittenClew = false;
                }
                if (_clewShaper != null && _clewShaper.TryGetCurrentClewVertexWorldPos(out Vector3 exactClewWorld))
                {
                    for (int i = 0; i < _sheetAttachments.Count; i++)
                    {
                        SheetAttachmentEntry entry = _sheetAttachments[i];
                        if (entry.Transform == null || entry.Transform.parent == null) continue;
                        Vector3 attTargetLocal = entry.Transform.parent.InverseTransformPoint(exactClewWorld);
                        entry.Transform.localPosition = attTargetLocal;
                        entry.LastAppliedLocalOffset = attTargetLocal - entry.BaseLocalPos;
                        entry.LastWrittenLocalPos = attTargetLocal;
                        entry.HasWritten = true;
                    }
                }
                return;
            }

            float unroll = Mathf.Clamp01(sail.currentUnroll);
            float sailScale = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(sail.sailArea, 10f)) * 0.34f, 1.2f, 4.5f);

            // Recover Animator's clean base localPosition & localRotation for _clewBone (before any previous-frame swing/droop/drop offset)
            Vector3 reefDropDelta = Vector3.zero;
            Vector3 clewAnimLocalPos = Vector3.zero;
            Quaternion clewAnimLocalRot = Quaternion.identity;
            Vector3 clewWorldBaseBone = Vector3.zero;
            bool hasClewBone = _clewBone != null && _clewBone.parent != null;
            if (hasClewBone)
            {
                clewAnimLocalPos = _clewBone.localPosition;
                clewAnimLocalRot = _clewBone.localRotation;
                if (_hasWrittenClew && (clewAnimLocalPos - _lastWrittenClewLocalPos).sqrMagnitude < 1e-7f)
                {
                    clewAnimLocalPos -= _lastAppliedClewLocalOffset;
                }
                if (_hasWrittenClew && Quaternion.Angle(clewAnimLocalRot, _lastWrittenClewLocalRot) < 0.05f)
                {
                    clewAnimLocalRot = Quaternion.Inverse(_lastAppliedClewLocalRotOffset) * clewAnimLocalRot;
                }
                _clewBone.localPosition = clewAnimLocalPos;
                _clewBone.localRotation = clewAnimLocalRot;
                clewWorldBaseBone = _clewBone.parent.TransformPoint(clewAnimLocalPos);

                if (unroll > 0.95f && reefExtraSlack > 0.001f && Plugin.ReefExtraDropDistance.Value > 0.001f)
                {
                    float dropDist = sailScale * reefExtraSlack * Plugin.ReefExtraDropDistance.Value;
                    if (_sheetOriginRef != null)
                    {
                        float minClewY = _sheetOriginRef.position.y - 0.30f;
                        dropDist = Mathf.Min(dropDist, Mathf.Max(0f, clewWorldBaseBone.y - minClewY));
                    }
                    reefDropDelta = new Vector3(0f, -dropDist, 0f);
                }
            }

            // 2) Exact, WIND-INVARIANT 3D wooden yard basis (fixedYardAxis, eClew, nPos)
            // Use the exact Peak <-> Tack line measured from pinned yard vertices so BOTH Peak AND Tack stay 0.000m
            // glued to the wooden yard at ANY Armature swing angle!
            Vector3 yardPivot = _yardCenterRef != null ? _yardCenterRef.position : sail.transform.position;
            Vector3 fixedYardAxis = Vector3.zero;
            if (_hasExactYardExtremes && _visualRoot != null)
            {
                Vector3 exactPeak = _visualRoot.TransformPoint(_peakInVis);
                Vector3 exactTack = _visualRoot.TransformPoint(_tackInVis);
                Vector3 tackToPeak = exactPeak - exactTack;
                if (tackToPeak.sqrMagnitude > 0.01f)
                {
                    yardPivot = 0.5f * (exactPeak + exactTack);
                    fixedYardAxis = tackToPeak.normalized;
                }
            }
            if (fixedYardAxis.sqrMagnitude < 0.001f && _yardTopRef != null)
            {
                Vector3 toTop = _yardTopRef.position - yardPivot;
                if (toTop.sqrMagnitude > 0.01f)
                {
                    fixedYardAxis = toTop.normalized;
                }
            }

            Vector3 sailUp = sail.transform.TransformDirection(Vector3.up).normalized;
            if (fixedYardAxis.sqrMagnitude < 0.001f)
            {
                fixedYardAxis = Vector3.Cross(sailUp, Vector3.down).normalized;
            }

            // Actual clew position on the sail (prefer sail_rope_att__angle_), including Shipyard clew-corner shaping.
            // Cancel Animator's 41..90° reefing rotation & 0.8..1.4x scale on bones[1] via reefBoneFix so the cloth clew
            // vertex and sail_rope_att__angle_ stay locked to 0.000m at EVERY unroll without mutating _clonedMesh!
            float tReef = Mathf.InverseLerp(0f, 0.85f, unroll);
            float reefShapeScale = tReef * tReef * (3f - 2f * tReef);
            Vector3 clewShapeWorld = (_clewShaper != null && _visualRoot != null)
                ? _visualRoot.TransformVector(_clewShaper.GetClewLocalOffset()) * reefShapeScale
                : Vector3.zero;
            Vector3 animShapeDelta = _clewShaper != null ? _clewShaper.MeasureCurrentAnimClewShapeDeltaWorld() : Vector3.zero;
            Vector3 reefBoneFix = clewShapeWorld - animShapeDelta;

            Vector3 actualClewPos = yardPivot + Vector3.down;
            if (_sheetAttachments.Count > 0 && _sheetAttachments[0].Transform != null)
            {
                SheetAttachmentEntry att0 = _sheetAttachments[0];
                Vector3 attAnimLocal = att0.Transform.localPosition;
                if (att0.HasWritten && (attAnimLocal - att0.LastWrittenLocalPos).sqrMagnitude < 1e-7f)
                {
                    attAnimLocal -= att0.LastAppliedLocalOffset;
                }
                actualClewPos = att0.Transform.parent.TransformPoint(attAnimLocal) + reefDropDelta + clewShapeWorld;
            }
            else if (_clewBone != null)
            {
                actualClewPos = _clewBone.position + clewShapeWorld;
            }

            Vector3 clewFromPivot = actualClewPos - yardPivot;
            Vector3 eClewRaw = clewFromPivot - fixedYardAxis * Vector3.Dot(clewFromPivot, fixedYardAxis);
            float clewRadius = Mathf.Max(eClewRaw.magnitude, 0.5f);
            Vector3 eClew = eClewRaw.sqrMagnitude > 0.0001f
                ? (eClewRaw / eClewRaw.magnitude)
                : Vector3.Cross(sailUp, fixedYardAxis).normalized;

            // Orient fixedYardAxis strictly against sailUp (NEVER wind!) so Cross(fixedYardAxis, eClew) == +nPos
            if (Vector3.Dot(Vector3.Cross(fixedYardAxis, eClew), sailUp) < 0f)
            {
                fixedYardAxis = -fixedYardAxis;
            }
            Vector3 nPos = Vector3.Cross(fixedYardAxis, eClew).normalized;
            SailNormalWorld = nPos;

            // 3) Symmetric signed sheet corridor [thetaMin, thetaMax] anchored to deck/bumkin block on BOTH tacks!
            float blockSignedDeg = 0f;
            if (_sheetOriginRef != null)
            {
                float clewOffsetN = Vector3.Dot(actualClewPos - _sheetOriginRef.position, nPos);
                float rawBlockDeg = -Mathf.Asin(Mathf.Clamp(clewOffsetN / clewRadius, -0.95f, 0.95f)) * Mathf.Rad2Deg;
                blockSignedDeg = Mathf.Clamp(rawBlockDeg, -Plugin.MaxTightenToBlockDeg.Value, Plugin.MaxTightenToBlockDeg.Value);
            }

            float maxEase = Plugin.MaxSheetEaseSwingDeg.Value;
            float boundA = Mathf.Lerp(blockSignedDeg, +maxEase, sheetEase);
            float boundB = Mathf.Lerp(blockSignedDeg, -maxEase, sheetEase);
            float thetaMin = Mathf.Min(boundA, boundB);
            float thetaMax = Mathf.Max(boundA, boundB);

            // 4) Nonlinear wing lift/drag polar + realistic sail twist (~0.50 * theta) + signed torque equilibrium
            Vector3 appWind = sail.apparentWind;
            float windMag = appWind.magnitude;
            float wN = Vector3.Dot(appWind, nPos);
            float wE = Vector3.Dot(appWind, eClew);

            // Good Tack vs Bad Tack: when wind blows from the mast side (pushing sail AWAY from mast) -> Good Tack (1.0)
            if (windMag > 0.2f)
            {
                Vector3 yardOffsetDir = (dipSide >= 0 ? 1f : -1f) * sailUp;
                float tackDot = Vector3.Dot(appWind / windMag, yardOffsetDir);
                TackQuality = Mathf.InverseLerp(-0.25f, 0.25f, tackDot);
            }
            else
            {
                TackQuality = 1f;
            }

            float heightMult = sail.windcenter != null
                ? Mathf.Lerp(0.8f, 1.4f, Mathf.InverseLerp(0f, 22f, sail.windcenter.position.y))
                : 1f;
            float shadowMult = sail.GetCurrentShadowMult();
            bool sunk = sail.damage != null && sail.damage.sunk;
            float envFactor = sunk ? 0f : (windMag * heightMult * shadowMult * unroll / 8.0f);

            float kWind = Plugin.WindTorqueGain.Value;
            float kGrav = Plugin.ClothWeightTorque.Value * Mathf.Max(unroll, 0.1f);
            float horizontalYardFactor = Mathf.Clamp01(Mathf.Abs(Vector3.Dot(eClew, Vector3.down)));
            float gravMultiplier = Mathf.Lerp(0.75f, 1.55f, horizontalYardFactor);

            // Dynamic luffing angles: flat tight sail holds attached flow closer to wind; bad tack luffs slightly earlier
            float badTackLuffShift = (1f - TackQuality) * 2.5f;
            float effLuffZero = Mathf.Lerp(Plugin.LuffZeroDeg.Value, Plugin.LuffZeroDeg.Value + 3f, sheetEase);
            float effLuffFull = Mathf.Max(effLuffZero + 3f, Mathf.Lerp(Plugin.LuffFullDeg.Value - 2f, Plugin.LuffFullDeg.Value + 3f, sheetEase) + badTackLuffShift);
            const float twistRatio = 0.50f;

            // Camber hint for monotonic bisection (final CamberAmount computed from actual pressure afterwards)
            float camberHint = SmoothRange(0f, 0.45f, sheetEase) * 0.7f;
            float sheetCapture = GetSheetCaptureFactor();

            float EvaluateAeroCoeff(float alphaDeg, float camber, out float attach)
            {
                attach = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(effLuffZero, effLuffFull, alphaDeg));
                if (attach <= 0.0001f) return 0f;

                // Cambered airfoil lift curve (strong at 14-26 deg close-hauled) blending smoothly to drag polar (26-90 deg)
                float liftCurve = Mathf.Sin(Mathf.Clamp01(alphaDeg / 26f) * (Mathf.PI * 0.5f)) * (0.76f + 0.14f * camber);
                float dragCurve = Mathf.Lerp(0.76f, 1.0f, Mathf.InverseLerp(22f, 90f, alphaDeg)) * (0.95f + 0.10f * camber);
                float stallBlend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(20f, 55f, alphaDeg));
                float polar = Mathf.Lerp(liftCurve, dragCurve, stallBlend);
                return polar * attach;
            }

            float EvaluateSignedWindState(float deg, float camber, out float alphaDeg, out float windSign, out float attach, out float cAero)
            {
                if (windMag < 0.05f || envFactor <= 0.0001f)
                {
                    alphaDeg = 0f;
                    windSign = 0f;
                    attach = 0f;
                    cAero = 0f;
                    return 0f;
                }
                float effRad = (deg * twistRatio) * Mathf.Deg2Rad;
                float wnSigned = wN * Mathf.Cos(effRad) - wE * Mathf.Sin(effRad);
                // Smooth continuous sign around wnSigned == 0 (eliminates wave-rocking hunting/jitter near head-to-wind!)
                windSign = Mathf.Clamp(wnSigned / 1.25f, -1f, 1f);
                alphaDeg = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(wnSigned) / windMag)) * Mathf.Rad2Deg;
                cAero = EvaluateAeroCoeff(alphaDeg, camber, out attach);
                float wideFactor = Mathf.InverseLerp(25f, 80f, alphaDeg);
                float wideSpill = Mathf.Lerp(1.0f, sheetCapture, wideFactor);
                return envFactor * cAero * wideSpill;
            }

            float EvaluateNetTorque(float deg)
            {
                float p = EvaluateSignedWindState(deg, camberHint, out _, out float wSign, out _, out _);
                float grav = kGrav * gravMultiplier * Mathf.Sin(deg * Mathf.Deg2Rad);
                return wSign * kWind * p - grav;
            }

            float thetaEq;
            float sheetTension;
            float halfSpan = 0.5f * (thetaMax - thetaMin);

            if (unroll < 0.03f)
            {
                thetaEq = 0f;
                sheetTension = 0f;
            }
            else if (halfSpan < 0.5f)
            {
                thetaEq = 0.5f * (thetaMin + thetaMax);
                float pTight = EvaluateSignedWindState(thetaEq, camberHint, out _, out _, out _, out _);
                sheetTension = 0.12f + kWind * pTight;
            }
            else
            {
                float netAtMax = EvaluateNetTorque(thetaMax);
                float netAtMin = EvaluateNetTorque(thetaMin);
                if (netAtMax >= 0f)
                {
                    thetaEq = thetaMax;
                    sheetTension = netAtMax;
                }
                else if (netAtMin <= 0f)
                {
                    thetaEq = thetaMin;
                    sheetTension = -netAtMin;
                }
                else
                {
                    // Strictly monotonic root on [thetaMin, thetaMax] via 8-step bisection
                    float lo = thetaMin;
                    float hi = thetaMax;
                    for (int iter = 0; iter < 8; iter++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (EvaluateNetTorque(mid) > 0f) lo = mid;
                        else hi = mid;
                    }
                    thetaEq = 0.5f * (lo + hi);
                    sheetTension = 0f;
                }

                if (sheetEase < 0.06f && sheetTension < 0.12f)
                {
                    sheetTension = 0.12f;
                }
            }

            // While dipping across the mast, pull sail smoothly toward 0° so it clears the mast cleanly
            if (IsDipping)
            {
                thetaEq = Mathf.Lerp(thetaEq, 0f, Mathf.Sin(_dipAnimProgress * Mathf.PI));
            }

            // 4b) Unified 3D Clew Equilibrium Solver (3-sphere PBD: Peak T, Tack K, Sheet Block B)
            // Unifies aerodynamic swing, gravity droop, camber foreshortening, and sheet-block pull into ONE 3D clew point C,
            // then decomposes C cleanly into Armature rotation around fixedYardAxis + in-plane _clewBone offset.
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            Vector3 deckUp = sail.shipRigidbody != null ? sail.shipRigidbody.transform.up : Vector3.up;
            Vector3 peakPos = (_hasExactYardExtremes && _visualRoot != null)
                ? _visualRoot.TransformPoint(_peakInVis)
                : (_yardTopRef != null ? _yardTopRef.position : (yardPivot + fixedYardAxis * 3f));
            Vector3 tackPos = (_hasExactYardExtremes && _visualRoot != null)
                ? _visualRoot.TransformPoint(_tackInVis)
                : (2f * yardPivot - peakPos);
            float baseLeechLen = Mathf.Max((actualClewPos - peakPos).magnitude, 0.4f);
            float baseFootLen = Mathf.Max((actualClewPos - tackPos).magnitude, 0.4f);

            // Show the active windward/leeward stop in telemetry
            SheetStopDeg = (wN >= 0f) ? thetaMax : thetaMin;

            // Evaluate aerodynamic state at current swing angle for live outputs & force direction
            float curPressure = EvaluateSignedWindState(CurrentSwingDeg, CamberAmount, out float curAlphaDeg, out float curWindSign, out float curAttach, out float curAero);
            EffectiveAlphaDeg = curAlphaDeg;
            AerodynamicPressure = curPressure;
            AerodynamicPolar = curAero;

            // Real aerodynamic luffing with symmetric heavy-canvas smoothing (no sudden drop into luffing or snap out of it!)
            float rawLuff = (windMag > 0.5f && unroll >= 0.1f) ? Mathf.Clamp01(1f - curAttach) : 0f;
            float luffTau = (rawLuff < _smoothedLuff) ? 0.75f : 0.65f;
            _smoothedLuff = Mathf.Lerp(_smoothedLuff, rawLuff, 1f - Mathf.Exp(-dt / luffTau));
            LuffIntensity = _smoothedLuff;

            // Camber (belly fullness) forms under real aerodynamic pressure when the sheet is eased
            float easeBellyFactor = SmoothRange(0.02f, 0.30f, sheetEase);
            CamberAmount = Mathf.Clamp01(curPressure * 1.45f) * easeBellyFactor;

            // Real 3D normal of twisted sail projected onto boat deck plane
            float curEffRad = (CurrentSwingDeg * twistRatio) * Mathf.Deg2Rad;
            float forceSide = curWindSign >= 0f ? 1f : -1f;
            Vector3 realNormal = forceSide * (nPos * Mathf.Cos(curEffRad) - eClew * Mathf.Sin(curEffRad));
            realNormal.Normalize();
            RealSwungNormal = realNormal;
            Vector3 horizNormal = Vector3.ProjectOnPlane(realNormal, deckUp);
            HorizontalForceScale = Mathf.Clamp(horizNormal.magnitude, 0.25f, 1.0f);
            Vector3 normalDirDeck = horizNormal.sqrMagnitude > 0.0001f ? horizNormal.normalized : (forceSide * nPos);

            // True Lift (perpendicular to apparent wind) + Drag (parallel to apparent wind) aerodynamic vector model!
            // Couples angle of attack, camber (induced drag upwind / cup drag downwind), aspect ratio, yard pitch, and tack quality.
            float aspectRatio = Mathf.Clamp(GetAspectRatio(), 0.50f, 2.00f);
            float aspectLog = Mathf.Clamp(Mathf.Log(aspectRatio), -0.7f, 0.7f);
            float pitchSigned = GetPitchNormalizedSigned();

            // Lift coefficient C_L: peaks in attached flow (14-28 deg), boosted by modest reaching camber & high AR, penalized by Bad Tack
            float reachCamberBoost = SmoothRange(0.0f, 0.40f, CamberAmount) * (1f - SmoothRange(0.45f, 0.95f, CamberAmount) * 0.55f);
            float arLiftFactor = 1f + aspectLog * 0.14f * Plugin.AspectRatioPhysicsStrength.Value;
            float pitchLiftFactor = 1f + pitchSigned * Plugin.PitchUpwindBonus.Value;
            float tackLiftFactor = 1f - (1f - TackQuality) * Plugin.BadTackUpwindPenalty.Value;
            float liftStallDrop = 1f - SmoothRange(36f, 82f, curAlphaDeg);
            float cl = Mathf.Sin(Mathf.Clamp01(curAlphaDeg / 26f) * (Mathf.PI * 0.5f))
                     * (0.90f + 0.14f * reachCamberBoost)
                     * arLiftFactor * pitchLiftFactor * tackLiftFactor * liftStallDrop * curAttach;

            // Drag coefficient C_D: parasitic/luffing + induced drag (using true physical sail AR ≈ 3.2 * relativeAR so L/D ≈ 4.5-6.0 upwind!) + downwind bluff cup
            float cdParasitic = Mathf.Lerp(0.055f, 0.15f, LuffIntensity) + (1f - TackQuality) * 0.045f;
            float physicalAR = Mathf.Clamp(3.2f * aspectRatio * Mathf.Lerp(0.82f, 1.18f, yardPitch), 1.5f, 7.5f);
            float cdInduced = (cl * cl) / (Mathf.PI * 0.80f * physicalAR) * (1f + 1.15f * CamberAmount);

            float cupAngleFactor = SmoothRange(22f, 84f, curAlphaDeg) * curAttach;
            float bellyCupBoost = 1f + CamberAmount * Plugin.CamberDownwindBellyBonus.Value;
            float pitchCupBoost = 1f + (pitchSigned < 0f ? (-pitchSigned) * Plugin.PitchDownwindDriveBonus.Value : 0f);
            float cdCup = 0.88f * cupAngleFactor * bellyCupBoost * pitchCupBoost;
            float cd = cdParasitic + cdInduced + cdCup;

            // Combine Lift + Drag vectors in the deck plane
            Vector3 appWindDeck = Vector3.ProjectOnPlane(sail.apparentWind, deckUp);
            Vector3 eDrag = appWindDeck.sqrMagnitude > 1e-4f ? appWindDeck.normalized : normalDirDeck;
            Vector3 liftProj = Vector3.ProjectOnPlane(normalDirDeck, eDrag);
            Vector3 eLift = liftProj.sqrMagnitude > 1e-4f
                ? liftProj.normalized
                : (Vector3.Cross(deckUp, eDrag).normalized * forceSide);
            Vector3 cTotal = eLift * cl + eDrag * cd;

            LiftCoeff = cl;
            DragCoeff = cd;
            AeroForceMag = (windMag > 0.05f && !sunk) ? Mathf.Clamp(cTotal.magnitude, 0f, 1.45f) : 0f;
            HorizontalForceDir = cTotal.sqrMagnitude > 1e-4f ? cTotal.normalized : normalDirDeck;

            // Visual stall / over-bellied upwind indicator for intuitive Unity Cloth feedback
            float overSheetStall = SmoothRange(36f, 62f, curAlphaDeg) * (1f - SmoothRange(0.15f, 0.45f, sheetEase));
            float overBelliedUpwind = (1f - SmoothRange(16f, 28f, curAlphaDeg)) * SmoothRange(0.50f, 0.90f, CamberAmount);
            StallIntensity = (windMag > 0.8f && unroll >= 0.1f && curAttach > 0.25f)
                ? Mathf.Clamp01(Mathf.Max(overSheetStall, overBelliedUpwind))
                : 0f;

            HasValidAerodynamics = unroll >= 0.03f;

            // Organic luffing sway wave fed into the 3D clew target
            float luffWanderDeg = 0f;
            float maxFlutterAmp = Plugin.LuffClewFlutterDeg.Value;
            if (!IsDipping && maxFlutterAmp > 0.05f && LuffIntensity > 0.10f && windMag > 0.8f && unroll > 0.1f && halfSpan > 2.0f)
            {
                float windFactor = Mathf.Clamp01(windMag / 12f);
                float t = Time.time * Mathf.Lerp(0.65f, 1.15f, windFactor) + _luffPhaseOffset;
                float wave = Mathf.Sin(t * 1.7f) * 0.6f + Mathf.Sin(t * 2.9f + 1.3f) * 0.4f;
                float amp = Mathf.Min(halfSpan * 0.30f, maxFlutterAmp) * LuffIntensity * windFactor;
                luffWanderDeg = wave * amp;
            }

            float seedDeg = Mathf.Clamp(thetaEq + luffWanderDeg, thetaMin, thetaMax);
            Quaternion seedRot = Quaternion.AngleAxis(seedDeg, fixedYardAxis);
            Vector3 cTarget = yardPivot + seedRot * (actualClewPos - yardPivot);

            // True horizontality of the WOODEN YARD itself (0.0 = steep/upright yard, 1.0 = flat horizontal yard)
            float yardVert = Mathf.Abs(Vector3.Dot(fixedYardAxis, deckUp));
            float yardIsHoriz = 1f - SmoothRange(0.20f, 0.55f, yardVert);
            float uprightWeight = 1f - yardIsHoriz;
            YardHorizDebug = yardIsHoriz;

            // Real 3D sheet sphere centered at deck/bumkin block B (_sheetOriginRef)
            // Compute physically reachable cTightHauled first so sheetLenMin NEVER exceeds sail edge geometry!
            bool hasBlock = _sheetOriginRef != null;
            Vector3 blockPos = hasBlock ? _sheetOriginRef.position : yardPivot;
            float sheetLenMin = 0f;
            float sheetLenMax = 0f;
            float sheetLen = 100f;
            Vector3 cTight = actualClewPos;
            Vector3 cTightHauled = actualClewPos;
            if (hasBlock)
            {
                cTight = yardPivot + Quaternion.AngleAxis(blockSignedDeg, fixedYardAxis) * (actualClewPos - yardPivot);
                cTightHauled = cTight;
                float naturalBlockDist = Vector3.Distance(cTight, blockPos);
                if (uprightWeight > 0.01f && Plugin.SheetTightPullRatio.Value > 0.005f)
                {
                    float targetPullDist = Mathf.Max(0.35f, naturalBlockDist * (1f - Plugin.SheetTightPullRatio.Value * uprightWeight));
                    Vector3 toBlockH = blockPos - cTightHauled;
                    if (toBlockH.magnitude > targetPullDist && toBlockH.sqrMagnitude > 1e-4f)
                    {
                        cTightHauled = blockPos - toBlockH.normalized * targetPullDist;
                    }
                    // Keep cTightHauled strictly reachable on the inextensible sail edges!
                    for (int k = 0; k < 6; k++)
                    {
                        Vector3 fromPeakH = cTightHauled - peakPos;
                        if (fromPeakH.magnitude > baseLeechLen && fromPeakH.sqrMagnitude > 1e-4f)
                            cTightHauled = peakPos + fromPeakH.normalized * baseLeechLen;
                        Vector3 fromTackH = cTightHauled - tackPos;
                        if (fromTackH.magnitude > baseFootLen && fromTackH.sqrMagnitude > 1e-4f)
                            cTightHauled = tackPos + fromTackH.normalized * baseFootLen;
                    }
                }

                Vector3 cPosMax = yardPivot + Quaternion.AngleAxis(thetaMax, fixedYardAxis) * (actualClewPos - yardPivot);
                Vector3 cNegMax = yardPivot + Quaternion.AngleAxis(thetaMin, fixedYardAxis) * (actualClewPos - yardPivot);
                float hauledMinDist = Vector3.Distance(cTightHauled, blockPos);
                sheetLenMin = Mathf.Lerp(hauledMinDist, naturalBlockDist, yardIsHoriz);
                sheetLenMax = Mathf.Max(naturalBlockDist + 0.05f, Mathf.Max(Vector3.Distance(cPosMax, blockPos), Vector3.Distance(cNegMax, blockPos)));
                float easeCurve = Mathf.Pow(sheetEase, 0.65f);
                sheetLen = Mathf.Lerp(sheetLenMin, sheetLenMax, easeCurve);
            }

            // Single unified, heavily smoothed pressure ratio (0.0 = zero pressure/luffing, 1.0 = full taut high-pressure sail)
            // Capped slew-rate BOTH up (0.65/s) and down (0.65/s) so the sail NEVER snaps out OR drops suddenly!
            // Also account for:
            //   1) High cantilevered clew (e.g. vertical yard where clew sticks straight aft high above the tack -> needs strong wind to hold up!)
            //   2) Horizontal/heeled canopy gravity load (planeHoriz = |dot(realNormal, up)|)
            float hingeSlackNow = _angleCtrl != null ? _angleCtrl.GetSlack() : 0f;
            float fullLiftP = Mathf.Max(0.40f, Plugin.FullLiftPressure.Value);
            Vector3 footDir = (cTarget - tackPos).sqrMagnitude > 1e-4f
                ? (cTarget - tackPos).normalized
                : Vector3.forward;
            // True world-space upward foot slope sine: ~0.15..0.25 at normal neutral pitch (untouched!),
            // ~0.80..0.90 when yard is vertical and clew is cantilevered high in the air.
            float footUpSin = Vector3.Dot(footDir, Vector3.up);
            float clewCantilever = SmoothRange(0.30f, 0.82f, footUpSin);
            _lastClewCantilever = clewCantilever;
            float planeHoriz = Mathf.Abs(Vector3.Dot(RealSwungNormal, Vector3.up));
            float tightHold = Mathf.Clamp01(1f - sheetEase / 0.12f) * (1f - hingeSlackNow);

            float effFullLiftP = fullLiftP * (1f + 0.90f * clewCantilever + 0.25f * planeHoriz * (1f - tightHold));
            float rawLift = SmoothRange(effFullLiftP * 0.08f, effFullLiftP * 1.85f, curPressure);
            float rawSupport = rawLift * (1f - _smoothedLuff * 0.90f);
            float expSupport = Mathf.Lerp(_smoothedAeroSupport, rawSupport, 1f - Mathf.Exp(-dt / 0.70f));
            _smoothedAeroSupport = Mathf.MoveTowards(_smoothedAeroSupport, expSupport, dt * 0.65f);

            float aeroSupport = _smoothedAeroSupport;
            float unloadFactor = (!IsDipping && unroll > 0.15f) ? Mathf.Clamp01(1f - aeroSupport) : 0f;
            UnloadDebug = unloadFactor;

            // Active block haul-down applies ONLY to upright yards and stays constant at fixed sheetEase!
            float sheetPullFactor = (!IsDipping && unroll > 0.15f)
                ? Mathf.Clamp01(1f - sheetEase / 0.15f) * (1f - hingeSlackNow * 0.8f) * uprightWeight
                : 0f;

            if (!IsDipping && unroll > 0.15f)
            {
                float droopConfig = Plugin.LuffClewDroopAmount.Value;
                float camberConfig = Plugin.CamberClewForeshorten.Value;
                float allowedLeechStretch = Mathf.Max(
                    Plugin.LuffLeechStretch.Value * unloadFactor,
                    Plugin.SheetDownLeechStretch.Value * sheetPullFactor);
                float maxLeechLen = baseLeechLen * (1f + allowedLeechStretch);

                Vector3 cOpen = cTarget;

                // Point 0: C_taut (High P: flat sail, anchored strictly at constant tied length sheetLen)
                Vector3 cTaut = Vector3.Lerp(cOpen, cTightHauled, sheetPullFactor);
                if (hasBlock)
                {
                    Vector3 fromBlockTaut = cTaut - blockPos;
                    float dBlockTaut = fromBlockTaut.magnitude;
                    if (dBlockTaut > sheetLen && dBlockTaut > 1e-4f)
                    {
                        cTaut = blockPos + (fromBlockTaut / dBlockTaut) * sheetLen;
                    }
                }

                // Point 1: C_belly (Normal/Lower P: drops slightly downward + arcs sideways along the constant-length sheet sphere!)
                float yardAngleAbs = _hingeJoint != null ? Mathf.Abs(_hingeJoint.angle) : 0f;
                float planeAlign = 1f - SmoothRange(38f, 68f, yardAngleAbs);
                PlaneAlignDebug = planeAlign;
                float sheetEaseShape = Mathf.Lerp(0.75f, 1.0f, SmoothRange(0.0f, 0.14f, sheetEase))
                                     * (1f - SmoothRange(0.65f, 0.98f, sheetEase) * 0.55f);
                float bellyFrac = Mathf.Clamp01(camberConfig * 0.80f * planeAlign * uprightWeight * sheetEaseShape * unroll);

                // Downward drop creates real geometric room inside the constant sheetLen sphere so clew orbits smoothly sideways!
                // On a steep/vertical yard where clew is cantilevered high above the tack, gravity pulls the clew further down the leech arc.
                Vector3 bellyBase = Vector3.Lerp(cOpen, cTaut, sheetPullFactor * 0.65f);
                Vector3 cBellyInPlane = bellyBase;
                float extraCantileverDrop = clewCantilever * 0.42f * unroll;
                if (bellyFrac > 0.002f || extraCantileverDrop > 0.005f)
                {
                    Vector3 pulledInPlane = Vector3.Lerp(bellyBase, tackPos, bellyFrac * 0.45f)
                        - deckUp.normalized * (baseFootLen * (0.22f * bellyFrac + extraCantileverDrop));
                    Vector3 fromPeakInPlane = pulledInPlane - peakPos;
                    if (fromPeakInPlane.sqrMagnitude > 1e-4f)
                    {
                        cBellyInPlane = peakPos + fromPeakInPlane.normalized * baseLeechLen;
                    }
                }

                // Point 2: C_luff (Zero P: upright = vertical pendulum below Peak; horizontal = straight down preserving axialOffset!)
                Vector3 uprightPendulum = Vector3.Lerp(tackPos, peakPos - deckUp.normalized * maxLeechLen, Plugin.LuffClewDroopDownBias.Value);
                Vector3 horizHangDir = Vector3.ProjectOnPlane(-deckUp, fixedYardAxis);
                Vector3 axialOffset = fixedYardAxis * Vector3.Dot(actualClewPos - yardPivot, fixedYardAxis);
                Vector3 horizPendulum = horizHangDir.sqrMagnitude > 1e-4f
                    ? (yardPivot + axialOffset + horizHangDir.normalized * (clewRadius * 0.96f))
                    : cTaut;
                Vector3 rawLuffCorner = Vector3.Lerp(uprightPendulum, horizPendulum, yardIsHoriz);
                Vector3 cLuff = Vector3.Lerp(cBellyInPlane, rawLuffCorner, Mathf.Clamp01(droopConfig * unroll));

                // Two-stage smooth monotonic curve:
                //   - Stage 1 (u = 0.00 -> 0.45): High P (cTaut) -> Working belly (cBellyInPlane), ZERO gravity collapse!
                //   - Stage 2 (u = 0.45 -> 1.00): Working belly -> 3D gravity pendulum (cLuff) ONLY when pressure truly drops!
                float u = unloadFactor;
                float uBelly = SmoothRange(0.00f, 0.50f, u);
                float uCollapse = SmoothRange(0.45f, 1.00f, u);
                Vector3 cWorking = Vector3.Lerp(cTaut, cBellyInPlane, uBelly);
                cTarget = Vector3.Lerp(cWorking, cLuff, uCollapse);

                // Subtle canopy gravity sag on tilted/horizontal sails in light wind (before PBD sheet-sphere enforcement)
                float canopySagFrac = Mathf.Clamp01(planeHoriz * u * (1f - tightHold) * unroll);
                if (canopySagFrac > 0.005f)
                {
                    cTarget -= Vector3.up * (baseFootLen * 0.14f * canopySagFrac);
                }

                // Organic lateral clew & sheet-rope sway during luffing (stays strictly inside constant sheetLen PBD sphere!)
                if (LuffIntensity > 0.10f && windMag > 0.8f && halfSpan > 1.5f)
                {
                    float windFactor = Mathf.Clamp01(windMag / 10f);
                    float tl = Time.time * Mathf.Lerp(0.85f, 1.45f, windFactor) + _luffPhaseOffset;
                    float swayWave = Mathf.Sin(tl * 2.3f) * 0.65f + Mathf.Sin(tl * 3.9f + 1.3f) * 0.35f;
                    float slackAllowance = Mathf.Lerp(0.25f, 1.0f, SmoothRange(0.0f, 0.35f, sheetEase));
                    float swayDist = baseFootLen * 0.12f * LuffIntensity * windFactor * slackAllowance * unroll;
                    cTarget += nPos * (swayWave * swayDist);
                }

                // Asymmetric early-peaked leeward arc (active on tight/moderate sheets; fades out when sheetEase is wide open
                // on beam reach so the sail never J-hooks past thetaMax!):
                float tightArcScale = 1f - SmoothRange(0.25f, 0.75f, sheetEase);
                if (bellyFrac > 0.002f && tightArcScale > 0.005f && u > 0.01f && u < 0.995f)
                {
                    float arcEnvelope = SmoothRange(0.02f, 0.28f, u) * Mathf.Pow(1f - u, 1.4f);
                    float lateralFrac = Mathf.Min(1.15f * bellyFrac * arcEnvelope * tightArcScale, 0.38f);
                    Vector3 leewardNormal = curWindSign * (seedRot * nPos);
                    cTarget += leewardNormal * (baseFootLen * lateralFrac);
                }

                // STRICT constant tied sheet rope length (NEVER stretches longer than sheetLen!)
                float effectiveSheetLen = sheetLen;

                float minLeechLen = baseLeechLen * 0.65f;
                float maxFootCompress = Mathf.Clamp(Mathf.Max(0.25f, Mathf.Max(droopConfig * 0.90f, camberConfig * 0.65f)), 0.25f, 0.90f);
                float minFootLen = baseFootLen * (1f - maxFootCompress);
                float maxFootLen = baseFootLen;
                float sheetConstraintPull = 0f;

                for (int iter = 0; iter < 8; iter++)
                {
                    // Constraint 1: Leech (Peak -> Clew)
                    Vector3 fromPeak = cTarget - peakPos;
                    float dPeak = fromPeak.magnitude;
                    if (dPeak > 1e-4f)
                    {
                        if (dPeak > maxLeechLen) cTarget = peakPos + (fromPeak / dPeak) * maxLeechLen;
                        else if (dPeak < minLeechLen) cTarget = peakPos + (fromPeak / dPeak) * minLeechLen;
                    }

                    // Constraint 2: Foot (Tack -> Clew)
                    Vector3 fromTack = cTarget - tackPos;
                    float dTack = fromTack.magnitude;
                    if (dTack > 1e-4f)
                    {
                        if (dTack > maxFootLen) cTarget = tackPos + (fromTack / dTack) * maxFootLen;
                        else if (dTack < minFootLen) cTarget = tackPos + (fromTack / dTack) * minFootLen;
                    }

                    // Constraint 3: Sheet rope LAST (Block B -> Clew strictly <= sheetLen!)
                    if (hasBlock)
                    {
                        Vector3 fromBlock = cTarget - blockPos;
                        float dBlock = fromBlock.magnitude;
                        if (dBlock > effectiveSheetLen && dBlock > 1e-4f)
                        {
                            sheetConstraintPull += (dBlock - effectiveSheetLen);
                            cTarget = blockPos + (fromBlock / dBlock) * effectiveSheetLen;
                        }
                    }
                }

                if (sheetConstraintPull > 0.005f)
                {
                    sheetTension = Mathf.Max(sheetTension, Mathf.Clamp01(sheetConstraintPull * 1.5f) * (0.15f + kWind * curPressure));
                }
            }

            SheetTension = sheetTension;

            // 5) Unified 3D 2nd-order spring-damper in VisualRoot local space (C1-smooth, immune to boat turning/rolling!)
            Transform stateFrame = _visualRoot != null ? _visualRoot : sail.transform;
            Vector3 cTargetVis = stateFrame.InverseTransformPoint(cTarget);
            if (!_hasClewVisState)
            {
                _clewVisPos = cTargetVis;
                _clewVisVel = Vector3.zero;
                _hasClewVisState = true;
            }
            else
            {
                float pressureLoad = Mathf.Clamp01(aeroSupport);
                float stiffness = IsDipping ? 22f : Mathf.Lerp(4.2f, 9.0f, pressureLoad);
                float dampingRatio = IsDipping ? 0.90f : Mathf.Lerp(0.92f, 1.00f, pressureLoad);
                float dampingCoeff = 2f * dampingRatio * Mathf.Sqrt(stiffness);

                float maxClewSpeed = IsDipping ? 12f : Mathf.Max(2.2f, clewRadius * 0.60f);
                Vector3 acc3D = stiffness * (cTargetVis - _clewVisPos) - dampingCoeff * _clewVisVel;
                _clewVisVel = Vector3.ClampMagnitude(_clewVisVel + acc3D * dt, maxClewSpeed);
                _clewVisPos += _clewVisVel * dt;
            }

            Vector3 cWorld = stateFrame.TransformPoint(_clewVisPos);
            if (hasBlock && !IsDipping && unroll > 0.15f)
            {
                Vector3 fromBlockWorld = cWorld - blockPos;
                float dWorldBlock = fromBlockWorld.magnitude;
                if (dWorldBlock > sheetLen && dWorldBlock > 1e-4f)
                {
                    cWorld = blockPos + (fromBlockWorld / dWorldBlock) * sheetLen;
                }
            }

            // 6) Exact 2-Bone Decomposition: Armature rotates ONLY around wooden yard (fixedYardAxis),
            // while remaining in-plane 3D offset goes to _clewBone + _sheetAttachments (zero Tack/Peak detachment!)
            Vector3 rVec = cWorld - yardPivot;
            Vector3 rPerp = rVec - fixedYardAxis * Vector3.Dot(rVec, fixedYardAxis);
            float visualSwingDeg = CurrentSwingDeg;
            if (rPerp.sqrMagnitude > 1e-4f)
            {
                visualSwingDeg = Mathf.Atan2(Vector3.Dot(rPerp, nPos), Vector3.Dot(rPerp, eClew)) * Mathf.Rad2Deg;
            }
            visualSwingDeg = Mathf.Clamp(visualSwingDeg, thetaMin, thetaMax);
            CurrentSwingDeg = visualSwingDeg;

            Quaternion swingRot = Quaternion.AngleAxis(visualSwingDeg, fixedYardAxis);
            Vector3 cRigidSwung = yardPivot + swingRot * (actualClewPos - yardPivot);
            Vector3 inPlaneSwungDelta = cWorld - cRigidSwung;
            Vector3 preSwingClewDelta = Quaternion.Inverse(swingRot) * inPlaneSwungDelta;
            _currentDroopFactor = Mathf.Clamp01(preSwingClewDelta.magnitude / Mathf.Max(baseFootLen * 0.45f, 0.25f));

            // 6) Rotate _armature by swingRot (keeping the cloth clew 100% synced with the sheet rope),
            // while BL_StaticLuffBone (bones[2] on _visualRoot) keeps the curved luff edge welded 0.000m to the curved wooden yard!
            if (hasClewBone)
            {
                Vector3 totalBoneDelta = reefDropDelta + ((reefBoneFix + preSwingClewDelta) / _clewBoneWeight);
                if (totalBoneDelta.sqrMagnitude > 1e-7f)
                {
                    Vector3 targetLocalClew = _clewBone.parent.InverseTransformPoint(clewWorldBaseBone + totalBoneDelta);
                    _clewBone.localPosition = targetLocalClew;
                    _lastAppliedClewLocalOffset = targetLocalClew - clewAnimLocalPos;
                    _lastWrittenClewLocalPos = targetLocalClew;
                    _hasWrittenClew = true;
                }
                else if (_hasWrittenClew)
                {
                    _clewBone.localPosition = clewAnimLocalPos;
                    _lastAppliedClewLocalOffset = Vector3.zero;
                    _lastWrittenClewLocalPos = clewAnimLocalPos;
                    _hasWrittenClew = false;
                }
            }

            if (Mathf.Abs(visualSwingDeg) > 0.01f)
            {
                _armature.position = yardPivot + swingRot * (_armature.position - yardPivot);
                _armature.rotation = swingRot * _armature.rotation;
            }

            for (int i = 0; i < _sheetAttachments.Count; i++)
            {
                SheetAttachmentEntry entry = _sheetAttachments[i];
                if (entry.Transform == null || entry.Transform.parent == null) continue;

                Vector3 attAnimLocal = entry.Transform.localPosition;
                if (entry.HasWritten && (attAnimLocal - entry.LastWrittenLocalPos).sqrMagnitude < 1e-7f)
                {
                    attAnimLocal -= entry.LastAppliedLocalOffset;
                }

                Vector3 attBaseWorld = entry.Transform.parent.TransformPoint(attAnimLocal) + reefDropDelta + clewShapeWorld + preSwingClewDelta;
                Vector3 attSwungWorld = Mathf.Abs(visualSwingDeg) > 0.01f
                    ? yardPivot + swingRot * (attBaseWorld - yardPivot)
                    : attBaseWorld;

                Vector3 attTargetLocal = entry.Transform.parent.InverseTransformPoint(attSwungWorld);
                entry.Transform.localPosition = attTargetLocal;
                entry.LastAppliedLocalOffset = attTargetLocal - attAnimLocal;
                entry.LastWrittenLocalPos = attTargetLocal;
                entry.HasWritten = true;
            }

            // 7) Real physical sheet rope slack from 3D block distance (L_sheet - |C - B|) + HingeJoint slack
            float altSlack = 0f;
            if (hasBlock && sheetLen > 0.25f)
            {
                float curBlockDist = Vector3.Distance(cWorld, blockPos);
                altSlack = Mathf.Clamp01((sheetLen - curBlockDist) / Mathf.Max(sheetLen * 0.55f, 0.45f));
            }
            else if (halfSpan > 1f)
            {
                float distToStop = Mathf.Min(
                    Mathf.Max(0f, thetaMax - visualSwingDeg),
                    Mathf.Max(0f, visualSwingDeg - thetaMin));
                altSlack = Mathf.Clamp01(distToStop / halfSpan);
            }
            float targetAltSlack = Mathf.Clamp(altSlack * 0.56f * unroll, 0f, 0.56f);
            float hingeSlack = _angleCtrl != null ? _angleCtrl.GetSlack() * 0.56f : 0f;
            float targetTotalSlack = Mathf.Clamp(Mathf.Max(hingeSlack, targetAltSlack), 0f, 0.56f);

            _smoothedRopeSlack = Mathf.Lerp(_smoothedRopeSlack, targetTotalSlack, Mathf.Clamp01(dt * 4.5f));
            SheetSlackAmount = _smoothedRopeSlack;

            if (SheetRopeEffect != null)
            {
                SheetRopeEffect.currentRopeLength = 1f;
                SheetRopeEffect.totalRopeLength = Mathf.Clamp(1f - _smoothedRopeSlack, 0.44f, 1.0f);
            }
        }

        private static readonly HashSet<int> LoggedPrefabs = new HashSet<int>();

        private void LogHierarchy()
        {
            if (!LoggedPrefabs.Add(sail.prefabIndex)) return;

            var sb = new StringBuilder();
            sb.AppendLine($"[BetterLateens] === Lateen Sail Dump: '{sail.sailName}' (prefabIndex={sail.prefabIndex}) ===");
            sb.AppendLine($"  VisualRoot={(_visualRoot ? _visualRoot.name : "null")}, Armature={(_armature ? _armature.name : "null")}");
            sb.AppendLine($"  YardCenter={(_yardCenterRef ? _yardCenterRef.name : "null")}, YardTop={(_yardTopRef ? _yardTopRef.name : "null")}");
            sb.AppendLine($"  SheetOrigin={(_sheetOriginRef ? _sheetOriginRef.name : "null")}, SheetRopeEffect={(SheetRopeEffect ? SheetRopeEffect.name : "null")}");
            DumpChildrenRecursive(sail.transform, 1, sb);
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static void DumpChildrenRecursive(Transform t, int depth, StringBuilder sb)
        {
            if (t == null || depth > 5) return;
            string indent = new string(' ', depth * 2);
            for (int i = 0; i < t.childCount; i++)
            {
                Transform c = t.GetChild(i);
                MeshFilter mf = c.GetComponent<MeshFilter>();
                MeshRenderer mr = c.GetComponent<MeshRenderer>();
                SkinnedMeshRenderer smr = c.GetComponent<SkinnedMeshRenderer>();
                string meshInfo = "";
                if (mf != null && mf.sharedMesh != null) meshInfo += $" MF='{mf.sharedMesh.name}'(v={mf.sharedMesh.vertexCount},sub={mf.sharedMesh.subMeshCount})";
                if (mr != null) meshInfo += " [MR]";
                if (smr != null) meshInfo += " [SMR]";
                sb.AppendLine($"{indent}- {c.name} lPos={c.localPosition} lRot={c.localEulerAngles}{meshInfo}");
                DumpChildrenRecursive(c, depth + 1, sb);
            }
        }
    }
}
