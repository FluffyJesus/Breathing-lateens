using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    internal enum AltWinchKind
    {
        None,
        YardPitch,
        SailTension,
        TackVang
    }

    internal struct ActiveAltSession
    {
        public LateenTrimState Trim;
        public LateenTackVang Vang;
        public AltWinchKind Kind;
    }

    [HarmonyPatch]
    internal static class WinchAltModePatches
    {
        private static readonly Dictionary<GPButtonRopeWinch, ActiveAltSession> ActiveSessions =
            new Dictionary<GPButtonRopeWinch, ActiveAltSession>();

        private static GoPointerButton _currentHoveredButton;

        internal static bool IsPointingAtUIButton()
        {
            return _currentHoveredButton != null && _currentHoveredButton.gameObject.activeInHierarchy;
        }

        private static readonly AccessTools.FieldRef<GoPointerButton, GoPointer> StickyClickedByRef =
            AccessTools.FieldRefAccess<GoPointerButton, GoPointer>("stickyClickedBy");

        private static readonly AccessTools.FieldRef<GoPointerButton, bool> IsClickedRef =
            AccessTools.FieldRefAccess<GoPointerButton, bool>("isClicked");

        private static readonly AccessTools.FieldRef<GoPointerButton, GoPointerMovement> IsClickedByRef =
            AccessTools.FieldRefAccess<GoPointerButton, GoPointerMovement>("isClickedBy");

        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, float> CurrentInputRef =
            AccessTools.FieldRefAccess<GPButtonRopeWinch, float>("currentInput");

        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, float> LastAngleRef =
            AccessTools.FieldRefAccess<GPButtonRopeWinch, float>("lastAngle");

        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, PurchasableBoat> BoatRef =
            AccessTools.FieldRefAccess<GPButtonRopeWinch, PurchasableBoat>("boat");

        private static readonly MethodInfo UpdateAudioMethod =
            AccessTools.Method(typeof(GPButtonRopeWinch), "UpdateAudio");

        private static readonly AccessTools.FieldRef<LookUI, TextMesh> LookUIControlsText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("controlsText");

        private static readonly AccessTools.FieldRef<LookUI, TextMesh> LookUIExtraText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("extraText");

        internal static bool TryGetLateenWinchInfo(GPButtonRopeWinch winch, out LateenTrimState trim, out AltWinchKind kind)
        {
            trim = null;
            kind = AltWinchKind.None;

            if (winch == null || winch.rope == null) return false;

            if (winch.rope is RopeControllerSailReef reefCtrl && reefCtrl.sail != null)
            {
                if (reefCtrl.sail.category == SailCategory.lateen)
                {
                    trim = SailPhysicsPatches.GetOrCreateTrim(reefCtrl.sail);
                    kind = AltWinchKind.YardPitch;
                    return trim != null;
                }
            }
            else if (winch.rope is RopeControllerSailAngle angleCtrl && angleCtrl.sailHinge != null)
            {
                Sail sail = angleCtrl.sailHinge.GetComponent<Sail>();
                if (sail != null && sail.category == SailCategory.lateen)
                {
                    trim = SailPhysicsPatches.GetOrCreateTrim(sail);
                    kind = AltWinchKind.SailTension;
                    return trim != null;
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(GPButtonRopeWinch), "OnActivate", typeof(GoPointer))]
        [HarmonyPrefix]
        private static void Winch_OnActivate_Prefix(GPButtonRopeWinch __instance)
        {
            if (Plugin.IsAltHeld() && LateenTackVang.TryGetBelayedOnWinch(__instance, out LateenTackVang belayedVang))
            {
                ActiveSessions[__instance] = new ActiveAltSession
                {
                    Trim = belayedVang.Trim,
                    Vang = belayedVang,
                    Kind = AltWinchKind.TackVang
                };
                return;
            }

            if (Plugin.IsAltHeld() && TryGetLateenWinchInfo(__instance, out LateenTrimState trim, out AltWinchKind kind))
            {
                ActiveSessions[__instance] = new ActiveAltSession
                {
                    Trim = trim,
                    Kind = kind
                };
                ModCompatibilityPatches.OnAltSessionStart(__instance, trim, kind);
            }
            else
            {
                ActiveSessions.Remove(__instance);
            }
        }

        [HarmonyPatch(typeof(GPButtonRopeWinch), "OnUnactivate", typeof(GoPointer))]
        [HarmonyPostfix]
        private static void Winch_OnUnactivate_Postfix(GPButtonRopeWinch __instance)
        {
            // In sticky-click mode (Settings.winchesWithMouse == false), releasing LMB fires OnUnactivate
            // right after OnActivate while the winch stays sticky-clicked! Keep Alt Mode active until UnStickyClick.
            if (__instance.IsStickyClicked()) return;
            ActiveSessions.Remove(__instance);
        }

        [HarmonyPatch(typeof(GoPointerButton), "OnAltActivate", typeof(GoPointer))]
        [HarmonyPostfix]
        private static void GoPointerButton_OnAltActivate_Postfix(GoPointerButton __instance)
        {
            if (!(__instance is GPButtonRopeWinch winch)) return;

            // 1) Carrying a yard tack line -> plain RMB (or Alt+RMB) on ANY winch belays it onto that winch!
            if (LateenTackVang.CarriedVang != null)
            {
                LateenTackVang.CarriedVang.BelayToWinch(winch);
                return;
            }

            if (!Plugin.IsAltHeld()) return;

            // 2) Alt+RMB on a winch with a belayed tack line -> cast off the tack line!
            if (LateenTackVang.TryGetBelayedOnWinch(winch, out LateenTackVang belayedVang))
            {
                ActiveSessions.Remove(winch);
                belayedVang.CastOff();
                return;
            }

            // 3) Alt+RMB on lateen reef winch -> dip yard across mast
            if (!TryGetLateenWinchInfo(winch, out LateenTrimState trim, out AltWinchKind kind)) return;
            if (kind != AltWinchKind.YardPitch) return;

            if (trim.TryStartDip(out string reason))
            {
                if (UISoundPlayer.instance != null)
                {
                    UISoundPlayer.instance.PlayUISound(UISounds.winchClick, 0.5f, 0.7f);
                }
            }
            else if (!string.IsNullOrEmpty(reason) && NotificationUi.instance != null)
            {
                NotificationUi.instance.ShowNotification(reason);
            }
        }

        [HarmonyPatch(typeof(GoPointerButton), "UnStickyClick")]
        [HarmonyPostfix]
        private static void GoPointerButton_UnStickyClick_Postfix(GoPointerButton __instance)
        {
            if (__instance is GPButtonRopeWinch winch)
            {
                ActiveSessions.Remove(winch);
            }
        }

        [HarmonyPatch(typeof(GPButtonRopeWinch), "Update")]
        [HarmonyPrefix]
        private static bool Winch_Update_Prefix(GPButtonRopeWinch __instance)
        {
            if (!ActiveSessions.TryGetValue(__instance, out ActiveAltSession session))
            {
                return true; // Normal vanilla winch behavior
            }

            GoPointer stickyBy = StickyClickedByRef(__instance);
            bool clicked = IsClickedRef(__instance);
            bool rotGrabbed = __instance.rotHandle != null && __instance.rotHandle.IsGrabbed();

            if (session.Trim == null || (!stickyBy && !clicked && !rotGrabbed))
            {
                ActiveSessions.Remove(__instance);
                return true;
            }

            float input = CurrentInputRef(__instance);
            if (stickyBy != null)
            {
                float dt = Mathf.Max(Time.deltaTime, 0.0001f);
                input = (stickyBy.movement.GetKeyboardDelta().y / dt) * 0.69f;
            }
            else if (clicked)
            {
                GoPointerMovement clickedBy = IsClickedByRef(__instance);
                if (clickedBy != null && (clickedBy.pointer.type != GoPointer.PointerType.crosshairMouse || Settings.winchesWithMouse))
                {
                    input -= clickedBy.GetDeltaRotation().y;
                }
            }

            input = Mathf.Clamp(input, -50f, 50f);

            float currentVal = session.Kind == AltWinchKind.YardPitch
                ? session.Trim.yardPitch
                : (session.Kind == AltWinchKind.TackVang && session.Vang != null
                    ? session.Vang.NormalizedHaul
                    : session.Trim.sheetEase);

            // Stop cranking past limits:
            // - YardPitch: pull (+input) raises peak (0 -> 1) with progressive gravity resistance,
            //              release (-input) lowers peak (1 -> 0) smoothly with gravity
            // - TackVang:  pull (+input) hauls yard tack closer to winch (0 -> 1), release (-input) eases it (1 -> 0)
            // - SheetEase: pull (+input) tightens sheet (1 -> 0), release (-input) eases sheet (0 -> 1)
            if (session.Kind == AltWinchKind.TackVang)
            {
                if (session.Vang == null || !session.Vang.IsBelayed)
                {
                    ActiveSessions.Remove(__instance);
                    return true;
                }
                if (input > 0f)
                {
                    if (currentVal >= 1f)
                    {
                        input = 0f;
                    }
                    else
                    {
                        // Weighty tack hauling: progressive resistance from line tension + wind pressure on the sail!
                        float windLoad = session.Trim != null ? Mathf.Clamp01(session.Trim.AerodynamicPressure * 0.35f) : 0f;
                        float totalLoad = Mathf.Clamp01(session.Vang.GetCurrentTensionRatio() * 0.70f + windLoad * 0.55f);
                        input *= Mathf.Lerp(0.55f, 0.16f, totalLoad);
                    }
                }
                else if (input < 0f)
                {
                    if (currentVal <= 0f) input = 0f;
                    else input *= 0.65f;
                }
            }
            else if (session.Kind == AltWinchKind.YardPitch)
            {
                if (input > 0f)
                {
                    if (currentVal >= 1f)
                    {
                        input = 0f;
                    }
                    else
                    {
                        // Progressive gravity resistance: heavier and slower the steeper/higher you hoist the yard!
                        float hoistEase = Mathf.Lerp(0.48f, 0.14f, Mathf.Pow(currentVal, 1.35f));
                        input *= hoistEase;
                    }
                }
                else if (input < 0f)
                {
                    if (currentVal <= 0f)
                    {
                        input = 0f;
                    }
                    else
                    {
                        // Smooth, controlled lowering with gravity (easier than hoisting, still weighty)
                        input *= Mathf.Lerp(0.50f, 0.62f, currentVal);
                    }
                }
            }
            else
            {
                // Apply realistic wind tension resistance when pulling the sheet in against high pressure
                if (input > 1f)
                {
                    float resistance = Mathf.Clamp(session.Trim.SheetTension * 18f, 0f, 38f);
                    float maxPull = 50f - resistance;
                    if (input > maxPull) input = maxPull;
                    if (input < 9.44f) input = 9.44f;
                }
                if (input > 0f && currentVal <= 0f) input = 0f;
                if (input < 0f && currentVal >= 1f) input = 0f;
            }

            CurrentInputRef(__instance) = input;

            PurchasableBoat boat = BoatRef(__instance);
            bool canRotate = boat == null || boat.isPurchased();

            if (canRotate && input != 0f)
            {
                float rotStep = input * Time.deltaTime * 1.4f;
                __instance.transform.Rotate(Vector3.forward, rotStep * __instance.rotationSpeed * 0.75f, Space.Self);
            }

            // Compute rotation delta and ALWAYS sync lastAngle so returning to normal mode never jumps
            float curAngle = NormalizeAngle(__instance.transform.localEulerAngles.z);
            float lastAngle = LastAngleRef(__instance);
            float deltaRot = curAngle - lastAngle;
            LastAngleRef(__instance) = curAngle;
            while (deltaRot > 180f) deltaRot -= 360f;
            while (deltaRot < -180f) deltaRot += 360f;

            float gear = Mathf.Max(__instance.gearRatio, 0.5f);
            float kindSpeedMult = session.Kind == AltWinchKind.YardPitch ? 1.10f : 2.2f;
            float deltaVal = (deltaRot / 360f / gear) * kindSpeedMult * Plugin.AltWinchSensitivity.Value;

            float newVal;
            if (session.Kind == AltWinchKind.TackVang && session.Vang != null)
            {
                session.Vang.AdjustHaul(deltaVal * 0.36f);
                newVal = session.Vang.NormalizedHaul;
            }
            else if (session.Kind == AltWinchKind.YardPitch)
            {
                newVal = Mathf.Clamp01(currentVal + deltaVal);
                session.Trim.yardPitch = newVal;
            }
            else
            {
                // Pulling (+deltaRot) shortens sheetEase toward 0.0; releasing (-deltaRot) eases toward 1.0
                newVal = Mathf.Clamp01(currentVal - deltaVal);
                session.Trim.sheetEase = newVal;
            }

            // Play vanilla winch audio using our alt value for end-stop fade without touching rope.changed
            if (__instance.rope != null && UpdateAudioMethod != null)
            {
                float savedLen = __instance.rope.currentLength;
                __instance.rope.currentLength = newVal;
                try
                {
                    UpdateAudioMethod.Invoke(__instance, null);
                }
                finally
                {
                    __instance.rope.currentLength = savedLen;
                }
            }

            return false; // Skip vanilla Update (preserves vanilla reef/angle rope length)
        }

        [HarmonyPatch(typeof(LookUI), "ShowLookText", typeof(GoPointerButton))]
        [HarmonyPostfix]
        private static void LookUI_ShowLookText_Postfix(LookUI __instance, GoPointerButton button)
        {
            _currentHoveredButton = button;
            if (!(button is GPButtonRopeWinch winch)) return;

            TextMesh controlsText = LookUIControlsText(__instance);
            TextMesh extraText = LookUIExtraText(__instance);
            if (controlsText == null) return;

            // Priority 1: Player is carrying a yard tack line -> show belay prompt on ANY winch!
            if (LateenTackVang.CarriedVang != null)
            {
                controlsText.text = "[RMB] belay yard tack line";
                return;
            }

            // Priority 2: This winch has a belayed yard tack line -> show haul / cast off prompts!
            if (LateenTackVang.TryGetBelayedOnWinch(winch, out LateenTackVang belayedVang))
            {
                int haulPct = Mathf.RoundToInt(belayedVang.NormalizedHaul * 100f);
                if (ActiveSessions.TryGetValue(winch, out ActiveAltSession s) && s.Kind == AltWinchKind.TackVang)
                {
                    if (extraText != null)
                    {
                        extraText.text = $"Tack Line: {haulPct}%";
                    }
                    controlsText.text = "↑ ease tack\n↓ haul tack";
                }
                else if (!button.IsStickyClicked() && !button.IsCliked())
                {
                    controlsText.text = $"[Alt+LMB] haul tack line ({haulPct}%)\n[Alt+RMB] cast off tack line";
                }
                return;
            }

            if (!TryGetLateenWinchInfo(winch, out LateenTrimState trim, out AltWinchKind kind)) return;

            bool isActiveAlt = ActiveSessions.ContainsKey(winch);

            if (isActiveAlt)
            {
                if (kind == AltWinchKind.YardPitch)
                {
                    int pct = Mathf.RoundToInt(trim.yardPitch * 100f);
                    float deg = trim.GetPitchDegrees();
                    string sign = deg >= 0f ? "+" : "";
                    if (extraText != null)
                    {
                        extraText.text = $"Yard Pitch: {pct}% ({sign}{deg:0}°)";
                    }
                    controlsText.text = "↑ peak down\n↓ peak up";
                }
                else if (kind == AltWinchKind.SailTension)
                {
                    int pct = Mathf.RoundToInt(trim.sheetEase * 100f);
                    string status = trim.GetPhysicalStatusLabel();
                    if (extraText != null)
                    {
                        extraText.text = $"Sheet Ease: {pct}% ({status})";
                    }
                    controlsText.text = "↑ ease\n↓ haul";
                }
            }
            else if (!button.IsStickyClicked() && !button.IsCliked())
            {
                string modeName = kind == AltWinchKind.YardPitch ? "yard pitch" : "sheet ease";
                int pct = Mathf.RoundToInt((kind == AltWinchKind.YardPitch ? trim.yardPitch : trim.sheetEase) * 100f);
                if (kind == AltWinchKind.YardPitch)
                {
                    string tack = trim.GetTackStatusLabel();
                    if (Plugin.IsAltHeld())
                    {
                        bool canDip = trim.CanDipNow(out _);
                        string dipHint = canDip ? "[Alt+RMB] dip yard" : "[Alt+RMB] dip (need vertical + <=50% reef)";
                        controlsText.text = $"[Alt+LMB] yard pitch ({pct}%)\n{dipHint}";
                    }
                    else
                    {
                        controlsText.text = $"use ({tack})\n[Alt] {modeName} ({pct}%) / dip";
                    }
                }
                else
                {
                    if (Plugin.IsAltHeld())
                    {
                        controlsText.text = $"[Alt] adjust {modeName}\n({pct}%)";
                    }
                    else
                    {
                        controlsText.text = $"use\n[Alt] {modeName} ({pct}%)";
                    }
                }
            }
        }

        [HarmonyPatch(typeof(LookUI), "ClearText")]
        [HarmonyPostfix]
        private static void LookUI_ClearText_Postfix(LookUI __instance)
        {
            _currentHoveredButton = null;
            if (__instance == null || GameState.currentShipyard != null || Camera.main == null) return;

            LateenTackVang hovered = LateenTackVang.HoveredVang;
            bool shouldShowTack = hovered != null && hovered.Trim != null
                && (Plugin.IsAltHeld() || hovered.State != LateenTackVang.VangState.Idle);

            LateenShroudShifter hoveredShroud = LateenShroudShifter.HoveredShifter;
            bool shouldShowShroud = !shouldShowTack && hoveredShroud != null && Plugin.IsAltHeld();

            if (!shouldShowTack && !shouldShowShroud) return;

            TextMesh controlsText = LookUIControlsText(__instance);
            TextMesh extraText = LookUIExtraText(__instance);

            if (shouldShowTack)
            {
                __instance.transform.position = hovered.Trim.GetTackWorldPosition();
                __instance.transform.LookAt(Camera.main.transform);
                if (extraText != null) extraText.text = "yard tack";
                if (controlsText != null)
                {
                    string rmbHint = hovered.State == LateenTackVang.VangState.Idle
                        ? "[Alt+RMB] grab tack line"
                        : "[Alt+RMB] cast off tack line";
                    controlsText.text = rmbHint;
                }
            }
            else if (shouldShowShroud)
            {
                __instance.transform.position = hoveredShroud.GetInteractWorldPos();
                __instance.transform.LookAt(Camera.main.transform);
                if (extraText != null) extraText.text = "running shrouds";
                if (controlsText != null)
                {
                    bool canShift = hoveredShroud.Trim == null || hoveredShroud.Trim.CanDipNow(out _);
                    controlsText.text = canShift
                        ? "[Alt+RMB] shift shrouds"
                        : "[Alt+RMB] shift (need ±10° mast + <=50% reef)";
                }
            }
        }

		private static float NormalizeAngle(float z)
        {
            while (z >= 180f) z -= 360f;
            while (z < -180f) z += 360f;
            return z;
        }
    }
}