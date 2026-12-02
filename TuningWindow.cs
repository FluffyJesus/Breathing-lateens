using BepInEx.Configuration;
using UnityEngine;

namespace BetterLateens
{
    internal class TuningWindow : MonoBehaviour
    {
        private bool _visible;
        private Rect _windowRect = new Rect(24f, 24f, 450f, 680f);
        private Vector2 _scrollPos;
        private bool _prevCursorVisible;
        private CursorLockMode _prevCursorLock;

        private void Update()
        {
            if (Input.GetKeyDown(Plugin.TuningWindowKey.Value))
            {
                SetVisible(!_visible);
            }

            if (_visible)
            {
                if (Cursor.lockState != CursorLockMode.None)
                {
                    Cursor.lockState = CursorLockMode.None;
                }
                if (!Cursor.visible)
                {
                    Cursor.visible = true;
                }
            }
        }

        private void SetVisible(bool show)
        {
            if (_visible == show) return;
            _visible = show;

            if (_visible)
            {
                _prevCursorVisible = Cursor.visible;
                _prevCursorLock = Cursor.lockState;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                MouseLook.ToggleMouseLook(false);
            }
            else
            {
                Cursor.lockState = _prevCursorLock;
                Cursor.visible = _prevCursorVisible;
                MouseLook.ToggleMouseLook(true);
            }
        }

        private void OnGUI()
        {
            if (!_visible) return;
            _windowRect = GUI.Window(846213, _windowRect, DrawWindow, $"{Plugin.PluginName} v{Plugin.PluginVersion}  [{Plugin.TuningWindowKey.Value} to close]");
        }

        private void DrawWindow(int id)
        {
            _scrollPos = GUILayout.BeginScrollView(_scrollPos);

            DrawSection("Live Telemetry (Nearest Lateen Sails)");
            DrawLiveTelemetry();

            DrawShipyardClewSection();

            DrawSection("Yard & Sheet Trim");
            DrawSlider("Winch Sensitivity", Plugin.AltWinchSensitivity, 0.2f, 3.0f, "F2");
            DrawSlider("Max Pitch Up (°)", Plugin.MaxPitchUpDegrees, 5f, 45f, "F0");
            DrawSlider("Max Pitch Down (°)", Plugin.MaxPitchDownDegrees, 5f, 80f, "F0");
            DrawSlider("Yard Sheet Flex (°)", Plugin.YardSheetFlexDeg, 0f, 15f, "F1");
            DrawSlider("Sheet Pull To Block", Plugin.SheetTightPullRatio, 0f, 0.85f, "F2");
            DrawSlider("Sheet Down Leech Stretch", Plugin.SheetDownLeechStretch, 0f, 0.25f, "F2");

            DrawSection("Luffing & 3D Pendulum Droop");
            DrawSlider("Full Lift Pressure (P)", Plugin.FullLiftPressure, 0.40f, 4.50f, "F2");
            DrawSlider("Clew Droop Amount", Plugin.LuffClewDroopAmount, 0f, 1.0f, "F2");
            DrawSlider("Clew Droop Down Bias", Plugin.LuffClewDroopDownBias, 0f, 1.0f, "F2");
            DrawSlider("Clew Leech Stretch", Plugin.LuffLeechStretch, 0f, 0.35f, "F2");
            DrawSlider("Luff Clew Sway (°)", Plugin.LuffClewFlutterDeg, 0f, 8f, "F1");

            DrawSection("Belly & Yard Dipping");
            DrawSlider("Belly Clew Contraction", Plugin.CamberClewForeshorten, 0f, 1.0f, "F2");
            DrawSlider("Tight Billow Mult", Plugin.FlattenBillowTight, 0.35f, 1.0f, "F2");
            DrawSlider("Full Camber Billow", Plugin.FullBillowCamber, 1.0f, 1.5f, "F2");
            DrawToggle("Require Vertical + <=50% Reef to Dip", Plugin.RequirePrepToDip);
            DrawSlider("Dip Duration (sec)", Plugin.DipDurationSeconds, 1.0f, 6.0f, "F1");

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save Config"))
            {
                Plugin.Instance.Config.Save();
            }
            if (GUILayout.Button("Reset Defaults"))
            {
                ResetDefaults();
            }
            if (GUILayout.Button("Close"))
            {
                SetVisible(false);
            }
            GUILayout.EndHorizontal();

            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        private static void DrawShipyardClewSection()
        {
            if (GameState.currentShipyard == null || GameState.currentShipyard.sailInstaller == null) return;
            Sail currentSail = GameState.currentShipyard.sailInstaller.GetCurrentSail();
            if (currentSail == null || currentSail.category != SailCategory.lateen || currentSail.IsInstalled()) return;

            LateenTrimState trim = SailPhysicsPatches.GetOrCreateTrim(currentSail);
            if (trim == null) return;

            DrawSection($"Shipyard Clew Shaping ({currentSail.sailName})");

            float aft = trim.ClewAftOffset;
            float up = trim.ClewUpOffset;

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Clew Aft / Fwd: {aft:+0.00;-0.00;0.00} m", GUILayout.Width(225f));
            float nextAft = GUILayout.HorizontalSlider(aft, trim.ClewMinAft, trim.ClewMaxAft);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Clew Up / Down: {up:+0.00;-0.00;0.00} m", GUILayout.Width(225f));
            float nextUp = GUILayout.HorizontalSlider(up, trim.ClewMinUp, trim.ClewMaxUp);
            GUILayout.EndHorizontal();

            if (Mathf.Abs(nextAft - aft) > 0.005f || Mathf.Abs(nextUp - up) > 0.005f)
            {
                trim.SetClewShape(nextAft, nextUp, true);
            }

            if (GUILayout.Button("Reset Clew Corner (0, 0)"))
            {
                trim.SetClewShape(0f, 0f, true);
            }
        }

        private static void DrawSection(string title)
        {
            GUILayout.Space(6f);
            GUILayout.Label($"<b>{title}</b>");
        }

        private static void DrawLiveTelemetry()
        {
            LateenTrimState[] trims = Object.FindObjectsOfType<LateenTrimState>();
            if (trims == null || trims.Length == 0)
            {
                GUILayout.Label("  (no lateen sails loaded)");
                return;
            }

            Transform cam = Camera.main != null ? Camera.main.transform : null;
            int shown = 0;
            for (int i = 0; i < trims.Length && shown < 4; i++)
            {
                LateenTrimState t = trims[i];
                if (t == null || t.sail == null || !t.sail.IsInstalled()) continue;
                if (cam != null && Vector3.Distance(cam.position, t.sail.transform.position) > 40f) continue;

                GUILayout.Label(
                    $"  {t.sail.sailName}: {t.GetPhysicalStatusLabel()} ({t.GetTackStatusLabel()}) | " +
                    $"α={t.EffectiveAlphaDeg:F0}° P={t.AerodynamicPressure:F2} CL={t.LiftCoeff:F2} CD={t.DragCoeff:F2} Luff={t.LuffIntensity:F2}");
                shown++;
            }
            if (shown == 0)
            {
                GUILayout.Label("  (no lateen sails within 40m)");
            }
        }

        private static void DrawSlider(string label, ConfigEntry<float> entry, float min, float max, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {entry.Value.ToString(fmt)}", GUILayout.Width(225f));
            float next = GUILayout.HorizontalSlider(entry.Value, min, max);
            if (Mathf.Abs(next - entry.Value) > 0.0005f)
            {
                entry.Value = next;
            }
            GUILayout.EndHorizontal();
        }

        private static void DrawToggle(string label, ConfigEntry<bool> entry)
        {
            bool next = GUILayout.Toggle(entry.Value, label);
            if (next != entry.Value)
            {
                entry.Value = next;
            }
        }

        private static void ResetDefaults()
        {
            Plugin.AltWinchSensitivity.Value = (float)Plugin.AltWinchSensitivity.DefaultValue;
            Plugin.MaxPitchUpDegrees.Value = (float)Plugin.MaxPitchUpDegrees.DefaultValue;
            Plugin.MaxPitchDownDegrees.Value = (float)Plugin.MaxPitchDownDegrees.DefaultValue;
            Plugin.CenterOfEffortShiftMult.Value = (float)Plugin.CenterOfEffortShiftMult.DefaultValue;
            Plugin.InvertYardPitchVisual.Value = (bool)Plugin.InvertYardPitchVisual.DefaultValue;
            Plugin.PitchUpwindBonus.Value = (float)Plugin.PitchUpwindBonus.DefaultValue;
            Plugin.PitchDownwindDriveBonus.Value = (float)Plugin.PitchDownwindDriveBonus.DefaultValue;
            Plugin.PitchHeelReduction.Value = (float)Plugin.PitchHeelReduction.DefaultValue;
            Plugin.MaxSheetEaseSwingDeg.Value = (float)Plugin.MaxSheetEaseSwingDeg.DefaultValue;
            Plugin.MaxTightenToBlockDeg.Value = (float)Plugin.MaxTightenToBlockDeg.DefaultValue;
            Plugin.WindTorqueGain.Value = (float)Plugin.WindTorqueGain.DefaultValue;
            Plugin.ClothWeightTorque.Value = (float)Plugin.ClothWeightTorque.DefaultValue;
            Plugin.LuffZeroDeg.Value = (float)Plugin.LuffZeroDeg.DefaultValue;
            Plugin.LuffFullDeg.Value = (float)Plugin.LuffFullDeg.DefaultValue;
            Plugin.LuffClewFlutterDeg.Value = (float)Plugin.LuffClewFlutterDeg.DefaultValue;
            Plugin.LuffClewDroopAmount.Value = (float)Plugin.LuffClewDroopAmount.DefaultValue;
            Plugin.LuffClewDroopDownBias.Value = (float)Plugin.LuffClewDroopDownBias.DefaultValue;
            Plugin.LuffLeechStretch.Value = (float)Plugin.LuffLeechStretch.DefaultValue;
            Plugin.FullLiftPressure.Value = (float)Plugin.FullLiftPressure.DefaultValue;
            Plugin.CamberClewForeshorten.Value = (float)Plugin.CamberClewForeshorten.DefaultValue;
            Plugin.SheetTightPullRatio.Value = (float)Plugin.SheetTightPullRatio.DefaultValue;
            Plugin.SheetDownLeechStretch.Value = (float)Plugin.SheetDownLeechStretch.DefaultValue;
            Plugin.YardSheetFlexDeg.Value = (float)Plugin.YardSheetFlexDeg.DefaultValue;
            Plugin.CamberUpwindFlatBonus.Value = (float)Plugin.CamberUpwindFlatBonus.DefaultValue;
            Plugin.CamberDownwindBellyBonus.Value = (float)Plugin.CamberDownwindBellyBonus.DefaultValue;
            Plugin.FlattenBillowTight.Value = (float)Plugin.FlattenBillowTight.DefaultValue;
            Plugin.FullBillowCamber.Value = (float)Plugin.FullBillowCamber.DefaultValue;
            Plugin.EnableClothBillowMod.Value = (bool)Plugin.EnableClothBillowMod.DefaultValue;
            Plugin.ReefExtraDropDistance.Value = (float)Plugin.ReefExtraDropDistance.DefaultValue;
            Plugin.RequirePrepToDip.Value = (bool)Plugin.RequirePrepToDip.DefaultValue;
            Plugin.DipDurationSeconds.Value = (float)Plugin.DipDurationSeconds.DefaultValue;
            Plugin.BadTackUpwindPenalty.Value = (float)Plugin.BadTackUpwindPenalty.DefaultValue;
            Plugin.AspectRatioPhysicsStrength.Value = (float)Plugin.AspectRatioPhysicsStrength.DefaultValue;
        }
    }
}
