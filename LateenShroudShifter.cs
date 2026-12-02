using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterLateens
{
    /// <summary>
    /// Universal manual "running shrouds" (съёмные ванты) for lateen sails across vanilla ships,
    /// ShipyardExpansion parts, and modded ships (San Juan, Sanbuq, Dhow).
    ///
    /// Player looks at the shroud base on the rail/mast (within 4.2m) and presses Alt+RMB
    /// (same prep requirements as yard dipping: yard within ±10° of mast & sail reefed <=50%)
    /// to cast off and shift the shrouds smoothly to the opposite rail using exact 3D reflection.
    ///
    /// On LoadGame and Shipyard exit, shrouds always sync strictly to the side OPPOSITE the yard (dipSide).
    /// </summary>
    internal sealed class LateenShroudShifter : IDisposable
    {
        private class ChildClothEntry
        {
            public Cloth Cloth;
            public Transform Transform;
            public Transform OrigParent;
            public Vector3 OrigLocalPosInShroud;
            public Quaternion OrigLocalRotInShroud;
            public Vector3 OrigLocalScale;
            public Vector3 OrigPosInOuterParent;
            public Vector3 MirroredPosInOuterParent;
            public Vector3 CenterPosInOuterParent;
            public Quaternion RotInOuterParent;
        }

        private class ShroudEntry
        {
            public Transform Transform;

            public Vector3 OrigLocalPos;
            public Quaternion OrigLocalRot;
            public Vector3 OrigLocalScale;

            public Vector3 MirroredLocalPos;
            public Quaternion MirroredLocalRot;
            public Vector3 MirroredLocalScale;

            public Vector3 CenterLocalPos;
            public Quaternion CenterLocalRot;

            // Local-space sample points along the reachable lower shroud ropes (rail to eye level)
            public Vector3[] LocalInteractPoints;

            // Any Unity Cloth children (e.g. shroud pennants / flags like 'flag (2)') that need positive lossyScale & ClearTransformMotion
            public ChildClothEntry[] ChildCloths;
        }

        private const float InteractMaxDistance = 4.6f;
        private const float InteractMaxAngleDeg = 24f;
        private const float ShiftDurationSeconds = 2.0f;

        private static readonly List<LateenShroudShifter> AllShifters = new List<LateenShroudShifter>();
        private static LateenShroudShifter _hoveredShifter;
        private static int _lastHoverFrame = -1;

        public static LateenShroudShifter HoveredShifter => _hoveredShifter;

        private readonly Sail _sail;
        private readonly LateenTrimState _trim;
        private readonly List<ShroudEntry> _entries = new List<ShroudEntry>();
        private bool _searched;
        private bool _wasInShipyard;
        private int _currentSide = 1; // +1 = vanilla original side (opposite vanilla yard), -1 = opposite mirrored side
        private bool _isShifting;
        private float _shiftProgress;
        private bool _playedCastOff;
        private bool _playedSetUp;
        private Vector3 _lastHoveredWorldPos;

        public bool HasShrouds
        {
            get
            {
                EnsureFound();
                return _entries.Count > 0;
            }
        }

        public bool IsShifting => _isShifting;
        public int CurrentSide => _currentSide;
        public LateenTrimState Trim => _trim;

        public LateenShroudShifter(Sail sail, LateenTrimState trim)
        {
            _sail = sail;
            _trim = trim;
            if (!AllShifters.Contains(this))
            {
                AllShifters.Add(this);
            }
        }

        /// <summary>
        /// Immediately snaps shrouds to the side strictly OPPOSITE the yard (dipSide: +1 = vanilla, -1 = dipped).
        /// Used on LoadGame and Shipyard exit so shrouds NEVER desync with the yard!
        /// </summary>
        public void SyncImmediate(int dipSide)
        {
            EnsureFound();
            _isShifting = false;
            _currentSide = dipSide >= 0 ? 1 : -1;
            bool mirrored = _currentSide < 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                ShroudEntry e = _entries[i];
                if (e.Transform == null) continue;
                e.Transform.localPosition = mirrored ? e.MirroredLocalPos : e.OrigLocalPos;
                e.Transform.localRotation = mirrored ? e.MirroredLocalRot : e.OrigLocalRot;
                e.Transform.localScale = mirrored ? e.MirroredLocalScale : e.OrigLocalScale;
                SyncChildCloths(e, mirrored, clearMotion: true);
            }
        }

        private static void SyncChildCloths(ShroudEntry e, bool mirrored, bool clearMotion)
        {
            if (e.ChildCloths == null || e.ChildCloths.Length == 0) return;
            for (int c = 0; c < e.ChildCloths.Length; c++)
            {
                ChildClothEntry cc = e.ChildCloths[c];
                if (cc.Transform == null) continue;
                // Reparented to shroud's outer parent (always positive scale!) so Unity 2019 NvCloth moves 100% natively!
                cc.Transform.localPosition = mirrored ? cc.MirroredPosInOuterParent : cc.OrigPosInOuterParent;
                cc.Transform.localRotation = cc.RotInOuterParent;
                if (clearMotion && cc.Cloth != null)
                {
                    cc.Cloth.ClearTransformMotion();
                }
            }
        }

        private static void LerpChildCloths(ShroudEntry e, Vector3 fromPosOffset, bool toCenter, bool fromCenter, bool targetMirrored, float t)
        {
            if (e.ChildCloths == null || e.ChildCloths.Length == 0) return;
            for (int c = 0; c < e.ChildCloths.Length; c++)
            {
                ChildClothEntry cc = e.ChildCloths[c];
                if (cc.Transform == null) continue;
                Vector3 fromPos = targetMirrored ? cc.OrigPosInOuterParent : cc.MirroredPosInOuterParent;
                Vector3 toPos = targetMirrored ? cc.MirroredPosInOuterParent : cc.OrigPosInOuterParent;
                if (toCenter)
                    cc.Transform.localPosition = Vector3.Lerp(fromPos, cc.CenterPosInOuterParent, t);
                else if (fromCenter)
                    cc.Transform.localPosition = Vector3.Lerp(cc.CenterPosInOuterParent, toPos, t);
                else
                    cc.Transform.localPosition = cc.CenterPosInOuterParent;
                cc.Transform.localRotation = cc.RotInOuterParent;
                if (cc.Cloth != null) cc.Cloth.ClearTransformMotion();
            }
        }

        private void RestoreChildClothParents()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                ShroudEntry e = _entries[i];
                if (e.ChildCloths == null) continue;
                for (int c = 0; c < e.ChildCloths.Length; c++)
                {
                    ChildClothEntry cc = e.ChildCloths[c];
                    if (cc.Transform == null || cc.OrigParent == null) continue;
                    cc.Transform.SetParent(cc.OrigParent, false);
                    cc.Transform.localPosition = cc.OrigLocalPosInShroud;
                    cc.Transform.localRotation = cc.OrigLocalRotInShroud;
                    cc.Transform.localScale = cc.OrigLocalScale;
                    if (cc.Cloth != null) cc.Cloth.ClearTransformMotion();
                }
            }
        }

        public bool TryStartManualShift(out string reason)
        {
            EnsureFound();
            if (_entries.Count == 0)
            {
                reason = null;
                return false;
            }
            if (_isShifting)
            {
                reason = "Shifting shrouds...";
                return false;
            }
            if (_trim != null && !_trim.CanDipNow(out reason))
            {
                return false;
            }

            _currentSide = -_currentSide;
            _shiftProgress = 0f;
            _isShifting = true;
            _playedCastOff = false;
            _playedSetUp = false;
            reason = null;
            return true;
        }

        public Vector3 GetInteractWorldPos()
        {
            if (_lastHoveredWorldPos.sqrMagnitude > 0.001f)
            {
                return _lastHoveredWorldPos;
            }
            if (_entries.Count > 0 && _entries[0].Transform != null && _entries[0].LocalInteractPoints != null && _entries[0].LocalInteractPoints.Length > 0)
            {
                return _entries[0].Transform.TransformPoint(_entries[0].LocalInteractPoints[0]);
            }
            return _sail != null ? _sail.transform.position : Vector3.zero;
        }

        public void UpdateManualShrouds()
        {
            if (_sail == null || !_sail.IsInstalled()) return;

            // In Shipyard: snap shrouds to clean vanilla pose so Shipyard parts never double-mirror,
            // and upon leaving Shipyard re-discover active shrouds and strictly sync opposite the yard (dipSide).
            if (GameState.currentShipyard != null)
            {
                if (!_wasInShipyard)
                {
                    _wasInShipyard = true;
                    _isShifting = false;
                    if (_searched && _entries.Count > 0)
                    {
                        SyncImmediate(1);
                        RestoreChildClothParents();
                    }
                }
                return;
            }
            else if (_wasInShipyard)
            {
                _wasInShipyard = false;
                _searched = false;
                _entries.Clear();
                SyncImmediate(_trim != null ? _trim.dipSide : 1);
            }

            UpdateGlobalHover();

            // Handle manual Alt+RMB on hovered shrouds (when not carrying a tack line!)
            if (_hoveredShifter == this && LateenTackVang.CarriedVang == null && Plugin.IsAltHeld() && Input.GetMouseButtonDown(1))
            {
                if (!TryStartManualShift(out string reason) && !string.IsNullOrEmpty(reason))
                {
                    NotificationUi.instance?.ShowNotification(reason);
                }
            }

            if (!_isShifting) return;

            _shiftProgress += Time.deltaTime / ShiftDurationSeconds;
            if (_shiftProgress >= 1f)
            {
                _shiftProgress = 1f;
                SyncImmediate(_currentSide);
                if (!_playedSetUp)
                {
                    _playedSetUp = true;
                    UISoundPlayer.instance?.PlayUISound(UISounds.winchClick, 0.45f, 1.15f);
                }
                return;
            }

            UpdateShiftAnimation(_shiftProgress, _currentSide);
        }

        private void UpdateShiftAnimation(float progress, int targetSide)
        {
            if (_entries.Count == 0) return;

            bool targetMirrored = targetSide < 0;

            if (progress < 0.30f)
            {
                if (!_playedCastOff && progress > 0.05f)
                {
                    _playedCastOff = true;
                    UISoundPlayer.instance?.PlayUISound(UISounds.buttonHover, 0.40f, 0.90f);
                }
                float t = Mathf.SmoothStep(0f, 1f, progress / 0.30f);
                for (int i = 0; i < _entries.Count; i++)
                {
                    ShroudEntry e = _entries[i];
                    if (e.Transform == null) continue;
                    Vector3 fromPos = targetMirrored ? e.OrigLocalPos : e.MirroredLocalPos;
                    Quaternion fromRot = targetMirrored ? e.OrigLocalRot : e.MirroredLocalRot;
                    Vector3 fromScale = targetMirrored ? e.OrigLocalScale : e.MirroredLocalScale;
                    e.Transform.localPosition = Vector3.Lerp(fromPos, e.CenterLocalPos, t);
                    e.Transform.localRotation = Quaternion.Slerp(fromRot, e.CenterLocalRot, t);
                    e.Transform.localScale = Vector3.Lerp(fromScale, new Vector3(fromScale.x * 0.15f, fromScale.y, fromScale.z), t);
                    LerpChildCloths(e, Vector3.zero, toCenter: true, fromCenter: false, targetMirrored: targetMirrored, t: t);
                }
            }
            else if (progress <= 0.70f)
            {
                float t = Mathf.SmoothStep(0f, 1f, (progress - 0.30f) / 0.40f);
                for (int i = 0; i < _entries.Count; i++)
                {
                    ShroudEntry e = _entries[i];
                    if (e.Transform == null) continue;
                    Vector3 fromScale = targetMirrored ? e.OrigLocalScale : e.MirroredLocalScale;
                    Vector3 toScale = targetMirrored ? e.MirroredLocalScale : e.OrigLocalScale;
                    e.Transform.localPosition = e.CenterLocalPos;
                    e.Transform.localRotation = e.CenterLocalRot;
                    Vector3 curScale = Vector3.Lerp(
                        new Vector3(fromScale.x * 0.15f, fromScale.y, fromScale.z),
                        new Vector3(toScale.x * 0.15f, toScale.y, toScale.z),
                        t);
                    e.Transform.localScale = curScale;
                    LerpChildCloths(e, Vector3.zero, toCenter: false, fromCenter: false, targetMirrored: targetMirrored, t: t);
                }
            }
            else
            {
                float t = Mathf.SmoothStep(0f, 1f, (progress - 0.70f) / 0.30f);
                for (int i = 0; i < _entries.Count; i++)
                {
                    ShroudEntry e = _entries[i];
                    if (e.Transform == null) continue;
                    Vector3 toPos = targetMirrored ? e.MirroredLocalPos : e.OrigLocalPos;
                    Quaternion toRot = targetMirrored ? e.MirroredLocalRot : e.OrigLocalRot;
                    Vector3 toScale = targetMirrored ? e.MirroredLocalScale : e.OrigLocalScale;
                    e.Transform.localPosition = Vector3.Lerp(e.CenterLocalPos, toPos, t);
                    e.Transform.localRotation = Quaternion.Slerp(e.CenterLocalRot, toRot, t);
                    e.Transform.localScale = Vector3.Lerp(new Vector3(toScale.x * 0.15f, toScale.y, toScale.z), toScale, t);
                    LerpChildCloths(e, Vector3.zero, toCenter: false, fromCenter: true, targetMirrored: targetMirrored, t: t);
                }
            }
        }

        private static void UpdateGlobalHover()
        {
            if (_lastHoverFrame == Time.frameCount) return;
            _lastHoverFrame = Time.frameCount;
            _hoveredShifter = null;

            Transform cam = Camera.main != null ? Camera.main.transform : null;
            if (cam == null || GameState.currentShipyard != null) return;
            if (LateenTackVang.HoveredVang != null || LateenTackVang.CarriedVang != null) return;

            float bestScore = float.MaxValue;
            for (int i = 0; i < AllShifters.Count; i++)
            {
                LateenShroudShifter s = AllShifters[i];
                if (s == null || s._sail == null || !s._sail.IsInstalled() || s._isShifting) continue;
                s.EnsureFound();
                if (s._entries.Count == 0) continue;

                for (int eIdx = 0; eIdx < s._entries.Count; eIdx++)
                {
                    ShroudEntry e = s._entries[eIdx];
                    if (e.Transform == null || e.LocalInteractPoints == null) continue;
                    for (int pIdx = 0; pIdx < e.LocalInteractPoints.Length; pIdx++)
                    {
                        Vector3 p = e.Transform.TransformPoint(e.LocalInteractPoints[pIdx]);
                        Vector3 toP = p - cam.position;
                        float dist = toP.magnitude;
                        if (dist > InteractMaxDistance || dist < 0.25f) continue;

                        float angle = Vector3.Angle(cam.forward, toP / dist);
                        if (angle > InteractMaxAngleDeg) continue;

                        float score = angle + dist * 2f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            _hoveredShifter = s;
                            s._lastHoveredWorldPos = p;
                        }
                    }
                }
            }
        }

        private void EnsureFound()
        {
            if (_searched || _sail == null || _sail.shipRigidbody == null) return;
            _searched = true;

            Transform boatRoot = _sail.shipRigidbody.transform;
            Transform myMast = _sail.transform.parent;
            if (myMast == null) return;

            BoatRefs boatRefs = boatRoot.GetComponent<BoatRefs>();
            Mast[] allMasts = boatRefs != null ? boatRefs.masts : null;

            Vector3 boatRight = boatRoot.right.normalized;
            Vector3 boatUp = boatRoot.up.normalized;
            Vector3 boatFwd = boatRoot.forward.normalized;
            Vector3 myMastPos = myMast.position;

            var matchedTransforms = new HashSet<Transform>();
            var portCandidates = new List<Transform>();
            var stbdCandidates = new List<Transform>();
            bool hasSymmetricDoubleShroud = false;

            Vector3 myMastUp = GetMastUpDir(myMast, boatUp);

            foreach (MeshRenderer mr in boatRoot.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (mr == null || !mr.enabled) continue;
                Transform t = mr.transform;

                // Pure component-based exclusion (ZERO name/keyword checks!):
                // Skip sails, ship items, interactive buttons/winches, and dynamic rope effects
                if (t.GetComponentInParent<Sail>() != null) continue;
                if (t.GetComponentInParent<ShipItem>() != null) continue;
                if (t.GetComponentInParent<GoPointerButton>() != null) continue;
                if (t.GetComponentInParent<RopeController>() != null) continue;
                if (t.GetComponentInParent<RopeEffect>() != null) continue;
                if (HasAncestorInSet(t, matchedTransforms, boatRoot)) continue;

                MeshFilter mf = t.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Mesh mesh = mf.sharedMesh;

                float minLat, maxLat, centerLat;
                Vector3 botWorldCenter, topWorldCenter;
                string rejectReason = null;

                if (mesh.isReadable && mesh.vertexCount >= 6)
                {
                    if (!AnalyzeReadableShroudMesh(
                        t, mesh, boatRoot.position, myMastPos, boatRight, boatUp, boatFwd,
                        out minLat, out maxLat, out centerLat, out botWorldCenter, out topWorldCenter, out rejectReason))
                    {
                        LogShroudSkipIfRelevant(t, _sail.sailName, rejectReason);
                        continue;
                    }
                }
                else
                {
                    // Non-readable AssetBundle mesh (e.g. ShipyardExpansion custom masts): pure geometry AABB analysis!
                    if (!AnalyzeBoundsShroudMesh(
                        t, mesh.bounds, boatRoot.position, myMastPos, boatRight, boatUp,
                        out minLat, out maxLat, out centerLat, out botWorldCenter, out topWorldCenter, out rejectReason))
                    {
                        LogShroudSkipIfRelevant(t, _sail.sailName, rejectReason);
                        continue;
                    }
                }

                // Check mast ownership: direct child of myMast OR shroud top/base matches myMast (handles raked masts up to 45°!)
                bool isChildOfMyMast = t.IsChildOf(myMast);
                float myAxisDist = DistPointToAxis(topWorldCenter, myMastPos, myMastUp);
                float myBotForeAftDist = Mathf.Abs(Vector3.Dot(botWorldCenter - myMastPos, boatFwd));
                float myScore = Mathf.Min(myAxisDist, myBotForeAftDist + 0.6f);
                if (!isChildOfMyMast && myAxisDist > 3.2f && myBotForeAftDist > 2.8f)
                {
                    LogShroudSkipIfRelevant(t, _sail.sailName, $"too far from mast (axisDist={myAxisDist:F2}, botFA={myBotForeAftDist:F2})");
                    continue;
                }

                bool closestToMyMast = true;
                if (!isChildOfMyMast && allMasts != null)
                {
                    for (int m = 0; m < allMasts.Length; m++)
                    {
                        Mast other = allMasts[m];
                        if (other == null || other.transform == myMast) continue;
                        if (!other.gameObject.activeInHierarchy) continue;
                        if (other.sails == null || other.sails.Count == 0) continue;
                        // Skip bowsprits/stays by geometry (angle from vertical > 45°)
                        Vector3 otherUp = GetMastUpDir(other.transform, boatUp);
                        if (Vector3.Angle(otherUp, boatUp) > 45f) continue;
                        float otherAxisDist = DistPointToAxis(topWorldCenter, other.transform.position, otherUp);
                        float otherBotForeAft = Mathf.Abs(Vector3.Dot(botWorldCenter - other.transform.position, boatFwd));
                        float otherScore = Mathf.Min(otherAxisDist, otherBotForeAft + 0.6f);
                        if (otherScore < myScore - 0.15f)
                        {
                            closestToMyMast = false;
                            break;
                        }
                    }
                }
                if (!closestToMyMast)
                {
                    LogShroudSkipIfRelevant(t, _sail.sailName, $"closer to another mast (myScore={myScore:F2})");
                    continue;
                }

                float mastOverlapTol = 0.70f;
                if (minLat < -mastOverlapTol && maxLat > mastOverlapTol)
                {
                    // Single mesh spanning BOTH rails -> symmetric double shrouds on this mast!
                    LogShroudSkipIfRelevant(t, _sail.sailName, $"symmetric double shrouds (minLat={minLat:F2}, maxLat={maxLat:F2})");
                    hasSymmetricDoubleShroud = true;
                    continue;
                }

                if (maxLat < mastOverlapTol && centerLat < -0.15f)
                {
                    matchedTransforms.Add(t);
                    portCandidates.Add(t);
                }
                else if (minLat > -mastOverlapTol && centerLat > 0.15f)
                {
                    matchedTransforms.Add(t);
                    stbdCandidates.Add(t);
                }
                else
                {
                    LogShroudSkipIfRelevant(t, _sail.sailName, $"centered/ambiguous lat (min={minLat:F2}, max={maxLat:F2}, avg={centerLat:F2})");
                }
            }

            List<Transform> chosen = null;
            if (!hasSymmetricDoubleShroud)
            {
                if (portCandidates.Count > 0 && stbdCandidates.Count == 0)
                {
                    chosen = portCandidates;
                }
                else if (stbdCandidates.Count > 0 && portCandidates.Count == 0)
                {
                    chosen = stbdCandidates;
                }
            }

            if (chosen == null) return;

            for (int i = 0; i < chosen.Count; i++)
            {
                Transform t = chosen[i];
                Transform p = t.parent;
                MeshFilter mf = t.GetComponent<MeshFilter>();
                Bounds lb = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds : new Bounds();

                // Exact 3D reflection across the boat's vertical symmetry plane
                Vector3 origWorldPos = t.position;
                Vector3 mirroredWorldPos = boatRoot.position + Reflect(origWorldPos - boatRoot.position, boatRight);
                Vector3 centerWorldPos = 0.5f * (origWorldPos + mirroredWorldPos);

                Vector3 rFwd = Reflect(t.forward, boatRight);
                Vector3 rUp = Reflect(t.up, boatRight);
                Quaternion mirroredWorldRot = Quaternion.LookRotation(rFwd, rUp);

                Vector3 midFwd = t.forward + rFwd;
                Vector3 midUp = t.up + rUp;
                Quaternion centerWorldRot = (midFwd.sqrMagnitude > 1e-4f && midUp.sqrMagnitude > 1e-4f)
                    ? Quaternion.LookRotation(midFwd.normalized, midUp.normalized)
                    : t.rotation;

                Vector3 mirroredLocalPos = p != null ? p.InverseTransformPoint(mirroredWorldPos) : mirroredWorldPos;
                Vector3 centerLocalPos = p != null ? p.InverseTransformPoint(centerWorldPos) : centerWorldPos;
                Quaternion mirroredLocalRot = p != null ? (Quaternion.Inverse(p.rotation) * mirroredWorldRot) : mirroredWorldRot;
                Quaternion centerLocalRot = p != null ? (Quaternion.Inverse(p.rotation) * centerWorldRot) : centerWorldRot;

                Vector3 origScale = t.localScale;
                Vector3 mirroredScale = new Vector3(-origScale.x, origScale.y, origScale.z);

                // Compute reachable interaction points right on the outer rail/shroud ropes (rail, eye level, upper reach)
                Vector3[] localInteractPts = FindShroudInteractPoints(t, mf != null ? mf.sharedMesh : null, lb, myMastPos, boatRight, boatUp);

                // Find any Cloth flags/pennants attached to this shroud:
                //   1) Direct children of t (e.g. Dhow's 'short_s/flag_low')
                //   2) Direct siblings under a shroud wrapper container (e.g. ShipyardExpansion's 'sanbuq_foremast_shrouds1/flag (2)')
                // Reparent them to the shroud's outer parent p (always positive scale!) so Unity 2019 NvCloth moves cleanly across the mast!
                var clothCandidates = new List<Cloth>();
                Cloth[] childRaw = t.GetComponentsInChildren<Cloth>(true);
                if (childRaw != null) clothCandidates.AddRange(childRaw);
                if (p != null && p != myMast && p != boatRoot)
                {
                    for (int sIdx = 0; sIdx < p.childCount; sIdx++)
                    {
                        Transform sib = p.GetChild(sIdx);
                        if (sib == null || sib == t || !sib.gameObject.activeInHierarchy) continue;
                        if (sib.GetComponentInParent<Sail>() != null) continue;
                        Cloth sibCloth = sib.GetComponent<Cloth>();
                        if (sibCloth != null && !clothCandidates.Contains(sibCloth))
                        {
                            clothCandidates.Add(sibCloth);
                        }
                    }
                }

                ChildClothEntry[] childCloths = null;
                if (clothCandidates.Count > 0 && p != null)
                {
                    var ccList = new List<ChildClothEntry>(clothCandidates.Count);
                    for (int c = 0; c < clothCandidates.Count; c++)
                    {
                        Cloth cl = clothCandidates[c];
                        if (cl == null || cl.transform == t) continue;
                        Transform ct = cl.transform;
                        Transform origParent = ct.parent;
                        Vector3 origLocalPosInShroud = ct.localPosition;
                        Quaternion origLocalRotInShroud = ct.localRotation;
                        Vector3 origChildScale = ct.localScale;

                        Renderer cr = ct.GetComponent<Renderer>();
                        Vector3 origBoundsCenter = cr != null ? cr.bounds.center : ct.position;
                        Vector3 mirroredBoundsCenter = boatRoot.position + Reflect(origBoundsCenter - boatRoot.position, boatRight);
                        Vector3 deltaWorld = mirroredBoundsCenter - origBoundsCenter;

                        // Reparent to outer parent p (preserving exact current world pose!) so negative shroud scale NEVER touches Cloth
                        if (ct.parent != p)
                        {
                            ct.SetParent(p, true);
                        }
                        Vector3 origPosInOuter = ct.localPosition;
                        Quaternion rotInOuter = ct.localRotation;
                        Vector3 mirroredPosInOuter = p.InverseTransformPoint(ct.position + deltaWorld);
                        Vector3 centerPosInOuter = 0.5f * (origPosInOuter + mirroredPosInOuter);

                        ccList.Add(new ChildClothEntry
                        {
                            Cloth = cl,
                            Transform = ct,
                            OrigParent = origParent,
                            OrigLocalPosInShroud = origLocalPosInShroud,
                            OrigLocalRotInShroud = origLocalRotInShroud,
                            OrigLocalScale = origChildScale,
                            OrigPosInOuterParent = origPosInOuter,
                            MirroredPosInOuterParent = mirroredPosInOuter,
                            CenterPosInOuterParent = centerPosInOuter,
                            RotInOuterParent = rotInOuter
                        });
                        if (Plugin.DebugLogHierarchy.Value)
                        {
                            Plugin.Log.LogInfo($"[Shrouds] Detach-linked shroud flag Cloth '{ct.name}' for '{t.name}' (deltaLat={deltaWorld.magnitude:F2}m).");
                        }
                    }
                    if (ccList.Count > 0) childCloths = ccList.ToArray();
                }

                _entries.Add(new ShroudEntry
                {
                    Transform = t,
                    OrigLocalPos = t.localPosition,
                    OrigLocalRot = t.localRotation,
                    OrigLocalScale = origScale,
                    MirroredLocalPos = mirroredLocalPos,
                    MirroredLocalRot = mirroredLocalRot,
                    MirroredLocalScale = mirroredScale,
                    CenterLocalPos = centerLocalPos,
                    CenterLocalRot = centerLocalRot,
                    LocalInteractPoints = localInteractPts,
                    ChildCloths = childCloths
                });

                if (Plugin.DebugLogHierarchy.Value)
                {
                    Plugin.Log.LogInfo($"[Shrouds] Linked '{t.name}' to '{_sail.sailName}' (manual shift ready).");
                }
            }
        }

        private static Vector3[] FindShroudInteractPoints(Transform t, Mesh mesh, Bounds localB, Vector3 mastPos, Vector3 boatRight, Vector3 boatUp)
        {
            Vector3 railWorld;
            Vector3 topWorld;

            if (mesh != null && mesh.isReadable && mesh.vertexCount > 0)
            {
                Vector3[] verts = mesh.vertices;
                float minH = float.MaxValue;
                float maxH = float.MinValue;
                for (int i = 0; i < verts.Length; i++)
                {
                    float h = Vector3.Dot(t.TransformPoint(verts[i]), boatUp);
                    if (h < minH) minH = h;
                    if (h > maxH) maxH = h;
                }

                Vector3 sumLow = Vector3.zero;
                int lowCount = 0;
                Vector3 sumHigh = Vector3.zero;
                int highCount = 0;
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 w = t.TransformPoint(verts[i]);
                    float h = Vector3.Dot(w, boatUp);
                    if (h <= minH + 0.55f) { sumLow += w; lowCount++; }
                    if (h >= maxH - 0.55f) { sumHigh += w; highCount++; }
                }
                railWorld = lowCount > 0 ? (sumLow / lowCount) : t.TransformPoint(localB.center);
                topWorld = highCount > 0 ? (sumHigh / highCount) : (railWorld + boatUp * 6f);
            }
            else
            {
                // Non-readable mesh fallback: pick the OUTERMOST bottom corners (at the rail, NOT the mast side!)
                Vector3 c = localB.center;
                Vector3 e = localB.extents;
                float minH = float.MaxValue;
                float maxH = float.MinValue;
                float maxAbsLat = 0f;
                Vector3[] corners = new Vector3[8];
                int idx = 0;
                for (int ix = -1; ix <= 1; ix += 2)
                {
                    for (int iy = -1; iy <= 1; iy += 2)
                    {
                        for (int iz = -1; iz <= 1; iz += 2)
                        {
                            Vector3 wc = t.TransformPoint(new Vector3(c.x + ix * e.x, c.y + iy * e.y, c.z + iz * e.z));
                            corners[idx++] = wc;
                            float h = Vector3.Dot(wc, boatUp);
                            if (h < minH) minH = h;
                            if (h > maxH) maxH = h;
                            float absLat = Mathf.Abs(Vector3.Dot(wc - mastPos, boatRight));
                            if (absLat > maxAbsLat) maxAbsLat = absLat;
                        }
                    }
                }

                Vector3 sumRail = Vector3.zero;
                int railCount = 0;
                Vector3 sumTop = Vector3.zero;
                int topCount = 0;
                for (int i = 0; i < 8; i++)
                {
                    float h = Vector3.Dot(corners[i], boatUp);
                    float absLat = Mathf.Abs(Vector3.Dot(corners[i] - mastPos, boatRight));
                    if (h <= minH + 0.6f && absLat >= maxAbsLat - 0.35f)
                    {
                        sumRail += corners[i];
                        railCount++;
                    }
                    if (h >= maxH - 0.6f)
                    {
                        sumTop += corners[i];
                        topCount++;
                    }
                }
                railWorld = railCount > 0 ? (sumRail / railCount) : t.TransformPoint(c);
                topWorld = topCount > 0 ? (sumTop / topCount) : (railWorld + boatUp * 6f);
            }

            Vector3 dir = topWorld - railWorld;
            float len = dir.magnitude;
            Vector3 unitDir = len > 0.1f ? (dir / len) : boatUp;

            // Sample 3 points along the shroud rope from rail up to ~2.4m so looking anywhere at the reachable shroud triggers!
            Vector3 p0 = railWorld + unitDir * Mathf.Min(0.6f, len * 0.15f);
            Vector3 p1 = railWorld + unitDir * Mathf.Min(1.5f, len * 0.32f);
            Vector3 p2 = railWorld + unitDir * Mathf.Min(2.4f, len * 0.50f);

            return new[]
            {
                t.InverseTransformPoint(p0),
                t.InverseTransformPoint(p1),
                t.InverseTransformPoint(p2)
            };
        }

        private static void LogShroudSkipIfRelevant(Transform t, string sailName, string reason)
        {
            if (!Plugin.DebugLogHierarchy.Value || t == null || string.IsNullOrEmpty(reason)) return;
            string n = t.name;
            if (n.IndexOf("shroud", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("shround", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Plugin.Log.LogInfo($"[Shrouds-Diag] Skipped '{n}' for '{sailName}': {reason}");
            }
        }

        private static bool AnalyzeBoundsShroudMesh(
            Transform t,
            Bounds localB,
            Vector3 boatOrigin,
            Vector3 mastPos,
            Vector3 boatRight,
            Vector3 boatUp,
            out float minLat,
            out float maxLat,
            out float avgLat,
            out Vector3 botWorldCenter,
            out Vector3 topWorldCenter,
            out string rejectReason)
        {
            rejectReason = null;
            Vector3 c = localB.center;
            Vector3 e = localB.extents;
            float minH = float.MaxValue, maxH = float.MinValue;
            minLat = float.MaxValue;
            maxLat = float.MinValue;
            Vector3[] corners = new Vector3[8];
            int idx = 0;

            for (int ix = -1; ix <= 1; ix += 2)
            {
                for (int iy = -1; iy <= 1; iy += 2)
                {
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        Vector3 w = t.TransformPoint(new Vector3(c.x + ix * e.x, c.y + iy * e.y, c.z + iz * e.z));
                        corners[idx++] = w;
                        float h = Vector3.Dot(w - boatOrigin, boatUp);
                        float lat = Vector3.Dot(w - mastPos, boatRight);
                        if (h < minH) minH = h;
                        if (h > maxH) maxH = h;
                        if (lat < minLat) minLat = lat;
                        if (lat > maxLat) maxLat = lat;
                    }
                }
            }

            avgLat = Vector3.Dot(t.TransformPoint(c) - mastPos, boatRight);
            float height = maxH - minH;
            botWorldCenter = t.TransformPoint(c) - boatUp * (height * 0.5f);
            topWorldCenter = t.TransformPoint(c) + boatUp * (height * 0.5f);

            if (height < 2.8f) { rejectReason = $"non-readable height={height:F2} < 2.8"; return false; }
            float maxAbsLat = Mathf.Max(Mathf.Abs(minLat), Mathf.Abs(maxLat));
            if (maxAbsLat < 0.65f) { rejectReason = $"non-readable maxAbsLat={maxAbsLat:F2} < 0.65"; return false; }
            return true;
        }

        private static bool AnalyzeReadableShroudMesh(
            Transform t,
            Mesh mesh,
            Vector3 boatOrigin,
            Vector3 mastPos,
            Vector3 boatRight,
            Vector3 boatUp,
            Vector3 boatFwd,
            out float minLat,
            out float maxLat,
            out float avgLat,
            out Vector3 botWorldCenter,
            out Vector3 topWorldCenter,
            out string rejectReason)
        {
            rejectReason = null;
            Vector3[] verts = mesh.vertices;
            float minH = float.MaxValue;
            float maxH = float.MinValue;
            minLat = float.MaxValue;
            maxLat = float.MinValue;
            float sumLat = 0f;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 w = t.TransformPoint(verts[i]);
                float h = Vector3.Dot(w - boatOrigin, boatUp);
                float lat = Vector3.Dot(w - mastPos, boatRight);
                if (h < minH) minH = h;
                if (h > maxH) maxH = h;
                if (lat < minLat) minLat = lat;
                if (lat > maxLat) maxLat = lat;
                sumLat += lat;
            }

            avgLat = sumLat / verts.Length;
            float height = maxH - minH;
            botWorldCenter = Vector3.zero;
            topWorldCenter = Vector3.zero;

            // Shrouds are tall vertical/slanted lines reaching from rail up toward masthead (at least 2.8m tall)
            if (height < 2.8f) { rejectReason = $"height={height:F2} < 2.8"; return false; }

            float sumBotAbsLat = 0f;
            int botCount = 0;
            Vector3 sumBotPos = Vector3.zero;

            float sumTopAbsLat = 0f;
            int topCount = 0;
            Vector3 sumTopPos = Vector3.zero;
            float topMinLat = float.MaxValue, topMaxLat = float.MinValue;
            float topMinFwd = float.MaxValue, topMaxFwd = float.MinValue;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 w = t.TransformPoint(verts[i]);
                float h = Vector3.Dot(w - boatOrigin, boatUp);
                float lat = Vector3.Dot(w - mastPos, boatRight);
                float absLat = Mathf.Abs(lat);
                if (h <= minH + 0.65f)
                {
                    sumBotAbsLat += absLat;
                    sumBotPos += w;
                    botCount++;
                }
                if (h >= maxH - 0.65f)
                {
                    sumTopAbsLat += absLat;
                    sumTopPos += w;
                    topCount++;
                    float fwd = Vector3.Dot(w - boatOrigin, boatFwd);
                    if (lat < topMinLat) topMinLat = lat;
                    if (lat > topMaxLat) topMaxLat = lat;
                    if (fwd < topMinFwd) topMinFwd = fwd;
                    if (fwd > topMaxFwd) topMaxFwd = fwd;
                }
            }

            if (botCount == 0 || topCount == 0) { rejectReason = "empty bot/top slice"; return false; }

            float botAbsLat = sumBotAbsLat / botCount;
            float topAbsLat = sumTopAbsLat / topCount;
            botWorldCenter = sumBotPos / botCount;
            topWorldCenter = sumTopPos / topCount;

            // Pure geometric shroud signature:
            // 1) Bottom is anchored out at the rail (not at the centerline like a mast or forestay/backstay)
            // 2) Top converges inward toward the masthead (narrower than bottom AND compact at the top, rejecting hulls/cabins!)
            // 3) Fore/aft rake angle from vertical <= 45° (supports forward- and aft-raked masts, rejects bowsprit stays!)
            if (botAbsLat < 0.55f) { rejectReason = $"botAbsLat={botAbsLat:F2} < 0.55"; return false; }
            if (topAbsLat > botAbsLat - 0.25f) { rejectReason = $"no taper (bot={botAbsLat:F2}, top={topAbsLat:F2})"; return false; }
            if (topAbsLat > 1.15f) { rejectReason = $"topAbsLat={topAbsLat:F2} > 1.15"; return false; }
            if ((topMaxLat - topMinLat) > 1.5f || (topMaxFwd - topMinFwd) > 1.5f)
            {
                rejectReason = $"topSpan too wide (lat={topMaxLat - topMinLat:F2}, fwd={topMaxFwd - topMinFwd:F2})";
                return false;
            }

            Vector3 foreAftProj = Vector3.ProjectOnPlane(topWorldCenter - botWorldCenter, boatRight);
            float faDeg = foreAftProj.sqrMagnitude > 1e-4f ? Vector3.Angle(foreAftProj, boatUp) : 0f;
            if (faDeg > 45f) { rejectReason = $"foreAftTilt={faDeg:F1}° > 45°"; return false; }

            return true;
        }

        private static Vector3 GetMastUpDir(Transform mastTf, Vector3 boatUp)
        {
            if (mastTf == null) return boatUp;
            Vector3 best = boatUp;
            float bestAbs = 0.5f;
            Vector3[] axes = { mastTf.up, mastTf.forward, mastTf.right };
            for (int i = 0; i < 3; i++)
            {
                float d = Vector3.Dot(axes[i], boatUp);
                if (Mathf.Abs(d) > bestAbs)
                {
                    bestAbs = Mathf.Abs(d);
                    best = d >= 0f ? axes[i] : -axes[i];
                }
            }
            return best.normalized;
        }

        private static float DistPointToAxis(Vector3 p, Vector3 origin, Vector3 unitAxis)
        {
            Vector3 v = p - origin;
            Vector3 proj = Vector3.Dot(v, unitAxis) * unitAxis;
            return (v - proj).magnitude;
        }

        private static Vector3 Reflect(Vector3 v, Vector3 unitNormal)
        {
            return v - 2f * Vector3.Dot(v, unitNormal) * unitNormal;
        }

        private static bool HasAncestorInSet(Transform t, HashSet<Transform> set, Transform stopAt)
        {
            Transform cur = t.parent;
            while (cur != null && cur != stopAt)
            {
                if (set.Contains(cur)) return true;
                cur = cur.parent;
            }
            return false;
        }

        public void Dispose()
        {
            AllShifters.Remove(this);
            if (_hoveredShifter == this) _hoveredShifter = null;
            SyncImmediate(1);
            RestoreChildClothParents();
            _entries.Clear();
        }
    }
}
