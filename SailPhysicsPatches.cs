using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    [HarmonyPatch]
    internal static class SailPhysicsPatches
    {
        private static readonly AccessTools.FieldRef<Sail, float> SailRelativeWindAngle =
            AccessTools.FieldRefAccess<Sail, float>("relativeWindAngle");

        private static readonly AccessTools.FieldRef<Sail, float> SailTotalWindForce =
            AccessTools.FieldRefAccess<Sail, float>("totalWindForce");

        private static readonly AccessTools.FieldRef<Sail, float> SailUnamplifiedForward =
            AccessTools.FieldRefAccess<Sail, float>("unamplifiedForwardForce");

        private static readonly AccessTools.FieldRef<Sail, float> SailUnamplifiedSideway =
            AccessTools.FieldRefAccess<Sail, float>("unamplifiedSidewayForce");

        private static readonly AccessTools.FieldRef<Sail, bool> SailPushingBackwards =
            AccessTools.FieldRefAccess<Sail, bool>("pushingBoatBackwards");

        private static readonly AccessTools.FieldRef<Sail, Rigidbody> SailRigidbodyRef =
            AccessTools.FieldRefAccess<Sail, Rigidbody>("sailRigidbody");

        private static readonly AccessTools.FieldRef<WindCloth, Sail> WindClothSail =
            AccessTools.FieldRefAccess<WindCloth, Sail>("sail");

        private static readonly AccessTools.FieldRef<WindCloth, Cloth> WindClothComponent =
            AccessTools.FieldRefAccess<WindCloth, Cloth>("cloth");

        private static readonly AccessTools.FieldRef<RopeControllerSailAngle, Sail> AngleCtrlSail =
            AccessTools.FieldRefAccess<RopeControllerSailAngle, Sail>("sail");

        private static readonly AccessTools.FieldRef<RopeControllerSailAngle, RopeEffect> AngleCtrlMainRope =
            AccessTools.FieldRefAccess<RopeControllerSailAngle, RopeEffect>("mainRope");

        internal static LateenTrimState GetOrCreateTrim(Sail sail)
        {
            if (sail == null || sail.category != SailCategory.lateen)
            {
                return null;
            }

            LateenTrimState trim = sail.GetComponent<LateenTrimState>();
            if (trim == null)
            {
                trim = sail.gameObject.AddComponent<LateenTrimState>();
            }
            trim.Initialize(sail);
            return trim;
        }

        [HarmonyPatch(typeof(Sail), "Start")]
        [HarmonyPostfix]
        private static void Sail_Start_Postfix(Sail __instance)
        {
            if (__instance.category == SailCategory.lateen)
            {
                GetOrCreateTrim(__instance);
            }
        }

        [HarmonyPatch(typeof(Sail), "ChangeScale")]
        [HarmonyPostfix]
        private static void Sail_ChangeScale_Postfix(Sail __instance)
        {
            if (__instance.category != SailCategory.lateen) return;
            LateenTrimState trim = __instance.GetComponent<LateenTrimState>();
            if (trim != null)
            {
                trim.RefreshBasePositionFromScale();
            }
        }

        [HarmonyPatch(typeof(Sail), "ApplyRotationFromWind")]
        [HarmonyPrefix]
        private static bool Sail_ApplyRotationFromWind_Prefix(Sail __instance)
        {
            if (__instance.category != SailCategory.lateen) return true;

            LateenTrimState trim = __instance.GetComponent<LateenTrimState>();
            if (trim == null) return true;

            Rigidbody sailRb = SailRigidbodyRef(__instance);
            if (sailRb == null) return true;

            // Keep weathervane lever arm on the mast hinge stable so pitching the yard horizontal never flips torque
            Vector3 stablePos = __instance.transform.TransformPoint(trim.BaseWindCenterInSailSpace);
            sailRb.AddForceAtPosition(
                __instance.apparentWind * 0.22f * __instance.GetCurrentShadowMult(),
                stablePos,
                ForceMode.Force);
            return false;
        }

        [HarmonyPatch(typeof(Sail), "UpdateWindForceOnSail")]
        [HarmonyPrefix]
        private static void Sail_UpdateWindForceOnSail_Prefix(Sail __instance, out float __state)
        {
            __state = __instance.upwindEfficiency;
        }

        [HarmonyPatch(typeof(Sail), "UpdateWindForceOnSail")]
        [HarmonyPostfix]
        private static void Sail_UpdateWindForceOnSail_Postfix(Sail __instance, float __state)
        {
            // Always guarantee base upwindEfficiency stays untouched
            __instance.upwindEfficiency = __state;

            if (__instance.category != SailCategory.lateen) return;
            if (__instance.shipRigidbody == null) return;

            LateenTrimState trim = __instance.GetComponent<LateenTrimState>();
            if (trim == null || !trim.HasValidAerodynamics) return;

            // Replace vanilla rigid-yard force with true Lift + Drag aerodynamic vector (LiftCoeff * eL + DragCoeff * eD)
            float effAlpha = trim.EffectiveAlphaDeg;
            SailRelativeWindAngle(__instance) = effAlpha;

            float totalWind = SailTotalWindForce(__instance);
            // Keep base upwindEfficiency capped < 0.88 so cl/cd (which already include camber, pitch, AR & tack)
            // never double-count AND L/D angular rotation of HorizontalForceDir always passes cleanly into fwdShare!
            float effUpwind = Mathf.Clamp(__state, 0.05f, 0.88f);

            float rawForce = totalWind * trim.AeroForceMag
                           * Mathf.Max(Debugger.instance.debugYardMult, __instance.currentUnroll);

            if (__instance.damage != null && __instance.damage.sunk)
            {
                rawForce = 0f;
            }

            float wideWindFactor = Mathf.InverseLerp(25f, 80f, effAlpha);
            float wideSpill = Mathf.Lerp(1.0f, trim.GetSheetCaptureFactor(), wideWindFactor);
            float finalApplied = rawForce * trim.HorizontalForceScale * wideSpill;
            __instance.appliedWindForce = finalApplied;

            // Project true Lift+Drag resultant direction onto ship axes (high L/D points further forward; high induced drag rotates aft into heel!)
            Vector3 forceDir = trim.HorizontalForceDir;
            Vector3 shipFwd = __instance.shipRigidbody.transform.TransformDirection(Vector3.forward);
            Vector3 shipRight = __instance.shipRigidbody.transform.TransformDirection(Vector3.right);

            float fwdAngle = Vector3.Angle(forceDir, shipFwd);
            float fwdSign = 1f;
            if (fwdAngle > 90f)
            {
                fwdSign = -0.33f;
                fwdAngle = 180f - fwdAngle;
            }
            SailPushingBackwards(__instance) = fwdSign < 0f;

            float rightAngle = Vector3.Angle(forceDir, shipRight);
            float rightSign = rightAngle > 90f ? -1f : 1f;

            float fwdShare = Mathf.Lerp((90f - fwdAngle) / 90f, 1f, effUpwind);
            float sideShare = fwdAngle / 90f;

            SailUnamplifiedForward(__instance) = fwdSign * finalApplied * fwdShare;
            SailUnamplifiedSideway(__instance) = rightSign * finalApplied * sideShare * trim.GetSidewayForceMultiplier();
        }

        [HarmonyPatch(typeof(Sail), "ApplyForce")]
        [HarmonyPostfix]
        private static void Sail_ApplyForce_Postfix(Sail __instance)
        {
            if (GameState.currentShipyard != null) return;
            if (__instance.category != SailCategory.lateen) return;
            if (__instance.shipRigidbody == null || __instance.windcenter == null) return;
            if (__instance.currentUnroll < 0.05f) return;
            if (__instance.damage != null && __instance.damage.sunk) return;

            LateenTrimState trim = __instance.GetComponent<LateenTrimState>();
            if (trim == null || !trim.HasValidAerodynamics) return;

            // Upward-only bounded vertical lift from lowered/tilted lateen yards (e.g. running downwind):
            // gently lightens the bow and counteracts nose-diving without ever lifting boats airborne or pushing hulls underwater!
            float upLiftShare = Mathf.Clamp(Vector3.Dot(trim.RealSwungNormal, Vector3.up), 0f, 0.45f);
            if (upLiftShare <= 0.02f) return;

            float rawDriveN = Mathf.Max(0f, __instance.appliedWindForce) * __instance.GetRealSailPower() * 50f;
            float rawUpN = rawDriveN * upLiftShare * 0.35f;
            float maxSafeLiftN = __instance.shipRigidbody.mass * 9.81f * 0.12f;
            float clampedUpN = Mathf.Min(rawUpN, maxSafeLiftN);
            if (clampedUpN > 1f)
            {
                __instance.shipRigidbody.AddForceAtPosition(Vector3.up * clampedUpN, __instance.windcenter.position, ForceMode.Force);
            }
        }

        [HarmonyPatch(typeof(RopeControllerSailReef), "UpdateSailUnroll")]
        [HarmonyPostfix]
        private static void RopeControllerSailReef_UpdateSailUnroll_Postfix(RopeControllerSailReef __instance)
        {
            if (__instance.sail == null || __instance.sail.category != SailCategory.lateen) return;
            if ((bool)GameState.currentShipyard && !__instance.sail.IsInstalled()) return;

            LateenTrimState trim = GetOrCreateTrim(__instance.sail);
            if (trim == null) return;

            // Only split the reefing winch if optional ReefExtraDropDistance > 0; otherwise 100% vanilla reefing!
            if (Plugin.ReefExtraDropDistance.Value <= 0.001f)
            {
                trim.reefExtraSlack = 0f;
                return;
            }

            float rawUnroll = __instance.reverseReefing ? (1f - __instance.currentLength) : __instance.currentLength;
            const float splitPoint = 0.85f;

            if (rawUnroll <= 0.001f)
            {
                __instance.sail.currentUnroll = 0f;
                trim.reefExtraSlack = 0f;
            }
            else if (rawUnroll < splitPoint)
            {
                __instance.sail.currentUnroll = Mathf.Clamp01(rawUnroll / splitPoint);
                trim.reefExtraSlack = 0f;
            }
            else
            {
                __instance.sail.currentUnroll = 1f;
                trim.reefExtraSlack = Mathf.Clamp01((rawUnroll - splitPoint) / (1f - splitPoint));
            }
        }

        [HarmonyPatch(typeof(WindCloth), "Update")]
        [HarmonyPostfix]
        private static void WindCloth_Update_Postfix(WindCloth __instance)
        {
            Sail sail = WindClothSail(__instance);
            if (sail == null || sail.category != SailCategory.lateen) return;

            LateenTrimState trim = sail.GetComponent<LateenTrimState>();
            if (trim == null) return;

            Cloth cloth = WindClothComponent(__instance);
            if (cloth == null) return;

            // In Shipyard, keep the sailcloth crisp, taut, and flat (no gravity sag) so shaping & sizing are easy to judge!
            if (GameState.currentShipyard != null)
            {
                cloth.useGravity = false;
                cloth.externalAcceleration = Vector3.zero;
                cloth.randomAcceleration = Vector3.zero;
                cloth.stretchingStiffness = 1.0f;
                cloth.bendingStiffness = 0.35f;
                cloth.damping = 0.95f;
                return;
            }

            cloth.useGravity = true;

            // Smooth pressure & camber billow modulation + real aerodynamic lift normal acceleration
            // (Vanilla WindCloth only applies raw apparentWind * 0.25, which at low alpha=20..30° has tiny perpendicular
            // component and lets gravity sag the cloth even when aerodynamic lift P=1.9 is strong!)
            float luff = trim.LuffIntensity;
            float billowMult = Plugin.EnableClothBillowMod.Value ? trim.GetBillowMultiplier() : 1f;
            if (Plugin.EnableClothBillowMod.Value)
            {
                cloth.externalAcceleration *= billowMult;
            }

            float unloadFactor = Mathf.Clamp01(1f - trim.UnloadDebug * 0.85f);
            float badTackPinch = Mathf.Lerp(0.78f, 1.0f, trim.TackQuality);
            float stall = trim.StallIntensity;
            if (trim.HasValidAerodynamics && sail.currentUnroll >= 0.1f && trim.AerodynamicPressure > 0.05f)
            {
                float aeroLift = trim.AerodynamicPressure * (1f - luff * 0.90f) * unloadFactor * badTackPinch * sail.currentUnroll;
                // Do NOT double-multiply by billowMult (aeroLift already includes luff & unloadFactor!)
                float liftAccel = Mathf.Min(aeroLift * 3.4f * Mathf.Lerp(0.85f, 1.15f, trim.CamberAmount), 10f);
                cloth.externalAcceleration += trim.RealSwungNormal * liftAccel;
            }

            // Keep stretchingStiffness = 1.0 (vanilla) so free INF particles NEVER scallop into sawtooth teeth between the 13 yard pins!
            // Modulating bendingStiffness with a gentle filled floor (0.05..0.38) prevents luff-edge folding while still draping softly when unloaded.
            float pressureFill = Mathf.Clamp01(trim.AerodynamicPressure * (1f - luff * 0.85f) * unloadFactor);
            float bendFloor = Mathf.Lerp(0.0f, 0.05f, unloadFactor * (1f - luff));
            cloth.stretchingStiffness = 1.0f;
            cloth.bendingStiffness = Mathf.Lerp(bendFloor, 0.38f, pressureFill * (1f - stall * 0.30f));

            // Intuitive Unity Cloth visual feedback:
            //   - Luffing: crisp transverse leading-edge flutter (too close to wind / over-eased)
            //   - Stalled / over-bellied upwind: heavier low-amplitude leeward buffet so player can SEE trim inefficiency!
            //   - Optimal attached flow: zero random turbulence, smooth taut airfoil!
            if (luff > 0.05f && sail.currentUnroll >= 0.1f)
            {
                float targetDamp = Mathf.Max(__instance.minClothDamping, 0.09f);
                cloth.damping = Mathf.Lerp(cloth.damping, targetDamp, luff * 0.85f);

                float windMag = Mathf.Min(sail.apparentWind.magnitude, 14f);
                float t = Time.time + (sail.GetInstanceID() & 255) * 0.19f;
                float luffWave = Mathf.Sin(t * 3.8f) * 0.65f + Mathf.Sin(t * 6.4f + 1.1f) * 0.35f;
                Vector3 n = trim.SailNormalWorld;
                cloth.externalAcceleration += n * (luffWave * windMag * luff * 0.30f * sail.currentUnroll);

                float flap = windMag * luff * 0.40f * sail.currentUnroll;
                cloth.randomAcceleration = new Vector3(
                    (Mathf.Abs(n.x) * 0.85f + 0.15f) * flap,
                    flap * 0.15f,
                    (Mathf.Abs(n.z) * 0.85f + 0.15f) * flap);
            }
            else if (stall > 0.20f && sail.currentUnroll >= 0.1f)
            {
                float windMag = Mathf.Min(sail.apparentWind.magnitude, 14f);
                float buffet = windMag * stall * 0.16f * sail.currentUnroll;
                Vector3 n = trim.RealSwungNormal;
                cloth.randomAcceleration = new Vector3(
                    (Mathf.Abs(n.x) * 0.70f + 0.30f) * buffet,
                    buffet * 0.25f,
                    (Mathf.Abs(n.z) * 0.70f + 0.30f) * buffet);
            }
            else if (trim.UnloadDebug > 0.25f && sail.currentUnroll >= 0.1f)
            {
                // Gentle slow breathing wave + subtle ripple along slack hanging foot folds in calm / light breeze!
                float slackWeight = Mathf.InverseLerp(0.25f, 0.90f, trim.UnloadDebug) * sail.currentUnroll;
                float breeze = Mathf.Clamp(sail.apparentWind.magnitude, 0.9f, 5.5f);
                float t = Time.time + (sail.GetInstanceID() & 255) * 0.13f;
                float slowWave = Mathf.Sin(t * 1.15f) * 0.65f + Mathf.Sin(t * 2.05f + 1.7f) * 0.35f;
                Vector3 n = trim.RealSwungNormal;

                cloth.externalAcceleration += n * (slowWave * slackWeight * breeze * 0.32f);
                float ripple = slackWeight * breeze * 0.11f;
                cloth.randomAcceleration = new Vector3(
                    (Mathf.Abs(n.x) * 0.80f + 0.20f) * ripple,
                    ripple * 0.12f,
                    (Mathf.Abs(n.z) * 0.80f + 0.20f) * ripple);
                cloth.damping = Mathf.Lerp(cloth.damping, Mathf.Max(__instance.minClothDamping, 0.11f), slackWeight * 0.55f);
            }
            else
            {
                cloth.randomAcceleration = Vector3.zero;
            }
        }

        [HarmonyPatch(typeof(RopeControllerSailAngle), "UpdateRopes")]
        [HarmonyPostfix]
        private static void RopeControllerSailAngle_UpdateRopes_Postfix(RopeControllerSailAngle __instance)
        {
            Sail sail = AngleCtrlSail(__instance);
            if (sail == null || sail.category != SailCategory.lateen) return;

            LateenTrimState trim = sail.GetComponent<LateenTrimState>();
            if (trim == null || trim.SheetRopeEffect == null) return;

            // Keep Update() synced with LateUpdate()'s already-smoothed SheetSlackAmount so vanilla UpdateRopes() never fights it
            RopeEffect sheetRope = trim.SheetRopeEffect;
            if (sheetRope != AngleCtrlMainRope(__instance))
            {
                sheetRope.currentRopeLength = 1f;
                sheetRope.totalRopeLength = Mathf.Clamp(1f - trim.SheetSlackAmount, 0.44f, 1.0f);
            }
        }
    }
}
