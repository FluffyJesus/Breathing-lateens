using System.Collections.Generic;
using UnityEngine;

namespace BetterLateens
{
    /// <summary>
    /// Immersive physical Tack Line / Vang for lateen sails:
    ///   1. Look at the lower end of the wooden yard (Tack) with empty hands and press Alt+RMB to grab the tack line.
    ///   2. Walk to any winch on the boat and press RMB to belay the tack line onto the drum.
    ///   3. Use Alt+LMB on that winch to haul/ease the tack line (swinging the yard perpendicular to back the sail out of irons!).
    ///   4. Press Alt+RMB on the belayed winch (or on Tack) to cast off and stow the line.
    /// </summary>
    internal class LateenTackVang : MonoBehaviour
    {
        public enum VangState
        {
            Idle,
            Carried,
            Belayed
        }

        private const int RopeSegments = 12;
        private const float GrabMaxDistance = 4.2f;
        private const float GrabMaxAngleDeg = 20f;
        private const float CarryDropDistance = 28.0f;
        private const float MinRopeLength = 0.65f;

        private static readonly List<LateenTackVang> AllVangs = new List<LateenTackVang>();
        private static readonly Dictionary<GPButtonRopeWinch, LateenTackVang> BelayedByWinch =
            new Dictionary<GPButtonRopeWinch, LateenTackVang>();

        private static LateenTackVang _hoveredVang;
        private static int _lastHoverFrame = -1;

        public static LateenTackVang CarriedVang { get; private set; }
        public static LateenTackVang HoveredVang => _hoveredVang;

        private LateenTrimState _trim;
        private Sail _sail;
        private Rigidbody _sailRb;
        private VangState _state = VangState.Idle;
        private GPButtonRopeWinch _belayedWinch;
        private float _targetRopeLength = 4f;
        private float _maxRopeLength = 10f;

        private GameObject _ropeObj;
        private LineRenderer _lineRenderer;
        private readonly Vector3[] _ropePoints = new Vector3[RopeSegments + 1];

        public VangState State => _state;
        public bool IsBelayed => _state == VangState.Belayed && _belayedWinch != null;
        public GPButtonRopeWinch BelayedWinch => _belayedWinch;
        public LateenTrimState Trim => _trim;

        public float NormalizedHaul
        {
            get
            {
                float span = Mathf.Max(_maxRopeLength - MinRopeLength, 0.5f);
                return Mathf.Clamp01(1f - (_targetRopeLength - MinRopeLength) / span);
            }
        }

        public static bool TryGetBelayedOnWinch(GPButtonRopeWinch winch, out LateenTackVang vang)
        {
            if (winch != null && BelayedByWinch.TryGetValue(winch, out vang))
            {
                if (vang != null && vang._state == VangState.Belayed && vang._belayedWinch == winch)
                {
                    return true;
                }
                BelayedByWinch.Remove(winch);
            }
            vang = null;
            return false;
        }

        public void Initialize(LateenTrimState trim)
        {
            _trim = trim;
            _sail = trim != null ? trim.sail : null;
            _sailRb = _sail != null ? _sail.GetComponent<Rigidbody>() : null;
            if (!AllVangs.Contains(this))
            {
                AllVangs.Add(this);
            }
        }

        private void OnDestroy()
        {
            CastOff(silent: true);
            AllVangs.Remove(this);
            if (_hoveredVang == this) _hoveredVang = null;
            if (_ropeObj != null)
            {
                Destroy(_ropeObj);
                _ropeObj = null;
            }
        }

        public void GrabByPlayer()
        {
            if (_trim == null || _sail == null) return;

            if (CarriedVang != null && CarriedVang != this)
            {
                CarriedVang.CastOff(silent: true);
            }
            if (_belayedWinch != null)
            {
                BelayedByWinch.Remove(_belayedWinch);
                _belayedWinch = null;
            }

            _state = VangState.Carried;
            CarriedVang = this;
            EnsureRopeVisual();
            _lineRenderer.enabled = true;

            PlaySound(UISounds.buttonHover, 0.45f, 1.35f);
            NotificationUi.instance?.ShowNotification("Tack line in hand — RMB on a winch to belay");
        }

        public bool BelayToWinch(GPButtonRopeWinch winch)
        {
            if (winch == null || _trim == null || _sail == null) return false;

            // Ensure the winch is on the same boat (within reasonable distance)
            Vector3 tackPos = _trim.GetTackWorldPosition();
            Vector3 winchPos = winch.transform.position;
            float curDist = Vector3.Distance(tackPos, winchPos);
            if (curDist > CarryDropDistance)
            {
                return false;
            }

            // If another vang was already on this winch, cast it off first
            if (BelayedByWinch.TryGetValue(winch, out LateenTackVang existing) && existing != null && existing != this)
            {
                existing.CastOff(silent: true);
            }

            if (CarriedVang == this) CarriedVang = null;
            if (_belayedWinch != null) BelayedByWinch.Remove(_belayedWinch);

            _belayedWinch = winch;
            BelayedByWinch[winch] = this;
            _state = VangState.Belayed;

            _maxRopeLength = Mathf.Clamp(curDist + 4.0f, 4.0f, CarryDropDistance);
            _targetRopeLength = Mathf.Clamp(curDist, MinRopeLength, _maxRopeLength);

            EnsureRopeVisual();
            _lineRenderer.enabled = true;

            PlaySound(UISounds.winchClick, 0.55f, 1.0f);
            return true;
        }

        public void CastOff(bool silent = false)
        {
            bool wasActive = _state != VangState.Idle;
            if (CarriedVang == this) CarriedVang = null;
            if (_belayedWinch != null)
            {
                if (BelayedByWinch.TryGetValue(_belayedWinch, out LateenTackVang cur) && cur == this)
                {
                    BelayedByWinch.Remove(_belayedWinch);
                }
                _belayedWinch = null;
            }

            _state = VangState.Idle;
            if (_lineRenderer != null)
            {
                _lineRenderer.enabled = false;
            }

            if (wasActive && !silent)
            {
                PlaySound(UISounds.buttonHover, 0.4f, 0.85f);
            }
        }

        /// <summary>
        /// deltaNormalized > 0 hauls the tack closer (shortens rope); < 0 eases it (lengthens rope).
        /// </summary>
        public void AdjustHaul(float deltaNormalized)
        {
            if (!IsBelayed) return;
            float span = Mathf.Max(_maxRopeLength - MinRopeLength, 0.5f);
            _targetRopeLength = Mathf.Clamp(_targetRopeLength - deltaNormalized * span, MinRopeLength, _maxRopeLength);
        }

        public float GetCurrentTensionRatio()
        {
            if (!IsBelayed || _trim == null) return 0f;
            float dist = Vector3.Distance(_trim.GetTackWorldPosition(), _belayedWinch.transform.position);
            return Mathf.Clamp01((dist - _targetRopeLength) / 0.45f);
        }

        private void Update()
        {
            if (_trim == null || _sail == null || !_sail.IsInstalled())
            {
                if (_state != VangState.Idle) CastOff(silent: true);
                return;
            }

            if (GameState.currentShipyard != null)
            {
                if (_state != VangState.Idle) CastOff(silent: true);
                return;
            }

            UpdateGlobalTackHover();

            // Handle grabbing / casting off when looking at this sail's Tack with Alt+RMB
            if (_hoveredVang == this && !WinchAltModePatches.IsPointingAtUIButton() && Plugin.IsAltHeld() && Input.GetMouseButtonDown(1))
            {
                if (_state == VangState.Idle)
                {
                    if (IsPlayerHandsEmpty())
                    {
                        GrabByPlayer();
                    }
                }
                else
                {
                    CastOff();
                }
            }

            if (_state == VangState.Carried)
            {
                if (!IsPlayerHandsEmpty() || Input.GetKeyDown(KeyCode.Escape))
                {
                    CastOff();
                    return;
                }

                Transform cam = Camera.main != null ? Camera.main.transform : null;
                if (cam != null)
                {
                    Vector3 tackPos = _trim.GetTackWorldPosition();
                    if (Vector3.Distance(cam.position, tackPos) > CarryDropDistance)
                    {
                        CastOff();
                        return;
                    }
                }
            }
            else if (_state == VangState.Belayed)
            {
                if (_belayedWinch == null || !_belayedWinch.gameObject.activeInHierarchy)
                {
                    CastOff(silent: true);
                    return;
                }
            }
        }

        private void LateUpdate()
        {
            if (_state == VangState.Idle || _lineRenderer == null || !_lineRenderer.enabled || _trim == null) return;

            Vector3 startPos = _trim.GetTackWorldPosition();
            Vector3 endPos;
            float slack = 0f;

            if (_state == VangState.Carried)
            {
                Transform cam = Camera.main != null ? Camera.main.transform : null;
                if (cam == null) return;
                endPos = cam.position + cam.forward * 0.55f - cam.up * 0.30f + cam.right * 0.22f;
                slack = 0.22f;
            }
            else if (_state == VangState.Belayed && _belayedWinch != null)
            {
                endPos = _belayedWinch.transform.position;
                float dist = Vector3.Distance(startPos, endPos);
                slack = Mathf.Clamp((_targetRopeLength - dist) * 0.45f, 0f, 0.85f);
            }
            else
            {
                return;
            }

            for (int i = 0; i <= RopeSegments; i++)
            {
                float t = (float)i / RopeSegments;
                Vector3 p = Vector3.Lerp(startPos, endPos, t);
                p.y -= 4f * t * (1f - t) * slack;
                _ropePoints[i] = p;
            }
            _lineRenderer.SetPositions(_ropePoints);
        }

        private void FixedUpdate()
        {
            if (_state != VangState.Belayed || _belayedWinch == null || _trim == null || _sailRb == null) return;
            if (GameState.currentShipyard != null) return;

            Vector3 tackPos = _trim.GetTackWorldPosition();
            Vector3 winchPos = _belayedWinch.transform.position;
            Vector3 toWinch = winchPos - tackPos;
            float dist = toWinch.magnitude;
            if (dist <= _targetRopeLength || dist < 1e-4f) return;

            Vector3 pullDir = toWinch / dist;
            float stretch = dist - _targetRopeLength;

            // Relative velocity of the tack point vs the boat hull along the rope direction (critically damped!)
            Vector3 tackVel = _sailRb.GetPointVelocity(tackPos);
            Vector3 boatVel = _sail.shipRigidbody != null ? _sail.shipRigidbody.GetPointVelocity(winchPos) : Vector3.zero;
            float vAlong = Vector3.Dot(tackVel - boatVel, pullDir);

            // Use ForceMode.Acceleration (mass-independent!) with heavy damping so light Sail rigidbodies NEVER jitter!
            float pullAccel = Mathf.Clamp(stretch * 12f - vAlong * 5.5f, 0f, 22f);
            if (pullAccel > 0.01f)
            {
                _sailRb.AddForceAtPosition(pullDir * pullAccel, tackPos, ForceMode.Acceleration);
                // Mild angular damping while taut prevents HingeJoint ringing
                _sailRb.angularVelocity *= 0.90f;
            }
        }

        private static void UpdateGlobalTackHover()
        {
            if (_lastHoverFrame == Time.frameCount) return;
            _lastHoverFrame = Time.frameCount;
            _hoveredVang = null;

            Transform cam = Camera.main != null ? Camera.main.transform : null;
            if (cam == null || GameState.currentShipyard != null || WinchAltModePatches.IsPointingAtUIButton()) return;

            float bestScore = float.MaxValue;
            for (int i = 0; i < AllVangs.Count; i++)
            {
                LateenTackVang v = AllVangs[i];
                if (v == null || v._trim == null || v._sail == null || !v._sail.IsInstalled()) continue;

                Vector3 tackPos = v._trim.GetTackWorldPosition();
                Vector3 toTack = tackPos - cam.position;
                float dist = toTack.magnitude;
                if (dist > GrabMaxDistance || dist < 0.25f) continue;

                float angle = Vector3.Angle(cam.forward, toTack / dist);
                if (angle > GrabMaxAngleDeg) continue;

                float score = angle + dist * 2f;
                if (score < bestScore)
                {
                    bestScore = score;
                    _hoveredVang = v;
                }
            }
        }

        private static bool IsPlayerHandsEmpty()
        {
            GoPointer[] pointers = Object.FindObjectsOfType<GoPointer>();
            if (pointers == null) return true;
            for (int i = 0; i < pointers.Length; i++)
            {
                if (pointers[i] != null && pointers[i].GetHeldItem() != null)
                {
                    return false;
                }
            }
            return true;
        }

        private void EnsureRopeVisual()
        {
            if (_lineRenderer != null) return;

            _ropeObj = new GameObject("BL_TackVangRope");
            _ropeObj.transform.SetParent(transform, false);
            _lineRenderer = _ropeObj.AddComponent<LineRenderer>();
            _lineRenderer.positionCount = RopeSegments + 1;
            _lineRenderer.startWidth = 0.028f;
            _lineRenderer.endWidth = 0.028f;
            _lineRenderer.useWorldSpace = true;
            _lineRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            _lineRenderer.receiveShadows = true;

            // Borrow native Sailwind rope material from the sail's sheet rope if available
            Material ropeMat = null;
            if (_trim != null && _trim.SheetRopeEffect != null)
            {
                LineRenderer srcLr = _trim.SheetRopeEffect.GetComponent<LineRenderer>();
                if (srcLr != null) ropeMat = srcLr.sharedMaterial;
            }
            if (ropeMat == null)
            {
                Shader std = Shader.Find("Standard");
                ropeMat = new Material(std != null ? std : Shader.Find("Diffuse"))
                {
                    color = new Color(0.55f, 0.45f, 0.30f, 1f)
                };
            }
            _lineRenderer.sharedMaterial = ropeMat;
            _lineRenderer.enabled = false;
        }

        private static void PlaySound(UISounds sound, float vol, float pitch)
        {
            if (UISoundPlayer.instance != null)
            {
                UISoundPlayer.instance.PlayUISound(sound, vol, pitch);
            }
        }
    }
}
