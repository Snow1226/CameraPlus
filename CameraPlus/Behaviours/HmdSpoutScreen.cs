using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using CameraPlus.Configuration;
using CameraPlus.HarmonyPatches;
using CameraPlus.Utilities;
using Klak.Spout;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace CameraPlus.Behaviours
{
    // Owned by the persistent controller, independent of profile and desktop cameras.
    internal sealed class HmdSpoutScreen : MonoBehaviour
    {
        private Canvas _canvas;
        private const string SourceName = "VMCSpoutHMD";
        private SpoutReceiver _fallback;
        private IDisposable _receiver;
        private Action _receive;
        private Func<Texture2D> _texture;
        private int _receivedFrame = -1;
        private RawImage _mask, _image;
        private Material _maskMaterial;
        private Material _material;
        private XRSettings.StereoRenderingMode? _renderMode;
        private const float PanelDistance = 0.30f;

        private void SetVector(int id, Vector4 value)
        {
            _material.SetVector(id, value);
            _maskMaterial.SetVector(id, value);
        }

        private void SetFloat(string id, float value)
        {
            _material.SetFloat(id, value);
            _maskMaterial.SetFloat(id, value);
        }

        private void EnableKeyword(string keyword)
        {
            _material.EnableKeyword(keyword);
            _maskMaterial.EnableKeyword(keyword);
        }

        private void DisableKeyword(string keyword)
        {
            _material.DisableKeyword(keyword);
            _maskMaterial.DisableKeyword(keyword);
        }

        private bool LoadMaterial()
        {
            if (!Plugin.cameraController.Shaders.TryGetValue("CameraPlus/HmdSpoutSbs", out var shader) ||
                !shader || !shader.isSupported)
                return false;

            _material = new Material(shader);
            return true;
        }

        private void CreateScreen()
        {
            var root = new GameObject("VMCSpoutHMD Screen", typeof(RectTransform));
            root.SetActive(false);
            root.transform.SetParent(transform, false);
            root.layer = Layer.UI;

            _canvas = root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceCamera;
            // URP draws the mask and the blended image as separate UI layers.
            _maskMaterial = new Material(_material);
            _maskMaterial.SetFloat("_ClearAlpha", 1);
            _maskMaterial.SetInt("_WriteMask", (int)UnityEngine.Rendering.ColorWriteMask.Alpha);
            _maskMaterial.SetInt("_WriteDepth", 1);
            _maskMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
            _maskMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
            _mask = CreateLayer(root, "HMD Mask", _maskMaterial);
            _image = CreateLayer(root, "HMD Image", _material);
        }

        private static RawImage CreateLayer(GameObject root, string name, Material material)
        {
            var image = new GameObject(name, typeof(RectTransform));
            image.transform.SetParent(root.transform, false);
            image.layer = root.layer;
            var layer = image.AddComponent<RawImage>();
            layer.material = material;
            layer.raycastTarget = false;
            layer.enabled = false;
            var rect = layer.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return layer;
        }

        // Klak's public component performs a full SBS blit in Update. Bind its low-level
        // receiver once to copy the latest SBS frame just before rendering.
        private void StartReceiver()
        {
            try
            {
                var type = typeof(SpoutReceiver).Assembly.GetType("Klak.Spout.Receiver", true);
                _receiver = (IDisposable)Activator.CreateInstance(type, SourceName);
                _receive = (Action)Delegate.CreateDelegate(typeof(Action), _receiver, "Update");
                _texture = (Func<Texture2D>)Delegate.CreateDelegate(typeof(Func<Texture2D>), _receiver, "get_Texture");
                EnableKeyword("HMD_DIRECT_SPOUT");
                Plugin.Log.Notice("VMCSpoutHMD: buffered texture, before-render receive");
            }
            catch (Exception ex)
            {
                UseFallback(ex);
            }
        }

        private float _nextProbe;
        private float _startupDeadline;
        private bool _sourceAvailable;
        private volatile bool _sharedResourceFailed;
        private RenderTexture _display;

        private void OnLog(string message, string stack, LogType type)
        {
            // This callback can run on the render thread. Only signal the main thread.
            if (message != null && message.Contains("OpenSharedResource (VMCSpoutHMD)"))
                _sharedResourceFailed = true;
        }

        private uint _sourceHandle;
        private uint _failedHandle;

        private static uint ReadSourceHandle()
        {
            // Spout SharedTextureInfo starts with uint32 shareHandle, width, height.
            // Close both objects immediately so we never keep a stopped sender's map alive.
            try
            {
                using (var map = MemoryMappedFile.OpenExisting(SourceName, MemoryMappedFileRights.Read))
                using (var info = map.CreateViewAccessor(0, 12, MemoryMappedFileAccess.Read))
                {
                    if (info.ReadUInt32(4) < 2 || info.ReadUInt32(8) == 0) return 0;
                    return info.ReadUInt32(0);
                }
            }
            catch (FileNotFoundException)
            {
                return 0;
            }
        }

        private bool CheckSource()
        {
            float now = Time.realtimeSinceStartup;
            if (_sharedResourceFailed)
            {
                Disconnect();
                return false;
            }
            if (now < _nextProbe) return _sourceAvailable;
            try
            {
                bool listed = Array.IndexOf(SpoutManager.GetSourceNames(), SourceName) >= 0;
                uint handle = listed ? ReadSourceHandle() : 0;
                if (handle != _sourceHandle)
                {
                    HideScreen();
                    _sourceHandle = handle;
                }
                if (handle == 0) _failedHandle = 0;
                _sourceAvailable = handle != 0 && handle != _failedHandle;
                _nextProbe = now + (_sourceAvailable ? 0.1f : 0.5f);
                return _sourceAvailable;
            }
            catch (Exception ex)
            {
                HideScreen();
                _sourceAvailable = false;
                _nextProbe = now + 2f;
                Plugin.Log.Warn($"VMCSpoutHMD source check failed: {ex.Message}");
                return false;
            }
        }

        private void Disconnect(Exception error = null)
        {
            // A stale sender registration may outlive its D3D resource. Wait for a
            // new handle, removal and re-registration, or an explicit off/on.
            _failedHandle = _sourceHandle;
            _sourceAvailable = false;
            _sharedResourceFailed = false;
            _nextProbe = Time.realtimeSinceStartup + 0.5f;
            HideScreen();
            Plugin.Log.Warn($"VMCSpoutHMD stopped: {error?.Message ?? "shared texture unavailable"}");
        }

        private void StopReceiver()
        {
            var receiver = _receiver;
            _receiver = null;
            _receive = null;
            _texture = null;
            _receivedFrame = -1;
            receiver?.Dispose();
        }

        private void UseFallback(Exception ex)
        {
            StopReceiver();
            DisableKeyword("HMD_DIRECT_SPOUT");
            _fallback = _canvas.gameObject.AddComponent<SpoutReceiver>();
            _fallback.SetResources(Plugin.cameraController.spoutResources);
            _fallback.sourceName = SourceName;
            _fallback.targetMaterialProperty = "_MainTex";
            Plugin.Log.Notice($"VMCSpoutHMD: using standard receiver ({ex.Message})");
        }

        private static readonly int RotationL = Shader.PropertyToID("_HmdRotationL");
        private static readonly int RotationR = Shader.PropertyToID("_HmdRotationR");
        private static readonly int ProjectionL = Shader.PropertyToID("_HmdProjectionL");
        private static readonly int ProjectionR = Shader.PropertyToID("_HmdProjectionR");
        private InputDevice _hmd;

        private void UpdateReprojection()
        {
            if (!_canvas || !_canvas.gameObject.activeSelf || !_material) return;
            var head = _canvas.worldCamera;
            if (!_hmd.isValid) _hmd = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!PluginConfig.Instance.HmdSpoutReprojection || !head || !head.stereoEnabled ||
                !_hmd.isValid || !_hmd.TryGetFeatureValue(CommonUsages.deviceRotation, out var center))
            {
                SetVector(RotationL, Vector4.zero);
                SetVector(RotationR, Vector4.zero);
                return;
            }

            // Use tracking-space orientation, excluding Beat Saber's room rotation.
            SetEye(head, Camera.StereoscopicEye.Left, RotationL, ProjectionL,
                _hmd.TryGetFeatureValue(CommonUsages.leftEyeRotation, out var left) ? left : center);
            SetEye(head, Camera.StereoscopicEye.Right, RotationR, ProjectionR,
                _hmd.TryGetFeatureValue(CommonUsages.rightEyeRotation, out var right) ? right : center);
        }

        private void SetEye(Camera head, Camera.StereoscopicEye eye, int rotationId, int projectionId, Quaternion q)
        {
            var p = head.GetStereoProjectionMatrix(eye);
            if (!(p.m00 > 0f && p.m11 > 0f && Quaternion.Dot(q, q) > 0.9f))
            {
                SetVector(rotationId, Vector4.zero);
                return;
            }
            SetVector(projectionId, new Vector4(p.m00, p.m11, p.m02, p.m12));
            SetVector(rotationId, new Vector4(q.x, q.y, q.z, q.w));
        }

        private void OnEnable()
        {
            Application.logMessageReceivedThreaded += OnLog;
            Application.onBeforeRender += ReceiveBeforeRender;
        }

        private void ReceiveBeforeRender()
        {
            if (!_canvas || !_canvas.gameObject.activeSelf) return;
            if (!PluginConfig.Instance.HmdSpoutEnabled) { HideScreen(); return; }
            if (_sharedResourceFailed)
            {
                Disconnect();
                return;
            }
            UpdateReprojection();
            if (_receiver == null || _receivedFrame == Time.frameCount) return;
            _receivedFrame = Time.frameCount;
            try
            {
                _receive();
                DisplayFrame(_texture());
            }
            catch (Exception ex)
            {
                Disconnect(ex);
            }
        }

        private void LateUpdate()
        {
            if (!PluginConfig.Instance.HmdSpoutEnabled)
            {
                _sourceHandle = _failedHandle = 0;
                _sourceAvailable = _sharedResourceFailed = false;
                _nextProbe = 0f;
                HideScreen();
                return;
            }

            var head = MainCameraPatch.gameMainCamera;
            if (!head || !head.isActiveAndEnabled)
                head = Camera.main;
            if (!head || !head.stereoEnabled || !CheckSource())
            {
                HideScreen();
                return;
            }

            if (!_material && !LoadMaterial())
            {
                Plugin.Log.Error("Cannot load VMCSpoutHMD stereo shader. HMD overlay disabled.");
                enabled = false;
                return;
            }
            if (!_canvas) CreateScreen();
            var mode = XRSettings.stereoRenderingMode;
            if (_renderMode != mode)
            {
                _renderMode = mode;
                if (mode == XRSettings.StereoRenderingMode.SinglePassInstanced)
                    EnableKeyword("HMD_SBS_ARRAY");
                else
                    DisableKeyword("HMD_SBS_ARRAY");
                Plugin.Log.Notice($"VMCSpoutHMD stereo mode: {mode}");
            }
            if (_canvas.worldCamera != head)
                _canvas.worldCamera = head;
            float distance = Mathf.Max(PanelDistance, head.nearClipPlane + 0.005f);
            if (!Mathf.Approximately(_canvas.planeDistance, distance))
                _canvas.planeDistance = distance;
            if (!_canvas.gameObject.activeSelf)
                _canvas.gameObject.SetActive(true);

            SetFloat("_Threshold", PluginConfig.Instance.SpoutCameraAlpha);
            SetFloat("_PanelDistance", distance);
            if (_fallback)
                DisplayFrame(_fallback.receivedTexture);
            else if (_receiver == null)
            {
                _startupDeadline = Time.realtimeSinceStartup + 0.5f;
                StartReceiver();
            }
        }

        private void DisplayFrame(Texture frame)
        {
            if (!frame || frame.width < 2 || frame.width % 2 != 0 || frame.height <= 0)
            {
                // Klak needs a render event before its first texture becomes available.
                if (_image.enabled || Time.realtimeSinceStartup >= _startupDeadline)
                    Disconnect();
                return;
            }

            // Never leave the Canvas holding a sender-owned native texture.
            if (_receiver != null)
            {
                if (!_display || !_display.IsCreated() || _display.width != frame.width || _display.height != frame.height ||
                    _display.graphicsFormat != frame.graphicsFormat)
                {
                    ClearImage();
                    _display = new RenderTexture(frame.width, frame.height, 0, frame.graphicsFormat);
                    if (!_display.Create())
                    {
                        Disconnect();
                        return;
                    }
                }
                Graphics.CopyTexture(frame, 0, 0, _display, 0, 0);
                frame = _display;
            }
            if (_image.texture != frame) _mask.texture = _image.texture = frame;
            _mask.enabled = _image.enabled = true;
        }

        private void ClearImage()
        {
            if (_image)
            {
                _mask.enabled = _image.enabled = false;
                _mask.texture = _image.texture = null;
                _image.canvasRenderer.Clear();
                _mask.canvasRenderer.Clear();
            }
            if (_display) Destroy(_display);
            _display = null;
        }

        private void HideScreen()
        {
            if (_display || (_image && (_image.enabled || _image.texture))) ClearImage();
            if (_canvas && _canvas.gameObject.activeSelf) _canvas.gameObject.SetActive(false);
            if (_fallback)
            {
                _fallback.enabled = false;
                Destroy(_fallback);
                _fallback = null;
            }
            StopReceiver();
        }

        private void OnDisable()
        {
            Application.logMessageReceivedThreaded -= OnLog;
            Application.onBeforeRender -= ReceiveBeforeRender;
            HideScreen();
        }

        private void OnDestroy()
        {
            if (_canvas) Destroy(_canvas.gameObject);
            if (_maskMaterial) Destroy(_maskMaterial);
            if (_material) Destroy(_material);
        }
    }
}
