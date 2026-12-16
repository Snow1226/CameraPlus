using HarmonyLib;
using IPA.Loader;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace CameraPlus.HarmonyPatches
{
    [HarmonyPatch(typeof(FirstPersonFlyingController), "OnEnable")]
    internal class FPFCPatch
    {
        public static FirstPersonFlyingController instance { get; private set; } = null;
        static void Postfix(FirstPersonFlyingController __instance)
        {
            instance = __instance;
            Plugin.cameraController.SetBackScreenLayer(1);
#if DEBUG
            Plugin.Log.Notice("Find FPFC");
#endif
        }
    }
    internal class FPFCToggleEnable
    {
        //Temporarily monitor FPFCToggle of SiraUtil due to FPFC change in 1.29.4
        internal static MethodBase TargetMethod()
        {
            return PluginManager.GetPluginFromId("SiraUtil")?.Assembly?
                .GetType("SiraUtil.Tools.FPFC.CameraController")?
                .GetMethod("Activate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, Type.EmptyTypes, null);
        }

        internal static void Postfix()
        {
            if (!Plugin.cameraController) return;
            Plugin.cameraController.isFPFC = true;
#if DEBUG
            Plugin.Log.Notice("SiraUtil FPFC Toggle Enable");
#endif
            Plugin.cameraController.OnFPFCToggleEvent.Invoke();
        }
    }

    internal class FPFCToggleDisbale
    {
        internal static MethodBase TargetMethod()
        {
            return PluginManager.GetPluginFromId("SiraUtil")?.Assembly?
                .GetType("SiraUtil.Tools.FPFC.CameraController")?
                .GetMethod("Deactivate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, Type.EmptyTypes, null);
        }

        internal static void Postfix()
        {
            if (!Plugin.cameraController) return;
            Plugin.cameraController.isFPFC = false;
#if DEBUG
            Plugin.Log.Notice("SiraUtil FPFC Toggle False");
#endif
            Plugin.cameraController.OnFPFCToggleEvent.Invoke();
        }
    }
}
