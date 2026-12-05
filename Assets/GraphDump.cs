using System.Collections;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

/// <summary>
///     Diagnostic: a pass added to every frame of every camera (by <see cref="GraphDumpFeature" />), so screen frames and
///     texture frames alike, that logs the names of every pass in the render graph executing, on frames where
///     <see cref="Armed" /> is set. It shows a screen frame's graph and a texture frame's have the same passes.
/// </summary>
public class GraphDump : ScriptableRenderPass
{
    /// <summary>The label to log the next frame's pass list under; null logs nothing.</summary>
    public static string Armed;

    private class Data
    {
        public string Label;
    }

    public GraphDump() => renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        using var builder = renderGraph.AddUnsafePass<Data>("Graph Dump", out var data);
        data.Label = Armed;
        // A pass that uses no resource is culled whatever AllowPassCulling says.
        var resources = frameData.Get<UniversalResourceData>();
        if (resources.activeColorTexture.IsValid())
            builder.UseTexture(resources.activeColorTexture);
        builder.AllowPassCulling(false);
        builder.SetRenderFunc(static (Data d, UnsafeGraphContext _) =>
        {
            if (d.Label != null)
                Debug.Log($"[Repro]   {d.Label} passes: {PassNames()}");
        });
    }

    // The names of the passes in URP's render graph, read by reflection while it executes.
    private static string PassNames()
    {
        const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static |
                                 BindingFlags.Instance;
        var graph = typeof(UniversalRenderPipeline).GetField("s_RenderGraph", any)?.GetValue(null);
        if (graph?.GetType().GetField("m_RenderPasses", any)?.GetValue(graph) is not IList passes)
            return "unknown";
        var names = new StringBuilder($"{passes.Count}: ");
        foreach (var pass in passes)
            names.Append(pass.GetType().GetProperty("name", any)?.GetValue(pass)).Append(" | ");
        return names.ToString();
    }
}
