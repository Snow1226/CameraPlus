using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using IPA.Utilities;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.Rendering.Universal;
using HarmonyLib;
using UnityEngine.SceneManagement;
using Screen = UnityEngine.Screen;
using CameraPlus.Configuration;
using CameraPlus.HarmonyPatches;
using CameraPlus.VMCProtocol;
using CameraPlus.Utilities;
using CameraPlus.UI;
using Klak.Spout;

namespace CameraPlus.Behaviours
{
    [DefaultExecutionOrder(100)]
    public class CameraPlusBehaviour : MonoBehaviour
    {
        public enum CursorType
        {
            None,
            Horizontal,
            Vertical,
            DiagonalLeft,
            DiagonalRight
        }

        public bool ThirdPerson { get => Config.thirdPerson; set { Config.thirdPerson = value; }}
        internal float FOV { get => _cam.fieldOfView; set { _cam.fieldOfView = value; } }

        public Vector3 ThirdPersonPos;
        public Vector3 ThirdPersonRot;
        public Vector3 OffsetPosition;
        public Vector3 OffsetAngle;
        public CameraConfig Config = null;
        public bool RunCullingMask = false;

        public Rect ScreenRect = new Rect();
        public Vector2 ScreenPosition
        {
            get
            {
                return new Vector2(ScreenRect.x, ScreenRect.y);
            }
            set
            {
                ScreenRect.x = value.x;
                ScreenRect.y = value.y;
            }
        }

        internal Camera _cam;
        internal bool ShowWallCore = true;
        internal bool ShowWallFrame = true;
        internal CameraPreviewQuad _quad;
        internal RenderTexture _camRenderTexture;
        internal CameraOrigin _cameraOrigin;
        protected Camera _mainCamera = null;
        protected CameraMovement _cameraMovement = null;

        protected int _prevLayer;
        protected int _prevScreenPosX, _prevScreenPosY;

        protected bool _wasWindowActive = false;
        protected bool _mouseHeld = false;
        protected bool _isResizing = false;
        protected bool _isMoving = false;
        protected bool _xAxisLocked = false;
        protected bool _yAxisLocked = false;
        internal bool _isCameraDestroyed = false;
        internal bool _isMainCamera = false;
        internal bool _isTopmostAtCursorPos = false;
        protected DateTime _lastRenderUpdate;
        protected Vector2 _initialOffset = new Vector2(0, 0);
        protected Vector2 _lastGrabPos = new Vector2(0, 0);
        protected Vector2 _lastScreenPos;
        protected bool _isBottom = false, _isLeft = false;
        protected static GameObject MenuObj = null;
        public static CursorType currentCursor = CursorType.None;
        public static bool wasWithinBorder = false;
        public static bool anyInstanceBusy = false;
        private GUIStyle _multiplayerGUIStyle = null;
        private Vector3 prevMousePos = Vector3.zero;
        private Vector3 mouseRightDownPos = Vector3.zero;
        internal bool mouseMoveCamera = false;
        internal bool mouseMoveCameraSave = false;
        internal bool scriptEditMode = false;
        private Quaternion? _lastHeadLocalRotation;
        internal bool turnToHead = false;
        internal Vector3 turnToHeadOffset = Vector3.zero;
        internal bool turnToHeadHorizontal = false;
        internal CameraEffectStruct effectElements = new CameraEffectStruct();
        private bool _initializeExternalSender = false;
        internal bool renderScreen = true;
        internal SpoutReceiverScreen spoutReceiverScreen = null;
        private ExternalReciver _externalReciver = null;

        //private SpoutSender _spout = null;

        private BloomPrePassRendererSO _bloomRenderer;
        private VMCAvatarMarionette _marionette = null;
        public virtual void Init(CameraConfig config)
        {
            Config = config;
            Config.cam = this;
            _isMainCamera = Path.GetFileName(Config.FilePath) == $"{Plugin.MainCamera}.json";

            XRSettings.showDeviceView = false;

            Config.ConfigChangedEvent += PluginOnConfigChangedEvent;
            Config.Storage.Watch();

            _cameraOrigin = new GameObject("CameraPlusOrigin").AddComponent<CameraOrigin>();
            _cameraOrigin.transform.SetParent(transform);
            _cameraOrigin._cameraPlus = this;


            var c = CameraUtilities.GetMainCamera();
            if(c==null)
                c = CameraUtilities.GetMainCameraInactive();
            // Do not instantiate the HMD hierarchy. Its tracking, LIV and scene controllers
            // would run Awake/OnEnable on every profile change, even if destroyed afterwards.
            var source = c.GetComponent<Camera>();
            var gameObj = new GameObject(Path.GetFileName(Config.FilePath));
            gameObj.SetActive(false);
            gameObj.transform.SetParent(_cameraOrigin.transform, false);
            _cam = gameObj.AddComponent<Camera>();
            _cam.CopyFrom(source);
            _cam.targetTexture = null;
            _cam.rect = new Rect(0, 0, 1, 1);
            _cam.ResetWorldToCameraMatrix();
            _cam.ResetProjectionMatrix();
            _cam.ResetCullingMatrix();
            _cam.enabled = true;

            var data = gameObj.AddComponent<UniversalAdditionalCameraData>();
            var sourceData = source.GetComponent<UniversalAdditionalCameraData>();
            if (sourceData)
            {
                data.SetRenderer(AccessTools.FieldRefAccess<UniversalAdditionalCameraData, int>(sourceData, "m_RendererIndex"));
                data.renderShadows = sourceData.renderShadows;
                data.renderPostProcessing = sourceData.renderPostProcessing;
                data.volumeLayerMask = sourceData.volumeLayerMask;
                data.volumeTrigger = _cam.transform;
            }
            data.allowXRRendering = false;
            data.renderType = CameraRenderType.Base;
            data.requiresDepthTexture = true;
            data.requiresColorTexture = true;

            var sourceBloom = source.GetComponent<BloomPrePass>();
            if (sourceBloom && sourceBloom.passRenderer != null)
            {
                var bloom = gameObj.AddComponent<BloomPrePass>();
                bloom.CopyComponent(sourceBloom);
                // The renderer owns mutable light meshes and compute buffers in addition
                // to the per-camera render data. Neither should be shared with the HMD.
                _bloomRenderer = Instantiate(sourceBloom.passRenderer);
                AccessTools.Field(typeof(BloomPrePass), "_bloomPrepassRenderer").SetValue(bloom, _bloomRenderer);
                AccessTools.Field(typeof(BloomPrePass), "_bloomPrePassRenderData").SetValue(bloom, null);
                bloom.SetMode(BloomPrePass.Mode.RenderAndSetData);
                bloom.enabled = sourceBloom.enabled;
            }

            var sourceEffect = source.GetComponent<MainEffectController>();
            if (sourceEffect)
            {
                var effect = gameObj.AddComponent<MainEffectController>();
                foreach (var name in new[] { "_mainEffectContainer", "_fadeValue" })
                {
                    var field = AccessTools.Field(typeof(MainEffectController), name);
                    field.SetValue(effect, field.GetValue(sourceEffect));
                }
                effect.enabled = sourceEffect.enabled;
            }
            gameObj.SetActive(true);
            Plugin.Log.Notice($"CameraPlus {_cam.name}: source={source.name}, effect={sourceEffect?.container?.mainEffect?.GetType().Name}, independent bloom={_bloomRenderer != null}");

            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;

            _quad = new GameObject("PreviewQuad").AddComponent<CameraPreviewQuad>();
            _quad.transform.SetParent(_cam.transform);
            _quad.transform.localPosition = Vector3.zero;
            _quad.transform.localEulerAngles = Vector3.zero;
            _quad.Init(this);

            ReadConfig();

            if (ThirdPerson)
            {
                ThirdPersonPos = Config.Position;
                ThirdPersonRot = Config.Rotation;

                _cam.transform.position = ThirdPersonPos;
                _cam.transform.eulerAngles = ThirdPersonRot;
            }

            AddMovementScript();

            Plugin.cameraController.ActiveSceneChanged += SceneManager_activeSceneChanged;
            SceneManager_activeSceneChanged(new Scene(), new Scene());
            Plugin.Log.Notice($"Camera \"{Path.GetFileName(Config.FilePath)}\" successfully initialized! {Convert.ToString(_cam.cullingMask, 16)}");

            if (Config.vmcProtocol.mode == VMCProtocolMode.Sender && !_initializeExternalSender)
                InitExternalSender();

            Plugin.cameraController.OnSetCullingMask.AddListener(OnCullingMaskChangeEvent);
            Plugin.cameraController.OnFPFCToggleEvent.AddListener(OnFPFCToglleEvent);
            if (Config.spout.reciverAutoConnect)
                CreateSpoutScreen();
        }

        internal void CreateSpoutScreen()
        {
            if (!spoutReceiverScreen)
            {
                spoutReceiverScreen = new GameObject("SpoutReceiverScreen").AddComponent<SpoutReceiverScreen>();
                spoutReceiverScreen.transform.SetParent(transform);
                spoutReceiverScreen.AddSpoutScreen(Config.spout.reciverName, this);
            }
        }

        internal void DisableSpoutScreen()
        {
            if (!spoutReceiverScreen) return;
            Destroy(spoutReceiverScreen.gameObject);
            spoutReceiverScreen = null;
        }

        public void InitExternalSender()
        {
            if (Config.vmcProtocol.mode == VMCProtocolMode.Sender)
            {
                Plugin.cameraController.externalSender.AddSendTask(this, Config.vmcProtocol.address, Config.vmcProtocol.port);
                _initializeExternalSender = true;
            }
        }
        public void InitExternalReceiver()
        {
            if (Config.vmcProtocol.mode == VMCProtocolMode.Receiver)
            {
                if (Plugin.cameraController._vmcAvatar != null)
                {
                    _marionette = this.gameObject.AddComponent<VMCProtocol.VMCAvatarMarionette>();
                    ClearMovementScript();
                }
                else
                {
                    _externalReciver = this.gameObject.AddComponent<ExternalReciver>();
                    if (Plugin.cameraController.usedPort.Contains(Config.vmcProtocol.receiverPort))
                    {
                        Plugin.Log.Error($"External Receiver : Port {Config.vmcProtocol.receiverPort} uses the same port.");
                        Destroy(_externalReciver);
                        return;
                    }
                    else
                    {
                        _externalReciver.Initialize(Config.vmcProtocol.receiverPort);
                        ClearMovementScript();
                    }
                }
            }
        }
        public void DestoryVMCProtocolObject()
        {
            if(_externalReciver != null)
                Destroy(_externalReciver);

            if (_marionette)
                Destroy(_marionette);
            Plugin.cameraController.externalSender.RemoveTask(this);
            _initializeExternalSender = false;

            if (!string.IsNullOrWhiteSpace(Config.movementScript.movementScript) || Config.movementScript.songSpecificScript)
                AddMovementScript();
        }

        private void BeforeCamera(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
        {
            if (camera == _cam && (!ShowWallCore || !ShowWallFrame))
                TransparentWallsPatch.HideForCamera(camera, ShowWallCore, ShowWallFrame);
        }

        private void AfterCamera(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
        {
            if (camera == _cam) TransparentWallsPatch.Restore(camera);
        }

        public void OnEnable()
        {
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += BeforeCamera;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering += AfterCamera;
            if (Config != null)
            {
                if (Config.vmcProtocol.mode == VMCProtocolMode.Sender)
                    InitExternalSender();
                if (!string.IsNullOrWhiteSpace(Config.movementScript.movementScript) || Config.movementScript.songSpecificScript)
                    AddMovementScript();
                if (!Config.cameraExtensions.dontDrawDesktop)
                    Plugin.cameraController.ScreenCamera.RegistrationCamera(this);
                if (Config.spout.reciverAutoConnect)
                    CreateSpoutScreen();
            }
        }

        public void OnDisable()
        {
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= BeforeCamera;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering -= AfterCamera;
            TransparentWallsPatch.Restore(_cam);
            Plugin.cameraController.externalSender.RemoveTask(this);
            _initializeExternalSender = false;
            Plugin.cameraController.ScreenCamera.UnregistrationCamera(this);

            DisableSpoutScreen();
        }

        protected virtual void OnDestroy()
        {
            Config.ConfigChangedEvent -= PluginOnConfigChangedEvent;
            Config.Storage.Dispose();
            Plugin.cameraController.ActiveSceneChanged -= SceneManager_activeSceneChanged;

            _cameraMovement?.Shutdown();
            if (_bloomRenderer) Destroy(_bloomRenderer);

            _camRenderTexture?.Release();

            if (_marionette)
                Destroy(_marionette);

            Plugin.cameraController.externalSender.RemoveTask(this);
            _initializeExternalSender = false;

            Plugin.cameraController.OnSetCullingMask.RemoveListener(OnCullingMaskChangeEvent);


            if (_quad)
                Destroy(_quad);
        }

        protected virtual void PluginOnConfigChangedEvent(CameraConfig config)
        {
            ReadConfig();
        }

        protected virtual void ReadConfig()
        {
            if (!ThirdPerson && _cam != null && _mainCamera != null)
            {
                _cam.transform.position = _mainCamera.transform.position;
                _cam.transform.rotation = _mainCamera.transform.rotation;
            }
            else
            {
                ThirdPersonPos = Config.Position;
                ThirdPersonRot = Config.Rotation;
            }

            if (!Config.cameraExtensions.dontDrawDesktop)
                Plugin.cameraController.ScreenCamera.RegistrationCamera(this);
            else
                Plugin.cameraController.ScreenCamera.UnregistrationCamera(this);

            turnToHead = Config.cameraExtensions.turnToHead;
            turnToHeadOffset = Config.TurnToHeadOffset;
            turnToHeadHorizontal = Config.cameraExtensions.turnToHeadHorizontal;
            Config.SetCullingMask(Config.visibleObject);
            _quad.gameObject.SetActive(ThirdPerson && Config.PreviewCamera);
            _cam.fieldOfView = Config.fov;
            _cam.orthographic = Config.cameraExtensions.orthographicMode;
            _cam.orthographicSize = Config.cameraExtensions.orthographicSize;
            _cam.nearClipPlane = Config.cameraExtensions.nearClip;
            _cam.farClipPlane = Config.cameraExtensions.farClip;

            effectElements = Config.cameraEffect;
            ScreenRect = Config.rect;
            renderScreen = !Config.cameraExtensions.dontDrawDesktop;
            CreateScreenRenderTexture();
            _quad.SetCameraQuadPosition(PluginConfig.Instance.CameraQuadPosition);
        }

        internal virtual void CreateScreenRenderTexture()
        {
            try
            {
                if (Config.fitToCanvas)
                {
                    Config.screenPosX = 0;
                    Config.screenPosY = 0;
                    Config.screenWidth = Screen.width;
                    Config.screenHeight = Screen.height;
                }
                var w = (int)Math.Round(Config.screenWidth * Config.renderScale);
                var h = (int)Math.Round(Config.screenHeight * Config.renderScale);

                var changed = _camRenderTexture?.width != w || _camRenderTexture?.height != h ||
                            _camRenderTexture?.antiAliasing != Config.antiAliasing;

                if (changed)
                {
                    _camRenderTexture?.Release();
                    _camRenderTexture = new RenderTexture(w, h, 24)
                    {
                        useMipMap = false,
                        antiAliasing = Config.antiAliasing,
                        anisoLevel = 1,
                        useDynamicScale = false
                    };
                    /*
                    if (_spout == null)
                    {
                        _spout = this.gameObject.AddComponent<SpoutSender>();
                        _spout.SetResources(Plugin.cameraController.spoutResources);
                        _spout.spoutName = $"{_cam.name}";
                        _spout.captureMethod = CaptureMethod.Texture;

                    }
                    _spout.sourceTexture = _camRenderTexture;
                    */

                    _cam.targetTexture = _camRenderTexture;
                    _quad._previewMaterial.SetTexture("_MainTex", _camRenderTexture);
                }

                _prevLayer = Config.layer;
                _prevScreenPosX = Config.screenPosX;
                _prevScreenPosY = Config.screenPosY;

            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"Fail CreateScreenRenderTexture {ex}");
            }
        }
        
        public virtual void SceneManager_activeSceneChanged(Scene from, Scene to)
        {
            OnFPFCToglleEvent();
            if (this.gameObject.activeInHierarchy)
            {
                StartCoroutine(GetMainCamera());
                Config.SetCullingMask(Config.visibleObject);
            }
        }

        public void OnCullingMaskChangeEvent()
        {
            if (this.gameObject.activeInHierarchy)
            {
                StartCoroutine(GetMainCamera());
                Config.SetCullingMask(Config.visibleObject);
                OnFPFCToglleEvent();
            }
        }

        private void OnFPFCToglleEvent()
        {
            if (Plugin.cameraController.isFPFC)
                turnToHead = false;
            else
                turnToHead = Config.cameraExtensions.turnToHead;
        }

        protected virtual void Update()
        {
            Config.PollConfigChanges();
            // Only toggle the main camera in/out of third person with f1, not any extra cams
            if (_isMainCamera)
            {
                if (Input.GetKeyDown(KeyCode.F1))
                {
                    ThirdPerson = !ThirdPerson;
                    if (!ThirdPerson)
                    {
                        _cam.transform.position = _mainCamera.transform.position;
                        _cam.transform.rotation = _mainCamera.transform.rotation;
                    }
                    else
                    {
                        ThirdPersonPos = Config.Position;
                        ThirdPersonRot = Config.Rotation;
                    }
                    Config.Save();
                }
            }
            HandleMouseEvents();
        }

        private Quaternion? HeadRotation(Vector3 direction, Vector3 localAngles)
        {
            if (turnToHeadHorizontal)
            {
                direction.y = 0f;
                if (direction.sqrMagnitude > 1e-8f)
                {
                    localAngles.y = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                    return Quaternion.Euler(localAngles);
                }
            }
            else if (direction.sqrMagnitude > 1e-8f)
            {
                return Quaternion.LookRotation(direction, Vector3.up);
            }
            return null;
        }

        private void ApplyHeadRotation(Camera head, Vector3 localAngles)
        {
            var rig = _cam.transform;
            if (head)
            {
                var target = rig.parent.InverseTransformPoint(head.transform.position) + turnToHeadOffset;
                _lastHeadLocalRotation = HeadRotation(target - rig.localPosition, localAngles) ?? _lastHeadLocalRotation;
            }
            rig.localRotation = _lastHeadLocalRotation ?? Quaternion.Euler(localAngles);
        }

        private Quaternion? _lastAvatarAim;

        private void SendThirdPersonPose(bool trackHead, Camera head, Vector3 localAngles)
        {
            var rig = _cam.transform;
            if (spoutReceiverScreen)
            {
                _cameraOrigin.GetSpoutPose(rig, out var spoutPosition, out var spoutRotation);
                spoutReceiverScreen.WriteMemoryMappedData(spoutPosition, spoutRotation, FOV);
            }

            if (!_initializeExternalSender) return;

            // VMCProtocol keeps the avatar at the tracking origin.
            var room = RoomAdjustPatch.rotation;
            var inverseRoom = Quaternion.Inverse(room);
            var position = inverseRoom * (rig.localPosition - RoomAdjustPatch.position);
            var rotation = inverseRoom * rig.localRotation;
            var origin = Plugin.cameraController.origin;
            if (trackHead && origin)
            {
                if (head)
                {
                    var avatarHead = origin.InverseTransformPoint(head.transform.position);
                    var direction = room * (avatarHead - position) + turnToHeadOffset;
                    _lastAvatarAim = HeadRotation(direction, localAngles) ?? _lastAvatarAim;
                }
                rotation = inverseRoom * (_lastAvatarAim ?? Quaternion.Euler(localAngles));
            }
            else
                _lastAvatarAim = null;

            Plugin.cameraController.externalSender.SendCameraPose(this, position, rotation);
        }

        protected virtual void LateUpdate()
        {
            try
            {
                OffsetPosition = Vector3.zero;
                OffsetAngle = Vector3.zero;

                if (!_cam) return;
                _cameraOrigin.UpdatePose();
                bool trackHead = ThirdPerson && turnToHead && !Plugin.cameraController.isFPFC &&
                                 !Config.cameraExtensions.follow360map;
                if (!trackHead)
                {
                    _lastHeadLocalRotation = null;
                    if (!_mainCamera) return;
                }

                if (ThirdPerson)
                {
                    if (Plugin.cameraController._vmcAvatar != null)
                        if (Config.vmcProtocol.mode == VMCProtocolMode.Receiver && _marionette)
                            if (_marionette.receivedData)
                            {
                                _lastHeadLocalRotation = null;
                                _cam.transform.localPosition = _marionette.position;
                                _cam.transform.localRotation = _marionette.rotate;
                                _cam.fieldOfView = _marionette.fov > 0 ? _marionette.fov : Config.fov;
                                SendThirdPersonPose(false, null, default);
                                return;
                            }
                    if(_externalReciver != null)
                        if (Config.vmcProtocol.mode == VMCProtocolMode.Receiver)
                        {
                            _lastHeadLocalRotation = null;
                            _cam.transform.localPosition = _externalReciver.position;
                            _cam.transform.localRotation = _externalReciver.rotation;
                            _cam.fieldOfView = _externalReciver.fov > 0 ? _externalReciver.fov : Config.fov;
                            SendThirdPersonPose(false, null, default);
                            return;
                        }
                    _cam.transform.localPosition = ThirdPersonPos;
                    var localAngles = ThirdPersonRot;

                    if (OffsetPosition != Vector3.zero && OffsetAngle != Vector3.zero)
                    {
                        _cam.transform.localPosition = ThirdPersonPos + OffsetPosition;
                        localAngles += OffsetAngle;
                        Quaternion angle = Quaternion.AngleAxis(OffsetAngle.y, Vector3.up);
                        _cam.transform.localPosition -= OffsetPosition;
                        _cam.transform.localPosition = angle * transform.position;
                        _cam.transform.localPosition += OffsetPosition;

                    }
                    // Prefer Beat Saber's tracked camera over other MainCamera-tagged views.
                    var head = HarmonyPatches.MainCameraPatch.gameMainCamera;
                    if (!head || !head.isActiveAndEnabled)
                        head = Camera.main;
                    if (trackHead)
                        ApplyHeadRotation(head, localAngles);
                    else
                        _cam.transform.localEulerAngles = localAngles;

                    SendThirdPersonPose(trackHead, head, localAngles);

                    if (head && effectElements.dofAutoDistance)
                        effectElements.dofFocusDistance = (head.transform.position - _cam.transform.position).magnitude;
                    return;
                }
                var camera = _mainCamera.transform;
                _cam.transform.position = Vector3.Lerp(_cam.transform.position, camera.position + Config.FirstPersonPositionOffset,
                    Config.cameraExtensions.positionSmooth * Time.unscaledDeltaTime);

                if (!Config.cameraExtensions.firstPersonCameraForceUpRight)
                    _cam.transform.rotation = Quaternion.Slerp(_cam.transform.rotation, camera.rotation * Quaternion.Euler(Config.FirstPersonRotationOffset),
                        Config.cameraExtensions.rotationSmooth * Time.unscaledDeltaTime);
                else
                {
                    Quaternion rot = Quaternion.Slerp(_cam.transform.rotation, camera.rotation * Quaternion.Euler(Config.FirstPersonRotationOffset),
                        Config.cameraExtensions.rotationSmooth * Time.unscaledDeltaTime);
                    _cam.transform.rotation = rot * Quaternion.Euler(0, 0, -(rot.eulerAngles.z));
                }
                if (_initializeExternalSender)
                {
                    _cameraOrigin.GetVmcPose(_cam.transform, out var position, out var rotation);
                    Plugin.cameraController.externalSender.SendCameraPose(this, position, rotation);
                }
                if (spoutReceiverScreen)
                    spoutReceiverScreen.WriteMemoryMappedData(_cam.transform.position, _cam.transform.rotation, FOV);
            }
            catch(Exception ex)
            {
                Plugin.Log.Error($"CameraPlus {this.name}, Error in LateUpdate : {ex}");
            }
        }

        public string AddMovementScript()
        {
            string songScriptPath = String.Empty;
            if (Config.vmcProtocol.mode == VMCProtocolMode.Receiver) return "ExternalReceiver Enabled";
            if (!ThirdPerson) return "Camera Mode is First Person";

            if (!string.IsNullOrWhiteSpace( Config.movementScript.movementScript) || Config.movementScript.songSpecificScript)
            {
                ClearMovementScript();

                if (!string.IsNullOrWhiteSpace( SongScriptBeatmapPatch.customLevelPath) && Config.movementScript.songSpecificScript)
                    songScriptPath = SongScriptBeatmapPatch.customLevelPath;
                else if (File.Exists(Path.Combine(CameraUtilities.ScriptPath, Path.GetFileName(Config.movementScript.movementScript))))
                    songScriptPath = Path.Combine(CameraUtilities.ScriptPath, Path.GetFileName(Config.movementScript.movementScript));
                else
                    return "Not Find Script";

                _cameraMovement = _cam.gameObject.AddComponent<CameraMovement>();
                if (_cameraMovement.Init(this, songScriptPath))
                {
                    ThirdPersonPos = Config.Position;
                    ThirdPersonRot = Config.Rotation;
                    Config.thirdPerson = true;
                    ThirdPerson = true;
                }
                else
                    return "Fail CameraMovement Initialize";
                return songScriptPath;
            }
            return string.Empty;
        }
        public void ClearMovementScript()
        {
            if (_cameraMovement)
            {
                _cameraMovement.Shutdown();
                _cameraMovement = null;
                ThirdPersonPos = Config.Position;
                ThirdPersonRot = Config.Rotation;
                _cam.fieldOfView = Config.fov;
            }
        }

        protected IEnumerator GetMainCamera()
        {
            if (SceneManager.GetActiveScene().name == "GameCore")
            {
                while (CameraUtilities.GetMainCamera() == null)
                    yield return null;
                CameraUtilities.BaseCullingMask = Camera.main.cullingMask;
            }
            else
            {
                while (Camera.main == null)
                    yield return null;
            }
            _mainCamera = Camera.main;
        }

        public bool IsWithinRenderArea(Vector2 mousePos, CameraConfig c)
        {
            if (mousePos.x < c.screenPosX) return false;
            if (mousePos.x > c.screenPosX + c.screenWidth) return false;
            if (mousePos.y < c.screenPosY) return false;
            if (mousePos.y > c.screenPosY + c.screenHeight) return false;
            return true;
        }

        public bool IsTopmostRenderAreaAtPos(Vector2 mousePos)
        {
            if (!IsWithinRenderArea(mousePos, Config)) return false;
            foreach (CameraPlusBehaviour c in Plugin.cameraController.Cameras.Values)
            {
                if (c != this && c.gameObject.activeInHierarchy)
                {
                    if (!IsWithinRenderArea(mousePos, c.Config) && !c._mouseHeld) continue;

                    if (c.Config.rawLayer > Config.rawLayer)
                        return false;
                    if (c._mouseHeld && (c._isMoving || c._isResizing))
                        return false;
                }
            }
            return true;
        }

        public static void SetCursor(CursorType type)
        {
            if (type != currentCursor)
            {
                Texture2D texture = null;
                switch (type)
                {
                    case CursorType.Horizontal:
                        texture = MenuUI.MouseCursorTexture[0];
                        break;
                    case CursorType.Vertical:
                        texture = MenuUI.MouseCursorTexture[1];
                        break;
                    case CursorType.DiagonalRight:
                        texture = MenuUI.MouseCursorTexture[2];
                        break;
                    case CursorType.DiagonalLeft:
                        texture = MenuUI.MouseCursorTexture[3];
                        break;

                }
                UnityEngine.Cursor.SetCursor(texture, texture ? new Vector2(texture.width / 2, texture.height / 2) : new Vector2(0, 0), CursorMode.Auto);
                currentCursor = type;
            }
        }

        protected void HandleMouseEvents()
        {
            bool holdingLeftClick = Input.GetMouseButton(0);
            bool holdingRightClick = Input.GetMouseButton(1);
            bool holdingMiddleClick = Input.GetMouseButton(2);

            Vector3 mousePos = Input.mousePosition;

            _isTopmostAtCursorPos = IsTopmostRenderAreaAtPos(mousePos);
            if (_isTopmostAtCursorPos && mouseMoveCamera)
            {
                if (Input.GetMouseButtonDown(2))
                    prevMousePos = mousePos;

                if (holdingLeftClick)
                {
                    float scroll = Input.mouseScrollDelta.y;
                    if (scroll != 0)
                        ThirdPersonRot.z += scroll * CameraUtilities.s_mouseRotateSpeed[2];
                }

                if (holdingMiddleClick)
                    if (mousePos != prevMousePos)
                    {
                        Vector3 up = transform.TransformDirection(Vector3.up);
                        Vector3 right = transform.TransformDirection(Vector3.right);

                        ThirdPersonPos += right * (mousePos.x - prevMousePos.x) * CameraUtilities.s_mouseMoveSpeed[0] +
                                            up * (mousePos.y - prevMousePos.y) * CameraUtilities.s_mouseMoveSpeed[1];
                    }

                if (holdingRightClick)
                {
                    float scroll = Input.mouseScrollDelta.y;
                    if (scroll != 0)
                        ThirdPersonPos += transform.forward * scroll * CameraUtilities.s_mouseScrollSpeed;

                    if (mousePos != prevMousePos)
                    {
                        ThirdPersonRot.x += (mousePos.y - prevMousePos.y) * CameraUtilities.s_mouseRotateSpeed[0];
                        ThirdPersonRot.y += (mousePos.x - prevMousePos.x) * CameraUtilities.s_mouseRotateSpeed[1];
                    }
                }

                if (Input.GetMouseButtonDown(1))
                {
                    mouseRightDownPos = mousePos;
                    holdingRightClick = false;
                }
                else if (Input.GetMouseButtonUp(1))
                    holdingRightClick = (Vector3.Distance(mouseRightDownPos, mousePos) < 4);
                else
                    holdingRightClick = false;

                if (mouseMoveCameraSave && (Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1) || Input.GetMouseButtonUp(2)))
                {
                    Config.Position = ThirdPersonPos;
                    Config.Rotation = ThirdPersonRot;
                    Config.Save();
                }

                prevMousePos = mousePos;
            }

            // Only evaluate mouse events for the topmost render target at the mouse position
            if (!_mouseHeld && !_isTopmostAtCursorPos) return;
            if (Plugin.cameraController._contextMenu.IsMenuEnter) return;

            int tolerance = 5;
            bool cursorWithinBorder = CustomUtils.WithinRange((int)mousePos.x, -tolerance, tolerance) || CustomUtils.WithinRange((int)mousePos.y, -tolerance, tolerance) ||
                CustomUtils.WithinRange((int)mousePos.x, Config.screenPosX + Config.screenWidth - tolerance, Config.screenPosX + Config.screenWidth + tolerance) ||
                CustomUtils.WithinRange((int)mousePos.x, Config.screenPosX - tolerance, Config.screenPosX + tolerance) ||
                CustomUtils.WithinRange((int)mousePos.y, Config.screenPosY + Config.screenHeight - tolerance, Config.screenPosY + Config.screenHeight + tolerance) ||
                CustomUtils.WithinRange((int)mousePos.y, Config.screenPosY - tolerance, Config.screenPosY + tolerance);

            float currentMouseOffsetX = mousePos.x - Config.screenPosX;
            float currentMouseOffsetY = mousePos.y - Config.screenPosY;
            if (!_mouseHeld)
            {
                if (cursorWithinBorder)
                {
                    var isLeft = currentMouseOffsetX <= Config.screenWidth / 2;
                    var isBottom = currentMouseOffsetY <= Config.screenHeight / 2;
                    var centerX = Config.screenPosX + (Config.screenWidth / 2);
                    var centerY = Config.screenPosY + (Config.screenHeight / 2);
                    var offsetX = Config.screenWidth / 2 - tolerance;
                    var offsetY = Config.screenHeight / 2 - tolerance;
                    _xAxisLocked = CustomUtils.WithinRange((int)mousePos.x, centerX - offsetX + 1, centerX + offsetX - 1);
                    _yAxisLocked = CustomUtils.WithinRange((int)mousePos.y, centerY - offsetY + 1, centerY + offsetY - 1);

                    if (!Config.fitToCanvas)
                    {
                        if (_xAxisLocked)
                            SetCursor(CursorType.Vertical);
                        else if (_yAxisLocked)
                            SetCursor(CursorType.Horizontal);
                        else if (isLeft && isBottom || !isLeft && !isBottom)
                            SetCursor(CursorType.DiagonalLeft);
                        else if (isLeft && !isBottom || !isLeft && isBottom)
                            SetCursor(CursorType.DiagonalRight);
                    }
                    wasWithinBorder = true;
                }
                else if (!cursorWithinBorder && wasWithinBorder)
                {
                    SetCursor(CursorType.None);
                    wasWithinBorder = false;
                }
            }

            if (holdingLeftClick && !Config.fitToCanvas && !Config.cameraLock.lockScreen)
            {
                if (!_mouseHeld)
                {
                    _initialOffset.x = currentMouseOffsetX;
                    _initialOffset.y = currentMouseOffsetY;

                    _lastScreenPos = Config.ScreenPosition;
                    _lastGrabPos = new Vector2(mousePos.x, mousePos.y);

                    _isLeft = _initialOffset.x <= Config.screenWidth / 2;
                    _isBottom = _initialOffset.y <= Config.screenHeight / 2;
                    anyInstanceBusy = true;
                }
                _mouseHeld = true;

                if (!_isMoving && (_isResizing || cursorWithinBorder))
                {
                    _isResizing = true;
                    if (!_xAxisLocked)
                    {
                        int changeX = _isLeft ? (int)(_lastGrabPos.x - mousePos.x) : (int)(mousePos.x - _lastGrabPos.x);
                        Config.screenWidth += changeX;
                        Config.screenPosX = ((int)_lastScreenPos.x - (_isLeft ? changeX : 0));
                    }
                    if (!_yAxisLocked)
                    {
                        int changeY = _isBottom ? (int)(mousePos.y - _lastGrabPos.y) : (int)(_lastGrabPos.y - mousePos.y);
                        Config.screenHeight -= changeY;
                        Config.screenPosY = ((int)_lastScreenPos.y + (_isBottom ? changeY : 0));
                    }
                    _lastGrabPos = mousePos;
                    _lastScreenPos = Config.ScreenPosition;
                }
                else
                {
                    _isMoving = true;
                    Config.screenPosX = (int)mousePos.x - (int)_initialOffset.x;
                    Config.screenPosY = (int)mousePos.y - (int)_initialOffset.y;
                }
                Config.screenWidth = Mathf.Clamp(Config.screenWidth, 100, Screen.width);
                Config.screenHeight = Mathf.Clamp(Config.screenHeight, 100, Screen.height);
                Config.screenPosX = Mathf.Clamp(Config.screenPosX, 0, Screen.width - Config.screenWidth);
                Config.screenPosY = Mathf.Clamp(Config.screenPosY, 0, Screen.height - Config.screenHeight);
                ScreenRect = Config.rect;

                CreateScreenRenderTexture();
            }
            else if (_isResizing || _isMoving || _mouseHeld)
            {
                if (!_isCameraDestroyed)
                {
                    Config.Save();
                }
                _isResizing = false;
                _isMoving = false;
                _mouseHeld = false;
                anyInstanceBusy = false;
            }
        }
        void OnGUI()
        {
            if (MultiplayerSession.ConnectedPlayers != null && Config.multiplayer.displayPlayerInfo)
            {
                foreach (IConnectedPlayer connectedPlayer in MultiplayerSession.ConnectedPlayers)
                {
                    if (Config.multiplayer.targetPlayerNumber - 1 == connectedPlayer.sortIndex)
                    {
                        int size = 0;
                        var offsetY = Screen.height / 2;

                        GUI.skin.label.fontSize = Config.screenWidth / 8;
                        size = GUI.skin.label.fontSize + 15;

                        GUI.Label(new Rect(Config.screenPosX, Screen.height - Config.screenPosY - Config.screenHeight, Config.screenWidth, GUI.skin.label.fontSize + 15), connectedPlayer.userName);

                        if (SceneManager.GetActiveScene().name == "GameCore" && MultiplayerSession.ConnectedMultiplay)
                        {
                            if (MultiplayerScoreProviderPatch.Instance)
                            {
                                foreach (MultiplayerScoreProvider.RankedPlayer rankedPlayer in MultiplayerScoreProviderPatch.Instance.rankedPlayers)
                                    if (rankedPlayer.userId == connectedPlayer.userId)
                                    {
                                        if (_multiplayerGUIStyle == null)
                                            _multiplayerGUIStyle = new GUIStyle(GUI.skin.label);
                                        if (rankedPlayer.isFailed)
                                            _multiplayerGUIStyle.normal.textColor = Color.red;
                                        else
                                            _multiplayerGUIStyle.normal.textColor = Color.white;
                                        _multiplayerGUIStyle.fontSize = 30;
                                        GUI.Label(new Rect(Config.screenPosX, Screen.height - Config.screenPosY - Config.screenHeight + size + 45, Config.screenWidth, 40), String.Format("{0:#,0}", rankedPlayer.score), _multiplayerGUIStyle);
                                        GUI.Label(new Rect(Config.screenPosX, Screen.height - Config.screenPosY - Config.screenHeight + size + 5, Config.screenWidth, 40), "Rank " + MultiplayerScoreProviderPatch.Instance.GetPositionOfPlayer(connectedPlayer.userId).ToString(), _multiplayerGUIStyle);
                                        break;
                                    }
                                break;
                            }
                        }
                    }

                }
            }
        }
    }
}
