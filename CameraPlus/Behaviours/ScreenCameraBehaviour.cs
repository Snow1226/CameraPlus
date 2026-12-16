using CameraPlus.Utilities;
using System.Collections.Generic;
using System.Linq;
using CameraPlus.Configuration;
using Klak.Spout;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CameraPlus.Behaviours
{
    /// <summary>
    /// This is the monobehaviour that goes on the camera that handles
    /// displaying the actual feed from the camera to the screen.
    /// </summary>
    public class ScreenCameraBehaviour : MonoBehaviour
    {
        private Camera _cam;
        private CommandBuffer _commands;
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
            _commands = new CommandBuffer { name = "CameraPlus desktop" };
            _properties = new MaterialPropertyBlock();
            var data = gameObject.AddComponent<UniversalAdditionalCameraData>();
            data.allowXRRendering = false;
            data.renderPostProcessing = false;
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

        private void OnEnable() => RenderPipelineManager.endCameraRendering += OnCameraRendered;
        private void OnDisable() => RenderPipelineManager.endCameraRendering -= OnCameraRendered;

        private void OnDestroy()
        {
            Destroy(_dofMaterial);
            Destroy(_glitchMaterial);
            Destroy(_outlineMaterial);
            Destroy(_dotMateial);
            _commands?.Release();
            Destroy(_compositeMaterial);
            Destroy(_spoutMaterial);
            Destroy(_spoutTexture);
        }

        private void OnCameraRendered(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _cam) return;

            var previous = RenderTexture.active;
            try
            {
                _commands.Clear();
                _commands.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                Composite();
                _commands.SetViewport(new Rect(0, 0, Screen.width, Screen.height));
                RenderTexture.active = null;
                Graphics.ExecuteCommandBuffer(_commands);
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
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        private void Composite()
        {
            foreach (CameraPlusBehaviour c in _cameras)
            {
                if (c && c.renderScreen && c._camRenderTexture && c._camRenderTexture.IsCreated())
                {
                    if (c.effectElements.enableDOF) PostEffect.DepthOfField(c, c._camRenderTexture, _dofMaterial ??= new Material(Plugin.cameraController.Shaders["Effect/DepthOfFieldGauss"]));
                    if (c.effectElements.enableGlitch) PostEffect.Glitch(c, c._camRenderTexture, _glitchMaterial ??= new Material(Plugin.cameraController.Shaders["Effect/Glitch"]));
                    if (c.effectElements.enableOutline) PostEffect.Outline(c, c._camRenderTexture, _outlineMaterial ??= new Material(Plugin.cameraController.Shaders["Effect/Outline"]));
                    if (c.effectElements.enableDot) PostEffect.Dot(c, c._camRenderTexture, _dotMateial ??= new Material(Plugin.cameraController.Shaders["Effect/DotEffect"]));
                    var rect = c.ScreenRect;
                    if (rect.width <= 0 || rect.height <= 0) continue;
                    _properties.Clear();
                    _properties.SetTexture("_MainTex", c._camRenderTexture);
                    _properties.SetFloat("_Aspect", rect.width / rect.height);
                    _properties.SetFloat("_Wipe", PostEffect.ConfigureWipe(c, _properties));
                    _commands.SetViewport(rect);
                    _commands.DrawProcedural(Matrix4x4.identity, _compositeMaterial, 0,
                        MeshTopology.Triangles, 3, 1, _properties);
                }
            }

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
                    _commands.SetViewport(new Rect(0, 0, Screen.width, Screen.height));
                    _commands.DrawProcedural(Matrix4x4.identity, _spoutMaterial, 1, MeshTopology.Triangles, 3);
                }
            }
        }
    }
}
