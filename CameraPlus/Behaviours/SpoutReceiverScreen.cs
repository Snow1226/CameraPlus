using System;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using CameraPlus.Configuration;
using Klak.Spout;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace CameraPlus.Behaviours
{
    [DefaultExecutionOrder(1000)]
    internal class SpoutReceiverScreen : MonoBehaviour
    {
        private const int MemoryMappedCapacity = 4096;

        private Canvas _canvas;
        private RawImage _mask;
        private RawImage _image;
        private RenderTexture _lastSource;
        private CameraPlusBehaviour _parentBhaviour;
        private SpoutReceiver _spoutReceiver;

        private MemoryMappedFile _memoryMappedFile;
        private MemoryMappedViewAccessor _memoryMappedViewAccessor;
        private string _memoryMappedFileName;
        private Mutex _cameraMutex;

        private SpoutResources _spoutResources;
        
        private bool _spoutCameraEnabled;

        private void OnEnable()
        {
            _spoutCameraEnabled = true;
        }

        private void OnDisable()
        {
            _spoutCameraEnabled = false;
            WriteMemoryMappedData(_lastPosition, _lastRotation, _lastFov);
        }
        
        private void OnDestroy()
        {
            if (_mask) Destroy(_mask.material);
            if (_image) Destroy(_image.material);
            Destroy(_spoutResources);
            _memoryMappedViewAccessor?.Dispose();
            _memoryMappedViewAccessor = null;

            _memoryMappedFile?.Dispose();
            _memoryMappedFile = null;
            _cameraMutex?.Dispose();
            _cameraMutex = null;
        }

        internal void AddSpoutScreen(string spoutName, CameraPlusBehaviour parentBhaviour)
        {
            _parentBhaviour = parentBhaviour;
            _memoryMappedFileName = $"VMCSpout.Camera.{spoutName}";

            _spoutResources = SpoutResources.CreateInstance<SpoutResources>();
            _spoutResources.blitShader = Plugin.cameraController.Shaders["Hidden/Klak/Spout/Blit"];

            _canvas = new GameObject("SpoutCanvas", typeof(Canvas)).GetComponent<Canvas>();
            _canvas.transform.SetParent(transform, false);
            _canvas.renderMode = RenderMode.ScreenSpaceCamera;
            _canvas.worldCamera = parentBhaviour._cam;
            _canvas.enabled = false;

            // Keep the depth/alpha mask separate from the RGB pass so soft edges still blend.
            _mask = CreateLayer("Spout depth and alpha");
            _mask.material.SetFloat("_ClearAlpha", 1);
            _mask.material.SetInt("_WriteMask", (int)ColorWriteMask.Alpha);
            _mask.material.SetInt("_WriteDepth", 1);
            _mask.material.SetInt("_SrcBlend", (int)BlendMode.One);
            _mask.material.SetInt("_DstBlend", (int)BlendMode.Zero);
            _image = CreateLayer("Spout color");
            _spoutReceiver = gameObject.AddComponent<SpoutReceiver>();
            _spoutReceiver.SetResources(_spoutResources);
            // Klak owns this buffer and resizes it when the sender changes resolution.
            _spoutReceiver.sourceName = spoutName;
            Plugin.Log.Notice($"Spout: waiting for {spoutName} on {parentBhaviour._cam.name}");
        }

        private RawImage CreateLayer(string name)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
            var rect = image.rectTransform;
            rect.SetParent(_canvas.transform, false);
            rect.anchorMin = new Vector2(0.5f, 0);
            rect.anchorMax = new Vector2(0.5f, 1);
            rect.sizeDelta = Vector2.zero;
            rect.anchoredPosition = Vector2.zero;
            image.raycastTarget = false;
            image.material = new Material(Plugin.cameraController.Shaders["BeatSaber/Unlit/Transparent"]);
            image.gameObject.AddComponent<AspectRatioFitter>().aspectMode = AspectRatioFitter.AspectMode.HeightControlsWidth;
            return image;
        }

        private void LateUpdate()
        {
            if (!_canvas || !_spoutReceiver || !_parentBhaviour) return;
            var camera = _parentBhaviour._cam;
            var source = _spoutReceiver.receivedTexture;
            _canvas.enabled = camera && source && source.IsCreated();
            if (!_canvas.enabled) return;

            if (_lastSource != source)
            {
                _lastSource = source;
                _mask.texture = _image.texture = source;
                float aspect = (float)source.width / source.height;
                _mask.GetComponent<AspectRatioFitter>().aspectRatio = aspect;
                _image.GetComponent<AspectRatioFitter>().aspectRatio = aspect;
                Plugin.Log.Notice($"Spout: {_spoutReceiver.sourceName} {source.width}x{source.height} -> {camera.name}");
            }

            // ScreenSpaceCamera aligns the plane with the camera and fits its height to the frustum.
            var hmd = Camera.main;
            float distance = hmd ? Vector3.Distance(camera.transform.position, hmd.transform.position) : 1f;
            _canvas.planeDistance = Mathf.Clamp(distance, camera.nearClipPlane + 0.001f, camera.farClipPlane - 0.001f);
            float threshold = PluginConfig.Instance.SpoutCameraAlpha;
            _mask.material.SetFloat("_Threshold", threshold);
            _image.material.SetFloat("_Threshold", threshold);
        }

        private Vector3 _lastPosition;
        private Quaternion _lastRotation = Quaternion.identity;
        private float _lastFov;

        private void WriteCameraData(SpoutCameraData cameraData)
        {
            byte[] payload = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(cameraData));
            if (payload.Length + sizeof(int) > MemoryMappedCapacity)
            {
                Plugin.Log.Error($"Memory mapped payload too large: {payload.Length}");
                return;
            }

            try
            {
                // Allow a short wait for the final OnDisable notification.
                if (!_cameraMutex.WaitOne(_spoutCameraEnabled ? 0 : 100))
                {
                    if (!_spoutCameraEnabled)
                        Plugin.Log.Error("Timed out disabling Spout camera " + _memoryMappedFileName);
                    return;
                }
            }
            catch (AbandonedMutexException)
            {
                // Ownership transferred to us. Replace any incomplete frame.
            }

            try
            {
                _memoryMappedViewAccessor.Write(0, 0);
                _memoryMappedViewAccessor.WriteArray(sizeof(int), payload, 0, payload.Length);
                _memoryMappedViewAccessor.Write(0, payload.Length);
            }
            finally
            {
                _cameraMutex.ReleaseMutex();
            }
        }

        internal void WriteMemoryMappedData(Vector3 pos, Quaternion rot, float fov)
        {
            _lastPosition = pos;
            _lastRotation = rot;
            _lastFov = fov;
            if (_parentBhaviour == null)
                return;

            try
            {
                if (_cameraMutex == null)
                    _cameraMutex = new Mutex(false, "VMCSpout.Mutex." + _memoryMappedFileName);
                if (_memoryMappedViewAccessor == null)
                {
                    _memoryMappedFile = MemoryMappedFile.CreateOrOpen(_memoryMappedFileName, MemoryMappedCapacity, MemoryMappedFileAccess.ReadWrite);
                    _memoryMappedViewAccessor = _memoryMappedFile.CreateViewAccessor(0, MemoryMappedCapacity, MemoryMappedFileAccess.ReadWrite);
                }

                SpoutCameraData cameraData = new SpoutCameraData(_spoutCameraEnabled, _memoryMappedFileName, pos, rot, fov);
                WriteCameraData(cameraData);
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"WriteMemoryMappedData failed: {ex}");
            }
        }
    }

    public struct SpoutCameraData
    {
        public string DataVersion;
        public bool CameraEnabled;
        public string Name;
        public float Fov;
        public float[] Position;
        public float[] Rotation;
        public SpoutCameraData(bool cameraEnabled,string name, Vector3 pos, Quaternion rot, float fov)
        {
            this.DataVersion = "1.0";
            this.CameraEnabled = cameraEnabled;
            this.Name = name;
            this.Position = new float[] { pos.x, pos.y, pos.z };
            this.Rotation = new float[] { rot.x, rot.y, rot.z, rot.w };
            this.Fov = fov;
        }
    }
}
