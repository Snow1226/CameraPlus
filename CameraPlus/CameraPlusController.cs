using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Concurrent;
using IPA.Utilities;
using IPA.Loader;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Events;
using System.IO;
using System.Reflection;
using CameraPlus.HarmonyPatches;
using CameraPlus.Configuration;
using CameraPlus.Behaviours;
using CameraPlus.Utilities;
using CameraPlus.VMCProtocol;
using UnityEngine.UIElements;
using Klak.Spout;

namespace CameraPlus
{
    public class CameraPlusController : MonoBehaviour
    {
        public Action<Scene, Scene> ActiveSceneChanged;

        internal static CameraPlusController instance { get; private set; }
        public ConcurrentDictionary<string, GameObject> LoadedProfile = new ConcurrentDictionary<string, GameObject>();
        public ConcurrentDictionary<string, CameraPlusBehaviour> Cameras = new ConcurrentDictionary<string, CameraPlusBehaviour>();

        public string CurrentProfile = string.Empty;

        public bool MultiplayerSessionInit;
        internal PluginMetadata _vmcAvatar;
        internal Transform origin;

        internal Dictionary<string, Shader> Shaders = new Dictionary<string, Shader>();
        public ScreenCameraBehaviour ScreenCamera;
        private CameraMoverPointer _cameraMovePointer;
        public bool Initialized = false;

        internal UnityEvent OnFPFCToggleEvent = new UnityEvent();
        internal UnityEvent OnSetCullingMask = new UnityEvent();
        public bool isFPFC = false;

        internal ExternalSender externalSender = null;


        internal UI.ContextMenu _contextMenu = null;
        protected bool _contextMenuOpen = false;
        protected bool _mouseHeld = false;

        protected BeatLineManager _beatLineManager;
        protected EnvironmentSpawnRotation _environmentSpawnRotation;
        internal float _beatLineManagerYAngle = 0;

        public List<int> usedPort;

        [SerializeField] public SpoutResources spoutResources = null;

        private void Awake()
        {
            if (instance != null)
            {
                Plugin.Log?.Warn($"Instance of {this.GetType().Name} already exists, destroying.");
                GameObject.Destroy(this);
                return;
            }
            GameObject.DontDestroyOnLoad(this);
            instance = this;

            SceneManager.activeSceneChanged += this.OnActiveSceneChanged;
            CameraUtilities.CreateMainDirectory();
            CameraUtilities.CreateExampleScript();
        }
        private void Start()
        {
            ShaderLoad();
            gameObject.AddComponent<HmdSpoutScreen>();

            ScreenCamera = new GameObject("Screen Camera").AddComponent<ScreenCameraBehaviour>();
            ScreenCamera.transform.SetParent(transform);

            _cameraMovePointer = this.gameObject.AddComponent<CameraMoverPointer>();

            CameraUtilities.AddNewCamera(Plugin.MainCamera);
            MultiplayerSessionInit = false;

            externalSender = new GameObject("ExternalSender").AddComponent<ExternalSender>();
            externalSender.transform.SetParent(transform);

            _contextMenu = this.gameObject.AddComponent<UI.ContextMenu>();

            OnFPFCToggleEvent.AddListener(OnFPFCToglleEvent);

            _vmcAvatar = PluginManager.GetPluginFromId("VMCAvatar");

            usedPort = new List<int>();
        }

        private void Update()
        {
            if (Input.GetMouseButton(1))
            {
                if (!_mouseHeld)
                {
                    DisplayContextMenu();
                    _contextMenuOpen = true;
                }
                _mouseHeld = true;
            }
            else
                _mouseHeld = false;


        }

        private void LateUpdate()
        {
            if(SceneManager.GetActiveScene().name == "GameCore")
            {
                if (!_beatLineManager || !_environmentSpawnRotation)
                {
                    _beatLineManager = BeatLineManagerPatch.Instance;
                    _environmentSpawnRotation = EnvironmentSpawnRotationPatch.Instance;
                    return;
                }
                if (_beatLineManager.isMidRotationValid)
                {
                    double midRotation = (double)this._beatLineManager.midRotation;
                    float num1 = Mathf.DeltaAngle((float)midRotation, this._environmentSpawnRotation.targetRotation);
                    float num2 = (float)(-(double)this._beatLineManager.rotationRange * 0.5);
                    float num3 = this._beatLineManager.rotationRange * 0.5f;
                    if ((double)num1 > (double)num3)
                        num3 = num1;
                    else if ((double)num1 < (double)num2)
                        num2 = num1;
                    _beatLineManagerYAngle = (float)(midRotation + ((double)num2 + (double)num3) * 0.5);
                }
                else
                    _beatLineManagerYAngle = this._environmentSpawnRotation.targetRotation;
            }
            else
            {
                _beatLineManagerYAngle = 0;
            }
        }

        private static readonly int VrCameraFlag = Shader.PropertyToID("_CameraPlusIsVRCamera");

        private readonly HashSet<int> _reportedBloomCameras = new HashSet<int>();

        private void OnEnable()
        {
            RenderPipelineManager.beginContextRendering += RestoreWallVisibility;
            RenderPipelineManager.beginCameraRendering += SetPreviewCameraFlag;
            RenderPipelineManager.endCameraRendering += ReportBloom;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= RestoreWallVisibility;
            RenderPipelineManager.beginCameraRendering -= SetPreviewCameraFlag;
            RenderPipelineManager.endCameraRendering -= ReportBloom;
            _reportedBloomCameras.Clear();
        }

        private static void RestoreWallVisibility(ScriptableRenderContext context, List<Camera> cameras)
        {
            TransparentWallsPatch.RestorePreviousCamera();
        }

        private void ReportBloom(ScriptableRenderContext context, Camera camera)
        {
            if (!camera || !_reportedBloomCameras.Add(camera.GetInstanceID())) return;
            var bloom = camera.GetComponent<BloomPrePass>();
            if (!bloom) return;
            var effect = camera.GetComponent<MainEffectController>();
            var texture = Shader.GetGlobalTexture(BloomPrePassRendererSO.bloomPrePassTextureID);
            var size = texture ? $"{texture.width}x{texture.height}" : "not bound";
            Plugin.Log.Notice($"Bloom after {camera.name}: stereo={camera.stereoEnabled}, enabled={bloom.isActiveAndEnabled}, renderer={bloom.passRenderer?.GetInstanceID()}, effect={effect?.container?.mainEffect?.GetType().Name}, global texture={size}");
        }

        private static void SetPreviewCameraFlag(ScriptableRenderContext context, Camera camera)
        {
            // Record both values so that a desktop camera never inherits the preceding XR view.
            var cmd = CommandBufferPool.Get("CameraPlus preview visibility");
            try
            {
                cmd.SetGlobalFloat(VrCameraFlag, camera && camera.stereoEnabled ? 1f : 0f);
                context.ExecuteCommandBuffer(cmd);
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        private void ShaderLoad()
        {
            AssetBundle assetBundle = AssetBundle.LoadFromStream(Assembly.GetExecutingAssembly().GetManifestResourceStream("CameraPlus.Resources.Shader.customshader"));
            Shaders = assetBundle.LoadAllAssets<Shader>().ToDictionary(x => x.name);
            assetBundle.Unload(false);

#if DEBUG
            foreach (var shader in Shaders)
            {
                if (shader.Value.isSupported)
                    Plugin.Log?.Notice($"Shader {shader.Key} is  supported on this platform.");
            }
#endif
            spoutResources = SpoutResources.CreateInstance<SpoutResources>();
            spoutResources.blitShader = Plugin.cameraController.Shaders["Hidden/Klak/Spout/Blit"];

        }

        private void OnDestroy()
        {
            TransparentWallsPatch.Clear();
            MultiplayerSession.Close();
            SceneManager.activeSceneChanged -= this.OnActiveSceneChanged;
            Plugin.Log?.Debug($"{name}: OnDestroy()");
            instance = null; // This MonoBehaviour is being destroyed, so set the static instance property to null.
        }

        public void OnActiveSceneChanged(Scene from, Scene to)
        {
            if (from.name == "GameCore") TransparentWallsPatch.Clear();
            if (Initialized || (!Initialized && (to.name == "MainMenu")))
                StartCoroutine(DelayedActiveSceneChanged(from, to));
#if DEBUG
            Plugin.Log.Info($"Scene Change {from.name} to {to.name}");
#endif
        }

        private IEnumerator DelayedActiveSceneChanged(Scene from, Scene to)
        {
            bool isLevelEditor = false;
            yield return waitMainCamera();
            _reportedBloomCameras.Clear();

            if (PluginConfig.Instance.ProfileSceneChange)
            {
                if (!MultiplayerSession.ConnectedMultiplay || PluginConfig.Instance.MultiplayerProfile == "")
                {
                    if (to.name == "GameCore" && PluginConfig.Instance.SongSpecificScriptProfile != "" && SongScriptBeatmapPatch.customLevelPath != "")
                        CameraUtilities.ProfileChange(PluginConfig.Instance.SongSpecificScriptProfile);
                    else if (to.name == "GameCore" && PluginConfig.Instance.RotateProfile != "" && LevelDataPatch.is360Level)
                        CameraUtilities.ProfileChange(PluginConfig.Instance.RotateProfile);
                    else if (to.name == "GameCore" && PluginConfig.Instance.GameProfile != "")
                        CameraUtilities.ProfileChange(PluginConfig.Instance.GameProfile);
                    else if ((to.name == "MainMenu" || to.name == "MenuCore" || to.name == "HealthWarning") && PluginConfig.Instance.MenuProfile != "")
                        CameraUtilities.ProfileChange(PluginConfig.Instance.MenuProfile);
                    else if (to.name == "BeatmapEditor3D" || to.name == "BeatmapLevelEditorWorldUi")
                    {
                        CameraUtilities.TurnOffCameras();
                        isLevelEditor = true;
                    }
                }
            }
            if (!isLevelEditor)
            {
                if (ActiveSceneChanged != null)
                {
                    // Invoke each activeSceneChanged event
                    foreach (var func in ActiveSceneChanged?.GetInvocationList())
                    {
                        try
                        {
                            func?.DynamicInvoke(from, to);
                        }
                        catch (Exception ex)
                        {
                            Plugin.Log.Error($"Exception while invoking ActiveSceneChanged:" +
                                $" {ex.Message}\n{ex.StackTrace}");
                        }
                    }
                }
                else if (PluginConfig.Instance.ProfileSceneChange && to.name == "HealthWarning" && PluginConfig.Instance.MenuProfile != "")
                    CameraUtilities.ProfileChange(PluginConfig.Instance.MenuProfile);

                if (to.name == "GameCore")
                    origin = GameObject.Find("LocalPlayerGameCore/Origin")?.transform;
                if (to.name == "MainMenu")
                {
                    var chat = GameObject.Find("ChatDisplay");
                    if (chat)
                        chat.layer = Layer.UI;
                }
            }
            CloseContextMenu();

        }

        internal IEnumerator waitMainCamera()
        {
            while (CameraUtilities.GetMainCamera() == null)
                yield return null;
        }

        private void OnFPFCToglleEvent()
        {
            if (isFPFC)
                ScreenCamera.gameObject.SetActive(false);
            else
                ScreenCamera.gameObject.SetActive(true);
        }
        internal void SetBackScreenLayer(int layer)
        {
            ScreenCamera.SetLayer(layer);
        }

        internal void RemoveProfile(string profile)
        {
            GameObject obj;
            if (LoadedProfile.ContainsKey(profile))
            {
                LoadedProfile.TryRemove(profile, out obj);
                Destroy(obj);
            }
        }

        internal void DisplayContextMenu()
        {
            var c = CameraUtilities.GetTopmostInstanceAtCursorPos(Input.mousePosition);
            if (c != null)
                _contextMenu.EnableMenu(Input.mousePosition, c);
        }

        internal void CloseContextMenu()
        {
            _contextMenu?.DisableMenu();
            _contextMenuOpen = false;
        }
    }
}
