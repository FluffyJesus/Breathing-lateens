using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    public enum PitchAxisOption
    {
        LocalY,
        LocalX,
        LocalZ
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.breathinglateens.sailwind";
        public const string PluginName = "Breathing Lateens";
        public const string PluginVersion = "1.0.1";

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        // 1. Controls
        internal static ConfigEntry<KeyCode> AltModifierKey;
        internal static ConfigEntry<KeyCode> AltModifierKeySecondary;
        internal static ConfigEntry<KeyCode> TuningWindowKey;
        internal static ConfigEntry<float> AltWinchSensitivity;

        // 2. Yard Pitch (Reef Winch Alt-Mode)
        internal static ConfigEntry<float> MaxPitchUpDegrees;
        internal static ConfigEntry<float> MaxPitchDownDegrees;
        internal static ConfigEntry<PitchAxisOption> YardPitchAxis;
        internal static ConfigEntry<bool> InvertYardPitchVisual;
        internal static ConfigEntry<float> CenterOfEffortShiftMult;
        internal static ConfigEntry<float> PitchUpwindBonus;
        internal static ConfigEntry<float> PitchDownwindDriveBonus;
        internal static ConfigEntry<float> PitchHeelReduction;

        // 3. Pressure-Driven Sheet Model (Angle Winch Alt-Mode)
        internal static ConfigEntry<float> MaxSheetEaseSwingDeg;
        internal static ConfigEntry<float> MaxTightenToBlockDeg;
        internal static ConfigEntry<float> WindTorqueGain;
        internal static ConfigEntry<float> ClothWeightTorque;
        internal static ConfigEntry<float> LuffZeroDeg;
        internal static ConfigEntry<float> LuffFullDeg;
        internal static ConfigEntry<float> LuffClewFlutterDeg;
        internal static ConfigEntry<float> LuffClewDroopAmount;
        internal static ConfigEntry<float> LuffClewDroopDownBias;
        internal static ConfigEntry<float> LuffLeechStretch;
        internal static ConfigEntry<float> FullLiftPressure;
        internal static ConfigEntry<float> CamberClewForeshorten;
        internal static ConfigEntry<float> SheetTightPullRatio;
        internal static ConfigEntry<float> SheetDownLeechStretch;
        internal static ConfigEntry<float> YardSheetFlexDeg;
        internal static ConfigEntry<float> CamberUpwindFlatBonus;
        internal static ConfigEntry<float> CamberDownwindBellyBonus;
        internal static ConfigEntry<float> FlattenBillowTight;
        internal static ConfigEntry<float> FullBillowCamber;
        internal static ConfigEntry<bool> EnableClothBillowMod;
        internal static ConfigEntry<float> ReefExtraDropDistance;

        // 4. Yard Dipping & Sail Proportions
        internal static ConfigEntry<bool> RequirePrepToDip;
        internal static ConfigEntry<float> DipDurationSeconds;
        internal static ConfigEntry<float> BadTackUpwindPenalty;
        internal static ConfigEntry<float> AspectRatioPhysicsStrength;

        // 4. Debug
        internal static ConfigEntry<bool> DebugLogHierarchy;

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            BindConfig();

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll();

            gameObject.AddComponent<TuningWindow>();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. Press {TuningWindowKey.Value} to open live tuning window.");
        }

        private void Start()
        {
            // Initialize Shipyard & optional mod integrations in Start() so optional plugins are already loaded!
            ShipyardScalingPatches.Init(_harmony);
            ModCompatibilityPatches.Init(_harmony);
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        private void BindConfig()
        {
            AltModifierKey = Config.Bind(
                "1. Controls",
                "AltModifierKey",
                KeyCode.LeftAlt,
                "Primary modifier key held when clicking a lateen winch to enter Alt Mode.");

            AltModifierKeySecondary = Config.Bind(
                "1. Controls",
                "AltModifierKeySecondary",
                KeyCode.RightAlt,
                "Secondary modifier key held when clicking a lateen winch to enter Alt Mode.");

            TuningWindowKey = Config.Bind(
                "1. Controls",
                "TuningWindowKey",
                KeyCode.F8,
                "Hotkey to toggle the live in-game tuning window.");

            AltWinchSensitivity = Config.Bind(
                "1. Controls",
                "AltWinchSensitivity",
                1.0f,
                new ConfigDescription("Speed multiplier when adjusting yard pitch or sheet ease.", new AcceptableValueRange<float>(0.2f, 3.0f)));

            // Yard Pitch
            MaxPitchUpDegrees = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "MaxPitchUpDegrees",
                22f,
                new ConfigDescription("Maximum degrees the yard peak can be raised above vanilla neutral.", new AcceptableValueRange<float>(5f, 45f)));

            MaxPitchDownDegrees = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "MaxPitchDownDegrees",
                50f,
                new ConfigDescription("Maximum degrees the yard peak can be lowered (up to horizontal for downwind running).", new AcceptableValueRange<float>(5f, 80f)));

            YardPitchAxis = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "YardPitchAxis",
                PitchAxisOption.LocalY,
                "Local axis used to tilt the lateen yard visually.");

            InvertYardPitchVisual = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "InvertYardPitchVisual",
                false,
                "Invert the visual tilt direction of the yard peak.");

            CenterOfEffortShiftMult = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "CenterOfEffortShiftMult",
                1.0f,
                new ConfigDescription("Multiplier for how much tilting the yard shifts the sail Center of Effort (windcenter).", new AcceptableValueRange<float>(0f, 2.5f)));

            PitchUpwindBonus = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "PitchUpwindBonus",
                0.15f,
                new ConfigDescription("Upwind efficiency change at max peak up (+) or max peak down (-).", new AcceptableValueRange<float>(0f, 0.35f)));

            PitchDownwindDriveBonus = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "PitchDownwindDriveBonus",
                0.15f,
                new ConfigDescription("Extra downwind drive when the yard is lowered near horizontal (square-sail effect).", new AcceptableValueRange<float>(0f, 0.35f)));

            PitchHeelReduction = Config.Bind(
                "2. Yard Pitch (Reef Winch Alt)",
                "PitchHeelReduction",
                0.18f,
                new ConfigDescription("Sideways heeling force reduction when the yard peak is lowered.", new AcceptableValueRange<float>(0f, 0.40f)));

            // Pressure-Driven Sheet Model
            MaxSheetEaseSwingDeg = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "MaxSheetEaseSwingDeg",
                48f,
                new ConfigDescription("Maximum swing angle (degrees) around the wooden yard when sheetEase = 100%.", new AcceptableValueRange<float>(10f, 65f)));

            MaxTightenToBlockDeg = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "MaxTightenToBlockDeg",
                10f,
                new ConfigDescription("Inward cinch angle (degrees) toward the deck block when sheetEase = 0%.", new AcceptableValueRange<float>(0f, 55f)));

            WindTorqueGain = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "WindTorqueGain",
                1.35f,
                new ConfigDescription("How strongly aerodynamic wind pressure pushes the eased sail out against its weight.", new AcceptableValueRange<float>(0.3f, 4.0f)));

            ClothWeightTorque = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "ClothWeightTorque",
                1.40f,
                new ConfigDescription("Restoring gravity torque of the sailcloth pulling it back to rest in light wind/calm.", new AcceptableValueRange<float>(0.1f, 3.0f)));

            LuffZeroDeg = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "LuffZeroDeg",
                7f,
                new ConfigDescription("Effective wind attack angle (degrees) below which aerodynamic pressure drops to zero.", new AcceptableValueRange<float>(2f, 15f)));

            LuffFullDeg = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "LuffFullDeg",
                18f,
                new ConfigDescription("Effective wind attack angle (degrees) above which the sail is fully filled without luffing.", new AcceptableValueRange<float>(12f, 30f)));

            LuffClewFlutterDeg = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "LuffClewFlutterDeg",
                3.5f,
                new ConfigDescription("Smooth spring-damped sway amplitude (degrees) of the clew & sheet rope while luffing (0 = off).", new AcceptableValueRange<float>(0f, 8f)));

            LuffClewDroopAmount = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "LuffClewDroopAmount",
                1.0f,
                new ConfigDescription("How far (0..1) the clew swings along the 3D gravity pendulum to vertical under Peak when wind pressure drops.", new AcceptableValueRange<float>(0f, 1.0f)));

            LuffClewDroopDownBias = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "LuffClewDroopDownBias",
                0.85f,
                new ConfigDescription("3D pendulum target: 1.0 = strictly vertical leech directly under Peak, 0.0 = fold inward to Tack/yard.", new AcceptableValueRange<float>(0f, 1.0f)));

            LuffLeechStretch = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "LuffLeechStretch",
                0.10f,
                new ConfigDescription("Extra leech extension when collapsed under gravity (0.05..0.12 removes curved billow without rubber stretch).", new AcceptableValueRange<float>(0f, 0.50f)));

            FullLiftPressure = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "FullLiftPressure",
                1.50f,
                new ConfigDescription("Aerodynamic pressure (P in telemetry) required to fully lift the heavy sailcloth out of gravity droop (normal wind P=1.7..2.7, storm P=3.4..6.6).", new AcceptableValueRange<float>(0.40f, 4.50f)));

            CamberClewForeshorten = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "CamberClewForeshorten",
                0.45f,
                new ConfigDescription("Full 0..1 pull toward the in-plane yard-to-block point G (yellow triangle foot shortening) when sailing close-hauled/reach.", new AcceptableValueRange<float>(0f, 1.0f)));

            SheetTightPullRatio = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "SheetTightPullRatio",
                0.25f,
                new ConfigDescription("How far tightening the sheet (sheetEase -> 0) pulls the clew down toward the deck/bumkin block B (0 = natural length, 0.25 = crisp haul-down while keeping constant rope length).", new AcceptableValueRange<float>(0f, 0.85f)));

            SheetDownLeechStretch = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "SheetDownLeechStretch",
                0.0f,
                new ConfigDescription("Extra leech stretch allowed when hauling down to block B (0.0 = strict inextensible edge length, zero rubber stretch!).", new AcceptableValueRange<float>(0f, 0.25f)));

            YardSheetFlexDeg = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "YardSheetFlexDeg",
                7.0f,
                new ConfigDescription("Elastic downward pitch flex (degrees) of the wooden yard peak under strong sheet tension.", new AcceptableValueRange<float>(0f, 15f)));

            CamberUpwindFlatBonus = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "CamberUpwindFlatBonus",
                0.14f,
                new ConfigDescription("Upwind efficiency bonus when sheeted flat (low camber).", new AcceptableValueRange<float>(0f, 0.35f)));

            CamberDownwindBellyBonus = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "CamberDownwindBellyBonus",
                0.14f,
                new ConfigDescription("Extra drive in wide wind angles when the sail has a full pressure-filled belly.", new AcceptableValueRange<float>(0f, 0.35f)));

            FlattenBillowTight = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "FlattenBillowTight",
                0.68f,
                new ConfigDescription("Cloth billow multiplier when sheeted flat (0% ease).", new AcceptableValueRange<float>(0.35f, 1.0f)));

            FullBillowCamber = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "FullBillowCamber",
                1.14f,
                new ConfigDescription("Cloth billow multiplier when fully filled under pressure with eased sheet.", new AcceptableValueRange<float>(1.0f, 1.5f)));

            EnableClothBillowMod = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "EnableClothBillowMod",
                true,
                "Smoothly modulate cloth wind-billow by pressure & camber (never touches cloth stiffness).");

            ReefExtraDropDistance = Config.Bind(
                "3. Sheet Pressure Model (Angle Winch Alt)",
                "ReefExtraDropDistance",
                0.0f,
                new ConfigDescription("Optional extra downward drop of bones[1] when reefing past 85% (0 = disabled to prevent accordion wrinkles).", new AcceptableValueRange<float>(0f, 1.2f)));

            // 4. Yard Dipping & Proportions
            RequirePrepToDip = Config.Bind(
                "4. Yard Dipping & Proportions",
                "RequirePrepToDip",
                true,
                "Require yard peak raised near vertical (>=85%) and sail reefed to <=50% before dipping the yard across the mast.");

            DipDurationSeconds = Config.Bind(
                "4. Yard Dipping & Proportions",
                "DipDurationSeconds",
                2.8f,
                new ConfigDescription("Duration (seconds) of the smooth yard dipping animation across the mast.", new AcceptableValueRange<float>(1.0f, 6.0f)));

            BadTackUpwindPenalty = Config.Bind(
                "4. Yard Dipping & Proportions",
                "BadTackUpwindPenalty",
                0.12f,
                new ConfigDescription("Upwind efficiency penalty when sailing on the 'bad tack' (sail pressed against the mast).", new AcceptableValueRange<float>(0f, 0.30f)));

            AspectRatioPhysicsStrength = Config.Bind(
                "4. Yard Dipping & Proportions",
                "AspectRatioPhysicsStrength",
                1.0f,
                new ConfigDescription("Strength of sail aspect-ratio physics (taller = sharper upwind, longer/lower = less heel).", new AcceptableValueRange<float>(0f, 2.0f)));

            DebugLogHierarchy = Config.Bind(
                "5. Debug",
                "DebugLogHierarchy",
                false,
                "Log lateen sail Transform hierarchy and SkinnedMeshRenderer bones on initialization.");
        }

        internal static bool IsAltHeld()
        {
            return Input.GetKey(AltModifierKey.Value) || Input.GetKey(AltModifierKeySecondary.Value);
        }
    }
}
