using System.Numerics;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Auther.Drawing3D;

/// <summary>
/// Vortice Direct3D11 DaVinci Studio Renderer managing HLSL ink-and-seam shaders,
/// orbit camera matrices, exploded-view interpolation, and GPU picking state.
/// </summary>
public sealed class DaVinciStudioRenderer : IDisposable
{
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11VertexShader? _inkVs;
    private ID3D11PixelShader? _inkPs;
    private bool _disposed;

    public bool IsGpuInitialized => _device is not null;
    public Scene3D ActiveScene { get; private set; } = DynamicSceneLoader.LoadPreset("turbofan_engine");
    public string? SelectedNodeId { get; set; }
    public float ExplodeAmount { get; set; }
    public float OrbitYaw { get; set; } = 0.55f;
    public float OrbitPitch { get; set; } = 0.35f;
    public float OrbitDistance { get; set; } = 5.4f;

    public bool TryInitializeGpu()
    {
        if (_device is not null) return true;
        try
        {
            D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0],
                out _device,
                out _context);

            var shaderPath = Path.Combine(AppContext.BaseDirectory, "Shaders", "davinci_ink_and_seam.hlsl");
            if (File.Exists(shaderPath) && _device is not null)
            {
                var source = File.ReadAllText(shaderPath);
                var vsBytes = Compiler.Compile(source, "VSMain", shaderPath, "vs_5_0");
                var psBytes = Compiler.Compile(source, "PSMain", shaderPath, "ps_5_0");
                _inkVs = _device.CreateVertexShader(vsBytes.Span);
                _inkPs = _device.CreatePixelShader(psBytes.Span);
            }
            return _device is not null;
        }
        catch
        {
            return false;
        }
    }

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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _inkPs?.Dispose();
        _inkVs?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
