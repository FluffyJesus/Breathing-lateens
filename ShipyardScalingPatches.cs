using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    internal class BetterLateensClewButton : GoPointerButton
    {
        public int aftDir;
        public int upDir;

        private static BetterLateensClewButton _heldButton;
        private static float _heldTimer;

        public void SetText(string text)
        {
            TextMesh tm = GetComponentInChildren<TextMesh>(true);
            if (tm != null)
            {
                tm.text = text;
            }
        }

        public override void ExtraLateUpdate()
        {
            if (_heldButton == this && (Input.GetMouseButtonUp(0) || !Input.GetMouseButton(0)))
            {
                _heldButton = null;
            }
            if (_heldButton == this)
            {
                _heldTimer -= Time.deltaTime;
                if (_heldTimer <= 0f)
                {
                    _heldTimer = 0.06f;
                    ApplyStep();
                }
            }
        }

        public override void OnActivate()
        {
            UISoundPlayer.instance?.PlayUISound(UISounds.buttonHover, 0.33f, 3f);
            ShipyardUI.instance?.HideNewSailButtons();
            ShipyardUI.instance?.CloseSailCategoryMenu();
            ApplyStep();

            if (_heldButton != this)
            {
                _heldButton = this;
                _heldTimer = 0.18f;
            }
        }

        private void ApplyStep()
        {
            if (GameState.currentShipyard == null || GameState.currentShipyard.sailInstaller == null) return;
            Sail currentSail = GameState.currentShipyard.sailInstaller.GetCurrentSail();
            if (currentSail == null || currentSail.category != SailCategory.lateen || currentSail.IsInstalled()) return;

            LateenTrimState trim = SailPhysicsPatches.GetOrCreateTrim(currentSail);
            if (trim != null)
            {
                trim.AdjustClewShapeSteps(aftDir, upDir);
            }
        }
    }

    internal static class ShipyardScalingPatches
    {
        private struct LateenOrderSnapshot
        {
            public float Pitch;
            public float Ease;
            public int DipSide;
            public float ClewAft;
            public float ClewUp;
        }

        private static bool _initialized;
        private static Type _seScalerType;
        private static FieldInfo _seSailField;
        private static FieldInfo _seAngleLimitsField;

        private static readonly FieldInfo UiScaleUpField = AccessTools.Field(typeof(ShipyardUI), "scaleUpButton");
        private static readonly FieldInfo UiScaleDownField = AccessTools.Field(typeof(ShipyardUI), "scaleDownButton");
        private static readonly FieldInfo UiMoveDownField = AccessTools.Field(typeof(ShipyardUI), "moveDownButton");
        private static readonly FieldInfo ShipyardCurrentShipField = AccessTools.Field(typeof(Shipyard), "currentShip");
        private static readonly FieldInfo ColCheckerSailField = AccessTools.Field(typeof(ShipyardSailColChecker), "sail");
        private static readonly FieldInfo ColCheckerInitialRotField = AccessTools.Field(typeof(ShipyardSailColChecker), "initialRot");

        private static readonly List<GameObject> _clewButtons = new List<GameObject>();
        private static ShipyardUI _buttonsOwner;

        private static readonly Dictionary<string, LateenOrderSnapshot> _orderSnapshot =
            new Dictionary<string, LateenOrderSnapshot>();
        private static bool _inCancelOrder;

        internal static void Init(Harmony harmony)
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                // 1) Patch ShipyardUI.UpdateMoveButtons to spawn & toggle our 4 Clew Shaping buttons for uninstalled lateen sails
                MethodInfo updateMoveButtons = AccessTools.Method(typeof(ShipyardUI), "UpdateMoveButtons");
                if (updateMoveButtons != null)
                {
                    harmony.Patch(
                        updateMoveButtons,
                        postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(ShipyardUI_UpdateMoveButtons_Postfix)));
                }

                // 2) Patch Shipyard.ResetOrder & CancelOrder so previously shaped sails survive CancelOrder()
                MethodInfo resetOrder = AccessTools.Method(typeof(Shipyard), "ResetOrder");
                if (resetOrder != null)
                {
                    harmony.Patch(
                        resetOrder,
                        postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(Shipyard_ResetOrder_Postfix)));
                }

                MethodInfo cancelOrder = AccessTools.Method(typeof(Shipyard), "CancelOrder");
                if (cancelOrder != null)
                {
                    harmony.Patch(
                        cancelOrder,
                        prefix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(Shipyard_CancelOrder_Prefix)),
                        postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(Shipyard_CancelOrder_Postfix)));
                }

                // 2b) Keep ShipyardSailColChecker aligned with the tilted lateen yard (vanilla RunColCheck resets localRotation = initialRot!)
                MethodInfo runColCheck = AccessTools.Method(typeof(ShipyardSailColChecker), "RunColCheck");
                if (runColCheck != null)
                {
                    harmony.Patch(
                        runColCheck,
                        postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(ColChecker_RunColCheck_Postfix)));
                }

                // 3) Integrate cleanly with ShipyardExpansion:
                //    - SetScaleAbs: sync base position & safe cloth refresh
                //    - Awake: widen lateen Tilt angleLimits to [horizontal+10° .. mastAxis]
                //    - SetAngle: sync neutral rotation & absolute physical pitch limits
                Type seScalerType = AccessTools.TypeByName("ShipyardExpansion.SailScaler");
                if (seScalerType != null)
                {
                    _seScalerType = seScalerType;
                    _seSailField = AccessTools.Field(seScalerType, "sail");
                    _seAngleLimitsField = AccessTools.Field(seScalerType, "angleLimits");

                    MethodInfo seAwakeMethod = AccessTools.Method(seScalerType, "Awake");
                    if (seAwakeMethod != null)
                    {
                        harmony.Patch(
                            seAwakeMethod,
                            postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(SE_SailScaler_Awake_Postfix)));
                    }

                    MethodInfo setAngleMethod = AccessTools.Method(seScalerType, "SetAngle", new[] { typeof(float) });
                    if (setAngleMethod != null)
                    {
                        harmony.Patch(
                            setAngleMethod,
                            prefix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(SE_SailScaler_SetAngle_Prefix)),
                            postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(SE_SailScaler_SetAngle_Postfix)));
                    }

                    MethodInfo setScaleAbsMethod = AccessTools.Method(seScalerType, "SetScaleAbs", new[] { typeof(float), typeof(float) });
                    if (setScaleAbsMethod != null)
                    {
                        harmony.Patch(
                            setScaleAbsMethod,
                            postfix: new HarmonyMethod(typeof(ShipyardScalingPatches), nameof(SE_SailScaler_SetScaleAbs_Postfix)));
                    }
                }

                Plugin.Log.LogInfo("Shipyard Clew-Corner Shaping active (vanilla uniform +/- Size preserved).");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to initialize Shipyard Clew Shaping patches: {ex}");
            }
        }

        private static void EnsureClewButtonsCreated(ShipyardUI ui)
        {
            if (ui == null) return;
            if (_buttonsOwner == ui && _clewButtons.Count == 4 && _clewButtons[0] != null) return;

            _clewButtons.Clear();
            _buttonsOwner = ui;

            GameObject scaleUp = UiScaleUpField?.GetValue(ui) as GameObject;
            GameObject scaleDown = UiScaleDownField?.GetValue(ui) as GameObject;
            GameObject moveDown = UiMoveDownField?.GetValue(ui) as GameObject;
            if (scaleUp == null || scaleDown == null || moveDown == null) return;

            Transform parent = scaleDown.transform.parent;
            Vector3 dx = moveDown.transform.localPosition - scaleDown.transform.localPosition;
            Vector3 dy = scaleDown.transform.localPosition - scaleUp.transform.localPosition;

            // Clean 4-button row directly below the existing Sail controls (uses the hidden Width row + space under Tilt)
            _clewButtons.Add(CreateClewButton(scaleDown, parent, scaleDown.transform.localPosition + dy - 2f * dx, "Clew\n◄", +1, 0));
            _clewButtons.Add(CreateClewButton(scaleDown, parent, scaleDown.transform.localPosition + dy - 1f * dx, "Clew\n►", -1, 0));
            _clewButtons.Add(CreateClewButton(scaleDown, parent, scaleDown.transform.localPosition + dy,           "Clew\n▲", 0, +1));
            _clewButtons.Add(CreateClewButton(scaleDown, parent, moveDown.transform.localPosition + dy,            "Clew\n▼", 0, -1));
        }

        private static GameObject CreateClewButton(GameObject template, Transform parent, Vector3 localPos, string label, int aftDir, int upDir)
        {
            GameObject go = UnityEngine.Object.Instantiate(template, parent);
            go.name = "BL_ClewButton_" + label.Replace("\n", "_");
            go.transform.localPosition = localPos;
            go.transform.localRotation = template.transform.localRotation;
            go.transform.localScale = template.transform.localScale;

            // Remove vanilla ShipyardButton (and any ShipyardExpansion SailScaleButton if present)
            foreach (GoPointerButton existing in go.GetComponents<GoPointerButton>())
            {
                UnityEngine.Object.DestroyImmediate(existing);
            }

            BetterLateensClewButton btn = go.AddComponent<BetterLateensClewButton>();
            btn.aftDir = aftDir;
            btn.upDir = upDir;
            btn.SetText(label);
            go.SetActive(false);
            return go;
        }

        private static void ShipyardUI_UpdateMoveButtons_Postfix(ShipyardUI __instance)
        {
            if (GameState.currentShipyard == null || GameState.currentShipyard.sailInstaller == null) return;
            EnsureClewButtonsCreated(__instance);

            Sail currentSail = GameState.currentShipyard.sailInstaller.GetCurrentSail();
            bool show = currentSail != null && currentSail.category == SailCategory.lateen && !currentSail.IsInstalled();

            // Sync exact mast-axis (-10° past mast) / deck-horizon (+10°) tilt limits onto ShipyardExpansion's SailScaler
            if (show && _seScalerType != null && _seAngleLimitsField != null)
            {
                Component scaler = currentSail.GetComponent(_seScalerType);
                LateenTrimState trim = SailPhysicsPatches.GetOrCreateTrim(currentSail);
                if (scaler != null && trim != null)
                {
                    trim.GetShipyardTiltLimits(out float minWrapDeg, out float maxPosDeg);
                    _seAngleLimitsField.SetValue(scaler, new float[] { minWrapDeg, maxPosDeg });
                }
            }

            for (int i = 0; i < _clewButtons.Count; i++)
            {
                if (_clewButtons[i] != null)
                {
                    _clewButtons[i].SetActive(show);
                }
            }
        }

        private static void SE_SailScaler_Awake_Postfix(object __instance)
        {
            if (__instance == null || _seSailField == null || _seAngleLimitsField == null) return;
            Sail sail = _seSailField.GetValue(__instance) as Sail;
            if (sail == null || sail.category != SailCategory.lateen) return;

            // IMPORTANT: Do NOT initialize LateenTrimState here in Awake() (before Sail.Start / SailConnections)!
            // Just widen angleLimits so saved Shipyard tilts load un-clamped; exact mast-axis limits are applied in ShipyardUI.
            _seAngleLimitsField.SetValue(__instance, new float[] { 275f, 75f });
        }

        private static void ColChecker_RunColCheck_Postfix(ShipyardSailColChecker __instance)
        {
            if (__instance == null || ColCheckerSailField == null) return;
            Sail sail = ColCheckerSailField.GetValue(__instance) as Sail;
            if (sail == null || sail.category != SailCategory.lateen) return;

            LateenTrimState trim = sail.GetComponent<LateenTrimState>();
            if (trim == null) return;

            float tiltY = trim.GetShipyardVisualTiltY();
            Vector3 e = __instance.transform.localEulerAngles;
            __instance.transform.localEulerAngles = new Vector3(e.x, tiltY, e.z);
        }

        private static void SE_SailScaler_SetAngle_Prefix(object __instance)
        {
            if (__instance == null || _seSailField == null || _seAngleLimitsField == null) return;
            if (GameState.currentShipyard == null || GameState.currentlyLoading) return;
            Sail sail = _seSailField.GetValue(__instance) as Sail;
            if (sail == null || sail.category != SailCategory.lateen || sail.IsInstalled()) return;

            LateenTrimState trim = SailPhysicsPatches.GetOrCreateTrim(sail);
            if (trim != null)
            {
                trim.GetShipyardTiltLimits(out float minWrapDeg, out float maxPosDeg);
                _seAngleLimitsField.SetValue(__instance, new float[] { minWrapDeg, maxPosDeg });
            }
        }

        private static void SE_SailScaler_SetAngle_Postfix(object __instance)
        {
            if (__instance == null || _seSailField == null) return;
            Sail sail = _seSailField.GetValue(__instance) as Sail;
            if (sail == null || sail.category != SailCategory.lateen) return;

            LateenTrimState trim = sail.GetComponent<LateenTrimState>();
            if (trim != null)
            {
                trim.RefreshBaseRotationFromShipyard();
            }

            // Also update colChecker.initialRot so vanilla RunColCheck() preserves the yard's tilted orientation!
            SailConnections conns = sail.GetComponent<SailConnections>();
            if (conns != null && conns.colChecker != null && ColCheckerInitialRotField != null && trim != null)
            {
                Transform ccTf = conns.colChecker.transform;
                Vector3 e = ccTf.localEulerAngles;
                ccTf.localEulerAngles = new Vector3(e.x, trim.GetShipyardVisualTiltY(), e.z);
                ColCheckerInitialRotField.SetValue(conns.colChecker, ccTf.localRotation);
            }
        }

        private static void SE_SailScaler_SetScaleAbs_Postfix(object __instance)
        {
            if (__instance == null || _seSailField == null) return;
            Sail sail = _seSailField.GetValue(__instance) as Sail;
            if (sail == null || sail.category != SailCategory.lateen) return;

            LateenTrimState trim = sail.GetComponent<LateenTrimState>();
            if (trim != null)
            {
                trim.RefreshBasePositionFromScale();
            }

            // Only refresh cloth when interactively scaling an uninstalled sail in Shipyard (never during Mast.LoadSail / CancelOrder!)
            if (GameState.currentShipyard != null && !GameState.currentlyLoading && !GameState.shipyardUpdatingOrder && !sail.IsInstalled())
            {
                try
                {
                    if (trim != null && trim.isActiveAndEnabled && sail.cloth != null)
                    {
                        ClothSkinningCoefficient[] coeffs = sail.cloth.coefficients;
                        trim.RefreshClothWithCoefficients(coeffs, fullToggle: true);
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"SE_SailScaler_SetScaleAbs_Postfix cloth refresh skipped: {ex.Message}");
                }
            }
        }

        private static void Shipyard_ResetOrder_Postfix(Shipyard __instance)
        {
            // CancelOrder() calls ResetOrder() internally AFTER LoadData() recreates default sails —
            // never overwrite our saved snapshot while CancelOrder() is in progress!
            if (_inCancelOrder) return;
            SnapshotBoatLateens(__instance);
        }

        private static void Shipyard_CancelOrder_Prefix()
        {
            _inCancelOrder = true;
        }

        private static void Shipyard_CancelOrder_Postfix(Shipyard __instance)
        {
            try
            {
                RestoreBoatLateens(__instance);
            }
            finally
            {
                _inCancelOrder = false;
            }
        }

        private static void SnapshotBoatLateens(Shipyard shipyard)
        {
            _orderSnapshot.Clear();
            GameObject ship = ShipyardCurrentShipField?.GetValue(shipyard) as GameObject;
            if (ship == null) return;

            BoatRefs boatRefs = ship.GetComponent<BoatRefs>();
            if (boatRefs == null || boatRefs.masts == null) return;

            foreach (Mast mast in boatRefs.masts)
            {
                if (mast == null || mast.sails == null) continue;
                for (int sIdx = 0; sIdx < mast.sails.Count; sIdx++)
                {
                    GameObject sailGo = mast.sails[sIdx];
                    if (sailGo == null) continue;
                    Sail sail = sailGo.GetComponent<Sail>();
                    if (sail == null || sail.category != SailCategory.lateen) continue;

                    LateenTrimState trim = sail.GetComponent<LateenTrimState>();
                    if (trim == null) continue;

                    string key = $"{mast.orderIndex}|{sIdx}|{sail.prefabIndex}";
                    _orderSnapshot[key] = new LateenOrderSnapshot
                    {
                        Pitch = trim.yardPitch,
                        Ease = trim.sheetEase,
                        DipSide = trim.dipSide,
                        ClewAft = trim.ClewAftOffset,
                        ClewUp = trim.ClewUpOffset
                    };
                }
            }
        }

        private static void RestoreBoatLateens(Shipyard shipyard)
        {
            if (_orderSnapshot.Count == 0) return;
            GameObject ship = ShipyardCurrentShipField?.GetValue(shipyard) as GameObject;
            if (ship == null) return;

            BoatRefs boatRefs = ship.GetComponent<BoatRefs>();
            if (boatRefs == null || boatRefs.masts == null) return;

            foreach (Mast mast in boatRefs.masts)
            {
                if (mast == null || mast.sails == null) continue;
                for (int sIdx = 0; sIdx < mast.sails.Count; sIdx++)
                {
                    GameObject sailGo = mast.sails[sIdx];
                    if (sailGo == null) continue;
                    Sail sail = sailGo.GetComponent<Sail>();
                    if (sail == null || sail.category != SailCategory.lateen) continue;

                    string key = $"{mast.orderIndex}|{sIdx}|{sail.prefabIndex}";
                    if (_orderSnapshot.TryGetValue(key, out LateenOrderSnapshot snap))
                    {
                        LateenTrimState trim = SailPhysicsPatches.GetOrCreateTrim(sail);
                        if (trim != null)
                        {
                            trim.yardPitch = snap.Pitch;
                            trim.sheetEase = snap.Ease;
                            trim.SetDipSideImmediate(snap.DipSide);
                            trim.SetClewShape(snap.ClewAft, snap.ClewUp, refreshClothAndShipyard: false);
                        }
                    }
                }
            }
        }
    }
}
