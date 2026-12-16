using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace CameraPlus.HarmonyPatches
{
    [HarmonyPatch(typeof(StretchableObstacle), nameof(StretchableObstacle.SetAllProperties))]
    internal static class TransparentWallsPatch
    {
        private static readonly Dictionary<StretchableObstacle, (Renderer[] core, Renderer frame)> Walls = new();
        private static readonly List<Renderer> Hidden = new();
        private static Camera _owner;

        // Never move game objects to another layer: the URP displacement renderer list
        // applies its own layer filter after camera culling, including on the headset.
        private static void Postfix(StretchableObstacle __instance, Transform ____obstacleCore,
            ParametricBoxFrameController ____obstacleFrame, ParametricBoxFakeGlowController ____obstacleFakeGlow)
        {
            if (!____obstacleCore || Walls.ContainsKey(__instance)) return;
            var frame = ____obstacleFrame
                ? AccessTools.FieldRefAccess<ParametricBoxFrameController, MeshRenderer>(____obstacleFrame, "_meshRenderer")
                : null;
            var core = new List<Renderer>(____obstacleCore.GetComponentsInChildren<Renderer>(true));
            if (____obstacleFakeGlow)
            {
                var glow = AccessTools.FieldRefAccess<ParametricBoxFakeGlowController, MeshRenderer>(____obstacleFakeGlow, "_meshRenderer");
                if (glow && !core.Contains(glow)) core.Add(glow);
            }
            core.Remove(frame);
            if (Walls.Count == 0)
                Plugin.Log.Notice($"Wall rendering: original core layer={____obstacleCore.gameObject.layer}, displacement={ScreenDisplacementEffectRendererFeature.enabled}");
            Walls.Add(__instance, (core.ToArray(), frame));
        }

        internal static void HideForCamera(Camera camera, bool showCore, bool showFrame)
        {
            Restore(_owner);
            _owner = camera;
            foreach (var wall in Walls.Values)
            {
                if (!showCore)
                    foreach (var renderer in wall.core) Hide(renderer);
                if (!showFrame) Hide(wall.frame);
            }
        }

        private static void Hide(Renderer renderer)
        {
            if (!renderer || renderer.forceRenderingOff) return;
            renderer.forceRenderingOff = true;
            Hidden.Add(renderer);
        }

        internal static void Restore(Camera camera)
        {
            if (_owner != camera) return;
            foreach (var renderer in Hidden)
                if (renderer) renderer.forceRenderingOff = false;
            Hidden.Clear();
            _owner = null;
        }

        // A render can abort without endCameraRendering. Never leak that state to the next view.
        internal static void RestorePreviousCamera()
        {
            if (Hidden.Count != 0) Restore(_owner);
        }

        internal static void Clear()
        {
            Restore(_owner);
            Walls.Clear();
        }
    }
}