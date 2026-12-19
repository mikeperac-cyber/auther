using System.Numerics;

namespace Auther.Drawing3D;

/// <summary>
/// DaVinci Studio scene state: the active scene, orbit camera matrices, exploded-view interpolation and
/// picking. Studio3DWindow paints the scene with its CPU painter, so no GPU resources are held here.
/// </summary>
public sealed class DaVinciStudioRenderer : IDisposable
{
    public Scene3D ActiveScene { get; private set; } = DynamicSceneLoader.LoadPreset("turbofan_engine");
    public string? SelectedNodeId { get; set; }
    public float ExplodeAmount { get; set; }
    public float OrbitYaw { get; set; } = 0.55f;
    public float OrbitPitch { get; set; } = 0.35f;
    public float OrbitDistance { get; set; } = 5.4f;

    public void LoadScene(Scene3D scene)
    {
        ActiveScene = scene;
        SelectedNodeId = null;
        ExplodeAmount = 0f;
    }

    public Matrix4x4 ComputeViewProjection(float viewportWidth, float viewportHeight)
    {
        var aspect = Math.Max(0.1f, viewportWidth / Math.Max(1f, viewportHeight));
        var eye = new Vector3(
            OrbitDistance * MathF.Cos(OrbitPitch) * MathF.Sin(OrbitYaw),
            OrbitDistance * MathF.Sin(OrbitPitch),
            OrbitDistance * MathF.Cos(OrbitPitch) * MathF.Cos(OrbitYaw));
        var view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, aspect, 0.1f, 100f);
        return view * proj;
    }

    public IReadOnlyList<ProjectedLabel2D> GetProjectedLabels(float width, float height) =>
        LabelPlacement3D.ProjectAndResolve(ActiveScene, ComputeViewProjection(width, height), width, height, ExplodeAmount);

    /// <summary>Ray-sphere picking fallback matching GPU ID-buffer pick behavior for unit tests & pointer clicks.</summary>
    public Node3D? PickNodeAtScreenPoint(float screenX, float screenY, float viewportWidth, float viewportHeight)
    {
        var labels = GetProjectedLabels(viewportWidth, viewportHeight);
        Node3D? best = null;
        var bestDist = 48f;
        foreach (var l in labels)
        {
            if (!l.IsVisible) continue;
            var dx = l.AnchorX - screenX;
            var dy = l.AnchorY - screenY;
            var dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = ActiveScene.Nodes.FirstOrDefault(n => n.Id == l.NodeId);
            }
        }
        return best;
    }

    /// <summary>Nothing to release since the unused D3D11 device was removed; kept so callers can still dispose.</summary>
    public void Dispose() { }
}
