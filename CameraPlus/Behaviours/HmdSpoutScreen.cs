using System;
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
        private RawImage _image;
        private Material _material;
        private XRSettings.StereoRenderingMode? _renderMode;
        private const float PanelDistance = 0.30f;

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
            var image = new GameObject("HMD Image", typeof(RectTransform));
            image.transform.SetParent(root.transform, false);
            image.layer = root.layer;
            _image = image.AddComponent<RawImage>();
            _image.material = _material;
            _image.raycastTarget = false;
            _image.enabled = false;
            var rect = _image.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        // Klak's public component performs a full SBS blit in Update. Bind its low-level
        // receiver once so the HMD shader can sample the native texture directly.
        private void StartReceiver()
        {
            try
            {
                var type = typeof(SpoutReceiver).Assembly.GetType("Klak.Spout.Receiver", true);
                _receiver = (IDisposable)Activator.CreateInstance(type, SourceName);
                _receive = (Action)Delegate.CreateDelegate(typeof(Action), _receiver, "Update");
                _texture = (Func<Texture2D>)Delegate.CreateDelegate(typeof(Func<Texture2D>), _receiver, "get_Texture");
                _material.EnableKeyword("HMD_DIRECT_SPOUT");
                Plugin.Log.Notice("VMCSpoutHMD: direct texture, before-render receive");
            }
            catch (Exception ex)
            {
                UseFallback(ex);
            }
        }

        private void StopReceiver()
        {
            _receiver?.Dispose();
            _receiver = null;
            _receive = null;
            _texture = null;
            _receivedFrame = -1;
        }

        private void UseFallback(Exception ex)
        {
            StopReceiver();
            _material.DisableKeyword("HMD_DIRECT_SPOUT");
            _image.enabled = false;
            _image.texture = null;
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
                _material.SetVector(RotationL, Vector4.zero);
                _material.SetVector(RotationR, Vector4.zero);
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
                _material.SetVector(rotationId, Vector4.zero);
                return;
            }
            _material.SetVector(projectionId, new Vector4(p.m00, p.m11, p.m02, p.m12));
            _material.SetVector(rotationId, new Vector4(q.x, q.y, q.z, q.w));
        }

        private void OnEnable() => Application.onBeforeRender += ReceiveBeforeRender;

        private void ReceiveBeforeRender()
        {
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
                UseFallback(ex);
            }
        }

        private void LateUpdate()
        {
            if (!PluginConfig.Instance.HmdSpoutEnabled)
            {
                HideScreen();
                return;
            }

            var head = MainCameraPatch.gameMainCamera;
            if (!head || !head.isActiveAndEnabled)
                head = Camera.main;
            if (!head || !head.stereoEnabled)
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
            var mode = XRSettings.stereoRenderingMode;
            if (_renderMode != mode)
            {
                _renderMode = mode;
                if (mode == XRSettings.StereoRenderingMode.SinglePassInstanced)
                    _material.EnableKeyword("HMD_SBS_ARRAY");
                else
                    _material.DisableKeyword("HMD_SBS_ARRAY");
                Plugin.Log.Notice($"VMCSpoutHMD stereo mode: {mode}");
            }
            if (!_canvas) CreateScreen();
            if (_canvas.worldCamera != head)
                _canvas.worldCamera = head;
            float distance = Mathf.Max(PanelDistance, head.nearClipPlane + 0.005f);
            if (!Mathf.Approximately(_canvas.planeDistance, distance))
                _canvas.planeDistance = distance;
            if (!_canvas.gameObject.activeSelf)
                _canvas.gameObject.SetActive(true);

            SpoutReceiverScreen.UpdateScreenMaterial(_material);
            _material.SetFloat("_PanelDistance", distance);
            if (_fallback)
                DisplayFrame(_fallback.receivedTexture);
            else if (_receiver == null)
                StartReceiver();
        }

        private void DisplayFrame(Texture frame)
        {
            if (!frame || frame.width < 2 || frame.width % 2 != 0 || frame.height <= 0)
            {
                _image.enabled = false;
                return;
            }
            if (_image.texture != frame) _image.texture = frame;
            _image.enabled = true;
        }

        private void HideScreen()
        {
            if (!_canvas || !_canvas.gameObject.activeSelf) return;
            _image.enabled = false;
            _image.texture = null;
            _canvas.gameObject.SetActive(false);
            StopReceiver();
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= ReceiveBeforeRender;
            HideScreen();
        }

        private void OnDestroy()
        {
            if (_canvas) Destroy(_canvas.gameObject);
            if (_material) Destroy(_material);
        }
    }
}
