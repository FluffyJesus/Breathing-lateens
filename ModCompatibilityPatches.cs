using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    /// <summary>
    /// Custom RopeController paired with an on-demand virtual GPButtonRopeWinch so Sailwind Hand Over Hand
    /// spawns a genuine 3D rope coil / deck heap that can be hauled hand-over-hand, dropped anywhere on deck,
    /// and coiled back up — syncing bidirectionally with Breathing Lateens' yardPitch or sheetEase!
    /// </summary>
    internal sealed class LateenAltRopeController : RopeController
    {
        internal LateenTrimState Trim;
        internal AltWinchKind Kind;
        internal GPButtonRopeWinch SourceWinch;
        private float _lastSyncedLength = -1f;

        internal void Init(LateenTrimState trim, AltWinchKind kind, GPButtonRopeWinch sourceWinch)
        {
            Trim = trim;
            Kind = kind;
            SourceWinch = sourceWinch;
            float initial = ReadTrimAsLength();
            currentLength = initial;
            _lastSyncedLength = initial;
            currentResistance = 0f;
            changed = false;
        }

        private float ReadTrimAsLength()
        {
            if (Trim == null) return 0.5f;
            // In Sailwind RopeController, hauling IN decreases currentLength (1 -> 0):
            //   - YardPitch: hauling IN raises yard peak (yardPitch 0 -> 1) => length = 1 - yardPitch
            //   - SheetEase: hauling IN tightens sheet (sheetEase 1 -> 0)   => length = sheetEase
            return Kind == AltWinchKind.YardPitch
                ? Mathf.Clamp01(1f - Trim.yardPitch)
                : Mathf.Clamp01(Trim.sheetEase);
        }

        private void WriteLengthToTrim(float len)
        {
            if (Trim == null) return;
            len = Mathf.Clamp01(len);
            if (Kind == AltWinchKind.YardPitch)
            {
                Trim.yardPitch = 1f - len;
            }
            else if (Kind == AltWinchKind.SailTension)
            {
                Trim.sheetEase = len;
            }
        }

        private void Update()
        {
            // Cleanly tear down when entering Shipyard or if the sail/winch was removed
            if (GameState.currentShipyard != null || Trim == null || Trim.sail == null || !Trim.sail.IsInstalled() || SourceWinch == null)
            {
                ModCompatibilityPatches.DestroyCoilProxy(SourceWinch);
                return;
            }

            currentLength = Mathf.Clamp01(currentLength);

            // Update realistic hauling resistance in Sailwind's 0..50 load scale (Hand Over Hand divides resistance by 50f!)
            if (Kind == AltWinchKind.YardPitch)
            {
                currentResistance = Mathf.Lerp(32f, 47f, Mathf.Pow(Trim.yardPitch, 1.15f));
            }
            else
            {
                currentResistance = Mathf.Clamp(16f + Trim.SheetTension * 30f + Trim.AerodynamicPressure * 12f, 14f, 46f);
            }

            // Bidirectional sync: if HandOverHand moved currentLength, push to Trim (with weighty rate limit for YardPitch!);
            // else pull from Trim (Alt+LMB winch cranking)
            if (Mathf.Abs(currentLength - _lastSyncedLength) > 0.0002f)
            {
                if (Kind == AltWinchKind.YardPitch)
                {
                    // Cap heavy yard pitch speed so walking 2 steps toward the mast lowers the yard smoothly instead of crashing!
                    float targetLen = currentLength;
                    float maxStep = Time.deltaTime * 0.24f;
                    float steppedLen = Mathf.MoveTowards(_lastSyncedLength, targetLen, maxStep);
                    currentLength = steppedLen;
                    WriteLengthToTrim(steppedLen);
                    _lastSyncedLength = steppedLen;
                }
                else
                {
                    WriteLengthToTrim(currentLength);
                    _lastSyncedLength = currentLength;
                }
            }
            else
            {
                float fromTrim = ReadTrimAsLength();
                if (Mathf.Abs(fromTrim - _lastSyncedLength) > 0.0002f)
                {
                    currentLength = fromTrim;
                    _lastSyncedLength = fromTrim;
                }
            }
            changed = false;
        }
    }

    /// <summary>
    /// Soft runtime compatibility integrations (zero hard DLL dependencies):
    ///   1) Sail Rebalance (com.pro1p.sailwind.junkandgaffadjustment):
    ///      Disables its duplicate lateen brace-winch dipping & bad-tack penalty while preserving its Junk & Gaff rebalance.
    ///   2) Sailwind Hand Over Hand (SailwindHandOverHand):
    ///      Prevents HandOverHand from hijacking Alt+LMB on lateen winches and spawns a real on-demand Hand Over Hand
    ///      rope coil (yard pitch / sheet ease) beside the winch the first time the player uses Alt+LMB on it!
    /// </summary>
    internal static class ModCompatibilityPatches
    {
        private const string SailRebalanceHarmonyId = "com.pro1p.sailwind.junkandgaffadjustment";

        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, PurchasableBoat> WinchBoatRef =
            AccessTools.FieldRefAccess<GPButtonRopeWinch, PurchasableBoat>("boat");

        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, LineRenderer> WinchRopeEffectRef =
            AccessTools.FieldRefAccess<GPButtonRopeWinch, LineRenderer>("ropeEffect");

        // HandOverHand reflection bindings
        private static bool _hasHandOverHand;
        private static MethodInfo _tailsAddMethod;
        private static MethodInfo _tailsCapsizeMethod;
        private static MethodInfo _tailsLayToMethod;
        private static MethodInfo _tailsRadiusMethod;
        private static FieldInfo _tailFrameField;
        private static FieldInfo _tailPathField;
        private static FieldInfo _tailDirtyField;
        private static FieldInfo _tailsMouseField;

        private static readonly AccessTools.FieldRef<GoPointer, GoPointerButton> PointedAtButtonRef =
            AccessTools.FieldRefAccess<GoPointer, GoPointerButton>("pointedAtButton");

        private static readonly Dictionary<GPButtonRopeWinch, GameObject> AltCoilProxies =
            new Dictionary<GPButtonRopeWinch, GameObject>();

        internal static void Init(Harmony harmony)
        {
            TryInitSailRebalanceCompat(harmony);
            TryInitHandOverHandCompat(harmony);
        }

        private static void TryInitSailRebalanceCompat(Harmony harmony)
        {
            try
            {
                Type bracePatchType = AccessTools.TypeByName("SailRebalance.LateenBraceAttachmentPatch");
                if (bracePatchType == null) return;

                // Unpatch ONLY Sail Rebalance's lateen-specific patches; keep its Junk & Gaff rebalance 100% intact!
                UnpatchMethodById(harmony, AccessTools.Method(typeof(Sail), "ApplyForce"), SailRebalanceHarmonyId);
                UnpatchMethodById(harmony, AccessTools.Method(typeof(Mast), "UpdateControllerAttachments"), SailRebalanceHarmonyId);
                UnpatchMethodById(harmony, AccessTools.Method(typeof(GPButtonRopeWinch), "Update"), SailRebalanceHarmonyId);
                UnpatchMethodById(harmony, AccessTools.Method(typeof(SaveLoadManager), "LoadGame", new[] { typeof(int) }), SailRebalanceHarmonyId);
                UnpatchMethodById(harmony, AccessTools.Method(typeof(SaveLoadManager), "LoadModData"), SailRebalanceHarmonyId);
                UnpatchMethodById(harmony, AccessTools.Method(typeof(SaveLoadManager), "SaveModData"), SailRebalanceHarmonyId);

                AccessTools.Method(bracePatchType, "Reset")?.Invoke(null, null);
                Type registryType = AccessTools.TypeByName("SailRebalance.LateenControlRegistry");
                AccessTools.Method(registryType, "DisposeAllRigs")?.Invoke(null, null);
                Type persistType = AccessTools.TypeByName("SailRebalance.LateenYardPersistence");
                AccessTools.Method(persistType, "Reset")?.Invoke(null, null);

                Plugin.Log.LogInfo("[Compat] Sail Rebalance detected: disabled duplicate lateen dipping/brace system (Junk & Gaff rebalance preserved).");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Compat] Failed to apply Sail Rebalance compatibility patch: {ex.Message}");
            }
        }

        private static void UnpatchMethodById(Harmony harmony, MethodBase target, string harmonyId)
        {
            if (target == null) return;
            try
            {
                harmony.Unpatch(target, HarmonyPatchType.All, harmonyId);
            }
            catch
            {
                // Ignore if a specific version of Sail Rebalance doesn't patch this overload
            }
        }

        private static void TryInitHandOverHandCompat(Harmony harmony)
        {
            try
            {
                Type tailsType = AccessTools.TypeByName("SailwindHandOverHand.Tails");
                Type winchPatchesType = AccessTools.TypeByName("SailwindHandOverHand.WinchPatches");
                if (tailsType == null) return;

                _tailsAddMethod = AccessTools.Method(tailsType, "Add", new[] { typeof(GPButtonRopeWinch) });
                Type tailNestedType = tailsType.GetNestedType("Tail", BindingFlags.NonPublic | BindingFlags.Public);
                if (tailNestedType != null)
                {
                    _tailsCapsizeMethod = AccessTools.Method(tailsType, "Capsize", new[] { tailNestedType });
                    _tailsLayToMethod = AccessTools.Method(tailsType, "LayTo", new[] { tailNestedType, typeof(Vector3), typeof(Vector3), typeof(float) });
                    _tailsRadiusMethod = AccessTools.Method(tailsType, "Radius", new[] { tailNestedType });
                    _tailFrameField = AccessTools.Field(tailNestedType, "Frame");
                    _tailPathField = AccessTools.Field(tailNestedType, "Path");
                    _tailDirtyField = AccessTools.Field(tailNestedType, "Dirty");
                }

                // Ensure HandOverHand yields cleanly when player holds Alt on a Breathing Lateens winch
                if (winchPatchesType != null)
                {
                    MethodInfo hohActivate = AccessTools.Method(winchPatchesType, "OnActivatePrefix");
                    if (hohActivate != null)
                    {
                        harmony.Patch(
                            hohActivate,
                            prefix: new HarmonyMethod(typeof(ModCompatibilityPatches), nameof(HandOverHand_OnActivatePrefix_Guard)));
                    }
                }

                // HandOverHand starts coiling (picking up) a winch's rope on RMB inside Tails.Tick -> Tails.Pick(), and while
                // coiling it hides RMB from the game (GoPointer.AltButtonDown/Held return false). That swallows every
                // Breathing Lateens Alt+RMB action (yard dip, tack line cast-off/belay, shroud shift), so refuse the pick there.
                MethodInfo tailsPick = AccessTools.Method(tailsType, "Pick");
                _tailsMouseField = AccessTools.Field(tailsType, "_mouse");
                if (tailsPick != null)
                {
                    harmony.Patch(
                        tailsPick,
                        prefix: new HarmonyMethod(typeof(ModCompatibilityPatches), nameof(HandOverHand_TailsPick_Prefix)));
                }
                else
                {
                    Plugin.Log.LogWarning("[Compat] Hand Over Hand: Tails.Pick not found; Alt+RMB on lateen winches may start coiling instead.");
                }

                // Give our custom alt ropes realistic travel lengths (18m for heavy yard pitch tackle, 11m for sheet ease)
                Type ropeTravelType = AccessTools.TypeByName("SailwindHandOverHand.RopeTravel");
                if (ropeTravelType != null)
                {
                    MethodInfo metersMethod = AccessTools.Method(ropeTravelType, "Meters", new[] { typeof(RopeController) });
                    if (metersMethod != null)
                    {
                        harmony.Patch(
                            metersMethod,
                            prefix: new HarmonyMethod(typeof(ModCompatibilityPatches), nameof(HandOverHand_RopeTravel_Meters_Prefix)));
                    }
                }

                _hasHandOverHand = true;
                Plugin.Log.LogInfo("[Compat] Sailwind Hand Over Hand detected: on-demand Alt-Mode rope coils & input compatibility enabled.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Compat] Failed to initialize Sailwind Hand Over Hand integration: {ex.Message}");
            }
        }

        /// <summary>
        /// When Alt is held on a lateen winch (or a winch with a belayed tack line), let Breathing Lateens
        /// own the Alt+LMB interaction instead of HandOverHand starting a stock rope grip.
        /// </summary>
        private static bool HandOverHand_RopeTravel_Meters_Prefix(RopeController rope, ref float __result)
        {
            if (rope is LateenAltRopeController alt)
            {
                __result = alt.Kind == AltWinchKind.YardPitch ? 18.0f : 11.0f;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Blocks HandOverHand's RMB rope pick-up / coiling whenever the RMB press belongs to Breathing Lateens:
        ///   - carrying a yard tack line (plain RMB on a winch belays it),
        ///   - Alt held while pointing at a lateen reef/sheet winch or a winch with a belayed tack line,
        ///   - Alt held while looking at a yard tack or running shrouds.
        /// Returning null makes Tails.Tick skip coiling, so RMB reaches GoPointerButton.OnAltActivate as usual.
        /// </summary>
        private static bool HandOverHand_TailsPick_Prefix(ref object __result)
        {
            try
            {
                if (!BetterLateensOwnsRightClick()) return true;
                __result = null;
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool BetterLateensOwnsRightClick()
        {
            GoPointer mouse = _tailsMouseField != null ? _tailsMouseField.GetValue(null) as GoPointer : null;
            GPButtonRopeWinch winch = mouse != null ? PointedAtButtonRef(mouse) as GPButtonRopeWinch : null;

            if (LateenTackVang.CarriedVang != null) return winch != null;
            if (!Plugin.IsAltHeld()) return false;

            if (winch != null)
            {
                return LateenTackVang.TryGetBelayedOnWinch(winch, out _)
                    || WinchAltModePatches.TryGetLateenWinchInfo(winch, out _, out _);
            }

            return LateenTackVang.HoveredVang != null || LateenShroudShifter.HoveredShifter != null;
        }

        private static bool HandOverHand_OnActivatePrefix_Guard(GPButtonRopeWinch __instance, ref bool __result)
        {
            if (!Plugin.IsAltHeld()) return true;
            if (LateenTackVang.TryGetBelayedOnWinch(__instance, out _)
                || WinchAltModePatches.TryGetLateenWinchInfo(__instance, out _, out _))
            {
                __result = true;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Called when the player interacts with a lateen reef or sheet winch via Alt+LMB.
        /// Spawns a real on-demand Hand Over Hand coil beside that winch (zero deck clutter until first used!),
        /// which the player can then grab, haul hand-over-hand, drop anywhere on deck, or coil back up.
        /// </summary>
        internal static void OnAltSessionStart(GPButtonRopeWinch sourceWinch, LateenTrimState trim, AltWinchKind kind)
        {
            if (!_hasHandOverHand || sourceWinch == null || trim == null) return;
            if (kind != AltWinchKind.YardPitch && kind != AltWinchKind.SailTension) return;
            if (GameState.currentShipyard != null) return;

            if (AltCoilProxies.TryGetValue(sourceWinch, out GameObject existing) && existing != null)
            {
                return; // Coil already spawned for this winch
            }

            try
            {
                PurchasableBoat boat = WinchBoatRef(sourceWinch);
                if (boat == null || !boat.isPurchased()) return;

                LineRenderer srcLine = sourceWinch.rope != null ? sourceWinch.rope.GetComponent<LineRenderer>() : null;
                RopeEffect srcEffect = sourceWinch.rope != null ? sourceWinch.rope.GetComponent<RopeEffect>() : null;
                if (srcLine == null || srcLine.sharedMaterial == null) return;

                string label = kind == AltWinchKind.YardPitch ? "yard pitch" : "sheet ease";
                GameObject proxyGo = new GameObject($"BL_AltCoil_{label}");
                proxyGo.layer = 2; // Ignore Raycast so invisible proxy never blocks clicking the real winch!
                proxyGo.transform.SetParent(sourceWinch.transform.parent, false);
                // Anchor dead-center inside the real winch drum so the rope end NEVER floats outside the winch!
                proxyGo.transform.position = sourceWinch.transform.position;
                proxyGo.transform.rotation = sourceWinch.transform.rotation;

                SphereCollider col = proxyGo.AddComponent<SphereCollider>();
                col.radius = 0.015f;
                col.isTrigger = true;

                // Mirror material, width, and texture mode from the real winch's rope so Tails renders an identical rope
                LineRenderer proxyLine = proxyGo.AddComponent<LineRenderer>();
                proxyLine.sharedMaterial = srcLine.sharedMaterial;
                proxyLine.textureMode = srcLine.textureMode;
                proxyLine.alignment = srcLine.alignment;
                proxyLine.widthMultiplier = srcLine.widthMultiplier;
                proxyLine.startWidth = srcLine.startWidth;
                proxyLine.endWidth = srcLine.endWidth;
                proxyLine.colorGradient = srcLine.colorGradient;
                proxyLine.shadowCastingMode = srcLine.shadowCastingMode;
                proxyLine.receiveShadows = srcLine.receiveShadows;
                proxyLine.positionCount = 2;
                proxyLine.SetPosition(0, proxyGo.transform.position);
                proxyLine.SetPosition(1, proxyGo.transform.position + Vector3.up * 0.1f);
                proxyLine.enabled = false;

                RopeEffect proxyEffect = proxyGo.AddComponent<RopeEffect>();
                proxyEffect.ropeWidth = srcEffect != null ? srcEffect.ropeWidth : srcLine.startWidth;
                proxyEffect.attachment = (srcEffect != null && srcEffect.attachment != null)
                    ? srcEffect.attachment
                    : proxyGo.transform;
                proxyEffect.enabled = false;

                LateenAltRopeController altRope = proxyGo.AddComponent<LateenAltRopeController>();
                altRope.Init(trim, kind, sourceWinch);

                GPButtonRopeWinch proxyWinch = proxyGo.AddComponent<GPButtonRopeWinch>();
                proxyWinch.rope = altRope;
                proxyWinch.gearRatio = sourceWinch.gearRatio > 0f ? sourceWinch.gearRatio : 5f;
                proxyWinch.rotationSpeed = sourceWinch.rotationSpeed > 0f ? sourceWinch.rotationSpeed : 10f;
                proxyWinch.description = label;
                WinchBoatRef(proxyWinch) = boat;
                WinchRopeEffectRef(proxyWinch) = proxyLine;

                AltCoilProxies[sourceWinch] = proxyGo;

                // Immediately register with HandOverHand's Tails, drop off the drum, and lay the new coil ~0.72m toward
                // the player's feet (slightly to the side) so it NEVER overlaps the vanilla coil while exiting cleanly from the drum!
                object tailObj = _tailsAddMethod?.Invoke(null, new object[] { proxyWinch });
                if (tailObj != null && _tailsCapsizeMethod != null)
                {
                    _tailsCapsizeMethod.Invoke(null, new[] { tailObj });
                    TryLayCoilTowardPlayer(tailObj);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Compat] Failed to spawn Hand Over Hand alt coil: {ex.Message}");
            }
        }

        private static void TryLayCoilTowardPlayer(object tailObj)
        {
            if (_tailsLayToMethod == null || _tailsRadiusMethod == null || _tailFrameField == null || _tailPathField == null) return;
            Camera cam = Camera.main;
            if (cam == null) return;

            try
            {
                Transform frame = _tailFrameField.GetValue(tailObj) as Transform;
                List<Vector3> path = _tailPathField.GetValue(tailObj) as List<Vector3>;
                if (frame == null || path == null || path.Count == 0) return;

                float radius = (float)_tailsRadiusMethod.Invoke(null, new object[] { tailObj });
                Vector3 belayDeck = frame.TransformPoint(path[0]);
                Vector3 toPlayer = Vector3.ProjectOnPlane(cam.transform.position - belayDeck, frame.up);
                if (toPlayer.sqrMagnitude < 0.01f) toPlayer = Vector3.ProjectOnPlane(cam.transform.right, frame.up);
                Vector3 sideOffset = Vector3.Cross(frame.up, toPlayer.normalized) * 0.25f;
                Vector3 targetSpot = belayDeck + toPlayer.normalized * 0.72f + sideOffset;

                if (path.Count > 1) path.RemoveRange(1, path.Count - 1);
                _tailsLayToMethod.Invoke(null, new object[] { tailObj, belayDeck, targetSpot, radius });
                _tailDirtyField?.SetValue(tailObj, true);
            }
            catch
            {
                // Keep default Capsize landing if layout differs
            }
        }

        internal static void DestroyCoilProxy(GPButtonRopeWinch sourceWinch)
        {
            if (sourceWinch == null) return;
            if (AltCoilProxies.TryGetValue(sourceWinch, out GameObject go))
            {
                AltCoilProxies.Remove(sourceWinch);
                if (go != null) UnityEngine.Object.Destroy(go);
            }
        }
    }
}
