using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace BetterLateens
{
    [HarmonyPatch]
    internal static class SaveLoadPatches
    {
        private static string GetSidecarPath()
        {
            return Path.Combine(Application.persistentDataPath, $"slot{SaveSlots.currentSlot}_breathinglateens.txt");
        }

        private static string GetLegacySidecarPath()
        {
            return Path.Combine(Application.persistentDataPath, $"slot{SaveSlots.currentSlot}_betterlateens.txt");
        }

        [HarmonyPatch(typeof(SaveLoadManager), "SaveGame", typeof(bool))]
        [HarmonyPostfix]
        private static void SaveLoadManager_SaveGame_Postfix()
        {
            try
            {
                var lines = new List<string>();
                SaveableBoatCustomization[] boats = UnityEngine.Object.FindObjectsOfType<SaveableBoatCustomization>();
                foreach (SaveableBoatCustomization boatCustom in boats)
                {
                    if (boatCustom == null) continue;
                    SaveableObject saveObj = boatCustom.GetComponent<SaveableObject>();
                    BoatRefs boatRefs = boatCustom.GetComponent<BoatRefs>();
                    if (saveObj == null || boatRefs == null || boatRefs.masts == null) continue;

                    int boatSceneIndex = saveObj.sceneIndex;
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

                            string line = string.Format(
                                CultureInfo.InvariantCulture,
                                "{0}|{1}|{2}|{3}|{4:F4}|{5:F4}|v4|{6}|{7:F4}|{8:F4}",
                                boatSceneIndex,
                                mast.orderIndex,
                                sIdx,
                                sail.prefabIndex,
                                trim.yardPitch,
                                trim.sheetEase,
                                trim.dipSide,
                                trim.ClewAftOffset,
                                trim.ClewUpOffset);
                            lines.Add(line);
                        }
                    }
                }

                File.WriteAllLines(GetSidecarPath(), lines.ToArray());
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to save BetterLateens state: {ex}");
            }
        }

        [HarmonyPatch(typeof(SaveLoadManager), "LoadGame", typeof(int))]
        [HarmonyPostfix]
        private static void SaveLoadManager_LoadGame_Postfix()
        {
            try
            {
                string path = GetSidecarPath();
                if (!File.Exists(path))
                {
                    path = GetLegacySidecarPath();
                    if (!File.Exists(path)) return;
                }

                var lookup = new Dictionary<string, (float pitch, float ease, int dipSide, float clewAft, float clewUp)>();
                foreach (string rawLine in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(rawLine)) continue;
                    string[] parts = rawLine.Split('|');
                    if (parts.Length < 6) continue;

                    string key = $"{parts[0]}|{parts[1]}|{parts[2]}|{parts[3]}";
                    if (float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float pitch) &&
                        float.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
                    {
                        string ver = parts.Length >= 7 ? parts[6] : "v1";
                        bool isV2Plus = ver == "v2" || ver == "v3" || ver == "v4";
                        float ease = isV2Plus ? Mathf.Clamp01(val) : Mathf.Clamp01(1f - val);
                        int dipSide = 1;
                        if (parts.Length >= 8 && (ver == "v3" || ver == "v4") && int.TryParse(parts[7], out int parsedDip))
                        {
                            dipSide = parsedDip < 0 ? -1 : 1;
                        }
                        float clewAft = 0f;
                        float clewUp = 0f;
                        if (parts.Length >= 10 && ver == "v4")
                        {
                            float.TryParse(parts[8], NumberStyles.Float, CultureInfo.InvariantCulture, out clewAft);
                            float.TryParse(parts[9], NumberStyles.Float, CultureInfo.InvariantCulture, out clewUp);
                        }
                        lookup[key] = (Mathf.Clamp01(pitch), ease, dipSide, clewAft, clewUp);
                    }
                }

                if (lookup.Count == 0) return;

                SaveableBoatCustomization[] boats = UnityEngine.Object.FindObjectsOfType<SaveableBoatCustomization>();
                int restored = 0;
                foreach (SaveableBoatCustomization boatCustom in boats)
                {
                    if (boatCustom == null) continue;
                    SaveableObject saveObj = boatCustom.GetComponent<SaveableObject>();
                    BoatRefs boatRefs = boatCustom.GetComponent<BoatRefs>();
                    if (saveObj == null || boatRefs == null || boatRefs.masts == null) continue;

                    int boatSceneIndex = saveObj.sceneIndex;
                    foreach (Mast mast in boatRefs.masts)
                    {
                        if (mast == null || mast.sails == null) continue;
                        for (int sIdx = 0; sIdx < mast.sails.Count; sIdx++)
                        {
                            GameObject sailGo = mast.sails[sIdx];
                            if (sailGo == null) continue;
                            Sail sail = sailGo.GetComponent<Sail>();
                            if (sail == null || sail.category != SailCategory.lateen) continue;

                            string key = $"{boatSceneIndex}|{mast.orderIndex}|{sIdx}|{sail.prefabIndex}";
                            if (lookup.TryGetValue(key, out var values))
                            {
                                LateenTrimState trim = SailPhysicsPatches.GetOrCreateTrim(sail);
                                if (trim != null)
                                {
                                    trim.yardPitch = values.pitch;
                                    trim.sheetEase = values.ease;
                                    trim.SetDipSideImmediate(values.dipSide);
                                    if (Mathf.Abs(values.clewAft) > 0.0005f || Mathf.Abs(values.clewUp) > 0.0005f)
                                    {
                                        trim.SetClewShape(values.clewAft, values.clewUp, refreshClothAndShipyard: false);
                                    }
                                    restored++;
                                }
                            }
                        }
                    }
                }

                Plugin.Log.LogInfo($"Restored trim state for {restored} lateen sail(s) from slot {SaveSlots.currentSlot}.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to load BetterLateens state: {ex}");
            }
        }
    }
}
