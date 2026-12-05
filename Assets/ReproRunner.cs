using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
///     Repro: on Direct3D 11, a URP camera that renders to the screen and is then pointed at a render texture renders
///     into that texture vertically mirrored (rows in reverse order), when
///     <list type="bullet">
///         <item>the camera renders an 8-bit frame (HDR off),</item>
///         <item>another base camera renders after it, so URP adds no UI overlay passes to its frames, and</item>
///         <item>the texture has the screen's size and colour format.</item>
///     </list>
///     The frames into the texture then reuse the render graph's cached compile of the camera's screen frames, whose
///     final target has a top-left UV origin, so the final blit flips the rows. The compilation cache key leaves out an
///     imported texture's UV origin.
///     <para>
///         The scene has a red quad at the top of the view and a blue quad at the bottom. Each trial lets the camera
///         render to the screen for 30 frames, renders two frames into a texture, reads it back and logs which colour
///         is at the top. Controls: other formats, twice the screen's size, half float, and every format again with
///         compilation caching off. Results are the lines starting "[Repro]" in the log. When done, the player quits,
///         Play Mode stops, and an Editor started by ReproSetup.Play exits.
///     </para>
/// </summary>
public class ReproRunner : MonoBehaviour
{
    /// <summary>Editor session flag ReproSetup.Play sets: exit the Editor when the run ends.</summary>
    public const string ExitWhenDoneKey = "ReproRunner.ExitWhenDone";

    public Camera Cam;

    // The compiled graph Cam last executed while rendering to the screen (see CompiledGraph).
    private int _screenGraph;

    // Trial labels whose pass lists GraphDump has logged already: once per kind of trial is enough.
    private readonly HashSet<string> _dumped = new();

    private void OnEnable() => RenderPipelineManager.endCameraRendering += RecordScreenGraph;
    private void OnDisable() => RenderPipelineManager.endCameraRendering -= RecordScreenGraph;

    private IEnumerator Start()
    {
        // An 8-bit frame. With HDR, URP describes the screen with an HDR format, which no 8-bit texture matches.
        Cam.allowHDR = false;

        // A second base camera rendering after Cam, drawing nothing. URP records its UI overlay passes only for the last
        // base camera (UniversalRendererRenderGraph: rendersOverlayUI && isLastBaseCamera). With this one last, Cam's
        // screen frames have the same passes as its frames into a texture, as in a game with several screen cameras.
        var last = new GameObject("Last base camera").AddComponent<Camera>();
        last.depth = Cam.depth + 10;
        last.clearFlags = CameraClearFlags.Nothing;
        last.cullingMask = 0;

        var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        Debug.Log($"[Repro] Unity {Application.unityVersion}, {SystemInfo.graphicsDeviceType} " +
                  $"({SystemInfo.graphicsDeviceName}), uvStartsAtTop {SystemInfo.graphicsUVStartsAtTop}, " +
                  $"screen {Screen.width}x{Screen.height}, default LDR format " +
                  $"{SystemInfo.GetGraphicsFormat(DefaultFormat.LDR)}, URP MSAA {pipeline?.msaaSampleCount}");

        // Screen-sized textures in each 8-bit format: the one matching the screen's format is the one that flips.
        GraphicsFormat[] formats =
        {
            GraphicsFormat.R8G8B8A8_SRGB, GraphicsFormat.B8G8R8A8_SRGB,
            GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.B8G8R8A8_UNorm
        };
        for (var i = 0; i < 3; i++)
            yield return Trial("screen-sized, GetTemporary(w, h, 24, ARGB32)", 1, GraphicsFormat.None);
        foreach (var format in formats)
            for (var i = 0; i < 2; i++)
                yield return Trial($"screen-sized {format}", 1, format);
        yield return Trial("2x screen size R8G8B8A8_SRGB (control)", 2, GraphicsFormat.R8G8B8A8_SRGB);
        yield return Trial("screen-sized R16G16B16A16_SFloat (control)", 1, GraphicsFormat.R16G16B16A16_SFloat);

        SetCaching(false);
        Debug.Log($"[Repro] compilation caching switched to {Caching()}");
        foreach (var format in formats)
            yield return Trial($"screen-sized {format}, caching off (control)", 1, format);

        Debug.Log("[Repro] done");
#if UNITY_EDITOR
        // Started from the command line (ReproSetup.Play): exit, so the log is complete. Started by pressing Play: stop.
        if (UnityEditor.SessionState.GetBool(ExitWhenDoneKey, false))
            UnityEditor.EditorApplication.Exit(0);
        else
            UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    /// <summary>
    ///     Renders to the screen for 30 frames, then two frames into a texture, and logs whether the picture came out
    ///     upright or mirrored, with the compiled graph each texture frame used next to the screen frames'.
    /// </summary>
    /// <param name="label">What the trial is, for the log.</param>
    /// <param name="scale">The texture's size, as a multiple of the screen's.</param>
    /// <param name="format">
    ///     The texture's colour format, with a D24S8 depth buffer; GraphicsFormat.None for
    ///     GetTemporary(width, height, 24, RenderTextureFormat.ARGB32), the common way to ask for an 8-bit target.
    /// </param>
    private IEnumerator Trial(string label, int scale, GraphicsFormat format)
    {
        var dump = _dumped.Add(label);
        for (var i = 0; i < 30; i++)
        {
            GraphDump.Armed = dump && i == 29 ? "screen frame" : null;
            yield return null;
        }

        var width = Screen.width * scale;
        var height = Screen.height * scale;
        var target = format == GraphicsFormat.None
            ? RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32)
            : RenderTexture.GetTemporary(new RenderTextureDescriptor(width, height, format,
                GraphicsFormat.D24_UNorm_S8_UInt));
        var renders = 0;

        void OnEndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera != Cam || camera.targetTexture != target)
                return;
            renders++;
            Debug.Log($"[Repro]   texture frame {renders}: compiled graph {CompiledGraph()} " +
                      $"(screen frames: {_screenGraph})");
        }

        GraphDump.Armed = dump ? "texture frame" : null;
        RenderPipelineManager.endCameraRendering += OnEndCamera;
        Cam.targetTexture = target;
        while (renders < 2)
            yield return null;
        RenderPipelineManager.endCameraRendering -= OnEndCamera;
        GraphDump.Armed = null;
        Cam.targetTexture = null;

        var readback = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(target, readback);
        var picture = new Texture2D(width, height, TextureFormat.RGB24, false);
        var previous = RenderTexture.active;
        RenderTexture.active = readback;
        picture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        picture.Apply();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(readback);
        RenderTexture.ReleaseTemporary(target);

        // Texture2D row 0 is the bottom of the picture.
        var top = picture.GetPixel(width / 2, height * 85 / 100);
        var bottom = picture.GetPixel(width / 2, height * 15 / 100);
        Destroy(picture);
        var upright = top.r > top.b && bottom.b > bottom.r;
        var mirrored = top.b > top.r && bottom.r > bottom.b;
        Debug.Log($"[Repro] {label} (colour {target.graphicsFormat}, depth {target.depthStencilFormat}, " +
                  $"MSAA {target.antiAliasing}): top {Name(top)}, bottom {Name(bottom)} -> " +
                  (upright ? "UPRIGHT" : mirrored ? "MIRRORED" : "UNCLEAR"));
    }

    private void RecordScreenGraph(ScriptableRenderContext context, Camera camera)
    {
        if (camera == Cam && camera.targetTexture == null)
            _screenGraph = CompiledGraph();
    }

    /// <summary>
    ///     Identity of the compiled graph the render graph just executed (its NativePassCompiler's context data, read by
    ///     reflection). Two frames with the same value: the second reused the first's compile from the cache.
    /// </summary>
    private static int CompiledGraph()
    {
        var graph = RenderGraphOfUrp(out var any);
        var compiler = graph?.GetType().GetField("nativeCompiler", any)?.GetValue(graph);
        var context = compiler?.GetType().GetField("contextData", any)?.GetValue(compiler);
        return context != null ? RuntimeHelpers.GetHashCode(context) : 0;
    }

    private static string Name(Color c) => c.r > c.b ? "red" : c.b > c.r ? "blue" : $"({c.r:F2},{c.g:F2},{c.b:F2})";

    private static object RenderGraphOfUrp(out BindingFlags any)
    {
        any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
        return typeof(UniversalRenderPipeline).GetField("s_RenderGraph", any)?.GetValue(null);
    }

    private static object Caching()
    {
        var graph = RenderGraphOfUrp(out var any);
        var field = graph?.GetType().GetField("m_EnableCompilationCaching", any);
        return field != null ? field.GetValue(graph) : "unknown";
    }

    private static void SetCaching(bool on)
    {
        var graph = RenderGraphOfUrp(out var any);
        graph?.GetType().GetField("m_EnableCompilationCaching", any)?.SetValue(graph, on);
    }
}
