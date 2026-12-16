using HarmonyLib;

namespace CameraPlus.HarmonyPatches
{
    [HarmonyPatch(typeof(LevelSelectionNavigationController), "HandleLevelCollectionNavigationControllerDidPressActionButton")]
    internal class LevelDataPatch
	{
        public static bool is360Level = false;

        static void Prefix(LevelSelectionNavigationController __instance)
        {
            var characteristic = __instance.beatmapKey.characteristic;
            is360Level = characteristic == BeatmapCharacteristic.Degree360 ||
                         characteristic == BeatmapCharacteristic.Degree90;
        }
    }
}