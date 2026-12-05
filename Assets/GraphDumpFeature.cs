using UnityEngine.Rendering.Universal;

/// <summary>Adds <see cref="GraphDump" /> to every camera's frames (a diagnostic; see GraphDump).</summary>
public class GraphDumpFeature : ScriptableRendererFeature
{
    private GraphDump _pass;

    public override void Create() => _pass = new GraphDump();

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData) =>
        renderer.EnqueuePass(_pass);
}
