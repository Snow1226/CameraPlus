using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Run with Unity -batchmode -projectPath URPProject -executeMethod CameraPlusShaderBuild.VerifyAndBuild -quit.
public static class CameraPlusShaderBuild
{
    [MenuItem("CameraPlus/Verify and build shader bundle")]
    public static void VerifyAndBuild()
    {
        var paths = AssetDatabase.FindAssets("t:Shader", new[] { "Assets/Shaders" })
            .Select(AssetDatabase.GUIDToAssetPath).Where(p => !p.Contains("/wip/")).OrderBy(p => p).ToArray();
        foreach (var path in paths)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (!shader || ShaderUtil.ShaderHasError(shader))
                throw new InvalidOperationException("Shader errors: " + path + "\n" +
                    string.Join("\n", ShaderUtil.GetShaderMessages(shader).Select(m => m.message)));
        }
        VerifyPlane();
        VerifyComposition();
        VerifySpoutShaders();
        var output = Path.GetFullPath("Temp/CameraPlusShaderBundle");
        Directory.CreateDirectory(output);
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] {
            new AssetBundleBuild { assetBundleName = "customshader", assetNames = paths }
        }, BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        if (!manifest) throw new InvalidOperationException("CameraPlus shader bundle build failed.");
        var bundle = AssetBundle.LoadFromFile(Path.Combine(output, "customshader"));
        try
        {
            var shaders = bundle.LoadAllAssets<Shader>();
            var names = shaders.Select(s => s.name).ToArray();
            foreach (var required in new[] { "Hidden/CameraPlus/DesktopComposite", "BeatSaber/BlitCopyWithDepth",
                "BeatSaber/Unlit/Transparent", "Hidden/Klak/Spout/Blit",
                "CameraPlus/HmdSpoutSbs", "Hidden/CameraPlus/SpoutComposite", "Effect/DepthOfFieldGauss", "Effect/Glitch", "Effect/Outline", "Effect/DotEffect", "Effect/Wipe" })
                if (!names.Contains(required)) throw new InvalidOperationException("Missing shader: " + required);
            if (names.Distinct().Count() != names.Length) throw new InvalidOperationException("Duplicate shader names.");
        }
        finally { bundle.Unload(true); }
        var destination = Path.GetFullPath("../CameraPlus/Resources/Shader/customshader");
        File.Copy(Path.Combine(output, "customshader"), destination, true);
        Debug.Log("CAMERAPLUS_URP_VERIFY_OK: shader compilation, viewport/layer/wipe/alpha tests, bundle validation; " + paths.Length + " shaders.");
    }

    private static void VerifyPlane()
    {
        var root = new GameObject("Spout plane test");
        var camera = root.AddComponent<Camera>();
        camera.enabled = false;
        var output = new RenderTexture(590, 1080, 24);
        camera.targetTexture = output;
        var canvas = new GameObject("Screen", typeof(Canvas)).GetComponent<Canvas>();
        try
        {
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var image = new GameObject("Spout", typeof(UnityEngine.UI.RawImage)).GetComponent<UnityEngine.UI.RawImage>();
            image.rectTransform.SetParent(canvas.transform, false);
            image.rectTransform.anchorMin = Vector2.zero;
            image.rectTransform.anchorMax = Vector2.one;
            image.rectTransform.sizeDelta = Vector2.zero;
            image.texture = Solid(Color.green);
            image.material = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/Unlit-Alpha.shader"));
            camera.transform.SetPositionAndRotation(new Vector3(2, 1, -3), Quaternion.Euler(15, 42, 7));
            foreach (float d in new[] { 0.5f, 2f, 6f })
            {
                camera.fieldOfView = 45 + d * 5;
                canvas.planeDistance = d;
                Canvas.ForceUpdateCanvases();
                camera.Render();
                var corners = new Vector3[4];
                ((RectTransform)canvas.transform).GetWorldCorners(corners);
                var center = (corners[0] + corners[2]) * 0.5f;
                float height = 2 * d * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * 0.5f);
                if (Vector3.Distance(center, camera.transform.position + camera.transform.forward * d) > 0.001f ||
                    Vector3.Dot(canvas.transform.forward, camera.transform.forward) < 0.999f ||
                    Mathf.Abs(Vector3.Distance(corners[0], corners[1]) - height) > 0.001f)
                    throw new InvalidOperationException("Spout canvas geometry at " + d + ": " + center + " height " + Vector3.Distance(corners[0], corners[1]));
            }
            var previous = RenderTexture.active;
            RenderTexture.active = output;
            var pixel = new Texture2D(1, 1);
            pixel.ReadPixels(new Rect(295, 540, 1, 1), 0, 0); pixel.Apply();
            RenderTexture.active = previous;
            var sample = pixel.GetPixel(0, 0);
            // A near opaque surface must occlude only the part above the floor.
            var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var opaque = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            try
            {
                camera.transform.SetPositionAndRotation(new Vector3(0, 0, -3), Quaternion.identity);
                camera.fieldOfView = 60;
                canvas.planeDistance = 3;
                blocker.transform.position = new Vector3(0, 0, -2);
                blocker.transform.localScale = new Vector3(4, 4, 0.1f);
                opaque.SetColor("_BaseColor", Color.red);
                blocker.GetComponent<Renderer>().sharedMaterial = opaque;
                Canvas.ForceUpdateCanvases();
                camera.Render();
                RenderTexture.active = output;
                Color SampleAt(int y)
                {
                    pixel.ReadPixels(new Rect(295, y, 1, 1), 0, 0); pixel.Apply();
                    return pixel.GetPixel(0, 0);
                }
                Check(SampleAt(270), Color.green, "Spout below floor");
                Check(SampleAt(540), Color.green, "Spout floor tolerance");
                Check(SampleAt(810), Color.red, "Spout normal depth above floor");
                // At this pixel the panel is below Y=0, but the near block is above it.
                camera.transform.position = new Vector3(0, 1, -3);
                blocker.transform.position = new Vector3(0, 0.6f, -2);
                blocker.transform.localScale = new Vector3(2, 0.5f, 0.1f);
                camera.Render();
                RenderTexture.active = output;
                Check(SampleAt(160), Color.red, "above-floor object in front of submerged panel");
                blocker.transform.position = new Vector3(0, -0.05f, -1);
                blocker.transform.localScale = new Vector3(8, 0.1f, 8);
                camera.Render();
                RenderTexture.active = output;
                Check(SampleAt(160), Color.green, "submerged panel over horizontal floor");
                Debug.Log("CAMERAPLUS_FLOOR_OK");
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(blocker);
                UnityEngine.Object.DestroyImmediate(opaque);
            }
            UnityEngine.Object.DestroyImmediate(pixel);
            UnityEngine.Object.DestroyImmediate(image.texture);
            UnityEngine.Object.DestroyImmediate(image.material);
            if (sample.g < 0.5f || sample.r > 0.25f || sample.b > 0.25f)
                throw new InvalidOperationException("Spout canvas color: " + sample);
            Debug.Log("CAMERAPLUS_PLANE_OK");
        }
        finally
        {
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(output);
            UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    public static void VerifySpoutShaders()
    {
        var blit = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/Blit.shader"));
        var composite = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/SpoutComposite.shader"));
        var source = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
        var lower = new Color(0.5f, 0.25f, 0.75f, 0.25f);
        var upper = new Color(0.25f, 0.75f, 0.5f, 0.75f);
        source.SetPixels(new[] { lower, lower, upper, upper }); source.Apply();
        var target = new RenderTexture(64, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var readback = new Texture2D(64, 32, TextureFormat.RGBA32, false, true);
        var background = Solid(Color.red);
        var overlay = Solid(new Color(0, 1, 0, 0.5f));
        var previous = RenderTexture.active;
        try
        {
            target.Create();
            if (blit.passCount != 5) throw new InvalidOperationException("Klak Spout requires exactly 5 Blit passes.");
            for (var pass = 0; pass < 5; pass++)
            {
                Graphics.Blit(source, target, blit, pass); Read(target, readback);
                var expected = pass == 2 || pass == 3 ? lower : upper;
                if (pass == 4 && QualitySettings.activeColorSpace == ColorSpace.Linear)
                    expected = new Color(Mathf.GammaToLinearSpace(expected.r), Mathf.GammaToLinearSpace(expected.g), Mathf.GammaToLinearSpace(expected.b), expected.a);
                if (pass == 1 || pass == 3) expected.a = 1;
                var actual = readback.GetPixel(8, 8);
                Check(actual, expected, "Spout Blit pass " + pass);
                if (Mathf.Abs(actual.a - expected.a) > 0.01f)
                    throw new InvalidOperationException("Spout Blit alpha pass " + pass + ": " + actual);
            }
            composite.SetTexture("_OverlayTex", overlay);
            composite.SetFloat("_Threshold", 0.99f);
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(32,16), new Color(0.5f,0.5f,0), "Spout below threshold still blends RGB");
            if (readback.GetPixel(32,16).a < 0.99f) throw new InvalidOperationException("Below threshold must preserve camera alpha");
            composite.SetFloat("_Threshold", 0.4f);
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(32,16), new Color(0.5f,0.5f,0), "Spout partial alpha");
            if (readback.GetPixel(32,16).a > 0.01f) throw new InvalidOperationException("Above threshold must clear camera alpha");
            composite.SetFloat("_Threshold", 0);
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(32,16), new Color(0.5f,0.5f,0), "Spout zero threshold retains partial alpha");
            composite.SetFloat("_Threshold", 1);
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(32,16), Color.green, "Spout opaque mode");
            overlay.SetPixel(0,0,Color.clear); overlay.Apply();
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(32,16), Color.red, "Spout transparent background");
            overlay.SetPixel(0,0,Color.black); overlay.Apply();
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(32,16), Color.black, "Spout opaque black pixels");
            overlay.SetPixel(0,0,Color.green); overlay.Apply();
            composite.SetVector("_OverlayScale", new Vector4(2,1,0,0));
            Graphics.Blit(background, target, composite); Read(target, readback);
            Check(readback.GetPixel(8,16), Color.red, "Spout aspect fit outside image");
            Check(readback.GetPixel(32,16), Color.green, "Spout aspect fit center");
            // A landscape sender on a portrait camera is cropped equally on the left and right.
            var stripes = new Texture2D(4, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            try
            {
                stripes.SetPixels(new[] { Color.red, Color.green, Color.blue, Color.red }); stripes.Apply();
                composite.SetTexture("_OverlayTex", stripes);
                composite.SetVector("_OverlayScale", new Vector4((590f / 1080) / (1920f / 1080), 1, 0, 0));
                Graphics.Blit(background, target, composite); Read(target, readback);
                Check(readback.GetPixel(1,16), Color.green, "portrait camera left crop");
                Check(readback.GetPixel(62,16), Color.blue, "portrait camera right crop");
            }
            finally { UnityEngine.Object.DestroyImmediate(stripes); }
            Debug.Log("CAMERAPLUS_SPOUT_VERIFY_OK: 5 Blit passes, vertical orientation, alpha, sRGB conversion and camera composition.");
        }
        finally
        {
            RenderTexture.active = previous; target.Release();
            foreach (var obj in new UnityEngine.Object[] { blit, composite, source, target, readback, background, overlay })
                UnityEngine.Object.DestroyImmediate(obj);
        }
    }
    private static void VerifyComposition()
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/DesktopComposite.shader");
        var material = new Material(shader);
        var target = new RenderTexture(64, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var red = Solid(Color.red);
        var blue = Solid(Color.blue);
        var alpha = Solid(new Color(0, 1, 0, 0.5f));
        var readback = new Texture2D(64, 32, TextureFormat.RGBA32, false, true);
        var gradient = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
        gradient.SetPixels(new[] { Color.red, Color.green, Color.blue, Color.yellow }); gradient.Apply();
        var source = new RenderTexture(64, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var reference = new Texture2D(64, 32, TextureFormat.RGBA32, false, true);
        var previous = RenderTexture.active;
        var cmd = new CommandBuffer();
        try
        {
            target.Create();
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(false, true, Color.black);
            Draw(cmd, material, red, new Rect(0, 0, 64, 32));
            Draw(cmd, material, blue, new Rect(32, 0, 32, 32));
            Graphics.ExecuteCommandBuffer(cmd);
            Read(target, readback);
            Check(readback.GetPixel(8, 16), Color.red, "left viewport");
            Check(readback.GetPixel(48, 16), Color.blue, "right viewport and layer order");
            blue.SetPixel(0, 0, new Color(0, 0, 1, 0)); blue.Apply();
            cmd.Clear(); cmd.SetRenderTarget(target); cmd.ClearRenderTarget(false, true, Color.black);
            Draw(cmd, material, blue, new Rect(0, 0, 64, 32));
            Graphics.ExecuteCommandBuffer(cmd); Read(target, readback);
            Check(readback.GetPixel(32, 16), Color.blue, "zero-alpha camera RGB");
            if (readback.GetPixel(32, 16).a < 0.99f) throw new InvalidOperationException("Desktop alpha must be opaque");
            blue.SetPixel(0, 0, Color.blue); blue.Apply();
            source.Create(); Graphics.Blit(gradient, source); Read(source, reference);
            cmd.Clear(); cmd.SetRenderTarget(target); cmd.ClearRenderTarget(false, true, Color.black);
            Draw(cmd, material, source, new Rect(0, 0, 64, 32));
            Graphics.ExecuteCommandBuffer(cmd); Read(target, readback);
            foreach (var point in new[] { new Vector2Int(8, 8), new Vector2Int(48, 8), new Vector2Int(8, 24), new Vector2Int(48, 24) })
                Check(readback.GetPixel(point.x, point.y), reference.GetPixel(point.x, point.y), "render texture orientation " + point);
            cmd.Clear(); cmd.SetRenderTarget(target); cmd.ClearRenderTarget(false, true, Color.black);
            Draw(cmd, material, source, new Rect(0, 0, 64, 32), desktopOrientation: true);
            Graphics.ExecuteCommandBuffer(cmd); Read(target, readback);
            foreach (var point in new[] { new Vector2Int(8, 8), new Vector2Int(48, 8), new Vector2Int(8, 24), new Vector2Int(48, 24) })
            {
                var y = SystemInfo.graphicsUVStartsAtTop ? 31 - point.y : point.y;
                Check(readback.GetPixel(point.x, point.y), reference.GetPixel(point.x, y), "desktop UV branch rendered offscreen " + point);
            }
            for (var wipe = 0; wipe < 5; wipe++)
            {
                cmd.Clear(); cmd.SetRenderTarget(target); cmd.ClearRenderTarget(false, true, Color.red);
                Draw(cmd, material, blue, new Rect(0, 0, 64, 32), 1, wipe);
                Graphics.ExecuteCommandBuffer(cmd); Read(target, readback);
                Check(readback.GetPixel(32, 16), Color.red, "fully closed wipe " + wipe);
            }
            cmd.Clear(); cmd.SetRenderTarget(target); cmd.ClearRenderTarget(false, true, Color.red);
            Draw(cmd, material, alpha, new Rect(0, 0, 64, 32), overlay: true);
            Graphics.ExecuteCommandBuffer(cmd); Read(target, readback);
            var pixel = readback.GetPixel(32, 16);
            if (Mathf.Abs(pixel.r - 0.5f) > 0.03f || Mathf.Abs(pixel.g - 0.5f) > 0.03f)
                throw new InvalidOperationException("Spout alpha composition: " + pixel);
        }
        finally
        {
            RenderTexture.active = previous;
            cmd.Release(); target.Release();
            UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(material);
            UnityEngine.Object.DestroyImmediate(red); UnityEngine.Object.DestroyImmediate(blue);
            UnityEngine.Object.DestroyImmediate(alpha); UnityEngine.Object.DestroyImmediate(readback);
            source.Release(); UnityEngine.Object.DestroyImmediate(source);
            UnityEngine.Object.DestroyImmediate(gradient); UnityEngine.Object.DestroyImmediate(reference);
        }
    }
    private static Texture2D Solid(Color color)
    {
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
        texture.SetPixel(0, 0, color); texture.Apply(); return texture;
    }
    private static void Draw(CommandBuffer cmd, Material material, Texture texture, Rect viewport,
        float progress = 0, int wipe = 0, bool overlay = false, bool desktopOrientation = false)
    {
        var properties = new MaterialPropertyBlock();
        properties.SetTexture("_MainTex", texture);
        // This test renders to an offscreen RT; desktop rendering deliberately omits this correction.
        properties.SetFloat("_FlipY", !desktopOrientation && SystemInfo.graphicsUVStartsAtTop ? 1 : 0);
        properties.SetFloat("_Progress", progress); properties.SetFloat("_Wipe", wipe);
        properties.SetFloat("_Aspect", viewport.width / viewport.height);
        properties.SetFloat("_Threshold", 0);
        cmd.SetViewport(viewport);
        cmd.DrawProcedural(Matrix4x4.identity, material, overlay ? 1 : 0, MeshTopology.Triangles, 3, 1, properties);
    }
    private static void Read(RenderTexture target, Texture2D texture)
    {
        RenderTexture.active = target; texture.ReadPixels(new Rect(0, 0, 64, 32), 0, 0); texture.Apply();
    }
    private static void Check(Color actual, Color expected, string name)
    {
        if (Mathf.Abs(actual.r - expected.r) + Mathf.Abs(actual.g - expected.g) + Mathf.Abs(actual.b - expected.b) > 0.05f)
            throw new InvalidOperationException(name + ": " + actual + " expected " + expected);
    }
}
