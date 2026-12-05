using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
///     Entry points for the repro, run with -executeMethod:
///     <list type="bullet">
///         <item>Play: runs the repro in the Editor's Play Mode (no -batchmode; it needs a graphics device).</item>
///         <item>Build: builds the Windows player to Build/Repro.exe.</item>
///         <item>
///             SetupAndBuild: recreates what Assets/Settings and Assets/Repro.unity already hold, then builds: a URP
///             asset with a deferred renderer whose intermediate texture is always on (so the frame ends in URP's final
///             blit) and the GraphDump diagnostic, Direct3D 11 only, linear colour, a windowed 1280x720 player, and a
///             camera looking at a red quad (top) and a blue quad (bottom).
///         </item>
///         <item>AddDumpFeature: adds the GraphDump diagnostic to the renderer (SetupAndBuild already does).</item>
///     </list>
/// </summary>
public static class ReproSetup
{
    public static void SetupAndBuild()
    {
        Directory.CreateDirectory("Assets/Settings");

        var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
        renderer.renderingMode = RenderingMode.Deferred;
        renderer.intermediateTextureMode = IntermediateTextureMode.Always;
        AssetDatabase.CreateAsset(renderer, "Assets/Settings/ReproRenderer.asset");
        var pipeline = UniversalRenderPipelineAsset.Create(renderer);
        AssetDatabase.CreateAsset(pipeline, "Assets/Settings/ReproURP.asset");
        GraphicsSettings.defaultRenderPipeline = pipeline;
        for (var i = 0; i < QualitySettings.names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = pipeline;
        }

        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;
        PlayerSettings.resizableWindow = false;
        PlayerSettings.runInBackground = true;

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var cameraObject = new GameObject("Camera");
        var camera = cameraObject.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.gray;
        cameraObject.AddComponent<UniversalAdditionalCameraData>();
        cameraObject.AddComponent<ReproRunner>().Cam = camera;

        Quad("Red (top)", new Vector3(0, 1.2f, 5), new Color(1, 0, 0), "Assets/Settings/Red.mat");
        Quad("Blue (bottom)", new Vector3(0, -1.2f, 5), new Color(0, 0, 1), "Assets/Settings/Blue.mat");

        EditorSceneManager.SaveScene(scene, "Assets/Repro.unity");
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/Repro.unity", true) };
        AssetDatabase.SaveAssets();
        AddDumpFeature();
        Build();
    }

    /// <summary>Adds the GraphDump diagnostic feature to the renderer. Run: -executeMethod ReproSetup.AddDumpFeature</summary>
    public static void AddDumpFeature()
    {
        var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/ReproRenderer.asset");
        var feature = ScriptableObject.CreateInstance<GraphDumpFeature>();
        feature.name = "GraphDump";
        AssetDatabase.AddObjectToAsset(feature, renderer);
        renderer.rendererFeatures.Add(feature);
        renderer.SetDirty();
        EditorUtility.SetDirty(renderer);
        AssetDatabase.SaveAssets();
        Debug.Log($"[ReproSetup] renderer features: {renderer.rendererFeatures.Count}");
    }

    /// <summary>
    ///     Opens the scene and enters Play Mode, where the screen is the Game view's render texture; the runner exits
    ///     the Editor when done. Run without -batchmode (it needs a graphics device): -executeMethod ReproSetup.Play
    /// </summary>
    public static void Play()
    {
        SessionState.SetBool(ReproRunner.ExitWhenDoneKey, true);
        EditorSceneManager.OpenScene("Assets/Repro.unity");
        EditorApplication.isPlaying = true;
    }

    /// <summary>Builds the player from the scene SetupAndBuild made. Run: -executeMethod ReproSetup.Build</summary>
    public static void Build()
    {
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Repro.unity" }, "Build/Repro.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        Debug.Log($"[ReproSetup] build {report.summary.result}, {report.summary.totalErrors} errors");
    }

    private static void Quad(string name, Vector3 position, Color color, string materialPath)
    {
        var material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        material.SetColor("_BaseColor", color);
        AssetDatabase.CreateAsset(material, materialPath);
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = name;
        quad.transform.position = position;
        quad.transform.localScale = new Vector3(8f, 2f, 1f);
        quad.GetComponent<MeshRenderer>().sharedMaterial = material;
    }
}
