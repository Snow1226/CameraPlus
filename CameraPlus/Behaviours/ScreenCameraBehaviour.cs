using CameraPlus.Utilities;
using System.Collections.Generic;
using System.Linq;
using CameraPlus.Configuration;
using Klak.Spout;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;

namespace CameraPlus.Behaviours
{
    /// <summary>
    /// This is the monobehaviour that goes on the camera that handles
    /// displaying the actual feed from the camera to the screen.
    /// </summary>
    public class ScreenCameraBehaviour : MonoBehaviour
    {
        private Camera _cam;
        private DesktopPass _desktopPass;
        private UniversalAdditionalCameraData _cameraData;
        private bool _logDesktop = true;
        private MaterialPropertyBlock _properties;
        private List<CameraPlusBehaviour> _cameras;
        private RenderTexture _spoutTexture;
        
        private Material _dofMaterial = null;
        private Material _compositeMaterial = null;
        private Material _outlineMaterial = null;
        private Material _glitchMaterial = null;
        private Material _dotMateial = null;

        public SpoutReceiver ScreenSpoutReceiver;
        private Vector2 _spoutScreenOffset;
        private Material _spoutMaterial;
        public void SetLayer(int layer)
        {
            _cam.depth = layer;
        }

        public void RegistrationCamera(CameraPlusBehaviour cameraPlus)
        {
            if (_cameras.Find(c => c._cam.name == cameraPlus._cam.name) == null && cameraPlus.gameObject.activeInHierarchy == transform)
            {
                _cameras.Add(cameraPlus);
                _logDesktop = true;
                _cameras = _cameras.OrderBy(c => c.Config.layer).ToList();
            }
        }
        public void UnregistrationCamera(CameraPlusBehaviour cameraPlus)
        {
            if (_cameras.Find(c => c._cam.name == cameraPlus._cam.name) != null)
            {
                _cameras.Remove(cameraPlus);
                _cameras = _cameras.OrderBy(c => c.Config.layer).ToList();
            }
        }

        public void SortCamera()
        {
            _cameras = _cameras.OrderBy(c => c.Config.layer).ToList();
        }

        public void ClearScreenCamera()
        {
            _cameras.Clear();
        }

        public void Awake()
        {
#if DEBUG
            Plugin.Log.Notice("Created new screen camera behaviour component!");
#endif
            _cam = gameObject.AddComponent<Camera>();
            _cam.cullingMask = 0;
            _cam.depth = 1000;
            _compositeMaterial = new Material(Plugin.cameraController.Shaders["Hidden/CameraPlus/DesktopComposite"]);
            _desktopPass = new DesktopPass(this);
            _properties = new MaterialPropertyBlock();
            _cameraData = gameObject.AddComponent<UniversalAdditionalCameraData>();
            _cameraData.allowXRRendering = false;
            _cameraData.renderPostProcessing = false;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = Color.black;

            _cameras = new List<CameraPlusBehaviour>();

            _spoutScreenOffset = Vector2.zero;
            if(PluginConfig.Instance.AvatarSpoutAutoConnect)
                CreateSpoutScreen(PluginConfig.Instance.AvatarSpoutName);
        }

        public void CreateSpoutScreen(string spoutName)
        {
            if (!ScreenSpoutReceiver)
            {
                _spoutMaterial ??= new Material(Plugin.cameraController.Shaders["Hidden/CameraPlus/DesktopComposite"]);
                var spoutResources = SpoutResources.CreateInstance<SpoutResources>();
                spoutResources.blitShader = Plugin.cameraController.Shaders["Hidden/Klak/Spout/Blit"];
                
                ScreenSpoutReceiver = this.gameObject.AddComponent<SpoutReceiver>();
                ScreenSpoutReceiver.SetResources(spoutResources);
                ScreenSpoutReceiver.sourceName = spoutName;
                _spoutTexture = new RenderTexture(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32);
                ScreenSpoutReceiver.targetTexture = _spoutTexture;
                ScreenSpoutReceiver.targetMaterialProperty = "_MainTex";
            }
        }

        public void DisposeSpoutScreen()
        {
            if(!ScreenSpoutReceiver) return;
            Destroy(ScreenSpoutReceiver);
            ScreenSpoutReceiver = null;
        }

        private void OnEnable() => RenderPipelineManager.beginCameraRendering += BeforeCameraRendering;
        private void OnDisable() => RenderPipelineManager.beginCameraRendering -= BeforeCameraRendering;

        private void OnDestroy()
        {
            Destroy(_dofMaterial);
            Destroy(_glitchMaterial);
            Destroy(_outlineMaterial);
            Destroy(_dotMateial);
            Destroy(_compositeMaterial);
            Destroy(_spoutMaterial);
            Destroy(_spoutTexture);
        }

        private void BeforeCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _cam) return;

            // Run immediate blits before URP starts recording the desktop camera.
            var previous = RenderTexture.active;
            try
            {
                foreach (var c in _cameras)
                {
                    if (!c || !c.renderScreen || !c._camRenderTexture || !c._camRenderTexture.IsCreated()) continue;
                    if (c.effectElements.enableDOF) PostEffect.DepthOfField(c, c._camRenderTexture, _dofMaterial ??= new Material(Plugin.cameraController.Shaders["Effect/DepthOfFieldGauss"]));
                    if (c.effectElements.enableGlitch) PostEffect.Glitch(c, c._camRenderTexture, _glitchMaterial ??= new Material(Plugin.cameraController.Shaders["Effect/Glitch"]));
                    if (c.effectElements.enableOutline) PostEffect.Outline(c, c._camRenderTexture, _outlineMaterial ??= new Material(Plugin.cameraController.Shaders["Effect/Outline"]));
                    if (c.effectElements.enableDot) PostEffect.Dot(c, c._camRenderTexture, _dotMateial ??= new Material(Plugin.cameraController.Shaders["Effect/DotEffect"]));
                }
            }
            finally
            {
                RenderTexture.active = previous;
            }
            _cameraData.scriptableRenderer.EnqueuePass(_desktopPass);
        }

        // URP runs AfterRendering between the final blit and the overlay UI.
        // Compositing in endCameraRendering would cover the IMGUI context menu.
        private sealed class DesktopPass : ScriptableRenderPass
        {
            private readonly ScreenCameraBehaviour _screen;

            internal DesktopPass(ScreenCameraBehaviour screen)
            {
                _screen = screen;
                // In compatibility mode the final blit is +1 and UI is +2.
                // This pass is enqueued before URP adds its UI pass.
                renderPassEvent = RenderPassEvent.AfterRendering + 2;
            }

            [System.Obsolete("Used by URP compatibility mode")]
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                var commands = CommandBufferPool.Get("CameraPlus desktop");
                try
                {
                    commands.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                    _screen.Composite(CommandBufferHelpers.GetRasterCommandBuffer(commands));
                    context.ExecuteCommandBuffer(commands);
                }
                finally
                {
                    CommandBufferPool.Release(commands);
                }
            }

            private sealed class PassData
            {
                internal ScreenCameraBehaviour Screen;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                using var builder = graph.AddRasterRenderPass<PassData>("CameraPlus desktop", out var data);
                data.Screen = _screen;
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                    pass.Screen.Composite(context.cmd));
            }
        }

        private void Composite(RasterCommandBuffer commands)
        {
            if (_logDesktop && _cameras.Count > 0)
            {
                _logDesktop = false;
                foreach (var c in _cameras)
                {
                    if (!c || !c._camRenderTexture) continue;
                    var rt = c._camRenderTexture;
                    Plugin.Log.Notice($"Desktop {Screen.width}x{Screen.height}: {c._cam.name} RT={rt.width}x{rt.height} ready={rt.IsCreated()} viewport={c.ScreenRect} visible={c.renderScreen}");
                }
            }

            foreach (CameraPlusBehaviour c in _cameras)
            {
                if (c && c.renderScreen && c._camRenderTexture && c._camRenderTexture.IsCreated())
                {
                    var rect = c.ScreenRect;
                    if (rect.width <= 0 || rect.height <= 0) continue;
                    _properties.Clear();
                    _properties.SetTexture("_MainTex", c._camRenderTexture);
                    _properties.SetFloat("_Aspect", rect.width / rect.height);
                    _properties.SetFloat("_Wipe", PostEffect.ConfigureWipe(c, _properties));
                    commands.SetViewport(rect);
                    commands.DrawProcedural(Matrix4x4.identity, _compositeMaterial, 0,
                        MeshTopology.Triangles, 3, 1, _properties);
                }
            }

            commands.SetViewport(new Rect(0, 0, Screen.width, Screen.height));
            if (ScreenSpoutReceiver)
            {
                if ((SceneManager.GetActiveScene().name == "MainMenu" && PluginConfig.Instance.AvatarSpoutInMenu) ||
                    (SceneManager.GetActiveScene().name == "GameCore" && PluginConfig.Instance.AvatarSpoutInGame))
                {
                    _spoutMaterial.SetFloat("_Threshold", PluginConfig.Instance.SpoutCameraAlpha);
                    _spoutScreenOffset.x = Mathf.Clamp(-PluginConfig.Instance.AvatarSpoutPositionOffsetX / Screen.width, -1f, 1f);
                    _spoutScreenOffset.y = Mathf.Clamp(PluginConfig.Instance.AvatarSpoutPositionOffsetY / Screen.height,  -1f, 1f);

                    _spoutMaterial.SetVector("_Offset", _spoutScreenOffset);

                    _spoutMaterial.mainTexture = _spoutTexture;
                    commands.DrawProcedural(Matrix4x4.identity, _spoutMaterial, 1, MeshTopology.Triangles, 3);
                }
            }
        }
    }
}
