using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    /// <summary>
    /// Deforms ONLY the free clew corner of a lateen sail's SkinnedMeshRenderer in Shipyard
    /// without touching or scaling the wooden yard, using linear distance-from-yard weights.
    /// Preserves Unity Cloth.coefficients (yard pins) across mesh swaps and cloth refreshes.
    /// </summary>
    internal class LateenClewShaper
    {
        private static readonly FieldInfo ReefAnimField = AccessTools.Field(typeof(ReefEffectAnimUniversal), "anim");

        private class ColSubEntry
        {
            public Transform Transform;
            public Vector3 BaseLocalPos;
            public Vector3 BaseLocalScale;
            public Vector3 DeltaPerAftLocal;
            public Vector3 DeltaPerUpLocal;
        }

        private readonly Sail _sail;
        private readonly LateenTrimState _trim;
        private readonly Transform _visualRoot;
        private readonly Transform _yardCenterRef;
        private readonly Transform _yardTopRef;
        private readonly Transform _clewAttRef;

        private bool _prepared;
        private bool _hasClonedMesh;
        private int _clewVertIdx = -1;
        private SkinnedMeshRenderer _smr;
        private Mesh _baseMesh;
        private Mesh _clonedMesh;
        private Matrix4x4[] _baseBindposes;
        private BoneWeight[] _baseWeights;
        private ClothSkinningCoefficient[] _baseCoefficients;
        private Vector3[] _baseVerts;
        private Vector3[] _workVerts;
        private Vector3[] _deltaPerAft;
        private Vector3[] _deltaPerUp;

        private Vector3 _aVis;
        private Vector3 _cVis;
        private Vector3 _eClewPerp = Vector3.right;
        private float _hClew = 4f;
        private Vector3 _axisAftVis = Vector3.right;
        private Vector3 _axisUpVis = Vector3.up;
        private float _baseFootLength = 1f;
        private float _baseLeechHeight = 1f;

        private readonly List<ColSubEntry> _colSubs = new List<ColSubEntry>();

        public float ClewAft { get; private set; }
        public float ClewUp { get; private set; }

        public float MinClewAft => -0.45f * _hClew;
        public float MaxClewAft => 0.90f * _hClew;
        public float MinClewUp => -0.60f * _hClew;
        public float MaxClewUp => 0.55f * _hClew;
        public float StepSize => Mathf.Clamp(_hClew * 0.045f, 0.12f, 0.45f);

        public Vector3 AxisAftVis => _axisAftVis;
        public Vector3 AxisUpVis => _axisUpVis;

        public LateenClewShaper(Sail sail, LateenTrimState trim, Transform visualRoot, Transform yardCenterRef, Transform yardTopRef, Transform clewAttRef)
        {
            _sail = sail;
            _trim = trim;
            _visualRoot = visualRoot;
            _yardCenterRef = yardCenterRef;
            _yardTopRef = yardTopRef;
            _clewAttRef = clewAttRef;
        }

        public void EnsurePreparedForUI()
        {
            if (!_prepared)
            {
                PrepareBaseline();
            }
        }

        public Vector3 GetClewLocalOffset()
        {
            if (!_prepared || (Mathf.Abs(ClewAft) < 0.0001f && Mathf.Abs(ClewUp) < 0.0001f))
            {
                return Vector3.zero;
            }
            return _axisAftVis * ClewAft + _axisUpVis * ClewUp;
        }

        public float GetShapedAspectRatio()
        {
            if (!_prepared) return 1f;
            float effFoot = Mathf.Max(0.4f, _baseFootLength + ClewAft);
            float effLeech = Mathf.Max(0.4f, _baseLeechHeight - ClewUp);
            float baseRatio = _baseLeechHeight / Mathf.Max(0.4f, _baseFootLength);
            float curRatio = effLeech / effFoot;
            return Mathf.Clamp(curRatio / Mathf.Max(0.1f, baseRatio), 0.45f, 2.2f);
        }

        public void SetClewOffset(float aft, float up, bool refreshClothAndShipyard)
        {
            // Avoid cloning mesh at all if sail has never been shaped and target is (0, 0)
            if (!_hasClonedMesh && Mathf.Abs(aft) < 0.0005f && Mathf.Abs(up) < 0.0005f)
            {
                ClewAft = 0f;
                ClewUp = 0f;
                return;
            }

            if (!_prepared && !PrepareBaseline())
            {
                return;
            }

            float clampedAft = Mathf.Clamp(aft, MinClewAft, MaxClewAft);
            float clampedUp = Mathf.Clamp(up, MinClewUp, MaxClewUp);

            // Prevent the clew corner from crossing too close to (or past) the wooden yard line
            Vector3 desiredDelta = _axisAftVis * clampedAft + _axisUpVis * clampedUp;
            float newPerpDist = Vector3.Dot((_cVis + desiredDelta) - _aVis, _eClewPerp);
            float minPerpDist = 0.28f * _hClew;
            if (newPerpDist < minPerpDist)
            {
                Vector3 corrected = desiredDelta + _eClewPerp * (minPerpDist - newPerpDist);
                clampedAft = Mathf.Clamp(Vector3.Dot(corrected, _axisAftVis), MinClewAft, MaxClewAft);
                clampedUp = Mathf.Clamp(Vector3.Dot(corrected, _axisUpVis), MinClewUp, MaxClewUp);
            }

            ClewAft = clampedAft;
            ClewUp = clampedUp;

            // Capture original cloth pin coefficients BEFORE Unity resets them on sharedMesh reassignment!
            if (_baseCoefficients == null && _sail.cloth != null)
            {
                _baseCoefficients = CopyCoefficients(_sail.cloth.coefficients);
            }

            // Create a fresh Mesh instance (new InstanceID!) every time the shape changes so Unity 2019 NvCloth
            // is forced to discard the old fabric and cook brand-new rest edge lengths matching the shaped vertices!
            Mesh oldCloned = _clonedMesh;
            _clonedMesh = Object.Instantiate(_baseMesh);
            _clonedMesh.name = _baseMesh.name + "_ClewShaped";
            _hasClonedMesh = true;

            int count = _baseVerts.Length;
            for (int i = 0; i < count; i++)
            {
                _workVerts[i] = _baseVerts[i] + _deltaPerAft[i] * ClewAft + _deltaPerUp[i] * ClewUp;
            }

            _clonedMesh.vertices = _workVerts;
            _clonedMesh.RecalculateBounds();
            _clonedMesh.RecalculateNormals();

            _smr.sharedMesh = _clonedMesh;
            _smr.localBounds = _clonedMesh.bounds;

            if (oldCloned != null && oldCloned != _baseMesh)
            {
                Object.Destroy(oldCloned);
            }

            // Immediately restore yard pin coefficients right after sharedMesh assignment
            ApplyBaseCoefficientsNow();

            // Update shipyard collision sub-colliders near the clew (and trim oversized vanilla box padding when shaped
            // so OBSTRUCTED matches the actual visual sailcloth instead of firing ~1m above the railing!)
            bool isShaped = Mathf.Abs(ClewAft) > 0.02f || Mathf.Abs(ClewUp) > 0.02f;
            for (int i = 0; i < _colSubs.Count; i++)
            {
                ColSubEntry sub = _colSubs[i];
                if (sub.Transform != null)
                {
                    sub.Transform.localPosition = sub.BaseLocalPos
                        + sub.DeltaPerAftLocal * ClewAft
                        + sub.DeltaPerUpLocal * ClewUp;
                    sub.Transform.localScale = isShaped ? (sub.BaseLocalScale * 0.65f) : sub.BaseLocalScale;
                }
            }

            // Recompute sail area (and price) directly from the updated sharedMesh
            _sail.SetSailArea();

            if (refreshClothAndShipyard && !GameState.currentlyLoading)
            {
                _trim?.RefreshClothWithCoefficients(_baseCoefficients, fullToggle: true);

                if (GameState.currentShipyard != null)
                {
                    SailConnections conns = _sail.GetComponent<SailConnections>();
                    if (conns != null && conns.colChecker != null && !_sail.IsInstalled())
                    {
                        conns.colChecker.RunColCheck();
                    }
                    ShipyardUI.instance?.UpdateDescriptionText();
                    GameState.currentShipyard.UpdateOrder();
                }
            }
            else if (_baseCoefficients != null)
            {
                // During LoadGame, ReefEffectAnimUniversal.Start() will toggle cloth.enabled -> ensure pins are re-applied after!
                _trim?.RefreshClothWithCoefficients(_baseCoefficients, fullToggle: false);
            }
        }

        /// <summary>
        /// Returns the exact current world position of the clew corner vertex on the shaped sail mesh,
        /// so Shipyard preview keeps sail_rope_att__angle_ 100% glued to the visual corner with zero drift.
        /// </summary>
        public bool TryGetCurrentClewVertexWorldPos(out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (!_hasClonedMesh || _clewVertIdx < 0 || _smr == null || _workVerts == null) return false;

            Vector3 localPos = _workVerts[_clewVertIdx];
            Transform[] bones = _smr.bones;
            if (bones != null && _baseBindposes != null && _baseWeights != null
                && bones.Length > 0 && _baseBindposes.Length == bones.Length && _clewVertIdx < _baseWeights.Length)
            {
                BoneWeight bw = _baseWeights[_clewVertIdx];
                Vector3 p = Vector3.zero;
                float totalW = 0f;
                if (bw.weight0 > 0f && bw.boneIndex0 >= 0 && bw.boneIndex0 < bones.Length && bones[bw.boneIndex0] != null)
                {
                    p += (bones[bw.boneIndex0].localToWorldMatrix * _baseBindposes[bw.boneIndex0]).MultiplyPoint3x4(localPos) * bw.weight0;
                    totalW += bw.weight0;
                }
                if (bw.weight1 > 0f && bw.boneIndex1 >= 0 && bw.boneIndex1 < bones.Length && bones[bw.boneIndex1] != null)
                {
                    p += (bones[bw.boneIndex1].localToWorldMatrix * _baseBindposes[bw.boneIndex1]).MultiplyPoint3x4(localPos) * bw.weight1;
                    totalW += bw.weight1;
                }
                if (bw.weight2 > 0f && bw.boneIndex2 >= 0 && bw.boneIndex2 < bones.Length && bones[bw.boneIndex2] != null)
                {
                    p += (bones[bw.boneIndex2].localToWorldMatrix * _baseBindposes[bw.boneIndex2]).MultiplyPoint3x4(localPos) * bw.weight2;
                    totalW += bw.weight2;
                }
                if (bw.weight3 > 0f && bw.boneIndex3 >= 0 && bw.boneIndex3 < bones.Length && bones[bw.boneIndex3] != null)
                {
                    p += (bones[bw.boneIndex3].localToWorldMatrix * _baseBindposes[bw.boneIndex3]).MultiplyPoint3x4(localPos) * bw.weight3;
                    totalW += bw.weight3;
                }
                if (totalW > 1e-4f)
                {
                    worldPos = p / totalW;
                    return true;
                }
            }

            worldPos = _smr.transform.localToWorldMatrix.MultiplyPoint3x4(localPos);
            return true;
        }

        /// <summary>
        /// Evaluates the exact world-space displacement of the shaped clew vertex under the current Animator bone pose
        /// (1 vertex skinning evaluation per frame, zero mesh mutation) so LateenTrimState can cancel Animator's
        /// reefing rotation/scale on bones[1] to 0.000m precision.
        /// </summary>
        public Vector3 MeasureCurrentAnimClewShapeDeltaWorld()
        {
            if (!_hasClonedMesh || _clewVertIdx < 0 || _smr == null || _baseVerts == null || _workVerts == null)
            {
                return Vector3.zero;
            }
            if (Mathf.Abs(ClewAft) < 0.0005f && Mathf.Abs(ClewUp) < 0.0005f)
            {
                return Vector3.zero;
            }

            Vector3 localDelta = _workVerts[_clewVertIdx] - _baseVerts[_clewVertIdx];
            Transform[] bones = _smr.bones;
            if (bones != null && _baseBindposes != null && _baseWeights != null
                && bones.Length > 0 && _baseBindposes.Length == bones.Length && _clewVertIdx < _baseWeights.Length)
            {
                BoneWeight bw = _baseWeights[_clewVertIdx];
                Vector3 worldDelta = Vector3.zero;
                if (bw.weight0 > 0f && bw.boneIndex0 >= 0 && bw.boneIndex0 < bones.Length && bones[bw.boneIndex0] != null)
                {
                    Matrix4x4 m0 = bones[bw.boneIndex0].localToWorldMatrix * _baseBindposes[bw.boneIndex0];
                    worldDelta += m0.MultiplyVector(localDelta) * bw.weight0;
                }
                if (bw.weight1 > 0f && bw.boneIndex1 >= 0 && bw.boneIndex1 < bones.Length && bones[bw.boneIndex1] != null)
                {
                    Matrix4x4 m1 = bones[bw.boneIndex1].localToWorldMatrix * _baseBindposes[bw.boneIndex1];
                    worldDelta += m1.MultiplyVector(localDelta) * bw.weight1;
                }
                if (bw.weight2 > 0f && bw.boneIndex2 >= 0 && bw.boneIndex2 < bones.Length && bones[bw.boneIndex2] != null)
                {
                    Matrix4x4 m2 = bones[bw.boneIndex2].localToWorldMatrix * _baseBindposes[bw.boneIndex2];
                    worldDelta += m2.MultiplyVector(localDelta) * bw.weight2;
                }
                if (bw.weight3 > 0f && bw.boneIndex3 >= 0 && bw.boneIndex3 < bones.Length && bones[bw.boneIndex3] != null)
                {
                    Matrix4x4 m3 = bones[bw.boneIndex3].localToWorldMatrix * _baseBindposes[bw.boneIndex3];
                    worldDelta += m3.MultiplyVector(localDelta) * bw.weight3;
                }
                return worldDelta;
            }

            return _smr.transform.localToWorldMatrix.MultiplyVector(localDelta);
        }

        private void ApplyBaseCoefficientsNow()
        {
            if (_sail == null || _sail.cloth == null || _baseCoefficients == null) return;
            ClothSkinningCoefficient[] cur = _sail.cloth.coefficients;
            if (cur != null && cur.Length == _baseCoefficients.Length)
            {
                _sail.cloth.coefficients = CopyCoefficients(_baseCoefficients);
            }
        }

        internal static ClothSkinningCoefficient[] CopyCoefficients(ClothSkinningCoefficient[] src)
        {
            if (src == null) return null;
            var copy = new ClothSkinningCoefficient[src.Length];
            System.Array.Copy(src, copy, src.Length);
            return copy;
        }

        public void Dispose()
        {
            if (_clonedMesh != null)
            {
                Object.Destroy(_clonedMesh);
                _clonedMesh = null;
                _hasClonedMesh = false;
            }
        }

        private bool PrepareBaseline()
        {
            if (_sail == null || _sail.cloth == null || _visualRoot == null) return false;

            _smr = _sail.cloth.GetComponent<SkinnedMeshRenderer>();
            if (_smr == null || _smr.sharedMesh == null) return false;

            // Save original Cloth.coefficients (yard pins with maxDistance = 0) BEFORE any mesh swap!
            if (_baseCoefficients == null)
            {
                _baseCoefficients = CopyCoefficients(_sail.cloth.coefficients);
            }

            _baseMesh = _smr.sharedMesh;
            _baseVerts = _baseMesh.vertices;
            if (_baseVerts == null || _baseVerts.Length == 0) return false;

            _workVerts = new Vector3[_baseVerts.Length];
            _deltaPerAft = new Vector3[_baseVerts.Length];
            _deltaPerUp = new Vector3[_baseVerts.Length];

            // Temporarily evaluate Animator at fully unreefed pose (0f) so bones & clew are in exact base pose
            ReefEffectAnimUniversal reefAnim = _sail.GetComponent<ReefEffectAnimUniversal>();
            Animator anim = null;
            string clipName = "ArmatureAction";
            int layer = 0;
            bool restoredAnim = false;

            if (reefAnim != null)
            {
                anim = reefAnim.overrideAnimator != null
                    ? reefAnim.overrideAnimator
                    : (ReefAnimField?.GetValue(reefAnim) as Animator);
                if (anim == null && _sail.transform.parent != null)
                {
                    anim = _sail.transform.parent.GetComponent<Animator>();
                }
                if (anim == null)
                {
                    anim = _visualRoot.GetComponent<Animator>();
                }
                if (!string.IsNullOrEmpty(reefAnim.clipName))
                {
                    clipName = reefAnim.clipName;
                }
                layer = reefAnim.layer;

                if (anim != null && anim.isActiveAndEnabled && anim.runtimeAnimatorController != null)
                {
                    anim.Play(clipName, layer, 0f);
                    anim.Update(0f);
                    restoredAnim = true;
                }
            }

            try
            {
                Matrix4x4 visWorldToLocal = _visualRoot.worldToLocalMatrix;

                // 1) Precompute per-bone skinning matrices in VisualRoot space FIRST so we can measure the EXACT
                // cloth Tack -> Peak edge (w1 <= 0.02f) instead of offset furledSail!
                Transform[] bones = _smr.bones;
                Matrix4x4[] bindposes = _baseMesh.bindposes;
                BoneWeight[] weights = _baseMesh.boneWeights;
                _baseBindposes = bindposes;
                _baseWeights = weights;
                bool hasSkin = bones != null && bindposes != null && weights != null
                    && bones.Length > 0 && bindposes.Length == bones.Length && weights.Length == _baseVerts.Length;

                Matrix4x4[] boneVisMatrices = null;
                if (hasSkin)
                {
                    boneVisMatrices = new Matrix4x4[bones.Length];
                    for (int b = 0; b < bones.Length; b++)
                    {
                        boneVisMatrices[b] = bones[b] != null
                            ? (visWorldToLocal * bones[b].localToWorldMatrix * bindposes[b])
                            : Matrix4x4.identity;
                    }
                }

                Matrix4x4 smrToVis = visWorldToLocal * _smr.transform.localToWorldMatrix;
                Matrix4x4 visToSmr = smrToVis.inverse;

                Vector3 refCenterVis = _yardCenterRef != null
                    ? visWorldToLocal.MultiplyPoint3x4(_yardCenterRef.position)
                    : Vector3.zero;
                Vector3 refTopVis = _yardTopRef != null
                    ? visWorldToLocal.MultiplyPoint3x4(_yardTopRef.position)
                    : (refCenterVis + Vector3.up);
                Vector3 cVis = _clewAttRef != null
                    ? visWorldToLocal.MultiplyPoint3x4(_clewAttRef.position)
                    : (refCenterVis + Vector3.right + Vector3.down);

                // Scan skinned vertices to find exact cloth Peak/Tack along the wooden yard (w1 <= 0.02f) and exact _clewVertIdx
                Vector3 approxYardDir = (refTopVis - refCenterVis);
                approxYardDir = approxYardDir.sqrMagnitude > 1e-5f ? approxYardDir.normalized : Vector3.up;

                float minYardProj = float.MaxValue;
                float maxYardProj = float.MinValue;
                Vector3 exactTackVis = refCenterVis;
                Vector3 exactPeakVis = refTopVis;
                bool foundYardVerts = false;
                float bestClewDistSq = float.MaxValue;
                _clewVertIdx = -1;

                Vector3[] pVisAll = new Vector3[_baseVerts.Length];
                Matrix4x4[] mVisAll = new Matrix4x4[_baseVerts.Length];
                for (int i = 0; i < _baseVerts.Length; i++)
                {
                    Matrix4x4 mVis = hasSkin ? BlendSkinMatrix(boneVisMatrices, weights[i]) : smrToVis;
                    Vector3 pVis = mVis.MultiplyPoint3x4(_baseVerts[i]);
                    mVisAll[i] = mVis;
                    pVisAll[i] = pVis;

                    float dClewSq = (pVis - cVis).sqrMagnitude;
                    if (dClewSq < bestClewDistSq)
                    {
                        bestClewDistSq = dClewSq;
                        _clewVertIdx = i;
                    }

                    if (hasSkin)
                    {
                        BoneWeight bw = weights[i];
                        float w1 = 0f;
                        if (bw.boneIndex0 == 1) w1 += bw.weight0;
                        if (bw.boneIndex1 == 1) w1 += bw.weight1;
                        if (bw.boneIndex2 == 1) w1 += bw.weight2;
                        if (bw.boneIndex3 == 1) w1 += bw.weight3;
                        if (w1 <= 0.02f)
                        {
                            float proj = Vector3.Dot(pVis - refCenterVis, approxYardDir);
                            if (proj < minYardProj) { minYardProj = proj; exactTackVis = pVis; foundYardVerts = true; }
                            if (proj > maxYardProj) { maxYardProj = proj; exactPeakVis = pVis; foundYardVerts = true; }
                        }
                    }
                }

                // 2) Derive exact 2D sail-plane axes from true cloth Tack -> Peak (locks wClew == 0.000 along entire yard!)
                Vector3 aVis = foundYardVerts ? exactTackVis : refCenterVis;
                Vector3 tVis = foundYardVerts ? exactPeakVis : refTopVis;

                Vector3 uYard = (tVis - aVis);
                if (uYard.sqrMagnitude < 1e-5f) return false;
                uYard.Normalize();

                Vector3 cFromA = cVis - aVis;
                Vector3 dClew = cFromA - uYard * Vector3.Dot(cFromA, uYard);
                float hClew = dClew.magnitude;
                if (hClew < 0.05f) return false;
                Vector3 eClewPerp = dClew / hClew;

                _aVis = aVis;
                _cVis = cVis;
                _eClewPerp = eClewPerp;
                _hClew = hClew;

                Vector3 sailPlaneNormal = Vector3.Cross(uYard, eClewPerp);
                if (sailPlaneNormal.sqrMagnitude < 1e-5f) return false;
                sailPlaneNormal.Normalize();

                // Boat deck "up" projected onto the sail plane -> guarantees Clew Up/Down is vertical and in-plane
                Vector3 boatUpWorld = _sail.shipRigidbody != null ? _sail.shipRigidbody.transform.up : Vector3.up;
                Vector3 boatUpVis = visWorldToLocal.MultiplyVector(boatUpWorld);
                Vector3 upInPlane = Vector3.ProjectOnPlane(boatUpVis, sailPlaneNormal);
                if (upInPlane.sqrMagnitude < 1e-5f)
                {
                    upInPlane = tVis - cVis;
                }
                upInPlane.Normalize();
                if (Vector3.Dot(upInPlane, tVis - cVis) < 0f)
                {
                    upInPlane = -upInPlane;
                }
                _axisUpVis = upInPlane;

                // +axisAftVis is strictly horizontal in the sail plane, pointing from yard toward clew (aft)
                Vector3 aftInPlane = Vector3.Cross(sailPlaneNormal, _axisUpVis).normalized;
                if (Vector3.Dot(aftInPlane, cVis - aVis) < 0f)
                {
                    aftInPlane = -aftInPlane;
                }
                _axisAftVis = aftInPlane;

                _baseFootLength = Mathf.Max(0.8f, Mathf.Abs(Vector3.Dot(cVis - aVis, _axisAftVis)));
                _baseLeechHeight = Mathf.Max(0.8f, Mathf.Abs(Vector3.Dot(tVis - cVis, _axisUpVis)));

                for (int i = 0; i < _baseVerts.Length; i++)
                {
                    Matrix4x4 mVis = mVisAll[i];
                    Vector3 pVis = pVisAll[i];
                    float wClew = Mathf.Clamp01(Vector3.Dot(pVis - aVis, eClewPerp) / hClew);

                    if (wClew <= 0.005f)
                    {
                        _deltaPerAft[i] = Vector3.zero;
                        _deltaPerUp[i] = Vector3.zero;
                        continue;
                    }

                    Matrix4x4 invMVis = Mathf.Abs(mVis.determinant) > 1e-6f ? mVis.inverse : visToSmr;
                    _deltaPerAft[i] = invMVis.MultiplyVector(_axisAftVis * wClew);
                    _deltaPerUp[i] = invMVis.MultiplyVector(_axisUpVis * wClew);
                }

                // 3) Cache shipyard colChecker sub-colliders near the clew corner using colChecker's LOCAL coords
                // (never world sub.position, because RunColCheck teleports colChecker to y=1000f and sweeps -89..+89 deg!)
                _colSubs.Clear();
                SailConnections conns = _sail.GetComponent<SailConnections>();
                if (conns != null && conns.colChecker != null)
                {
                    Transform checkerRoot = conns.colChecker.transform;
                    Vector3 aftSailSpace = _sail.transform.InverseTransformVector(_visualRoot.TransformVector(_axisAftVis));
                    Vector3 upSailSpace = _sail.transform.InverseTransformVector(_visualRoot.TransformVector(_axisUpVis));
                    Vector3 checkerScale = checkerRoot.localScale;
                    float sx = Mathf.Abs(checkerScale.x) > 1e-4f ? checkerScale.x : 1f;
                    float sy = Mathf.Abs(checkerScale.y) > 1e-4f ? checkerScale.y : 1f;
                    float sz = Mathf.Abs(checkerScale.z) > 1e-4f ? checkerScale.z : 1f;

                    foreach (Transform sub in checkerRoot)
                    {
                        if (sub == null || sub.parent == null) continue;
                        // Clew/foot sub-colliders sit noticeably away from the yard origin (0,0,0) in colChecker local space
                        if (sub.localPosition.magnitude > 0.8f)
                        {
                            Vector3 aftLocal = new Vector3(aftSailSpace.x / sx, aftSailSpace.y / sy, aftSailSpace.z / sz) * 0.70f;
                            Vector3 upLocal = new Vector3(upSailSpace.x / sx, upSailSpace.y / sy, upSailSpace.z / sz) * 0.70f;
                            _colSubs.Add(new ColSubEntry
                            {
                                Transform = sub,
                                BaseLocalPos = sub.localPosition,
                                BaseLocalScale = sub.localScale,
                                DeltaPerAftLocal = aftLocal,
                                DeltaPerUpLocal = upLocal
                            });
                        }
                    }
                }

                _prepared = true;
                return true;
            }
            finally
            {
                if (restoredAnim && anim != null)
                {
                    anim.Play(clipName, layer, Mathf.Clamp01(1f - _sail.currentUnroll));
                    anim.Update(0f);
                }
            }
        }

        private static Matrix4x4 BlendSkinMatrix(Matrix4x4[] boneMatrices, BoneWeight bw)
        {
            Matrix4x4 m = new Matrix4x4();
            float totalW = bw.weight0 + bw.weight1 + bw.weight2 + bw.weight3;
            if (totalW < 1e-5f) return Matrix4x4.identity;

            if (bw.weight0 > 0f && bw.boneIndex0 >= 0 && bw.boneIndex0 < boneMatrices.Length)
                AddScaledMatrix(ref m, ref boneMatrices[bw.boneIndex0], bw.weight0);
            if (bw.weight1 > 0f && bw.boneIndex1 >= 0 && bw.boneIndex1 < boneMatrices.Length)
                AddScaledMatrix(ref m, ref boneMatrices[bw.boneIndex1], bw.weight1);
            if (bw.weight2 > 0f && bw.boneIndex2 >= 0 && bw.boneIndex2 < boneMatrices.Length)
                AddScaledMatrix(ref m, ref boneMatrices[bw.boneIndex2], bw.weight2);
            if (bw.weight3 > 0f && bw.boneIndex3 >= 0 && bw.boneIndex3 < boneMatrices.Length)
                AddScaledMatrix(ref m, ref boneMatrices[bw.boneIndex3], bw.weight3);
            return m;
        }

        private static void AddScaledMatrix(ref Matrix4x4 dst, ref Matrix4x4 src, float w)
        {
            dst.m00 += src.m00 * w; dst.m01 += src.m01 * w; dst.m02 += src.m02 * w; dst.m03 += src.m03 * w;
            dst.m10 += src.m10 * w; dst.m11 += src.m11 * w; dst.m12 += src.m12 * w; dst.m13 += src.m13 * w;
            dst.m20 += src.m20 * w; dst.m21 += src.m21 * w; dst.m22 += src.m22 * w; dst.m23 += src.m23 * w;
            dst.m30 += src.m30 * w; dst.m31 += src.m31 * w; dst.m32 += src.m32 * w; dst.m33 += src.m33 * w;
        }
    }
}
