using System;
using System.Reflection;
using IPA;
using IPA.Config;
using IPA.Config.Stores;
using HarmonyLib;
using UnityEngine;
using IPALogger = IPA.Logging.Logger;
using CameraPlus.Configuration;

namespace CameraPlus
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        internal static Plugin instance { get; private set; }
        public static IPALogger Log { get; private set; }

        internal static string Name => "CameraPlus";
        public static string MainCamera => "cameraplus";

        private Harmony _harmony;
        internal static CameraPlusController cameraController;
        [Init]

        public void Init(Config conf, IPALogger logger)
        {
            instance = this;
            PluginConfig.Instance = conf.Generated<Configuration.PluginConfig>();
            Log = logger;
        }

        [OnStart]
        public void OnApplicationStart()
        {
            _harmony = new Harmony("com.brian91292.beatsaber.cameraplus");
            _harmony.PatchAll(Assembly.GetExecutingAssembly());

            cameraController = new GameObject("CameraPlusController").AddComponent<CameraPlusController>();

            try
            {
                var activate = HarmonyPatches.FPFCToggleEnable.TargetMethod();
                var deactivate = HarmonyPatches.FPFCToggleDisbale.TargetMethod();
                if (activate == null || deactivate == null)
                {
                    Log.Warn("SiraUtil FPFC methods unavailable. Skipping FPFC integration.");
                    return;
                }

                _harmony.Patch(activate, postfix: new HarmonyMethod(typeof(HarmonyPatches.FPFCToggleEnable), "Postfix"));
                _harmony.Patch(deactivate, postfix: new HarmonyMethod(typeof(HarmonyPatches.FPFCToggleDisbale), "Postfix"));
            }
            catch (Exception ex)
            {
                Log.Warn($"Failed to initialize SiraUtil FPFC integration: {ex}");
            }
        }

        [OnExit]
        public void OnApplicationQuit()
        {
            if(cameraController)
                GameObject.Destroy(cameraController);
            CameraConfigFile.Flush();
            _harmony.UnpatchSelf();
        }
    }
}
